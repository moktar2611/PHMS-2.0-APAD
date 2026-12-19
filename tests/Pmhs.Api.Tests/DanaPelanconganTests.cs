using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Pmhs.Api.Auth;
using Pmhs.Api.Bas;
using Pmhs.Api.Dana;
using Pmhs.Api.PapanPemuka;
using Pmhs.Api.Pelancongan;
using Pmhs.Api.Pentadbiran;
using Pmhs.Api.Telematik;

namespace Pmhs.Api.Tests;

/// <summary>The ISBSF/SBST formula on its own, without a database.</summary>
public sealed class PengiraDanaTests
{
    private static readonly TetapanPenalti Penalti = new(TepatMasaBp: 50, PatuhBp: 50, KpiMaksPeratus: 10, TidakDijalankanSen: 5000);

    private static BarisDana Selesai(long id, bool tepat = true, bool patuh = true, decimal km = 20m, long tambang = 1000) =>
        new(id, "SELESAI", tepat, patuh, km, km + 0.5m, 10, tambang, false);

    [Fact]
    public void Perjalanan_selesai_dan_patuh_dibayar_ikut_km_rancang()
    {
        var baris = Enumerable.Range(1, 10).Select(i => Selesai(i)).ToList();
        var h = PengiraDana.Kira(baris, new TermaKontrak(250, 90, 95, TolakTambang: false, null), Penalti);

        Assert.Equal(10, h.Layak);
        Assert.Equal(200m, h.KmLayak);
        Assert.Equal(50_000, h.AmaunAsasSen);            // 200 km x RM2.50
        Assert.Equal(100m, h.PeratusTepatMasa);
        Assert.Equal(0, h.PenaltiTepatMasaSen + h.PenaltiPatuhSen + h.PenaltiTidakDijalankanSen);
        Assert.Equal(0, h.PotonganTambangSen);           // ISBSF-style: operator keeps fares
        Assert.Equal(50_000, h.AmaunLayakSen);
        Assert.All(h.Baris, b => Assert.Equal(PengiraDana.SebabLayak, b.Sebab));
    }

    [Fact]
    public void Kpi_bawah_sasaran_dan_perjalanan_tidak_dijalankan_dipotong()
    {
        // 20 trips due: 16 finished compliant (12 on time), 2 finished but stops skipped, 2 not run; 1 cancelled with reason.
        var baris = new List<BarisDana>();
        for (var i = 1; i <= 16; i++) baris.Add(Selesai(i, tepat: i <= 12));
        baris.Add(Selesai(17, tepat: true, patuh: false));
        baris.Add(Selesai(18, tepat: true, patuh: false));
        baris.Add(new BarisDana(19, "TIDAK_DIJALANKAN", false, false, 20m, 0, 0, 0, false));
        baris.Add(new BarisDana(20, "TIDAK_DIJALANKAN", false, false, 20m, 0, 0, 0, false));
        baris.Add(new BarisDana(21, "DIBATALKAN", null, null, 20m, 0, 0, 0, false));

        var h = PengiraDana.Kira(baris, new TermaKontrak(250, 90, 95, TolakTambang: true, null), Penalti);

        Assert.Equal(16, h.Layak);
        Assert.Equal(2, h.TidakDijalankan);
        Assert.Equal(1, h.Dibatalkan);
        Assert.Equal(70.0m, h.PeratusTepatMasa);         // 14 of 20 due
        Assert.Equal(80.0m, h.PeratusPatuh);             // 16 of 20 due
        Assert.Equal(80_000, h.AmaunAsasSen);            // 320 km x 250 sen
        // 20 points short x 0.5% = 10% and 15 points x 0.5% = 7.5%, capped together at 10% of base and split pro rata.
        Assert.Equal(8_000, h.PenaltiTepatMasaSen + h.PenaltiPatuhSen);
        Assert.Equal(3_429, h.PenaltiPatuhSen);
        Assert.Equal(10_000, h.PenaltiTidakDijalankanSen); // 2 x RM50, the cancelled trip draws none
        Assert.Equal(18_000, h.PotonganTambangSen);        // SBST: farebox of all 18 trips run is netted off
        Assert.Equal(80_000 - 8_000 - 10_000 - 18_000, h.AmaunLayakSen);
        Assert.Equal(PengiraDana.SebabTidakPatuh, h.Baris.Single(b => b.PerjalananId == 17).Sebab);
        Assert.Equal(PengiraDana.SebabDibatalkan, h.Baris.Single(b => b.PerjalananId == 21).Sebab);
    }

    [Fact]
    public void Pertikaian_diterima_menjadikan_perjalanan_layak_dan_had_bulanan_terpakai()
    {
        var baris = new List<BarisDana> { Selesai(1), new(2, "TIDAK_DIJALANKAN", false, false, 20m, 0, 0, 0, DiterimaPertikaian: true) };
        var h = PengiraDana.Kira(baris, new TermaKontrak(1000, 90, 95, false, HadBulananSen: 30_000), Penalti);

        Assert.Equal(2, h.Layak);
        Assert.Equal(PengiraDana.SebabPertikaian, h.Baris[1].Sebab);
        Assert.Equal(0, h.PenaltiTidakDijalankanSen);
        Assert.Equal(100m, h.PeratusPatuh);
        Assert.Equal(40_000, h.AmaunAsasSen);
        Assert.Equal(10_000, h.PotonganHadSen);
        Assert.Equal(30_000, h.AmaunLayakSen);
    }

