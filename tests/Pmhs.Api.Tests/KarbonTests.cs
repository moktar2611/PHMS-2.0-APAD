using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using Npgsql;
using Pmhs.Api.Auth;
using Pmhs.Api.Karbon;
using Pmhs.Api.Pentadbiran;

namespace Pmhs.Api.Tests;

/// <summary>The credit formula on its own.</summary>
public sealed class PengiraKarbonTests
{
    [Theory]
    [InlineData(0, 10, 0, 0)]
    [InlineData(-5000, 10, 0, 0)]        // more emission than baseline: no credits, never negative
    [InlineData(999.9, 0, 0, 0)]         // part tonnes never become a credit
    [InlineData(2006, 10, 1, 1)]         // 2.006 t: 1.805 t to operator -> 1 unit, the rest of the whole tonnes is buffer
    [InlineData(10_000, 10, 9, 1)]
    [InlineData(10_000, 0, 10, 0)]
    [InlineData(10_500, 50, 5, 5)]
    public void Unit_kredit_dibundar_ke_bawah_selepas_penampan(decimal kg, int penampan, int unit, int unitPenampan)
    {
        Assert.Equal((unit, unitPenampan), PengiraKarbon.KiraUnit(kg, penampan));
    }

    [Fact]
    public void No_siri_mengikut_bulan_dan_syarikat() =>
        Assert.Equal("PMHS-KRB-202611-ABC-000042", PengiraKarbon.NoSiri(new DateOnly(2026, 11, 1), "ABC", 42));
}

