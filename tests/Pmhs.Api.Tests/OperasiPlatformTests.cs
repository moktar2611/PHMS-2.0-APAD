using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using MimeKit;
using Npgsql;
using Pmhs.Api.Auth;
using Pmhs.Api.Pemandu;
using Pmhs.Api.Pentadbiran;
using Pmhs.Api.PetiNotifikasi;
using Pmhs.Api.Sistem;
using Pmhs.Api.Telematik;

namespace Pmhs.Api.Tests;

/// <summary>Platform operations from the module audit: job runner, GPS de-duplication, read audit, export log,
/// e-mail queue, data retention and process roles.</summary>
public sealed class OperasiPlatformTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private HttpClient Admin() => factory.ClientAs("pentadbir", [Peranan.PentadbirSistem]);
    private HttpClient Pegawai(string nama = "bppp") => factory.ClientAs(nama, [Peranan.PegawaiBppp]);

    private static string Unik(string awalan) => $"{awalan}{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}";

    private async Task<T> SqlAsync<T>(string sql, object? param = null)
    {
        await using var conn = new NpgsqlConnection(factory.ConnectionString);
        return await conn.ExecuteScalarAsync<T>(sql, param) ?? default!;
    }

    private async Task<string> SyarikatAsync()
    {
        var id = Unik("O-");
        Assert.Equal(HttpStatusCode.Created, (await Admin().PostAsJsonAsync("/api/pentadbiran/syarikat", new SyarikatMasuk(id, "Syarikat Operasi", null))).StatusCode);
        return id;
    }

    private async Task SetParameterAsync(string kunci, int nilai) =>
        await SqlAsync<int>("UPDATE tadbir.parameter SET nilai = @nilai WHERE kunci = @kunci", new { kunci, nilai });

    // ---------- Job runner ----------

    [Fact]
    public async Task Kerja_gagal_tidak_menghentikan_proses_dan_status_direkod()
    {
        var kerja = factory.Services.GetRequiredService<PencatatKerja>();
        var kod = Unik("UJIAN_");

        Assert.False(await kerja.JalankanAsync(kod, _ => throw new InvalidOperationException("ralat ujian"), CancellationToken.None));
        Assert.True(await kerja.JalankanAsync(kod, _ => Task.CompletedTask, CancellationToken.None));

        await using var conn = new NpgsqlConnection(factory.ConnectionString);
        var s = (await PencatatKerja.SenaraiAsync(conn, CancellationToken.None)).Single(x => x.Kod == kod);
        Assert.Equal(1, s.BilGagal);
        Assert.Equal(1, s.BilBerjaya);
        Assert.Contains("ralat ujian", s.RalatTerakhir);
        Assert.True(s.BerjayaTerakhir >= s.GagalTerakhir);

        var status = await Admin().GetFromJsonAsync<JsonElement>("/api/pentadbiran/status");
        Assert.Contains(status.GetProperty("kerja").EnumerateArray(), k => k.GetProperty("kod").GetString() == kod);
    }

    [Fact]
    public async Task Pembatalan_bukan_kegagalan()
    {
        var kerja = factory.Services.GetRequiredService<PencatatKerja>();
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            kerja.JalankanAsync(Unik("BATAL_"), ct => Task.Delay(1000, ct), cts.Token));
    }

    // ---------- GPS de-duplication ----------

    [Fact]
    public async Task Kedudukan_pendua_ditolak_dan_dikira()
    {
        var syarikat = await SyarikatAsync();
        var no = Unik("D");
        Assert.Equal(HttpStatusCode.Created,
            (await Admin().PostAsJsonAsync("/api/pentadbiran/kenderaan", new KenderaanMasuk(no, syarikat, "BAS_EKSPRES", null))).StatusCode);
        var masa = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        var fix = new KedudukanMasuk(masa, no, syarikat, 3.2, 101.6, 40, 90);
        var telematik = factory.ClientAs("penyedia", [Peranan.SistemTelematik]);

        var r1 = await (await telematik.PostAsJsonAsync("/api/telematik/kedudukan", new[] { fix })).Content.ReadFromJsonAsync<JsonElement>();
        var r2 = await (await telematik.PostAsJsonAsync("/api/telematik/kedudukan", new[] { fix, fix })).Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(1, r1.GetProperty("diterima").GetInt32());
        Assert.Equal(2, r2.GetProperty("diterima").GetInt32()); // valid fixes; the duplicates are counted separately
        Assert.Equal(2, r2.GetProperty("pendua").GetInt32());
        Assert.Equal(1L, await SqlAsync<long>(
            "SELECT count(*) FROM telematik.kedudukan WHERE no_pendaftaran = @no", new { no }));
    }

    // ---------- Read-access audit ----------

    [Fact]
    public async Task Paparan_profil_pemandu_dan_carian_diaudit_dan_boleh_dimatikan()
    {
        var syarikat = await SyarikatAsync();
        var kp = $"{Random.Shared.NextInt64(10_000_000_000, 99_999_999_999)}1";
        var res = await Admin().PostAsJsonAsync("/api/pemandu", new PemanduMasuk(kp, "Audit bin Baca", null, syarikat));
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        var id = (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid().ToString();
        var pegawai = Unik("pegawai");

        Assert.Equal(HttpStatusCode.OK, (await Pegawai(pegawai).GetAsync($"/api/pemandu/{id}")).StatusCode);
        Assert.Equal(1L, await SqlAsync<long>(
            "SELECT count(*) FROM tadbir.log_audit WHERE pelaku = @pegawai AND tindakan = 'PEMANDU_DILIHAT' AND sasaran = @id",
            new { pegawai, id }));

        await SetParameterAsync(KunciParameterAudit.LogCapaian, 0);
        try
        {
            Assert.Equal(HttpStatusCode.OK, (await Pegawai(pegawai).GetAsync($"/api/pemandu/{id}")).StatusCode);
            Assert.Equal(1L, await SqlAsync<long>(
                "SELECT count(*) FROM tadbir.log_audit WHERE pelaku = @pegawai AND tindakan = 'PEMANDU_DILIHAT'", new { pegawai }));
        }
        finally
        {
            await SetParameterAsync(KunciParameterAudit.LogCapaian, 1);
        }
    }

    // ---------- Export log ----------

    [Fact]
    public async Task Log_eksport_direkod_dan_hanya_pentadbir_boleh_baca()
    {
        var pegawai = Unik("eksport");
        var tajuk = Unik("Laporan ");
        Assert.Equal(HttpStatusCode.NoContent, (await Pegawai(pegawai).PostAsJsonAsync("/api/eksport/log",
            new EksportMasuk(tajuk, "api/pemandu", "CSV", 12))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Pegawai(pegawai).PostAsJsonAsync("/api/eksport/log",
            new EksportMasuk(tajuk, "api/pemandu", "EXE", 1))).StatusCode);

        var log = await Admin().GetFromJsonAsync<HalamanEksport>("/api/pentadbiran/log-eksport", Json);
        var r = Assert.Single(log!.Rekod, x => x.Tajuk == tajuk);
        Assert.Equal(pegawai, r.Pelaku);
        Assert.Equal(12, r.BilBaris);

        Assert.Equal(HttpStatusCode.Forbidden, (await Pegawai().GetAsync("/api/pentadbiran/log-eksport")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await factory.ClientAs("pemandu", [Peranan.Pemandu]).GetAsync("/api/eksport/tetapan")).StatusCode);

        // Append-only, like the audit trail.
        await Assert.ThrowsAsync<PostgresException>(() => SqlAsync<int>("DELETE FROM tadbir.log_eksport WHERE tajuk = @tajuk", new { tajuk }));
    }

    // ---------- E-mail queue ----------

    private sealed class PosPalsu : IPosEmel
    {
        public List<MimeMessage> Dihantar { get; } = [];
        public int GagalSebelum { get; set; }

        public Task HantarAsync(MimeMessage mesej, CancellationToken ct)
        {
            if (GagalSebelum-- > 0) throw new IOException("SMTP tidak tersedia");
            Dihantar.Add(mesej);
            return Task.CompletedTask;
        }
    }

    private PenghantarEmel Penghantar(PosPalsu pos) => new(
        factory.Services.GetRequiredService<NpgsqlDataSource>(), factory.Pengguna, pos,
        new TetapanEmel { Hos = "smtp.ujian", Daripada = "PMHS <noreply@ujian.local>" },
        factory.Services.GetRequiredService<IConfiguration>(), NullLogger<PenghantarEmel>.Instance);

    private void TambahPengguna(string nama, string peranan, string? syarikat, string? emel, bool aktif = true) =>
        factory.Pengguna.Pengguna[nama] = new Pengguna(nama, nama, nama, null, emel, aktif, syarikat, [peranan], true, [], DateTimeOffset.UtcNow);

    [Fact]
    public async Task Emel_dihantar_mengikut_peranan_dan_syarikat_dengan_cubaan_semula()
    {
        var syarikat = await SyarikatAsync();
        var lain = await SyarikatAsync();
        var awalan = Unik("e").ToLowerInvariant();
        TambahPengguna($"{awalan}-bppp", Peranan.PegawaiBppp, null, $"{awalan}-bppp@ujian.local");
        TambahPengguna($"{awalan}-op", Peranan.PengendaliSyarikat, syarikat, $"{awalan}-op@ujian.local");
        TambahPengguna($"{awalan}-oplain", Peranan.PengendaliSyarikat, lain, $"{awalan}-oplain@ujian.local");
        TambahPengguna($"{awalan}-tiada", Peranan.PegawaiBppp, null, null);
        TambahPengguna($"{awalan}-nyahaktif", Peranan.PegawaiBppp, null, $"{awalan}-x@ujian.local", aktif: false);

        await SqlAsync<int>("UPDATE notifikasi.jenis SET emel = true WHERE kod = 'AMARAN_TELEMATIK'");
        var id = await SqlAsync<long>("""
            INSERT INTO notifikasi.notifikasi (jenis, tahap, tajuk, isi, peranan, syarikat_id)
            VALUES ('AMARAN_TELEMATIK', 'KRITIKAL', @tajuk, 'Isi ujian', @peranan, @syarikat) RETURNING id
            """, new { tajuk = $"SOS {awalan}", peranan = new[] { Peranan.PegawaiBppp, Peranan.PengendaliSyarikat, Peranan.Pemandu }, syarikat });

        var pos = new PosPalsu { GagalSebelum = 1 };
        await Penghantar(pos).JalankanAsync(CancellationToken.None);
        await Penghantar(pos).JalankanAsync(CancellationToken.None);

        var kepada = pos.Dihantar.Where(m => (m.Subject ?? "").Contains(awalan, StringComparison.Ordinal))
            .SelectMany(m => m.To.Mailboxes.Select(x => x.Address)).Where(a => a.StartsWith(awalan)).Order().ToList();
        Assert.Equal([$"{awalan}-bppp@ujian.local", $"{awalan}-op@ujian.local"], kepada);
        Assert.Equal(0L, await SqlAsync<long>(
            "SELECT count(*) FROM notifikasi.emel_keluar WHERE notifikasi_id = @id AND status <> 'DIHANTAR'", new { id }));

        // Already worked out: a third round sends nothing new for this notification.
        var sebelum = pos.Dihantar.Count;
        await Penghantar(pos).JalankanAsync(CancellationToken.None);
        Assert.Equal(sebelum, pos.Dihantar.Count);
    }

    // ---------- Retention ----------

    [Fact]
    public async Task Pengekalan_memadam_log_integrasi_lama_mengikut_parameter()
    {
        var operasi = Unik("UJIAN_");
        await SqlAsync<int>("""
            INSERT INTO integrasi.log_panggilan (masa, arah, sistem, operasi, berjaya, tempoh_ms)
            VALUES (now() - interval '400 days', 'KELUAR', 'MYSIKAP', @operasi, true, 5),
                   (now() - interval '1 day', 'KELUAR', 'MYSIKAP', @operasi, true, 5)
            """, new { operasi });

        var pengekalan = factory.Services.GetRequiredService<PengekalanData>();
        await SetParameterAsync(KunciPengekalan.LogIntegrasiHari, 0);
        await pengekalan.JalankanAsync(CancellationToken.None);
        Assert.Equal(2L, await SqlAsync<long>("SELECT count(*) FROM integrasi.log_panggilan WHERE operasi = @operasi", new { operasi }));

        await SetParameterAsync(KunciPengekalan.LogIntegrasiHari, 365);
        await pengekalan.JalankanAsync(CancellationToken.None);
        Assert.Equal(1L, await SqlAsync<long>("SELECT count(*) FROM integrasi.log_panggilan WHERE operasi = @operasi", new { operasi }));
    }

    // ---------- Anti-robot proof on public forms ----------

    private static AduanAwamMasuk Aduan(string? bukti) => new(null, "WXY1234", "KELAKUAN",
        "Pemandu bercakap kasar dengan penumpang warga emas.", null, null, null, null, null, bukti);

    [Fact]
    public async Task Borang_awam_perlu_bukti_anti_robot_sekali_guna()
    {
        var awam = factory.CreateClient();
        var tanpa = await awam.PostAsJsonAsync("/api/awam/aduan", Aduan(null));
        Assert.Equal(HttpStatusCode.BadRequest, tanpa.StatusCode);
        Assert.Contains("bukti", await tanpa.Content.ReadAsStringAsync());

        var bukti = await BuktiUjian.DapatkanAsync(awam);
        Assert.Equal(HttpStatusCode.Created, (await awam.PostAsJsonAsync("/api/awam/aduan", Aduan(bukti))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await awam.PostAsJsonAsync("/api/awam/aduan", Aduan(bukti))).StatusCode); // replay

        // A wrong answer with a valid signature, and a forged signature, are both refused.
        var j = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(Convert.FromBase64String((await BuktiUjian.DapatkanAsync(awam))!))!;
        string Ubah(string kunci, object nilai)
        {
            var d = j.ToDictionary(x => x.Key, x => (object)x.Value);
            d[kunci] = nilai;
            return Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(d));
        }
        Assert.Equal(HttpStatusCode.BadRequest, (await awam.PostAsJsonAsync("/api/awam/aduan", Aduan(Ubah("number", j["number"].GetInt64() + 1)))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await awam.PostAsJsonAsync("/api/awam/aduan", Aduan(Ubah("signature", new string('0', 64))))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await awam.PostAsJsonAsync("/api/awam/aduan", Aduan("bukan-base64!"))).StatusCode);
    }

    [Fact]
    public async Task Cabaran_tamat_tempoh_ditolak()
    {
        var pengesah = factory.Services.GetRequiredService<PengesahBukti>();
        var c = pengesah.Cipta(1000, 1, DateTimeOffset.UtcNow.AddMinutes(-5));
        var n = Enumerable.Range(0, 1001).First(i => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(c.Salt + i))) == c.Challenge);
        var bukti = Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(new { algorithm = c.Algorithm, challenge = c.Challenge, number = n, salt = c.Salt, signature = c.Signature }));
        Assert.Equal("tamat", pengesah.Semak(bukti, DateTimeOffset.UtcNow));
        Assert.Null(pengesah.Semak(bukti, DateTimeOffset.UtcNow.AddMinutes(-5)));
    }

    [Fact]
    public async Task Anti_robot_boleh_dimatikan_melalui_parameter()
    {
        var awam = factory.CreateClient();
        await SetParameterAsync(KunciCaptcha.Aktif, 0);
        try
        {
            Assert.False((await awam.GetFromJsonAsync<JsonElement>("/api/awam/cabaran")).GetProperty("aktif").GetBoolean());
            Assert.Equal(HttpStatusCode.Created, (await awam.PostAsJsonAsync("/api/awam/aduan", Aduan(null))).StatusCode);
        }
        finally
        {
            await SetParameterAsync(KunciCaptcha.Aktif, 1);
        }
    }

    // ---------- IC numbers encrypted at rest ----------

    [Fact]
    public async Task No_kp_disulitkan_dalam_pangkalan_data_dan_masih_boleh_dicari()
    {
        var syarikat = await SyarikatAsync();
        var kp = $"{Random.Shared.NextInt64(10_000_000_000, 99_999_999_999)}2";
        var res = await Admin().PostAsJsonAsync("/api/pemandu", new PemanduMasuk(kp, "Sulit bin Rahsia", null, syarikat));
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        var id = (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        // Nothing readable in the table: the plain column is empty and the ciphertext does not contain the number.
        await using (var conn = new NpgsqlConnection(factory.ConnectionString))
        {
            var r = await conn.QuerySingleAsync<(string? NoKp, byte[] Sulit, byte[] Indeks)>(
                "SELECT no_kp, no_kp_sulit, no_kp_indeks FROM pemandu.pemandu WHERE id = @id", new { id });
            Assert.Null(r.NoKp);
            Assert.DoesNotContain(kp, System.Text.Encoding.Latin1.GetString(r.Sulit));
            Assert.Equal(32, r.Indeks.Length);
        }

        // Officers still see and search by the number; the same IC cannot be registered twice.
        Assert.Equal(kp, (await Pegawai().GetFromJsonAsync<JsonElement>($"/api/pemandu/{id}")).GetProperty("noKp").GetString());
        var carian = await Pegawai().GetFromJsonAsync<JsonElement>($"/api/pemandu?kp={kp}");
        Assert.Contains(id.ToString(), carian.GetRawText());
        Assert.Equal(HttpStatusCode.BadRequest, (await Admin().PostAsJsonAsync("/api/pemandu", new PemanduMasuk(kp, "Lain", null, null))).StatusCode);

        // A connection without the key (a DBA's psql, a restored backup) cannot decrypt.
        var tanpaKunci = factory.ConnectionString[..factory.ConnectionString.IndexOf(";Options=", StringComparison.Ordinal)];
        await using var c2 = new NpgsqlConnection(tanpaKunci);
        var e = await Assert.ThrowsAsync<PostgresException>(() =>
            c2.ExecuteScalarAsync<string>("SELECT pemandu.kp_buka(no_kp_sulit) FROM pemandu.pemandu WHERE id = @id", new { id }));
        Assert.Contains("Kripto:KunciKp", e.MessageText);
    }

    // ---------- Push notifications ----------

    private sealed class PushPalsu : IPosPush
    {
        public List<MesejPush> Dihantar { get; } = [];
        public HashSet<string> TokenTamat { get; } = [];

        public Task<KeputusanPush> HantarAsync(MesejPush m, CancellationToken ct)
        {
            if (m.Token is not null && TokenTamat.Contains(m.Token)) return Task.FromResult(KeputusanPush.Tamat);
            Dihantar.Add(m);
            return Task.FromResult(KeputusanPush.Berjaya);
        }
    }

    private async Task<(Guid Id, string Kp)> PemanduAsync(string syarikat)
    {
        var kp = $"{Random.Shared.NextInt64(10_000_000_000, 99_999_999_999)}4";
        var res = await Admin().PostAsJsonAsync("/api/pemandu", new PemanduMasuk(kp, "Pemandu Push", null, syarikat));
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        return ((await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid(), kp);
    }

    [Fact]
    public async Task Push_ke_telefon_pemandu_ikut_peraturan_peti_masuk_dan_pengumuman_ke_topik_awam()
    {
        var x = await SyarikatAsync();
        var y = await SyarikatAsync();
        var (a, kpA) = await PemanduAsync(x);
        var (_, kpB) = await PemanduAsync(y);
        var tokenA = "tokenA-" + Guid.NewGuid().ToString("N");
        var tokenB = "tokenB-" + Guid.NewGuid().ToString("N");
        Assert.Equal(HttpStatusCode.NoContent, (await factory.ClientAs(kpA, [Peranan.Pemandu]).PostAsJsonAsync("/api/aplikasi-pemandu/peranti", new PerantiMasuk(tokenA, "android"))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await factory.ClientAs(kpB, [Peranan.Pemandu]).PostAsJsonAsync("/api/aplikasi-pemandu/peranti", new PerantiMasuk(tokenB, "ios"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await factory.ClientAs(kpA, [Peranan.Pemandu]).PostAsJsonAsync("/api/aplikasi-pemandu/peranti", new PerantiMasuk("pendek", "android"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Pegawai().PostAsJsonAsync("/api/aplikasi-pemandu/peranti", new PerantiMasuk(tokenA, "android"))).StatusCode);

        var tajukA = Unik("Lesen PSV anda luput ");
        var tajukY = Unik("Makluman syarikat ");
        await SqlAsync<long>("""
            INSERT INTO notifikasi.notifikasi (jenis, tahap, tajuk, isi, peranan, syarikat_id, pemandu_id)
            VALUES ('PENGUMUMAN_DALAMAN', 'TINGGI', @tajukA, 'Isi peribadi', ARRAY['pemandu'], @x, @a),
                   ('PENGUMUMAN_DALAMAN', 'SEDERHANA', @tajukY, 'Isi syarikat', ARRAY['pemandu'], @y, NULL)
            """, new { tajukA, tajukY, x, a, y });
        var tajukAwam = Unik("Laluan bas baharu ");
        await SqlAsync<int>("INSERT INTO tadbir.pengumuman (tajuk, isi) VALUES (@tajukAwam, 'Mulai esok laluan baharu beroperasi.')", new { tajukAwam });

        var pos = new PushPalsu();
        var penghantar = new PenghantarPush(factory.Services.GetRequiredService<NpgsqlDataSource>(), pos, NullLogger<PenghantarPush>.Instance);
        await penghantar.JalankanAsync(CancellationToken.None);

        // Personal details stay off the lock screen by default (push.butiran = 0).
        var keA = Assert.Single(pos.Dihantar, m => m.Token == tokenA);
        Assert.DoesNotContain("Lesen", keA.Tajuk + keA.Isi);
        Assert.Single(pos.Dihantar, m => m.Token == tokenB); // the company broadcast reaches only company Y's driver
        Assert.Contains(pos.Dihantar, m => m.Topik == KunciPush.TopikAwam && m.Tajuk == tajukAwam);

        // Sent once; an unregistered token is removed.
        var sebelum = pos.Dihantar.Count;
        await penghantar.JalankanAsync(CancellationToken.None);
        Assert.Equal(sebelum, pos.Dihantar.Count);
        pos.TokenTamat.Add(tokenA);
        await SqlAsync<long>("""
            INSERT INTO notifikasi.notifikasi (jenis, tahap, tajuk, isi, peranan, pemandu_id) VALUES ('PENGUMUMAN_DALAMAN', 'RENDAH', 'x', 'y', ARRAY['pemandu'], @a)
            """, new { a });
        await penghantar.JalankanAsync(CancellationToken.None);
        Assert.Equal(0L, await SqlAsync<long>("SELECT count(*) FROM notifikasi.peranti WHERE token = @tokenA", new { tokenA }));
    }

    // ---------- Process roles ----------

    [Theory]
    [InlineData(null, "kerja,pengambilan,web")]
    [InlineData("semua", "kerja,pengambilan,web")]
    [InlineData("web", "web")]
    [InlineData(" Kerja , pengambilan ", "kerja,pengambilan")]
    public void Peranan_proses_dibaca_daripada_tetapan(string? tetapan, string jangka) =>
        Assert.Equal(jangka, new PerananProses(tetapan).ToString());

    [Fact]
    public void Peranan_proses_tidak_dikenali_ditolak() =>
        Assert.ThrowsAny<Exception>(() => new PerananProses("web,salah"));
}
