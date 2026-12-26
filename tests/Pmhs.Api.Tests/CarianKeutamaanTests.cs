using System.Net;
using System.Net.Http.Json;
using Dapper;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using MimeKit;
using Npgsql;
using Pmhs.Api.Auth;
using Pmhs.Api.Pentadbiran;
using Pmhs.Api.PetiNotifikasi;
using Pmhs.Api.Sistem;

namespace Pmhs.Api.Tests;

/// <summary>V0026: global search and personal notification settings.</summary>
public sealed class CarianKeutamaanTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private HttpClient Admin() => factory.ClientAs("pentadbir", [Peranan.PentadbirSistem]);

    private static string Unik(string awalan) => $"{awalan}{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}";

    private async Task<T> SqlAsync<T>(string sql, object? p = null)
    {
        await using var conn = new NpgsqlConnection(factory.ConnectionString);
        return await conn.ExecuteScalarAsync<T>(sql, p) ?? default!;
    }

    private async Task<(string Syarikat, string No)> SyarikatAsync(string nama)
    {
        var s = Unik("CR-");
        Assert.Equal(HttpStatusCode.Created, (await Admin().PostAsJsonAsync("/api/pentadbiran/syarikat", new SyarikatMasuk(s, nama, null))).StatusCode);
        var no = Unik("CRX");
        Assert.Equal(HttpStatusCode.Created, (await Admin().PostAsJsonAsync("/api/pentadbiran/kenderaan", new KenderaanMasuk(no, s, "BAS_HENTI", null))).StatusCode);
        return (s, RujukanEndpoints.NormalkanNoPendaftaran(no));
    }

    private static async Task<JawapanCarian> CariAsync(HttpClient c, string q)
    {
        var res = await c.GetAsync("/api/carian?q=" + Uri.EscapeDataString(q));
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        return (await res.Content.ReadFromJsonAsync<JawapanCarian>())!;
    }

    private static IReadOnlyList<HasilCarian> Kumpulan(JawapanCarian j, string kod) =>
        j.Kumpulan.SingleOrDefault(k => k.Kod == kod)?.Hasil ?? [];

    [Fact]
    public async Task Carian_merentas_rekod_mengikut_peranan_dan_syarikat()
    {
        var tanda = Unik("Zq");
        var (a, noA) = await SyarikatAsync($"Syarikat {tanda} A");
        var (b, noB) = await SyarikatAsync($"Syarikat {tanda} B");
        var kp = "8805" + Random.Shared.NextInt64(10000000, 99999999);
        var pemanduA = await SqlAsync<Guid>("""
            INSERT INTO pemandu.pemandu (no_kp, nama, syarikat_id, kod_qr, dicipta_oleh) VALUES (@kp, 'Pemandu ' || @tanda, @a, @qr, 'ujian') RETURNING id
            """, new { kp, tanda, a, qr = Guid.NewGuid().ToString("N") });
        await SqlAsync<Guid>("""
            INSERT INTO pemandu.pemandu (no_kp, nama, syarikat_id, kod_qr, dicipta_oleh) VALUES (@kp, 'Pemandu ' || @tanda || ' B', @b, @qr, 'ujian') RETURNING id
            """, new { kp = "8806" + Random.Shared.NextInt64(10000000, 99999999), tanda, b, qr = Guid.NewGuid().ToString("N") });
        var rujukan = "ADU-" + tanda.ToUpperInvariant();
        await SqlAsync<long>("""
            INSERT INTO pemandu.aduan (no_rujukan, syarikat_id, no_pendaftaran, kategori, keterangan)
            VALUES (@rujukan, @a, @noA, 'KELAKUAN', 'Pemandu bercakap kasar dengan penumpang.') RETURNING id
            """, new { rujukan, a, noA });
        var kodHentian = Unik("HC");
        await SqlAsync<int>("""
            INSERT INTO bas.hentian (kod, nama, lokasi) VALUES (@kod, 'Hentian ' || @tanda, 'SRID=4326;POINT(101.7 3.15)'::geography) RETURNING id
            """, new { kod = kodHentian, tanda });

        // Officer with driver and complaint access: everything.
        var semua = await CariAsync(Admin(), tanda);
        Assert.Equal(2, Kumpulan(semua, "SYARIKAT").Count(h => h.Rujukan == a || h.Rujukan == b));
        Assert.Contains(Kumpulan(semua, "PEMANDU"), h => h.Rujukan == pemanduA.ToString());
        Assert.Contains(Kumpulan(semua, "HENTIAN"), h => h.Rujukan == kodHentian);
        Assert.Contains(Kumpulan(await CariAsync(Admin(), rujukan.ToLowerInvariant()), "ADUAN"), h => h.Tajuk == rujukan);
        Assert.Equal(noA, Kumpulan(await CariAsync(Admin(), noA), "KENDERAAN")[0].Rujukan);
        // A full IC finds the driver by its hashed index; the IC is never in the answer.
        var olehKp = await CariAsync(Admin(), kp[..6] + "-" + kp[6..8] + "-" + kp[8..]);
        var hasilKp = Assert.Single(Kumpulan(olehKp, "PEMANDU"));
        Assert.Equal(pemanduA.ToString(), hasilKp.Rujukan);
        Assert.DoesNotContain(kp, System.Text.Json.JsonSerializer.Serialize(olehKp));
        Assert.True(await SqlAsync<bool>(
            "SELECT EXISTS (SELECT 1 FROM tadbir.log_audit WHERE tindakan = 'CARIAN_SISTEM' AND butiran->>'carian' = @kp)", new { kp }));

        // BAT may open driver profiles but does not handle complaints.
        var bat = await CariAsync(factory.ClientAs("bat-carian", [Peranan.PegawaiBat]), rujukan);
        Assert.Empty(Kumpulan(bat, "ADUAN"));
        Assert.NotEmpty(Kumpulan(await CariAsync(factory.ClientAs("bat-carian", [Peranan.PegawaiBat]), tanda), "PEMANDU"));

        // An operator only finds its own company's records.
        var op = factory.ClientAs("op-carian", [Peranan.PengendaliSyarikat], a);
        var milik = await CariAsync(op, tanda);
        Assert.All(milik.Kumpulan.Where(k => k.Kod != "HENTIAN").SelectMany(k => k.Hasil), h => Assert.Equal(a, h.SyarikatId));
        Assert.Single(Kumpulan(milik, "PEMANDU"));
        Assert.Empty(Kumpulan(await CariAsync(op, noB), "KENDERAAN"));
        Assert.NotEmpty(Kumpulan(await CariAsync(op, rujukan), "ADUAN"));

        // Too short, wildcards and no access.
        Assert.Empty((await CariAsync(Admin(), "Z")).Kumpulan);
        Assert.Empty(Kumpulan(await CariAsync(Admin(), "%%"), "PEMANDU"));
        Assert.Equal(HttpStatusCode.Unauthorized, (await factory.CreateClient().GetAsync("/api/carian?q=abc")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await factory.ClientAs("pemandu-x", [Peranan.Pemandu]).GetAsync("/api/carian?q=abc")).StatusCode);
    }

    // ---------- Personal notification settings ----------

    private sealed class PosPalsu : IPosEmel
    {
        public List<MimeMessage> Dihantar { get; } = [];

        public Task HantarAsync(MimeMessage mesej, CancellationToken ct)
        {
            Dihantar.Add(mesej);
            return Task.CompletedTask;
        }
    }

    private PenghantarEmel Penghantar(PosPalsu pos) => new(
        factory.Services.GetRequiredService<NpgsqlDataSource>(), factory.Pengguna, pos,
        new TetapanEmel { Hos = "smtp.ujian", Daripada = "PMHS <noreply@ujian.local>" },
        factory.Services.GetRequiredService<IConfiguration>(), NullLogger<PenghantarEmel>.Instance);

    private static async Task<List<KeutamaanNotifikasi>> KeutamaanAsync(HttpClient c) =>
        (await c.GetFromJsonAsync<List<KeutamaanNotifikasi>>("/api/notifikasi/keutamaan"))!;

    private static async Task<SenaraiNotifikasi> PetiAsync(HttpClient c) =>
        (await c.GetFromJsonAsync<SenaraiNotifikasi>("/api/notifikasi?had=100"))!;

    [Fact]
    public async Task Pengguna_boleh_mematikan_jenis_notifikasi_kecuali_kritikal()
    {
        var nama = Unik("bppp-k").ToLowerInvariant();
        var bppp = factory.ClientAs(nama, [Peranan.PegawaiBppp]);
        factory.Pengguna.Pengguna[nama] = new Pengguna(nama, nama, nama, null, $"{nama}@ujian.local", true, null, [Peranan.PegawaiBppp], true, [], DateTimeOffset.UtcNow);

        var asal = await KeutamaanAsync(bppp);
        var ringkasan = Assert.Single(asal, k => k.Jenis == "RINGKASAN_MINGGUAN");
        Assert.True(ringkasan.DalamAplikasi && ringkasan.Emel && ringkasan.BolehSenyap && ringkasan.EmelDihantar);
        Assert.False(Assert.Single(asal, k => k.Jenis == "SOS_BARU").BolehSenyap);
        Assert.DoesNotContain(asal, k => k.Jenis == "RINGKASAN_SYARIKAT"); // operators only

        var res = await bppp.PutAsJsonAsync("/api/notifikasi/keutamaan", new[]
        {
            new KeutamaanMasuk("RINGKASAN_MINGGUAN", false, false),
            new KeutamaanMasuk("SOS_BARU", false, false),
        });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var kini = (await res.Content.ReadFromJsonAsync<List<KeutamaanNotifikasi>>())!;
        Assert.False(kini.Single(k => k.Jenis == "RINGKASAN_MINGGUAN").DalamAplikasi);
        Assert.True(kini.Single(k => k.Jenis == "SOS_BARU").DalamAplikasi); // critical cannot be turned off

        // A type not routed to the user's role is refused.
        Assert.Equal(HttpStatusCode.BadRequest,
            (await bppp.PutAsJsonAsync("/api/notifikasi/keutamaan", new[] { new KeutamaanMasuk("RINGKASAN_SYARIKAT", false, false) })).StatusCode);

        var tajuk = Unik("Ringkasan ujian ");
        var biasa = await SqlAsync<long>("""
            INSERT INTO notifikasi.notifikasi (jenis, tahap, tajuk, isi, peranan) VALUES ('RINGKASAN_MINGGUAN', 'MAKLUMAN', @tajuk, 'isi', '{pegawai-bppp}') RETURNING id
            """, new { tajuk });
        var kritikal = await SqlAsync<long>("""
            INSERT INTO notifikasi.notifikasi (jenis, tahap, tajuk, isi, peranan) VALUES ('RINGKASAN_MINGGUAN', 'KRITIKAL', @tajuk, 'isi', '{pegawai-bppp}') RETURNING id
            """, new { tajuk = tajuk + " K" });

        var peti = await PetiAsync(bppp);
        Assert.DoesNotContain(peti.Item, n => n.Id == biasa);
        Assert.Contains(peti.Item, n => n.Id == kritikal);
        // Another officer still gets it.
        Assert.Contains((await PetiAsync(factory.ClientAs(Unik("bppp-lain"), [Peranan.PegawaiBppp]))).Item, n => n.Id == biasa);

        var pos = new PosPalsu();
        await Penghantar(pos).JalankanAsync(CancellationToken.None);
        var kepada = pos.Dihantar.Where(m => (m.Subject ?? "").Contains(tajuk, StringComparison.Ordinal))
            .Select(m => (m.Subject!, m.To.Mailboxes.Single().Address)).Where(x => x.Address == $"{nama}@ujian.local").ToList();
        Assert.Equal([tajuk + " K"], kepada.Select(x => x.Item1).Select(s => s[s.IndexOf(tajuk, StringComparison.Ordinal)..]).ToList());

        // Switching back on removes the stored choice.
        Assert.Equal(HttpStatusCode.OK,
            (await bppp.PutAsJsonAsync("/api/notifikasi/keutamaan", new[] { new KeutamaanMasuk("RINGKASAN_MINGGUAN", true, true) })).StatusCode);
        Assert.Equal(0L, await SqlAsync<long>("SELECT count(*) FROM notifikasi.keutamaan WHERE pengguna = @nama", new { nama }));
        Assert.Contains((await PetiAsync(bppp)).Item, n => n.Id == biasa);
    }
}