public sealed class KarbonTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private HttpClient Admin() => factory.ClientAs("pentadbir", [Peranan.PentadbirSistem]);
    private HttpClient Bppp(string nama) => factory.ClientAs(nama, [Peranan.PegawaiBppp]);
    private HttpClient Operator(string syarikat) => factory.ClientAs("op-" + syarikat, [Peranan.PengendaliSyarikat], syarikat);

    private static string Unik(string awalan) => $"{awalan}{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}";

    private static async Task Ok(HttpResponseMessage res, HttpStatusCode jangka = HttpStatusCode.NoContent) =>
        Assert.True(res.StatusCode == jangka, $"{(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()}");

    private async Task<string> SyarikatAsync()
    {
        var id = Unik("K-");
        await Ok(await Admin().PostAsJsonAsync("/api/pentadbiran/syarikat", new SyarikatMasuk(id, "Syarikat Karbon " + id, null)), HttpStatusCode.Created);
        return id;
    }

    private async Task<string> KenderaanAsync(string syarikat, string mod, string? tenaga)
    {
        var no = Unik("KB");
        await Ok(await Admin().PostAsJsonAsync("/api/pentadbiran/kenderaan",
            new KenderaanMasuk(no, syarikat, mod, null, JenisTenaga: tenaga, TahunDibuat: 2024)), HttpStatusCode.Created);
        return no;
    }

    private static DateOnly BulanLalu()
    {
        var kini = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(8));
        return new DateOnly(kini.Year, kini.Month, 1).AddMonths(-1);
    }

    /// <summary>
    /// GPS fixes 30 s apart heading east along latitude 3 N from 00:10 Malaysian time on the given day, each step
    /// <paramref name="darjahLangkah"/> degrees of longitude (0.0108 deg = about 1.2 km = 144 km/h).
    /// </summary>
    private async Task GpsAsync(string no, string syarikat, DateOnly hari, int bacaan, double darjahLangkah, double lonMula = 101.0)
    {
        await using var conn = new NpgsqlConnection(factory.ConnectionString);
        await conn.ExecuteAsync("""
            INSERT INTO telematik.kedudukan (masa, no_pendaftaran, syarikat_id, lokasi, kelajuan_kmj, sumber)
            SELECT ((@hari::date + time '00:10') AT TIME ZONE 'Asia/Kuala_Lumpur') + make_interval(secs => i * 30), @no, @syarikat,
                   ST_SetSRID(ST_MakePoint(@lon + i * @langkah, 3.0), 4326)::geography, 100, 'UJIAN'
            FROM generate_series(0, @n - 1) AS i
            """, new { hari, no, syarikat, n = bacaan, langkah = darjahLangkah, lon = lonMula });
    }

    [Fact]
    public async Task Jarak_gps_menolak_lompatan_dan_jurang()
    {
        var s = await SyarikatAsync();
        var no = await KenderaanAsync(s, "BAS_HENTI", null);
        var hari = BulanLalu().AddDays(4);
        await GpsAsync(no, s, hari, 11, 0.0027);                          // 10 steps of ~300 m = ~3 km
        await using var conn = new NpgsqlConnection(factory.ConnectionString);
        // A 200 km jump 30 s later (GPS noise) and a fix 2 hours later (signal gap): neither may add distance.
        await conn.ExecuteAsync("""
            INSERT INTO telematik.kedudukan (masa, no_pendaftaran, syarikat_id, lokasi, sumber) VALUES
              (((@hari::date + time '00:15:30') AT TIME ZONE 'Asia/Kuala_Lumpur'), @no, @s, ST_SetSRID(ST_MakePoint(103.0, 3.0), 4326)::geography, 'UJIAN'),
              (((@hari::date + time '02:30') AT TIME ZONE 'Asia/Kuala_Lumpur'), @no, @s, ST_SetSRID(ST_MakePoint(101.2, 3.0), 4326)::geography, 'UJIAN')
            """, new { hari, no, s });
        await Ok(await Admin().PostAsJsonAsync("/api/karbon/kira-semula", new KiraSemulaMasuk(hari, hari)), HttpStatusCode.OK);

        var h = await conn.QuerySingleAsync<(decimal Km, int Bacaan, string Tenaga, decimal G, decimal Kg, decimal KgDasar, bool Ada)>(
            "SELECT km, bacaan, jenis_tenaga, g_per_km, kg_co2e, kg_co2e_dasar, ada_faktor FROM karbon.harian WHERE no_pendaftaran = @no AND tarikh = @hari",
            new { no, hari });
        Assert.InRange(h.Km, 2.95m, 3.05m);
        Assert.Equal(13, h.Bacaan);
        Assert.Equal("DIESEL", h.Tenaga);                                  // no energy type -> the mode baseline
        Assert.Equal(1206.00m, h.G);                                        // 45 L/100 km x 2.68 kg/L
        Assert.Equal(h.Kg, h.KgDasar);
        Assert.True(h.Ada);

        // The vehicle list and dashboard see it, scoped to the operator.
        var senarai = await Operator(s).GetFromJsonAsync<List<KarbonKenderaan>>($"/api/karbon/kenderaan?bulan={hari:yyyy-MM}");
        Assert.Equal(no, Assert.Single(senarai!).NoPendaftaran);
        var lain = await Operator(await SyarikatAsync()).GetFromJsonAsync<List<KarbonKenderaan>>($"/api/karbon/kenderaan?bulan={hari:yyyy-MM}");
        Assert.Empty(lain!);
        var r = await Operator(s).GetFromJsonAsync<RingkasanKarbon>($"/api/karbon/ringkasan?bulan={hari:yyyy-MM}");
        Assert.Equal(1, r!.Jumlah.Kenderaan);
        Assert.Equal("BAS_HENTI", Assert.Single(r.IkutMod).Kod);
        Assert.Contains(r.Trend, t => t.Tarikh == new DateOnly(hari.Year, hari.Month, 1));
    }

    [Fact]
    public async Task Penyata_kredit_aliran_kerja_pindah_tebus_dan_batal()
    {
        var s = await SyarikatAsync();
        var penerima = await SyarikatAsync();
        var bas = await KenderaanAsync(s, "BAS_HENTI", null);
        var ev = await KenderaanAsync(s, "BAS_HENTI", "ELEKTRIK");
        // Admin-editable factor: an efficient electric bus at 50 kWh/100 km -> 50 x 0.74 x 10 = 370 g/km against 1206 for diesel.
        await Ok(await Admin().PutAsJsonAsync("/api/pentadbiran/karbon/faktor/BAS_HENTI/ELEKTRIK", new FaktorModMasuk(50m)));
        var bulan = BulanLalu();
        await GpsAsync(bas, s, bulan.AddDays(1), 200, 0.0108);
        await GpsAsync(ev, s, bulan.AddDays(2), 2200, 0.0108, 100.0);       // ~2,640 km in one day

        // Operators cannot generate; the current month cannot be generated.
        Assert.Equal(HttpStatusCode.Forbidden, (await Operator(s).PostAsJsonAsync("/api/karbon/penyata", new JanaPenyataMasuk($"{bulan:yyyy-MM}", s))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Bppp("bppp-a").PostAsJsonAsync("/api/karbon/penyata",
            new JanaPenyataMasuk($"{bulan.AddMonths(1):yyyy-MM}", s))).StatusCode);

        var res = await Bppp("bppp-a").PostAsJsonAsync("/api/karbon/penyata", new JanaPenyataMasuk($"{bulan:yyyy-MM}", s));
        await Ok(res, HttpStatusCode.OK);
        var id = (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("dicipta")[0].GetProperty("id").GetInt64();
        Assert.Equal(HttpStatusCode.BadRequest, (await Bppp("bppp-a").PostAsJsonAsync("/api/karbon/penyata", new JanaPenyataMasuk($"{bulan:yyyy-MM}", s))).StatusCode);

        var b = await Operator(s).GetFromJsonAsync<PenyataButiran>($"/api/karbon/penyata/{id}");
        var p = b!.Penyata;
        Assert.Equal("DRAF", p.Status);
        Assert.Equal(2, p.Kenderaan);
        var lineEv = b.Kenderaan.Single(k => k.NoPendaftaran == ev);
        Assert.Equal("ELEKTRIK", lineEv.JenisTenaga);
        Assert.InRange(lineEv.Km, 2600m, 2660m);
        Assert.Equal(Math.Round(lineEv.Km * 0.370m, 1), Math.Round(lineEv.KgCo2e, 1));
        Assert.Equal(0m, b.Kenderaan.Single(k => k.NoPendaftaran == bas).KgPenjimatan);
        Assert.Equal(p.KgCo2eDasar - p.KgCo2e, p.KgPenjimatan);
        Assert.Equal(PengiraKarbon.KiraUnit(p.KgPenjimatan, 10), (p.UnitKredit, p.UnitPenampan));
        Assert.Equal(1, p.UnitKredit);
        Assert.Equal(1, p.UnitPenampan);
        Assert.Equal(HttpStatusCode.NotFound, (await Operator(penerima).GetAsync($"/api/karbon/penyata/{id}")).StatusCode);

        // Verify, then the four-eyes rule on issuing.
        await Ok(await Bppp("bppp-a").PostAsJsonAsync($"/api/karbon/penyata/{id}/sahkan", new CatatanKarbonMasuk("Disemak")));
        Assert.Equal(HttpStatusCode.BadRequest, (await Bppp("bppp-a").PostAsJsonAsync($"/api/karbon/penyata/{id}/terbitkan", new CatatanKarbonMasuk(null))).StatusCode);
        await Ok(await Bppp("bppp-b").PostAsJsonAsync($"/api/karbon/penyata/{id}/terbitkan", new CatatanKarbonMasuk(null)));
        p = (await Admin().GetFromJsonAsync<PenyataButiran>($"/api/karbon/penyata/{id}"))!.Penyata;
        Assert.Equal("DITERBITKAN", p.Status);
        Assert.Equal($"PMHS-KRB-{bulan:yyyyMM}-{s}-000001", p.SiriMula);

        var akaun = await Operator(s).GetFromJsonAsync<AkaunKredit>("/api/karbon/kredit");
        Assert.Equal(1, Assert.Single(akaun!.Baki).Baki);

        // An operator moves only its own credits, and never more than it holds.
        Assert.Equal(HttpStatusCode.BadRequest, (await Operator(s).PostAsJsonAsync("/api/karbon/kredit/pindah", new PindahKreditMasuk(penerima, 2, null))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Operator(penerima).PostAsJsonAsync("/api/karbon/kredit/pindah", new PindahKreditMasuk(penerima, 1, null, Dari: s))).StatusCode);
        await Ok(await Operator(s).PostAsJsonAsync("/api/karbon/kredit/pindah", new PindahKreditMasuk(penerima, 1, "Jualan dalaman")), HttpStatusCode.OK);
        Assert.Equal(0, (await Operator(s).GetFromJsonAsync<AkaunKredit>("/api/karbon/kredit"))!.Baki.Single().Baki);

        // The receiver is notified and can retire it.
        await using (var conn = new NpgsqlConnection(factory.ConnectionString))
        {
            Assert.Equal(1, await conn.ExecuteScalarAsync<int>(
                "SELECT count(*)::int FROM notifikasi.notifikasi WHERE jenis = 'KARBON_PINDAHAN_MASUK' AND syarikat_id = @penerima", new { penerima }));
            Assert.Equal(1, await conn.ExecuteScalarAsync<int>(
                "SELECT count(*)::int FROM notifikasi.notifikasi WHERE jenis = 'KARBON_DITERBITKAN' AND syarikat_id = @s", new { s }));
        }
        Assert.Equal(HttpStatusCode.BadRequest, (await Operator(penerima).PostAsJsonAsync("/api/karbon/kredit/tebus", new TebusKreditMasuk(1, " "))).StatusCode);
        await Ok(await Operator(penerima).PostAsJsonAsync("/api/karbon/kredit/tebus", new TebusKreditMasuk(1, "Imbangan pelepasan 2026")), HttpStatusCode.OK);
        var ak = (await Operator(penerima).GetFromJsonAsync<AkaunKredit>("/api/karbon/kredit"))!.Baki.Single();
        Assert.Equal((1, 1, 0), (ak.Masuk, ak.Ditebus, ak.Baki));

        // Issued credits that have left the account cannot be cancelled.
        Assert.Equal(HttpStatusCode.BadRequest, (await Bppp("bppp-a").PostAsJsonAsync($"/api/karbon/penyata/{id}/batal", new CatatanKarbonMasuk("Salah faktor"))).StatusCode);
    }

    [Fact]
    public async Task Faktor_dan_jenis_tenaga_boleh_diubah_pentadbir()
    {
        var s = await SyarikatAsync();
        // A new energy type, made the baseline of a mode; the old baseline is cleared.
        await Ok(await Admin().PutAsJsonAsync("/api/pentadbiran/karbon/jenis-tenaga/B20", new JenisTenagaMasuk("B20", "Biodiesel B20", "L", 2.144m)), HttpStatusCode.Created);
        await Ok(await Admin().PutAsJsonAsync("/api/pentadbiran/karbon/faktor/BAS_KILANG/B20", new FaktorModMasuk(25m, GarisDasar: true)));
        var f = await Bppp("bppp-c").GetFromJsonAsync<FaktorKarbon>("/api/karbon/faktor");
        var dasar = f!.Faktor.Where(x => x.ModKod == "BAS_KILANG" && x.GarisDasar).ToList();
        Assert.Equal("B20", Assert.Single(dasar).JenisTenaga);
        Assert.Equal(536.0m, dasar[0].GPerKm);                              // 25 x 2.144 x 10

        // Validation and permissions.
        Assert.Equal(HttpStatusCode.BadRequest, (await Admin().PutAsJsonAsync("/api/pentadbiran/karbon/jenis-tenaga/X1", new JenisTenagaMasuk("X1", "X", "gal", 1m))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Admin().PutAsJsonAsync("/api/pentadbiran/karbon/faktor/BAS_KILANG/TIADA", new FaktorModMasuk(10m))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Bppp("bppp-c").PutAsJsonAsync("/api/pentadbiran/karbon/faktor/BAS_KILANG/B20", new FaktorModMasuk(1m))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Admin().PostAsJsonAsync("/api/pentadbiran/kenderaan",
            new KenderaanMasuk(Unik("KB"), s, "BAS_KILANG", null, JenisTenaga: "TIADA"))).StatusCode);

        // A vehicle on B20 now draws the new factor and counts as baseline (no saving).
        var no = await KenderaanAsync(s, "BAS_KILANG", null);
        var hari = BulanLalu().AddDays(6);
        await GpsAsync(no, s, hari, 11, 0.0027);
        await Ok(await Admin().PostAsJsonAsync("/api/karbon/kira-semula", new KiraSemulaMasuk(hari, hari)), HttpStatusCode.OK);
        var k = Assert.Single((await Admin().GetFromJsonAsync<List<KarbonKenderaan>>($"/api/karbon/kenderaan?bulan={hari:yyyy-MM}&syarikat={s}"))!);
        Assert.Equal("B20", k.JenisTenaga);
        Assert.Equal(536.0m, k.GPerKm);
        await Ok(await Admin().DeleteAsync("/api/pentadbiran/karbon/faktor/BAS_KILANG/B20"));
        await Ok(await Admin().PutAsJsonAsync("/api/pentadbiran/karbon/faktor/BAS_KILANG/DIESEL", new FaktorModMasuk(25m, GarisDasar: true)));
    }
}
