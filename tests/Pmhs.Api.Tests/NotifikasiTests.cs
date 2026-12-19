using System.Net;
using System.Net.Http.Json;
using Dapper;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Pmhs.Api.Auth;
using Pmhs.Api.PetiNotifikasi;

namespace Pmhs.Api.Tests;

public sealed class NotifikasiTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private HttpClient Admin() => factory.ClientAs("pentadbir", [Peranan.PentadbirSistem]);

    private static string Unik(string awalan) => $"{awalan}{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}";

    private async Task SqlAsync(string sql, object? param = null)
    {
        _ = factory.Server; // starting the API applies the migrations
        await using var ds = NpgsqlDataSource.Create(factory.ConnectionString);
        await using var conn = await ds.OpenConnectionAsync();
        await conn.ExecuteAsync(sql, param);
    }

    private async Task<T> SkalarAsync<T>(string sql, object? param = null)
    {
        await using var ds = NpgsqlDataSource.Create(factory.ConnectionString);
        await using var conn = await ds.OpenConnectionAsync();
        return await conn.ExecuteScalarAsync<T>(sql, param) ?? throw new InvalidOperationException("tiada nilai");
    }

    private async Task<string> SyarikatAsync()
    {
        var id = Unik("SN");
        await SqlAsync("INSERT INTO teras.syarikat (id, nama) VALUES (@id, 'Syarikat ujian notifikasi')", new { id });
        return id;
    }

    private async Task<string> KenderaanAsync(string syarikat, DateOnly? permitLuput = null)
    {
        var no = Unik("NT");
        await SqlAsync("INSERT INTO teras.kenderaan (no_pendaftaran, syarikat_id, mod_kod, permit_luput, no_permit) VALUES (@no, @syarikat, 'BAS_HENTI', @permitLuput, 'P-1')",
            new { no, syarikat, permitLuput });
        return no;
    }

    private Task AmaranAsync(string no, string syarikat, string tahap, string mesej) => SqlAsync("""
        INSERT INTO telematik.amaran (masa, no_pendaftaran, syarikat_id, jenis, tahap, mesej) VALUES (now(), @no, @syarikat, 'LAJU_BERLEBIHAN', @tahap, @mesej)
        """, new { no, syarikat, tahap, mesej });

    private static async Task<SenaraiNotifikasi> PetiAsync(HttpClient c, bool belum = false)
    {
        var res = await c.GetAsync("/api/notifikasi?had=100" + (belum ? "&belumDibaca=true" : ""));
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        return (await res.Content.ReadFromJsonAsync<SenaraiNotifikasi>())!;
    }

    [Fact]
    public async Task Amaran_tinggi_sampai_kepada_pengendali_syarikat_sendiri_dan_uppl_sahaja()
    {
        var a = await SyarikatAsync();
        var b = await SyarikatAsync();
        var no = await KenderaanAsync(a);
        var mesej = "Laju 130 km/j " + Unik("");
        await AmaranAsync(no, a, "TINGGI", mesej);
        await AmaranAsync(no, a, "RENDAH", "rendah " + mesej); // below the default minimum: no notification

        var opA = await PetiAsync(factory.ClientAs("op-a-" + a, [Peranan.PengendaliSyarikat], a));
        var item = Assert.Single(opA.Item, n => n.Isi.Contains(mesej));
        Assert.Equal("AMARAN_TELEMATIK", item.Jenis);
        Assert.Equal("TINGGI", item.Tahap);
        Assert.Equal("/amaran", item.Pautan);
        Assert.Contains(no, item.Tajuk);
        Assert.False(item.Dibaca);
        Assert.DoesNotContain(opA.Item, n => n.Isi.Contains("rendah " + mesej));

        Assert.DoesNotContain((await PetiAsync(factory.ClientAs("op-b-" + b, [Peranan.PengendaliSyarikat], b))).Item, n => n.Isi.Contains(mesej));
        Assert.Contains((await PetiAsync(factory.ClientAs("uppl1", [Peranan.PegawaiUppl]))).Item, n => n.Isi.Contains(mesej));
        Assert.DoesNotContain((await PetiAsync(factory.ClientAs("bat1", [Peranan.PegawaiBat]))).Item, n => n.Isi.Contains(mesej));
        // An operator token without a company sees no company's notifications.
        Assert.DoesNotContain((await PetiAsync(factory.ClientAs("op-tiada", [Peranan.PengendaliSyarikat]))).Item, n => n.Isi.Contains(mesej));
    }

    [Fact]
    public async Task Status_dibaca_disimpan_bagi_setiap_pengguna()
    {
        var a = await SyarikatAsync();
        var no = await KenderaanAsync(a);
        await AmaranAsync(no, a, "KRITIKAL", "satu " + no);
        await AmaranAsync(no, a, "KRITIKAL", "dua " + no);

        var op1 = factory.ClientAs("op1-" + a, [Peranan.PengendaliSyarikat], a);
        var op2 = factory.ClientAs("op2-" + a, [Peranan.PengendaliSyarikat], a);
        var awal = await PetiAsync(op1);
        Assert.Equal(2, awal.BelumDibaca);
        Assert.Equal(15, awal.SelangSaat);

        var pertama = awal.Item.Single(n => n.Isi.StartsWith("satu"));
        Assert.Equal(HttpStatusCode.NoContent, (await op1.PostAsync($"/api/notifikasi/{pertama.Id}/dibaca", null)).StatusCode);
        var selepas = await PetiAsync(op1);
        Assert.Equal(1, selepas.BelumDibaca);
        Assert.True(selepas.Item.Single(n => n.Id == pertama.Id).Dibaca);
        Assert.Single((await PetiAsync(op1, belum: true)).Item);
        Assert.Equal(2, (await PetiAsync(op2)).BelumDibaca); // another user of the same company is unaffected

        // Someone who cannot see it cannot mark it either.
        var lain = await SyarikatAsync();
        Assert.Equal(HttpStatusCode.NotFound,
            (await factory.ClientAs("op-lain", [Peranan.PengendaliSyarikat], lain).PostAsync($"/api/notifikasi/{pertama.Id}/dibaca", null)).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await op1.PostAsync("/api/notifikasi/dibaca-semua", null)).StatusCode);
        Assert.Equal(0, (await PetiAsync(op1)).BelumDibaca);
    }

    [Fact]
    public async Task Pentadbir_mengubah_penerima_dan_tahap_minimum()
    {
        var a = await SyarikatAsync();
        var no = await KenderaanAsync(a);
        var kod = "AMARAN_TELEMATIK";
        var asal = (await Admin().GetFromJsonAsync<List<JenisNotifikasi>>("/api/pentadbiran/notifikasi/jenis"))!.Single(j => j.Kod == kod);
        try
        {
            // The driver role is not allowed for telematics alerts.
            var salah = await Admin().PutAsJsonAsync($"/api/pentadbiran/notifikasi/jenis/{kod}",
                new JenisNotifikasiMasuk(true, [Peranan.Pemandu], "TINGGI", "TINGGI", asal.TajukTemplat, asal.IsiTemplat));
            Assert.Equal(HttpStatusCode.BadRequest, salah.StatusCode);

            var ok = await Admin().PutAsJsonAsync($"/api/pentadbiran/notifikasi/jenis/{kod}",
                new JenisNotifikasiMasuk(true, [.. asal.Peranan, Peranan.PegawaiBat], "TINGGI", "RENDAH", "Amaran {no_pendaftaran}", "Ujian: {mesej}"));
            Assert.Equal(HttpStatusCode.NoContent, ok.StatusCode);
            await AmaranAsync(no, a, "RENDAH", "rendah-bat " + no);

            var bat = await PetiAsync(factory.ClientAs("bat2", [Peranan.PegawaiBat]));
            var n = Assert.Single(bat.Item, x => x.Isi == "Ujian: rendah-bat " + no);
            Assert.Equal($"Amaran {no}", n.Tajuk);

            Assert.True(await SkalarAsync<bool>(
                "SELECT EXISTS (SELECT 1 FROM tadbir.log_audit WHERE tindakan = 'JENIS_NOTIFIKASI_DIKEMAS_KINI' AND sasaran = @kod)", new { kod }));

            // Switched off: nothing is created.
            await Admin().PutAsJsonAsync($"/api/pentadbiran/notifikasi/jenis/{kod}",
                new JenisNotifikasiMasuk(false, asal.Peranan, "TINGGI", "RENDAH", asal.TajukTemplat, asal.IsiTemplat));
            await AmaranAsync(no, a, "KRITIKAL", "mati " + no);
            Assert.DoesNotContain((await PetiAsync(factory.ClientAs("uppl2", [Peranan.PegawaiUppl]))).Item, x => x.Isi.Contains("mati " + no));
        }
        finally
        {
            await Admin().PutAsJsonAsync($"/api/pentadbiran/notifikasi/jenis/{kod}",
                new JenisNotifikasiMasuk(asal.Aktif, asal.Peranan, asal.Tahap, asal.TahapMinimum, asal.TajukTemplat, asal.IsiTemplat));
        }
    }

    [Fact]
    public async Task Pengumuman_dalaman_kepada_peranan_dan_syarikat_dipilih()
    {
        var a = await SyarikatAsync();
        var b = await SyarikatAsync();
        var tajuk = "Penyelenggaraan sistem " + Unik("");
        var res = await Admin().PostAsJsonAsync("/api/pentadbiran/notifikasi/pengumuman",
            new PengumumanDalamanMasuk(tajuk, "Sistem tidak tersedia pada 2 pagi.", [Peranan.PengendaliSyarikat, Peranan.PegawaiBppp], a, "SEDERHANA"));
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);

        Assert.Contains((await PetiAsync(factory.ClientAs("op-u-" + a, [Peranan.PengendaliSyarikat], a))).Item, n => n.Tajuk == tajuk && n.Pautan == null);
        Assert.DoesNotContain((await PetiAsync(factory.ClientAs("op-u-" + b, [Peranan.PengendaliSyarikat], b))).Item, n => n.Tajuk == tajuk);
        Assert.Contains((await PetiAsync(factory.ClientAs("bppp-u", [Peranan.PegawaiBppp]))).Item, n => n.Tajuk == tajuk);
        Assert.DoesNotContain((await PetiAsync(factory.ClientAs("uppl-u", [Peranan.PegawaiUppl]))).Item, n => n.Tajuk == tajuk);

        var tiadaPenerima = await Admin().PostAsJsonAsync("/api/pentadbiran/notifikasi/pengumuman",
            new PengumumanDalamanMasuk(tajuk, "Isi", [], null, "MAKLUMAN"));
        Assert.Equal(HttpStatusCode.BadRequest, tiadaPenerima.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await factory.ClientAs("bppp-u", [Peranan.PegawaiBppp]).PostAsJsonAsync(
            "/api/pentadbiran/notifikasi/pengumuman", new PengumumanDalamanMasuk(tajuk, "Isi", [Peranan.PegawaiBppp], null, "MAKLUMAN"))).StatusCode);

        var terkini = await Admin().GetFromJsonAsync<List<NotifikasiDihantar>>("/api/pentadbiran/notifikasi/terkini?jenis=PENGUMUMAN_DALAMAN");
        Assert.Contains(terkini!, n => n.Tajuk == tajuk && n.SyarikatId == a && n.Dibaca == 0);
    }

    [Fact]
    public async Task Aduan_awam_baharu_dan_ditutup()
    {
        var a = await SyarikatAsync();
        var rujukan = Unik("ADU");
        await SqlAsync("""
            INSERT INTO pemandu.aduan (no_rujukan, syarikat_id, kategori, keterangan) VALUES (@rujukan, @a, 'TAMBANG', 'Pemandu mengenakan caj berlebihan.')
            """, new { rujukan, a });
        var bppp = await PetiAsync(factory.ClientAs("bppp-a", [Peranan.PegawaiBppp]));
        var n = Assert.Single(bppp.Item, x => x.Tajuk.Contains(rujukan));
        Assert.StartsWith("/aduan/", n.Pautan);
        Assert.StartsWith("Tambang:", n.Isi);

        var op = factory.ClientAs("op-adu-" + a, [Peranan.PengendaliSyarikat], a);
        Assert.Equal("/pengendali/aduan", (await PetiAsync(op)).Item.Single(x => x.Tajuk.Contains(rujukan)).Pautan);

        await SqlAsync("UPDATE pemandu.aduan SET status = 'SELESAI', berasas = true, catatan_pegawai = 'Amaran diberi.' WHERE no_rujukan = @rujukan", new { rujukan });
        Assert.Contains((await PetiAsync(op)).Item, x => x.Jenis == "ADUAN_DITUTUP" && x.Tajuk == $"Aduan {rujukan} selesai" && x.Isi == "Amaran diberi.");
    }

    [Fact]
    public async Task Peringatan_tamat_tempoh_dihantar_sekali_bagi_setiap_peringkat()
    {
        var a = await SyarikatAsync();
        var hariIni = new DateOnly(2027, 3, 1);
        var no = await KenderaanAsync(a, hariIni.AddDays(5));
        var penyemak = factory.Services.GetRequiredService<PenyemakLuput>();
        var op = factory.ClientAs("op-luput-" + a, [Peranan.PengendaliSyarikat], a);

        Assert.True(await penyemak.SemakAsync(hariIni, CancellationToken.None) >= 1);
        var item = Assert.Single((await PetiAsync(op)).Item, x => x.Jenis == "PERMIT_LUPUT" && x.Tajuk.Contains(no));
        Assert.Contains("akan tamat dalam 5 hari", item.Tajuk);
        Assert.Equal("SEDERHANA", item.Tahap);

        await penyemak.SemakAsync(hariIni.AddDays(1), CancellationToken.None); // still the same stage: no repeat
        Assert.Single((await PetiAsync(op)).Item, x => x.Jenis == "PERMIT_LUPUT" && x.Tajuk.Contains(no));

        await penyemak.SemakAsync(hariIni.AddDays(5), CancellationToken.None); // expiry day
        var tamat = Assert.Single((await PetiAsync(op)).Item, x => x.Jenis == "PERMIT_LUPUT" && x.Tajuk.Contains("tamat hari ini") && x.Tajuk.Contains(no));
        Assert.Equal("TINGGI", tamat.Tahap);
    }

    [Fact]
    public async Task Pemandu_hanya_melihat_notifikasi_dirinya()
    {
        var a = await SyarikatAsync();
        var noKp1 = "8801" + Random.Shared.NextInt64(10000000, 99999999);
        var noKp2 = "8802" + Random.Shared.NextInt64(10000000, 99999999);
        var hariIni = new DateOnly(2027, 4, 1);
        foreach (var (kp, luput) in new[] { (noKp1, hariIni.AddDays(20)), (noKp2, hariIni.AddDays(200)) })
        {
            await SqlAsync("""
                WITH d AS (INSERT INTO pemandu.pemandu (no_kp, nama, syarikat_id, kod_qr, dicipta_oleh)
                           VALUES (@kp, 'Pemandu ' || @kp, @a, @qr, 'ujian') RETURNING id)
                INSERT INTO pemandu.lesen (pemandu_id, jenis, kelas, tarikh_luput, status) SELECT id, 'PSV', 'B', @luput, 'SAH' FROM d
                """, new { kp, a, qr = Guid.NewGuid().ToString("N"), luput });
        }
        await factory.Services.GetRequiredService<PenyemakLuput>().SemakAsync(hariIni, CancellationToken.None);

        var p1 = await PetiAsync(factory.ClientAs(noKp1, [Peranan.Pemandu]));
        var n = Assert.Single(p1.Item, x => x.Jenis == "LESEN_PSV_LUPUT");
        Assert.Null(n.Pautan); // the app has no portal links
        Assert.Contains("akan tamat dalam 20 hari", n.Tajuk);
        Assert.DoesNotContain((await PetiAsync(factory.ClientAs(noKp2, [Peranan.Pemandu]))).Item, x => x.Jenis == "LESEN_PSV_LUPUT");
        // The operator gets the same reminder with a link to the driver.
        Assert.Contains((await PetiAsync(factory.ClientAs("op-psv-" + a, [Peranan.PengendaliSyarikat], a))).Item,
            x => x.Jenis == "LESEN_PSV_LUPUT" && x.Pautan!.StartsWith("/pengendali/pemandu/"));
    }

    [Fact]
    public async Task Sos_dan_mesej_aplikasi_pemandu()
    {
        var a = await SyarikatAsync();
        var noKp = "8803" + Random.Shared.NextInt64(10000000, 99999999);
        var pemandu = await SkalarAsync<Guid>("""
            INSERT INTO pemandu.pemandu (no_kp, nama, syarikat_id, kod_qr, dicipta_oleh) VALUES (@noKp, 'Ali bin Abu', @a, @qr, 'ujian') RETURNING id
            """, new { noKp, a, qr = Guid.NewGuid().ToString("N") });
        var sos = await SkalarAsync<long>("""
            INSERT INTO apl.sos (uuid_klien, pemandu_id, syarikat_id, masa_klien, catatan) VALUES (gen_random_uuid(), @pemandu, @a, now(), 'Tayar pecah') RETURNING id
            """, new { pemandu, a });
        await SqlAsync("INSERT INTO apl.mesej (uuid_klien, pemandu_id, syarikat_id, arah, pengirim, pihak, isi) VALUES (gen_random_uuid(), @pemandu, @a, 'DARI_PEMANDU', @noKp, 'PEMANDU', 'Saya lewat 10 minit')",
            new { pemandu, a, noKp });

        var op = await PetiAsync(factory.ClientAs("op-sos-" + a, [Peranan.PengendaliSyarikat], a));
        var s = Assert.Single(op.Item, n => n.Jenis == "SOS_BARU");
        Assert.Equal("KRITIKAL", s.Tahap);
        Assert.Equal("SOS: Ali bin Abu", s.Tajuk);
        Assert.Contains(op.Item, n => n.Jenis == "MESEJ_DARI_PEMANDU" && n.Isi == "Saya lewat 10 minit");
        Assert.Contains((await PetiAsync(factory.ClientAs("uppl-sos", [Peranan.PegawaiUppl]))).Item, n => n.Jenis == "SOS_BARU" && n.Tajuk == "SOS: Ali bin Abu");

        await SqlAsync("UPDATE apl.sos SET ditangani_pada = now(), ditangani_oleh = 'op1', tindakan = 'Kenderaan ganti dihantar' WHERE id = @sos", new { sos });
        await SqlAsync("INSERT INTO apl.mesej (pemandu_id, syarikat_id, arah, pengirim, pihak, isi) VALUES (@pemandu, @a, 'KE_PEMANDU', 'op1', 'PENGENDALI', 'Baik, terima kasih')",
            new { pemandu, a });
        var app = await PetiAsync(factory.ClientAs(noKp, [Peranan.Pemandu]));
        Assert.Contains(app.Item, n => n.Jenis == "SOS_DITANGANI" && n.Isi.Contains("Kenderaan ganti dihantar"));
        Assert.Contains(app.Item, n => n.Jenis == "MESEJ_KE_PEMANDU" && n.Tajuk == "Mesej baharu daripada syarikat anda");
        Assert.DoesNotContain(app.Item, n => n.Jenis is "SOS_BARU" or "MESEJ_DARI_PEMANDU");
    }

    [Fact]
    public async Task Notis_apad_kepada_pengendali_teksi_dan_pelancongan()
    {
        var a = await SyarikatAsync();
        var no = await KenderaanAsync(a);
        await SqlAsync("INSERT INTO teksi.notifikasi (modul, no_pendaftaran, syarikat_id, mesej, dihantar_oleh) VALUES ('TEK', @no, @a, 'Meter tidak ditentukur', 'bppp1')", new { no, a });
        await SqlAsync("INSERT INTO pelancongan.notifikasi (no_pendaftaran, syarikat_id, sasaran, mesej, dihantar_oleh) VALUES (@no, @a, 'PENGENDALI', 'Lesen TOBTAB tamat', 'bppp1')", new { no, a });
        await SqlAsync("INSERT INTO pelancongan.notifikasi (no_pendaftaran, syarikat_id, sasaran, mesej, dihantar_oleh) VALUES (@no, @a, 'MOTAC', 'Untuk MOTAC sahaja', 'bppp1')", new { no, a });

        var op = await PetiAsync(factory.ClientAs("op-notis-" + a, [Peranan.PengendaliSyarikat], a));
        Assert.Contains(op.Item, n => n.Jenis == "NOTIS_TEKSI" && n.Isi == "Meter tidak ditentukur" && n.Pautan == "/teksi/notifikasi");
        Assert.Contains(op.Item, n => n.Jenis == "NOTIS_PELANCONGAN" && n.Isi == "Lesen TOBTAB tamat");
        Assert.DoesNotContain(op.Item, n => n.Isi == "Untuk MOTAC sahaja");
    }

    [Fact]
    public async Task Akaun_mesin_tiada_peti_notifikasi()
    {
        var res = await factory.ClientAs("penyedia", [Peranan.SistemTelematik]).GetAsync("/api/notifikasi");
        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
    }
}
