using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Pmhs.Api.Auth;
using Pmhs.Api.Bas;
using Pmhs.Api.Pemandu;
using Pmhs.Api.Pentadbiran;
using Pmhs.Api.Teksi;

namespace Pmhs.Api.Tests;

/// <summary>V0022: taxi tariff versions, driver-level fatigue, BPPP approval of imported stops.</summary>
public sealed class PenambahbaikanModulTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private HttpClient Admin() => factory.ClientAs("pentadbir", [Peranan.PentadbirSistem]);
    private HttpClient Bppp() => factory.ClientAs("bppp", [Peranan.PegawaiBppp]);
    private HttpClient Operator(string syarikat) => factory.ClientAs("op-" + syarikat, [Peranan.PengendaliSyarikat], syarikat);

    private static string Unik(string awalan) => $"{awalan}{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}";

    private async Task<T> SqlAsync<T>(string sql, object? param = null)
    {
        await using var conn = new NpgsqlConnection(factory.ConnectionString);
        return await conn.ExecuteScalarAsync<T>(sql, param) ?? default!;
    }

    private async Task<string> SyarikatAsync()
    {
        var id = Unik("M-");
        Assert.Equal(HttpStatusCode.Created, (await Admin().PostAsJsonAsync("/api/pentadbiran/syarikat", new SyarikatMasuk(id, "Syarikat Ujian", null))).StatusCode);
        return id;
    }

    private async Task<string> KenderaanAsync(string syarikat)
    {
        var no = Unik("WK");
        var res = await Admin().PostAsJsonAsync("/api/pentadbiran/kenderaan", new KenderaanMasuk(no, syarikat, "BAS_HENTI", null, KategoriPermit: "BB", KapasitiPenumpang: 44));
        Assert.True(res.StatusCode == HttpStatusCode.Created, await res.Content.ReadAsStringAsync());
        return RujukanEndpoints.NormalkanNoPendaftaran(no);
    }

    private static DateOnly HariIni => PenilaiOperasi.TarikhTempatan(DateTimeOffset.UtcNow);

    // ------------------------------------------------------------------ tariff versions

    [Fact]
    public async Task Tarif_teksi_berversi_ikut_tarikh_sah_dan_versi_lalu_dikunci()
    {
        var depan = HariIni.AddDays(10);
        var simpan = await Bppp().PutAsJsonAsync("/api/teksi/tarif", new TarifMasuk("TE", null, 700, 1, 300, 50, 50, depan, "Warta ujian"));
        Assert.True(simpan.IsSuccessStatusCode, await simpan.Content.ReadAsStringAsync());

        var senarai = (await Bppp().GetFromJsonAsync<List<TarifTeksi>>("/api/teksi/tarif"))!.Where(t => t.KategoriPermit == "TE" && t.NegeriKod is null).ToList();
        Assert.Equal(2, senarai.Count);
        var baharu = senarai.Single(t => t.SahDari == depan);
        Assert.Equal("AKAN_DATANG", baharu.Status);
        Assert.Equal("Warta ujian", baharu.Catatan);
        var lama = senarai.Single(t => t.SahDari != depan);
        Assert.Equal("SEMASA", lama.Status);

        // Today's fare uses the version in force; a trip after the start date uses the new one.
        // Daytime (10 am Malaysia time) so the night surcharge does not apply.
        static string Siang(DateOnly d) => Uri.EscapeDataString(new DateTimeOffset(d.ToDateTime(new TimeOnly(10, 0)), TimeSpan.FromHours(8)).ToString("o"));
        var kini = await Bppp().GetFromJsonAsync<JsonElement>($"/api/teksi/tarif/kira?kategori=TE&km=5&masa={Siang(HariIni)}");
        Assert.Equal(600 + 4 * 250, kini.GetProperty("tambangSen").GetInt32());
        Assert.Equal(lama.Id, kini.GetProperty("tarifId").GetInt32());
        var kelak = await Bppp().GetFromJsonAsync<JsonElement>($"/api/teksi/tarif/kira?kategori=TE&km=5&masa={Siang(depan.AddDays(1))}");
        Assert.Equal(700 + 4 * 300, kelak.GetProperty("tambangSen").GetInt32());
        Assert.Equal(baharu.Id, await SqlAsync<int>("SELECT id FROM teksi.tarif_pada('TE', NULL, @d)", new { d = depan.AddDays(1) }));

        // History is locked (tek.kunci_tarif_lalu = 1): no back-dated version, no edit or delete of a version in force.
        Assert.Equal(HttpStatusCode.BadRequest, (await Bppp().PutAsJsonAsync("/api/teksi/tarif",
            new TarifMasuk("TE", null, 500, 1, 200, 50, 50, HariIni.AddDays(-1)))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Bppp().DeleteAsync($"/api/teksi/tarif/{lama.Id}")).StatusCode);

        // A future version can still be corrected (same date updates it) and deleted.
        Assert.True((await Bppp().PutAsJsonAsync("/api/teksi/tarif", new TarifMasuk("TE", null, 720, 1, 300, 50, 50, depan))).IsSuccessStatusCode);
        Assert.Equal(720, await SqlAsync<int>("SELECT tambang_permulaan_sen FROM teksi.tarif WHERE id = @id", new { id = baharu.Id }));
        Assert.Equal(HttpStatusCode.NoContent, (await Bppp().DeleteAsync($"/api/teksi/tarif/{baharu.Id}")).StatusCode);
    }

    // ------------------------------------------------------------------ driver fatigue

    [Fact]
    public void Tempoh_memandu_dipecah_oleh_rehat_dan_mengira_kenderaan()
    {
        var t0 = new DateTimeOffset(2026, 12, 20, 0, 0, 0, TimeSpan.Zero);
        var minit = new List<MinitMemandu>();
        for (var m = 0; m < 60; m++) minit.Add(new(t0.AddMinutes(m), "A"));
        for (var m = 70; m < 120; m++) minit.Add(new(t0.AddMinutes(m), "B"));   // 10-minute stop: same stretch
        for (var m = 200; m < 210; m++) minit.Add(new(t0.AddMinutes(m), "B"));  // 80-minute rest: new stretch
        var t = PenyemakKeletihanPemandu.Tempoh(minit, 30);
        Assert.Equal(2, t.Count);
        Assert.Equal(120, t[0].Minit);
        Assert.Equal(["A", "B"], t[0].Kenderaan);
        Assert.Equal(10, t[1].Minit);
        Assert.Empty(PenyemakKeletihanPemandu.Tempoh([], 30));
    }

    private async Task<Guid> PemanduAsync(string syarikat, string kp) =>
        await SqlAsync<Guid>("""
            INSERT INTO pemandu.pemandu (no_kp, nama, syarikat_id, kod_qr, dicipta_oleh) VALUES (@kp, 'Pemandu Letih', @syarikat, @qr, 'ujian') RETURNING id
            """, new { kp, syarikat, qr = Guid.NewGuid().ToString("N") });

    /// <summary>One moving fix per minute from <paramref name="dariMinit"/> to <paramref name="hinggaMinit"/> minutes before now.</summary>
    private Task GerakAsync(string no, string syarikat, int dariMinit, int hinggaMinit) =>
        SqlAsync<int>("""
            INSERT INTO telematik.kedudukan (masa, no_pendaftaran, syarikat_id, lokasi, kelajuan_kmj, sumber)
            SELECT now() - make_interval(mins => m), @no, @syarikat, ST_SetSRID(ST_MakePoint(101.7, 3.1), 4326)::geography, 50, 'UJIAN'
            FROM generate_series(@hingga, @dari) AS m
            """, new { no, syarikat, dari = dariMinit, hingga = hinggaMinit });

    [Fact]
    public async Task Keletihan_pemandu_merentas_kenderaan_dan_had_harian()
    {
        var syarikat = await SyarikatAsync();
        var a = await KenderaanAsync(syarikat);
        var b = await KenderaanAsync(syarikat);
        var c = await KenderaanAsync(syarikat);

        // Driver 1 drives bus A for 2.5 h, swaps to bus B two minutes later and keeps going: 5 h without a 30-minute rest.
        var p1 = await PemanduAsync(syarikat, "900101145551");
        await SqlAsync<int>("""
            INSERT INTO pemandu.penugasan (pemandu_id, no_pendaftaran, syarikat_id, mula, tamat, dicipta_oleh) VALUES
              (@p, @a, @syarikat, now() - interval '6 hours', now() - interval '149 minutes', 'ujian'),
              (@p, @b, @syarikat, now() - interval '149 minutes', NULL, 'ujian')
            """, new { p = p1, a, b, syarikat });
        await GerakAsync(a, syarikat, 300, 150);
        await GerakAsync(b, syarikat, 148, 1);

        // Driver 2 drives bus C for 11 h in the last 24 h, with proper rests (so no single stretch is too long).
        var p2 = await PemanduAsync(syarikat, "900101145552");
        await SqlAsync<int>("INSERT INTO pemandu.penugasan (pemandu_id, no_pendaftaran, syarikat_id, mula, dicipta_oleh) VALUES (@p, @c, @syarikat, now() - interval '23 hours', 'ujian')", new { p = p2, c, syarikat });
        await GerakAsync(c, syarikat, 1300, 1081);   // 220 min
        await GerakAsync(c, syarikat, 1020, 801);    // 220 min
        await GerakAsync(c, syarikat, 740, 521);     // 220 min

        using var skop = factory.Services.CreateScope();
        var penyemak = skop.ServiceProvider.GetRequiredService<PenyemakKeletihanPemandu>();
        await penyemak.JalankanAsync(DateTimeOffset.UtcNow, CancellationToken.None);
        await penyemak.JalankanAsync(DateTimeOffset.UtcNow, CancellationToken.None);   // re-run adds nothing

        await using var conn = new NpgsqlConnection(factory.ConnectionString);
        var amaran = (await conn.QueryAsync<(string No, string Jenis, string Mesej)>(
            "SELECT no_pendaftaran, jenis, mesej FROM telematik.amaran WHERE syarikat_id = @syarikat AND jenis LIKE 'KELETIHAN_%'", new { syarikat })).ToList();
        var merentas = Assert.Single(amaran, x => x.Jenis == KunciKeletihanPemandu.JenisBerterusan);
        Assert.Equal(b, merentas.No);
        Assert.Contains("Pemandu Letih", merentas.Mesej, StringComparison.Ordinal);
        Assert.Contains(a, merentas.Mesej, StringComparison.Ordinal);
        Assert.DoesNotContain(amaran, x => x.Jenis == KunciKeletihanPemandu.JenisHarian && x.No != c);

        // 660 minutes is over the 600-minute daily limit: one daily alert for driver 2, nothing cross-vehicle.
        var harian = Assert.Single(amaran, x => x.Jenis == KunciKeletihanPemandu.JenisHarian);
        Assert.Equal(c, harian.No);
        Assert.DoesNotContain(amaran, x => x.Jenis == KunciKeletihanPemandu.JenisBerterusan && x.No == c);

        // The alerts count towards the driver's score like the per-vehicle fatigue alert.
        Assert.Contains("KELETIHAN_PEMANDU", SkorPrestasi.JenisKeletihan);

        // Switch off: nothing new.
        await SqlAsync<int>("UPDATE tadbir.parameter SET nilai = 0 WHERE kunci = 'keletihan.semak_pemandu'");
        Assert.Equal(0, await penyemak.JalankanAsync(DateTimeOffset.UtcNow.AddHours(1), CancellationToken.None));
        await SqlAsync<int>("UPDATE tadbir.parameter SET nilai = 1 WHERE kunci = 'keletihan.semak_pemandu'");
    }

    // ------------------------------------------------------------------ stop approval

    private static byte[] Gtfs(string stop)
    {
        var ms = new MemoryStream();
        using (var z = new ZipArchive(ms, ZipArchiveMode.Create, true))
        {
            foreach (var (nama, isi) in new[]
            {
                ("stops.txt", $"stop_id,stop_name,stop_lat,stop_lon\n{stop}1,Hentian Satu,3.1425,101.6964\n{stop}2,Hentian Dua,3.1496,101.6964\n"),
                ("routes.txt", "route_id,route_short_name,route_long_name,route_type\nR1,777,Satu - Dua,3\n"),
                ("trips.txt", "route_id,service_id,trip_id,direction_id\nR1,WD,T1,0\n"),
                ("stop_times.txt", $"trip_id,arrival_time,departure_time,stop_id,stop_sequence\nT1,07:00:00,07:00:00,{stop}1,1\nT1,07:10:00,07:10:00,{stop}2,2\n"),
                ("calendar.txt", "service_id,monday,tuesday,wednesday,thursday,friday,saturday,sunday,start_date,end_date\nWD,1,1,1,1,1,1,1,20260101,20271231\n"),
            })
            {
                using var w = new StreamWriter(z.CreateEntry(nama).Open());
                w.Write(isi);
            }
        }
        return ms.ToArray();
    }

    private async Task<HasilImportGtfs> ImportAsync(string syarikat, string stop)
    {
        using var borang = new MultipartFormDataContent { { new ByteArrayContent(Gtfs(stop)), "fail", "gtfs.zip" } };
        var res = await Operator(syarikat).PostAsync("/api/bas/gtfs/import", borang);
        var body = await res.Content.ReadAsStringAsync();
        Assert.True(res.IsSuccessStatusCode, body);
        return JsonSerializer.Deserialize<HasilImportGtfs>(body, JsonSerializerOptions.Web)!;
    }

    [Fact]
    public async Task Hentian_import_pengendali_menunggu_kelulusan_bppp_apabila_diaktifkan()
    {
        // Off by default: imported stops are active straight away.
        var s1 = await SyarikatAsync();
        Assert.Equal(0, (await ImportAsync(s1, "X")).HentianMenunggu);
        Assert.True(await SqlAsync<bool>("SELECT bool_and(aktif) FROM bas.hentian WHERE dicadang_oleh = @s1", new { s1 }));

        await SqlAsync<int>("UPDATE tadbir.parameter SET nilai = 1 WHERE kunci = 'bas.hentian_import_perlu_kelulusan'");
        try
        {
            var s2 = await SyarikatAsync();
            var h = await ImportAsync(s2, "Y");
            Assert.Equal(2, h.HentianMenunggu);
            var menunggu = (await Bppp().GetFromJsonAsync<List<Hentian>>("/api/bas/hentian?semakan=MENUNGGU"))!.Where(x => x.DicadangOleh == s2).ToList();
            Assert.Equal(2, menunggu.Count);
            Assert.All(menunggu, x => Assert.False(x.Aktif));

            // Hidden from the public: stop search and the public GTFS feed (the route is left out until its stops are approved).
            var carian = await factory.CreateClient().GetStringAsync("/api/jp/v1/cari?q=Hentian%20Satu");
            Assert.DoesNotContain(menunggu[0].Kod, carian, StringComparison.Ordinal);
            var gtfs = await factory.CreateClient().GetByteArrayAsync($"/api/bas/gtfs.zip?syarikat={s2}");
            using (var zip = new ZipArchive(new MemoryStream(gtfs)))
            {
                using var r = new StreamReader(zip.GetEntry("routes.txt")!.Open());
                Assert.DoesNotContain("777", await r.ReadToEndAsync(), StringComparison.Ordinal);
            }

            // Operators cannot decide; refusing needs a reason; BPPP approves one and refuses the other.
            Assert.Equal(HttpStatusCode.Forbidden, (await Operator(s2).PostAsJsonAsync($"/api/bas/hentian/{menunggu[0].Id}/semakan", new SemakanHentian(true, null))).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await Bppp().PostAsJsonAsync($"/api/bas/hentian/{menunggu[1].Id}/semakan", new SemakanHentian(false, null))).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, (await Bppp().PostAsJsonAsync($"/api/bas/hentian/{menunggu[0].Id}/semakan", new SemakanHentian(true, null))).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, (await Bppp().PostAsJsonAsync($"/api/bas/hentian/{menunggu[1].Id}/semakan", new SemakanHentian(false, "Koordinat di tengah jalan"))).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await Bppp().PostAsJsonAsync($"/api/bas/hentian/{menunggu[0].Id}/semakan", new SemakanHentian(true, null))).StatusCode);

            var selepas = (await Bppp().GetFromJsonAsync<List<Hentian>>("/api/bas/hentian"))!.Where(x => x.DicadangOleh == s2).OrderBy(x => x.Kod).ToList();
            Assert.Equal(("LULUS", true), (selepas[0].StatusSemakan, selepas[0].Aktif));
            Assert.Equal(("DITOLAK", false), (selepas[1].StatusSemakan, selepas[1].Aktif));
            Assert.Equal("Koordinat di tengah jalan", selepas[1].CatatanSemakan);

            // Officers importing are trusted: their new stops are active at once.
            using var borang = new MultipartFormDataContent { { new ByteArrayContent(Gtfs("Z")), "fail", "gtfs.zip" } };
            var res = await Bppp().PostAsync($"/api/bas/gtfs/import?syarikat={s2}", borang);
            Assert.Equal(0, JsonSerializer.Deserialize<HasilImportGtfs>(await res.Content.ReadAsStringAsync(), JsonSerializerOptions.Web)!.HentianMenunggu);
        }
        finally
        {
            await SqlAsync<int>("UPDATE tadbir.parameter SET nilai = 0 WHERE kunci = 'bas.hentian_import_perlu_kelulusan'");
        }
    }
}