    [Fact]
    public void Amaun_tidak_negatif_dan_tiada_perjalanan_tiada_bayaran()
    {
        var kosong = PengiraDana.Kira([], new TermaKontrak(250, 90, 95, true, null), Penalti);
        Assert.Null(kosong.PeratusTepatMasa);
        Assert.Equal(0, kosong.AmaunLayakSen);

        var rugi = PengiraDana.Kira([Selesai(1, km: 1m, tambang: 99_999)], new TermaKontrak(250, 90, 95, true, null), Penalti);
        Assert.Equal(0, rugi.AmaunLayakSen);
    }

    [Fact]
    public void Asas_km_dan_penalti_kontrak_mengatasi_sistem()
    {
        // Planned 20 km, measured 20.5 km (see Selesai). Accepted dispute on a not-run trip: paid on plan.
        List<BarisDana> baris = [Selesai(1), Selesai(2), new(3, "TIDAK_DIJALANKAN", false, false, 20m, 0m, 0, 0, DiterimaPertikaian: true),
            new(4, "TIDAK_DIJALANKAN", false, false, 20m, 0m, 0, 0, false)];
        var sebenar = PengiraDana.Kira(baris, new TermaKontrak(100, 0, 0, false, null, AsasKmDana.Sebenar), Penalti);
        Assert.Equal(61.0m, sebenar.KmLayak);                      // 20.5 + 20.5 + 20 (dispute)
        var terendah = PengiraDana.Kira(baris, new TermaKontrak(100, 0, 0, false, null, AsasKmDana.Terendah), Penalti);
        Assert.Equal(60.0m, terendah.KmLayak);
        Assert.Equal(5_000, terendah.PenaltiTidakDijalankanSen);   // system rate

        var sendiri = PengiraDana.Kira(baris, new TermaKontrak(100, 100, 100, false, null, PenaltiTepatMasaBp: 0, PenaltiPatuhBp: 0,
            PenaltiTidakDijalankanSen: 1_000), Penalti);
        Assert.Equal(0, sendiri.PenaltiTepatMasaSen + sendiri.PenaltiPatuhSen);
        Assert.Equal(1_000, sendiri.PenaltiTidakDijalankanSen);
        Assert.Equal(6_000 - 1_000, sendiri.AmaunLayakSen);
    }
}

/// <summary>SF-DANA and SF-PEL end to end against the real API and database.</summary>
public sealed class DanaPelanconganTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private HttpClient Admin() => factory.ClientAs("pentadbir", [Peranan.PentadbirSistem]);
    private HttpClient Bppp(string nama = "bppp") => factory.ClientAs(nama, [Peranan.PegawaiBppp]);
    private HttpClient Operator(string syarikat) => factory.ClientAs("op-" + syarikat, [Peranan.PengendaliSyarikat], syarikat);
    private HttpClient Telematik() => factory.ClientAs("penyedia", [Peranan.SistemTelematik]);

    private static string Unik(string awalan) => $"{awalan}{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}";

    private async Task<string> SyarikatAsync()
    {
        var id = Unik("D-");
        Assert.Equal(HttpStatusCode.Created, (await Admin().PostAsJsonAsync("/api/pentadbiran/syarikat", new SyarikatMasuk(id, "Syarikat Dana & Pelancongan", null))).StatusCode);
        return id;
    }

    private static async Task Ok(HttpResponseMessage res, HttpStatusCode jangka = HttpStatusCode.NoContent) =>
        Assert.True(res.StatusCode == jangka, $"{(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()}");

    /// <summary>A route with one BOP trip, and trips inserted for last month with the given statuses (as the evaluator would leave them).</summary>
    private async Task<(int Laluan, string Kod, DateOnly Bulan)> LaluanDenganPerjalananAsync(string syarikat, IEnumerable<(string Status, bool? Tepat, bool? Patuh, long Tambang)> perjalanan)
    {
        var kodH = new[] { Unik("DA"), Unik("DB") };
        foreach (var (k, i) in kodH.Select((k, i) => (k, i)))
            Assert.True((await Bppp().PostAsJsonAsync("/api/bas/hentian", new HentianMasuk(k, $"Hentian {k}", "HENTIAN", 3.2, 101.6 + i * 0.1))).IsSuccessStatusCode);
        var kod = Unik("R");
        var res = await Operator(syarikat).PostAsJsonAsync("/api/bas/laluan", new LaluanMasuk(syarikat, kod, "Laluan dana", "BB"));
        await Ok(res, HttpStatusCode.Created);
        var laluan = (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        await Ok(await Operator(syarikat).PutAsJsonAsync($"/api/bas/laluan/{laluan}/hentian", new[] { new HentianLaluanMasuk(kodH[0], 0), new HentianLaluanMasuk(kodH[1], 30) }));

        var kini = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(8));
        var bulan = new DateOnly(kini.Year, kini.Month, 1).AddMonths(-1);
        await Ok(await Operator(syarikat).PostAsJsonAsync($"/api/bas/laluan/{laluan}/jadual",
            new JadualMasuk("J1", "07:00", [1, 2, 3, 4, 5, 6, 7], bulan, null)), HttpStatusCode.Created);

        await using var conn = new NpgsqlConnection(factory.ConnectionString);
        var jadual = await conn.ExecuteScalarAsync<int>("SELECT id FROM bas.jadual WHERE laluan_id = @laluan", new { laluan });
        var hari = 0;
        foreach (var p in perjalanan)
        {
            var tarikh = bulan.AddDays(hari++);
            var bertolak = new DateTimeOffset(tarikh.ToDateTime(new TimeOnly(7, 0)), TimeSpan.FromHours(8));
            await conn.ExecuteAsync("""
                INSERT INTO bas.perjalanan (jadual_id, laluan_id, syarikat_id, tarikh, rancang_bertolak, rancang_tiba, status, hentian_jumlah,
                                            hentian_dilawati, jarak_rancang_km, jarak_sebenar_km, tepat_masa, patuh, penumpang, kutipan_tambang_sen, sebab_batal, dinilai_pada)
                VALUES (@jadual, @laluan, @syarikat, @tarikh, @mula, @tiba, @Status, 2, @dilawati, 20, @sebenar, @Tepat, @Patuh, @penumpang, @Tambang, @sebab, now())
                """, new
            {
                jadual,
                laluan,
                syarikat,
                tarikh,
                mula = bertolak.UtcDateTime,
                tiba = bertolak.AddMinutes(30).UtcDateTime,
                p.Status,
                dilawati = p.Status == "SELESAI" ? (p.Patuh == true ? 2 : 1) : 0,
                sebenar = p.Status == "SELESAI" ? 20.4 : 0,
                p.Tepat,
                p.Patuh,
                penumpang = p.Status == "SELESAI" ? 12 : (int?)null,
                p.Tambang,
                sebab = p.Status == "DIBATALKAN" ? "Banjir di laluan" : null,
            });
        }
        return (laluan, kod, bulan);
    }

    [Fact]
    public async Task Tuntutan_dari_perjalanan_aliran_kerja_dan_pertikaian()
    {
        var syarikat = await SyarikatAsync();
        var lain = await SyarikatAsync();
        // 8 compliant on-time trips, 1 late but compliant, 1 not run, 1 cancelled with a reason: 10 trips due.
        var trips = Enumerable.Repeat(("SELESAI", (bool?)true, (bool?)true, 500L), 8).ToList();
        trips.Add(("SELESAI", false, true, 500));
        trips.Add(("TIDAK_DIJALANKAN", false, false, 0));
        trips.Add(("DIBATALKAN", null, null, 0));
        var (laluan, kod, bulan) = await LaluanDenganPerjalananAsync(syarikat, trips);

        // Contract: SBST RM2.00/km, targets 90/95. Operators cannot create contracts.
        var kontrakMasuk = new KontrakMasuk(Unik("APAD/SBST/"), syarikat, "SBST", 200, [kod], bulan.AddMonths(-1));
        Assert.Equal(HttpStatusCode.Forbidden, (await Operator(syarikat).PostAsJsonAsync("/api/dana/kontrak", kontrakMasuk)).StatusCode);
        var kr = await Bppp().PostAsJsonAsync("/api/dana/kontrak", kontrakMasuk);
        await Ok(kr, HttpStatusCode.Created);
        var kontrakId = (await kr.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        // The same route cannot be in a second active contract for an overlapping period.
        var bertindih = await Bppp().PostAsJsonAsync("/api/dana/kontrak", kontrakMasuk with { NoKontrak = Unik("APAD/ISBSF/"), Skim = "ISBSF" });
        Assert.Equal(HttpStatusCode.BadRequest, bertindih.StatusCode);

        // The current month cannot be claimed yet.
        var kini = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(8));
        Assert.Equal(HttpStatusCode.BadRequest, (await Operator(syarikat).PostAsJsonAsync("/api/dana/tuntutan", new JanaTuntutanMasuk(kontrakId, $"{kini:yyyy-MM}"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Operator(lain).PostAsJsonAsync("/api/dana/tuntutan", new JanaTuntutanMasuk(kontrakId, $"{bulan:yyyy-MM}"))).StatusCode);

        var jr = await Operator(syarikat).PostAsJsonAsync("/api/dana/tuntutan", new JanaTuntutanMasuk(kontrakId, $"{bulan:yyyy-MM}"));
        await Ok(jr, HttpStatusCode.Created);
        var id = (await jr.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt64();
        Assert.Equal(HttpStatusCode.BadRequest, (await Operator(syarikat).PostAsJsonAsync("/api/dana/tuntutan", new JanaTuntutanMasuk(kontrakId, $"{bulan:yyyy-MM}"))).StatusCode);

        var b = (await Operator(syarikat).GetFromJsonAsync<TuntutanButiran>($"/api/dana/tuntutan/{id}"))!;
        var t = b.Tuntutan;
        Assert.Equal(DanaEndpoints.Draf, t.Status);
        Assert.Equal(11, t.PerjalananDirancang);
        Assert.Equal(9, t.PerjalananLayak);
        Assert.Equal(80.0m, t.PeratusTepatMasa);      // 8 of 10 due
        Assert.Equal(90.0m, t.PeratusPatuh);          // 9 of 10 due
        Assert.Equal(36_000, t.AmaunAsasSen);         // 9 x 20 km x 200 sen
        Assert.Equal(1_800, t.PenaltiTepatMasaSen);   // 10 points x 0.5% of base
        Assert.Equal(900, t.PenaltiPatuhSen);         // 5 points x 0.5%
        Assert.Equal(5_000, t.PenaltiTidakDijalankanSen);
        Assert.Equal(4_500, t.PotonganTambangSen);    // SBST default: farebox netted
        Assert.Equal(36_000 - 1_800 - 900 - 5_000 - 4_500, t.AmaunLayakSen);
        Assert.Equal(11, b.Baris.Count);
        Assert.Single(b.Laluan);
        Assert.Equal(HttpStatusCode.NotFound, (await Operator(lain).GetAsync($"/api/dana/tuntutan/{id}")).StatusCode);
        Assert.Empty((await Operator(lain).GetFromJsonAsync<List<TuntutanRingkas>>($"/api/dana/tuntutan?syarikat={syarikat}"))!);

        var csv = await Operator(syarikat).GetAsync($"/api/dana/tuntutan/{id}/csv");
        Assert.Equal("text/csv", csv.Content.Headers.ContentType?.MediaType);
        Assert.Equal(12, (await csv.Content.ReadAsStringAsync()).Trim().Split('\n').Length);

        // Officers cannot verify a draft; the operator submits, then disputes the trip that was not run.
        Assert.Equal(HttpStatusCode.BadRequest, (await Bppp().PostAsJsonAsync($"/api/dana/tuntutan/{id}/sahkan", new CatatanMasuk(null))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Operator(syarikat).PostAsJsonAsync($"/api/dana/tuntutan/{id}/sahkan", new CatatanMasuk(null))).StatusCode);
        await Ok(await Operator(syarikat).PostAsync($"/api/dana/tuntutan/{id}/hantar", null));
        var tidak = b.Baris.Single(x => x.Status == "TIDAK_DIJALANKAN");
        var layak = b.Baris.First(x => x.Layak);
        Assert.Equal(HttpStatusCode.BadRequest, (await Operator(syarikat).PostAsJsonAsync($"/api/dana/tuntutan/{id}/pertikaian", new PertikaianMasuk(layak.PerjalananId, "Perjalanan ini sudah layak dibayar"))).StatusCode);
        var pr = await Operator(syarikat).PostAsJsonAsync($"/api/dana/tuntutan/{id}/pertikaian", new PertikaianMasuk(tidak.PerjalananId, "Bas dijalankan tetapi peranti GPS rosak hari itu; tiket ETM dilampirkan."));
        await Ok(pr, HttpStatusCode.Created);
        var pertikaianId = (await pr.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt64();
        var sekat = await Bppp().PostAsJsonAsync($"/api/dana/tuntutan/{id}/sahkan", new CatatanMasuk(null));
        Assert.Equal(HttpStatusCode.BadRequest, sekat.StatusCode);
        Assert.Contains("pertikaian", await sekat.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);

        // Accepting the dispute pays the trip, removes its penalty and recalculates with the frozen terms.
        await Ok(await Bppp().PostAsJsonAsync($"/api/dana/pertikaian/{pertikaianId}/putus", new PutusPertikaianMasuk(true, "Disahkan dengan rekod ETM.")));
        t = (await Bppp().GetFromJsonAsync<TuntutanButiran>($"/api/dana/tuntutan/{id}"))!.Tuntutan;
        Assert.Equal(10, t.PerjalananLayak);
        Assert.Equal(0, t.PenaltiTidakDijalankanSen);
        Assert.Equal(40_000, t.AmaunAsasSen);
        Assert.Equal(90.0m, t.PeratusTepatMasa);       // the disputed trip counts as on time: target met, no KPI penalty
        Assert.Equal(100.0m, t.PeratusPatuh);
        Assert.Equal(0, t.PenaltiTepatMasaSen + t.PenaltiPatuhSen);
        Assert.Equal(40_000 - 4_500, t.AmaunLayakSen);

        // Verify, then approval by a second officer (maker-checker), then paid.
        await Ok(await Bppp().PostAsJsonAsync($"/api/dana/tuntutan/{id}/sahkan", new CatatanMasuk("Semakan dokumen lengkap")));
        Assert.Equal(HttpStatusCode.BadRequest, (await Bppp().PostAsJsonAsync($"/api/dana/tuntutan/{id}/luluskan", new CatatanMasuk(null))).StatusCode);
        await Ok(await Bppp("bppp-pelulus").PostAsJsonAsync($"/api/dana/tuntutan/{id}/luluskan", new CatatanMasuk(null)));
        Assert.Equal(HttpStatusCode.BadRequest, (await Operator(syarikat).PostAsync($"/api/dana/tuntutan/{id}/kira", null)).StatusCode);
        await Ok(await Admin().PostAsJsonAsync($"/api/dana/tuntutan/{id}/bayar", new BayarMasuk("IGFMAS-BV-0001")));

        var akhir = (await Operator(syarikat).GetFromJsonAsync<TuntutanButiran>($"/api/dana/tuntutan/{id}"))!;
        Assert.Equal(DanaEndpoints.Dibayar, akhir.Tuntutan.Status);
        Assert.Equal(["DRAF", "DIHANTAR", "DISAHKAN", "DILULUSKAN", "DIBAYAR"], akhir.Log.Select(l => l.Kepada));
        Assert.Equal("DITERIMA", Assert.Single(akhir.Pertikaian).Status);

        var laporan = await Bppp().GetFromJsonAsync<JsonElement>($"/api/dana/laporan?tahun={bulan.Year}&syarikat={syarikat}");
        var baris = Assert.Single(laporan.GetProperty("baris").EnumerateArray());
        Assert.Equal(1, baris.GetProperty("dibayar").GetInt32());
        Assert.Equal(akhir.Tuntutan.AmaunLayakSen, baris.GetProperty("amaunDiluluskanSen").GetInt64());

        await using var conn = new NpgsqlConnection(factory.ConnectionString);
        var audit = await conn.QueryAsync<string>("SELECT tindakan FROM tadbir.log_audit WHERE sasaran = @no", new { no = akhir.Tuntutan.NoTuntutan });
        Assert.Contains(TindakanAuditDana.TuntutanDibayar, audit);
        Assert.Contains(TindakanAuditDana.PertikaianDiputuskan, audit);
    }

    [Fact]
    public async Task Tuntutan_ditolak_jika_perjalanan_belum_dinilai_dan_boleh_dikembalikan()
    {
        var syarikat = await SyarikatAsync();
        var (_, kod, bulan) = await LaluanDenganPerjalananAsync(syarikat, [("SELESAI", true, true, 0), ("DIJADUALKAN", null, null, 0)]);
        var kr = await Admin().PostAsJsonAsync("/api/dana/kontrak", new KontrakMasuk(Unik("ISBSF-"), syarikat, "ISBSF", 150, [kod], bulan));
        await Ok(kr, HttpStatusCode.Created);
        var kontrakId = (await kr.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();

        var gagal = await Operator(syarikat).PostAsJsonAsync("/api/dana/tuntutan", new JanaTuntutanMasuk(kontrakId, $"{bulan:yyyy-MM}"));
        Assert.Equal(HttpStatusCode.BadRequest, gagal.StatusCode);
        Assert.Contains("belum selesai dinilai", await gagal.Content.ReadAsStringAsync());

        await using (var conn = new NpgsqlConnection(factory.ConnectionString))
            await conn.ExecuteAsync("UPDATE bas.perjalanan SET status = 'TIDAK_DIJALANKAN', tepat_masa = false, patuh = false WHERE syarikat_id = @syarikat AND status = 'DIJADUALKAN'", new { syarikat });

        var jr = await Operator(syarikat).PostAsJsonAsync("/api/dana/tuntutan", new JanaTuntutanMasuk(kontrakId, $"{bulan:yyyy-MM}"));
        await Ok(jr, HttpStatusCode.Created);
        var id = (await jr.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt64();
        var t = (await Operator(syarikat).GetFromJsonAsync<TuntutanButiran>($"/api/dana/tuntutan/{id}"))!.Tuntutan;
        Assert.Equal(0, t.PotonganTambangSen);        // ISBSF default: fares stay with the operator
        Assert.Equal(3_000, t.AmaunAsasSen);          // 1 x 20 km x 150 sen

        await Ok(await Operator(syarikat).PostAsync($"/api/dana/tuntutan/{id}/hantar", null));
        Assert.Equal(HttpStatusCode.BadRequest, (await Bppp().PostAsJsonAsync($"/api/dana/tuntutan/{id}/kembalikan", new CatatanMasuk("x"))).StatusCode);
        await Ok(await Bppp().PostAsJsonAsync($"/api/dana/tuntutan/{id}/kembalikan", new CatatanMasuk("Sila lampirkan laporan ETM bulanan.")));
        var semula = (await Operator(syarikat).GetFromJsonAsync<TuntutanButiran>($"/api/dana/tuntutan/{id}"))!.Tuntutan;
        Assert.Equal(DanaEndpoints.Dikembalikan, semula.Status);
        Assert.Equal("Sila lampirkan laporan ETM bulanan.", semula.Catatan);
        await Ok(await Operator(syarikat).PostAsync($"/api/dana/tuntutan/{id}/kira", null));
        await Ok(await Operator(syarikat).PostAsync($"/api/dana/tuntutan/{id}/hantar", null));

        // In-app notifications follow the workflow: fund officers when submitted, the operator when sent back.
        var petiBppp = await Bppp().GetFromJsonAsync<PetiNotifikasi.SenaraiNotifikasi>("/api/notifikasi?had=100");
        Assert.Equal(2, petiBppp!.Item.Count(n => n.Jenis == "DANA_DIHANTAR" && n.Pautan == $"/dana/tuntutan/{id}"));
        var petiOp = await Operator(syarikat).GetFromJsonAsync<PetiNotifikasi.SenaraiNotifikasi>("/api/notifikasi?had=100");
        var kembali = Assert.Single(petiOp!.Item, n => n.Jenis == "DANA_DIKEMBALIKAN");
        Assert.Contains("Sila lampirkan laporan ETM bulanan.", kembali.Isi);
        Assert.DoesNotContain(petiOp.Item, n => n.Jenis == "DANA_DIHANTAR");
    }

    // ------------------------------------------------------------------ settings APAD can change (V0007)

    [Fact]
    public async Task Terma_kontrak_dan_parameter_dana_boleh_diubah()
    {
        var syarikat = await SyarikatAsync();
        var (_, kod, bulan) = await LaluanDenganPerjalananAsync(syarikat, [("SELESAI", true, true, 900), ("TIDAK_DIJALANKAN", false, false, 0)]);
        var kr = await Admin().PostAsJsonAsync("/api/dana/kontrak", new KontrakMasuk(Unik("APAD/SBST/"), syarikat, "SBST", 100, [kod], bulan,
            TolakTambang: false, AsasKm: AsasKmDana.Sebenar, PenaltiTepatMasaBp: 0, PenaltiPatuhBp: 0, PenaltiTidakDijalankanSen: 1_000));
        await Ok(kr, HttpStatusCode.Created);
        var kontrakId = (await kr.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        var kontrak = (await Bppp().GetFromJsonAsync<List<Kontrak>>($"/api/dana/kontrak?syarikat={syarikat}"))!.Single();
        Assert.Equal((90, 95), (kontrak.SasaranTepatMasaPeratus, kontrak.SasaranPatuhPeratus));   // defaults from parameters
        Assert.Equal(AsasKmDana.Sebenar, kontrak.AsasKm);
        Assert.Equal(HttpStatusCode.BadRequest, (await Admin().PutAsJsonAsync($"/api/dana/kontrak/{kontrakId}",
            new KontrakMasuk(kontrak.NoKontrak, syarikat, "SBST", 100, [kod], bulan, AsasKm: "PURATA"))).StatusCode);

        var jr = await Operator(syarikat).PostAsJsonAsync("/api/dana/tuntutan", new JanaTuntutanMasuk(kontrakId, $"{bulan:yyyy-MM}"));
        await Ok(jr, HttpStatusCode.Created);
        var id = (await jr.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt64();
        var t = (await Operator(syarikat).GetFromJsonAsync<TuntutanButiran>($"/api/dana/tuntutan/{id}"))!.Tuntutan;
        Assert.Equal(2_040, t.AmaunAsasSen);                       // 20.4 measured km x 100 sen
        Assert.Equal(0, t.PenaltiTepatMasaSen + t.PenaltiPatuhSen); // contract rate 0 overrides the system's 50 bp
        Assert.Equal(1_000, t.PenaltiTidakDijalankanSen);
        Assert.Equal(1_040, t.AmaunLayakSen);

        // Maker-checker can be switched off by parameter; the same officer then verifies and approves.
        await Ok(await Operator(syarikat).PostAsync($"/api/dana/tuntutan/{id}/hantar", null));
        await Ok(await Bppp().PostAsJsonAsync($"/api/dana/tuntutan/{id}/sahkan", new CatatanMasuk(null)));
        await Ok(await Admin().PutAsJsonAsync($"/api/pentadbiran/parameter/{KunciParameterDana.PegawaiBerbeza}", new ParameterMasuk(0)), HttpStatusCode.OK);
        try
        {
            await Ok(await Bppp().PostAsJsonAsync($"/api/dana/tuntutan/{id}/luluskan", new CatatanMasuk(null)));
        }
        finally
        {
            await Ok(await Admin().PutAsJsonAsync($"/api/pentadbiran/parameter/{KunciParameterDana.PegawaiBerbeza}", new ParameterMasuk(1)), HttpStatusCode.OK);
        }
    }

    [Fact]
    public async Task Mod_dan_kategori_permit_pelancongan_baharu_tanpa_kod()
    {
        var syarikat = await SyarikatAsync();
        var mod = "VAN_" + Unik("");
        var kat = "PX" + Unik("");
        Assert.Equal(HttpStatusCode.Forbidden, (await Operator(syarikat).PostAsJsonAsync("/api/pentadbiran/kategori-permit",
            new KategoriPermitMasuk(kat, "Van pelancongan", "PELANCONGAN", "BAS_PERSIARAN"))).StatusCode);
        await Ok(await Admin().PostAsJsonAsync("/api/pentadbiran/mod-kenderaan", new ModKenderaan(mod, "Van pelancongan", 100)), HttpStatusCode.Created);
        await Ok(await Admin().PutAsJsonAsync($"/api/pentadbiran/mod-kenderaan/{mod}", new ModKenderaan(mod, "Van persiaran", 95)), HttpStatusCode.OK);
        Assert.Contains((await Admin().GetFromJsonAsync<List<ModKenderaan>>("/api/pentadbiran/mod-kenderaan"))!, m => m.Kod == mod && m.HadLajuLalaiKmj == 95);
        Assert.Equal(HttpStatusCode.BadRequest, (await Admin().PostAsJsonAsync("/api/pentadbiran/kategori-permit",
            new KategoriPermitMasuk(kat, "Van pelancongan", "KERETAPI", mod))).StatusCode);
        await Ok(await Admin().PostAsJsonAsync("/api/pentadbiran/kategori-permit", new KategoriPermitMasuk(kat.ToLowerInvariant(), "Van pelancongan", "PELANCONGAN", mod)),
            HttpStatusCode.Created);

        var no = Unik("VP");
        await Ok(await Admin().PostAsJsonAsync("/api/pentadbiran/kenderaan", new KenderaanMasuk(no, syarikat, mod, null, KategoriPermit: kat)), HttpStatusCode.Created);
        var r = await Bppp().GetFromJsonAsync<JsonElement>($"/api/pelancongan/kenderaan?syarikat={syarikat}&kelas={kat}");
        var k = Assert.Single(r.GetProperty("kenderaan").Deserialize<List<KenderaanPelancongan>>(JsonSerializerOptions.Web)!);
        Assert.Equal((no, kat, "Van pelancongan"), (k.NoPendaftaran, k.Kelas, k.NamaKelas));
        Assert.Contains(r.GetProperty("ringkasan").GetProperty("ikutKelas").EnumerateArray(),
            x => x.GetProperty("kod").GetString() == kat && x.GetProperty("bilangan").GetInt32() == 1);

        // In use: cannot delete. Moved to another group: no longer a tourism vehicle.
        Assert.Equal(HttpStatusCode.BadRequest, (await Admin().DeleteAsync($"/api/pentadbiran/kategori-permit/{kat}")).StatusCode);
        await Ok(await Admin().PutAsJsonAsync($"/api/pentadbiran/kategori-permit/{kat}", new KategoriPermitMasuk(kat, "Van barangan", "BARANGAN", mod)), HttpStatusCode.OK);
        r = await Bppp().GetFromJsonAsync<JsonElement>($"/api/pelancongan/kenderaan?syarikat={syarikat}");
        Assert.Equal(0, r.GetProperty("ringkasan").GetProperty("jumlah").GetInt32());
        await Ok(await Admin().PutAsJsonAsync($"/api/pentadbiran/kenderaan/{no}", new KenderaanMasuk(no, syarikat, mod, null)), HttpStatusCode.OK);
        await Ok(await Admin().DeleteAsync($"/api/pentadbiran/kategori-permit/{kat}"));
    }

    // ------------------------------------------------------------------ Mod Pelancongan

    [Fact]
    public async Task Repositori_pelancongan_tobtab_dan_notifikasi()
    {
        var syarikat = await SyarikatAsync();
        var lain = await SyarikatAsync();
        var bp = Unik("BP");
        var tpp = Unik("TPP") + "3";
        await Ok(await Admin().PostAsJsonAsync("/api/pentadbiran/kenderaan", new KenderaanMasuk(bp, syarikat, "BAS_PERSIARAN", null, KategoriPermit: "BP",
            NoPermit: "PP-1", PermitLuput: DateOnly.FromDateTime(DateTime.UtcNow.AddDays(200)), KapasitiPenumpang: 40)), HttpStatusCode.Created);
        await Ok(await Admin().PostAsJsonAsync("/api/pentadbiran/kenderaan", new KenderaanMasuk(tpp, syarikat, "KERETA_PELANCONGAN", null, KategoriPermit: "TPP")), HttpStatusCode.Created);
        var kategori = await Admin().GetFromJsonAsync<List<KategoriPermit>>("/api/pentadbiran/kategori-permit");
        Assert.Contains(kategori!, k => k.Kod == "TPP" && k.Kumpulan == "PELANCONGAN");

        // The BP coach is on the road; the TPP car has not reported.
        var kini = DateTimeOffset.UtcNow;
        await Ok(await Telematik().PostAsJsonAsync("/api/telematik/kedudukan", new[]
        {
            new KedudukanMasuk(kini.AddMinutes(-2), bp, syarikat, 3.15, 101.70, 60, 90),
            new KedudukanMasuk(kini.AddMinutes(-1), bp, syarikat, 3.16, 101.70, 62, 90),
        }), HttpStatusCode.Accepted);

        var r = await Bppp().GetFromJsonAsync<JsonElement>($"/api/pelancongan/kenderaan?syarikat={syarikat}");
        var ring = r.GetProperty("ringkasan");
        Assert.Equal(2, ring.GetProperty("jumlah").GetInt32());
        Assert.Equal(1, ring.GetProperty("gpsAktif").GetInt32());
        Assert.Equal(0, ring.GetProperty("tobtabSah").GetInt32());
        var senarai = r.GetProperty("kenderaan").Deserialize<List<KenderaanPelancongan>>(JsonSerializerOptions.Web)!;
        Assert.Equal("BELUM_DIDAFTAR", senarai.Single(k => k.NoPendaftaran == bp).StatusTobtab);
        Assert.Equal("AKTIF", senarai.Single(k => k.NoPendaftaran == bp).StatusGps);
        Assert.Equal("TIADA", senarai.Single(k => k.NoPendaftaran == tpp).StatusGps);
        var tapis = await Bppp().GetFromJsonAsync<JsonElement>($"/api/pelancongan/kenderaan?syarikat={syarikat}&kelas=TPP");
        Assert.Single(tapis.GetProperty("kenderaan").EnumerateArray());
        var orangLain = await Operator(lain).GetFromJsonAsync<JsonElement>($"/api/pelancongan/kenderaan?syarikat={syarikat}");
        Assert.Empty(orangLain.GetProperty("kenderaan").EnumerateArray());

        // TOBTAB licence ending in 1 = expired at MOTAC (stub). Only APAD sets it.
        Assert.Equal(HttpStatusCode.Forbidden, (await Operator(syarikat).PutAsJsonAsync($"/api/pelancongan/tobtab/{syarikat}", new LesenTobtabMasuk("KPK/LN 1001"))).StatusCode);
        await Ok(await Bppp().PutAsJsonAsync($"/api/pelancongan/tobtab/{syarikat}", new LesenTobtabMasuk("KPK/LN 1001")), HttpStatusCode.OK);
        var lesen = (await Operator(syarikat).GetFromJsonAsync<List<LesenTobtab>>("/api/pelancongan/tobtab"))!.Single();
        Assert.Equal("TAMAT", lesen.Status);
        Assert.Equal(2, lesen.BilanganKenderaan);
        Assert.NotNull(lesen.DisemakPada);

        // A tourism vehicle moving with an expired TOBTAB licence raises one alert a day.
        var penilai = factory.Services.GetRequiredService<PenilaiOperasi>();
        Assert.True(await penilai.SemakDokumenAsync(kini, CancellationToken.None) >= 1);
        await penilai.SemakDokumenAsync(kini, CancellationToken.None);
        var amaran = (await Bppp().GetFromJsonAsync<List<Amaran>>($"/api/amaran?syarikat={syarikat}&semua=true"))!;
        var tobtab = Assert.Single(amaran, a => a.Jenis == JenisAmaranBas.TobtabTidakSah);
        Assert.Equal(bp, tobtab.NoPendaftaran);

        // Renewed licence (ending in 7 = valid) clears the status.
        await Ok(await Bppp().PutAsJsonAsync($"/api/pelancongan/tobtab/{syarikat}", new LesenTobtabMasuk("KPK/LN 1007")), HttpStatusCode.OK);
        r = await Bppp().GetFromJsonAsync<JsonElement>($"/api/pelancongan/kenderaan?syarikat={syarikat}&tobtab=SAH");
        Assert.Equal(2, r.GetProperty("kenderaan").GetArrayLength());
        Assert.Equal(1, r.GetProperty("ringkasan").GetProperty("amaranHariIni").GetInt32());

        // Notice to the operator, acknowledged by the operator only; notice to MOTAC goes through the connector.
        var nr = await Bppp().PostAsJsonAsync("/api/pelancongan/notifikasi", new NotifikasiMasuk(bp, "PENGENDALI", "Sila pastikan pemandu berehat sebelum perjalanan pulang.", tobtab.Id));
        await Ok(nr, HttpStatusCode.Created);
        var nid = (await nr.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt64();
        Assert.Equal(HttpStatusCode.NotFound, (await Operator(lain).PostAsync($"/api/pelancongan/notifikasi/{nid}/akui", null)).StatusCode);
        await Ok(await Operator(syarikat).PostAsync($"/api/pelancongan/notifikasi/{nid}/akui", null));
        var motac = await Bppp().PostAsJsonAsync("/api/pelancongan/notifikasi", new NotifikasiMasuk(tpp, "MOTAC", "Kenderaan beroperasi di luar zon permit pelancongan."));
        await Ok(motac, HttpStatusCode.Created);
        Assert.StartsWith("MOTAC-STUB-", (await motac.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("rujukanLuar").GetString());
        var notis = (await Operator(syarikat).GetFromJsonAsync<List<Notifikasi>>("/api/pelancongan/notifikasi?semua=true"))!;
        Assert.Equal(2, notis.Count);
        Assert.NotNull(notis.Single(n => n.Id == nid).DiakuiPada);
        Assert.Equal(HttpStatusCode.BadRequest, (await Bppp().PostAsJsonAsync("/api/pelancongan/notifikasi", new NotifikasiMasuk(Unik("X"), "PENGENDALI", "Kenderaan tiada"))).StatusCode);

        // MOTAC appears on the integration status page.
        var integrasi = await Admin().GetFromJsonAsync<JsonElement>("/api/pentadbiran/integrasi");
        Assert.Contains(integrasi.EnumerateArray(), i => i.GetProperty("sistem").GetString() == "MOTAC");
    }
}
