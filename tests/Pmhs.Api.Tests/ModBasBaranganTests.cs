using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Dapper;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Pmhs.Api.Auth;
using Pmhs.Api.Barangan;
using Pmhs.Api.Bas;
using Pmhs.Api.PapanPemuka;
using Pmhs.Api.Pentadbiran;
using Pmhs.Api.Telematik;
using TransitRealtime;

namespace Pmhs.Api.Tests;

/// <summary>Mod Bas and Mod Barangan end to end: BOP to evaluated trips, GTFS, deliveries, goods zones, documents.</summary>
public sealed class ModBasBaranganTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private HttpClient Admin() => factory.ClientAs("pentadbir", [Peranan.PentadbirSistem]);
    private HttpClient Pegawai() => factory.ClientAs("bppp", [Peranan.PegawaiBppp]);
    private HttpClient Operator(string syarikat) => factory.ClientAs("op-" + syarikat, [Peranan.PengendaliSyarikat], syarikat);
    private HttpClient Telematik() => factory.ClientAs("penyedia", [Peranan.SistemTelematik]);

    private PenilaiOperasi Penilai => factory.Services.GetRequiredService<PenilaiOperasi>();

    private static DateTimeOffset Kini() => DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());

    private static string Unik(string awalan) => $"{awalan}{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}";

    private async Task<string> SyarikatAsync()
    {
        var id = Unik("B-");
        Assert.Equal(HttpStatusCode.Created, (await Admin().PostAsJsonAsync("/api/pentadbiran/syarikat", new SyarikatMasuk(id, "Syarikat Bas & Lori", null))).StatusCode);
        return id;
    }

    private async Task<string> KenderaanAsync(string syarikat, KenderaanMasuk k)
    {
        var res = await Admin().PostAsJsonAsync("/api/pentadbiran/kenderaan", k with { SyarikatId = syarikat });
        Assert.True(res.StatusCode == HttpStatusCode.Created, await res.Content.ReadAsStringAsync());
        return RujukanEndpoints.NormalkanNoPendaftaran(k.NoPendaftaran);
    }

    private async Task HantarAsync(IEnumerable<KedudukanMasuk> k)
    {
        foreach (var bahagian in k.Chunk(1000))
        {
            var res = await Telematik().PostAsJsonAsync("/api/telematik/kedudukan", bahagian);
            Assert.True(res.StatusCode == HttpStatusCode.Accepted, await res.Content.ReadAsStringAsync());
        }
    }

    private async Task<List<Amaran>> AmaranAsync(string syarikat) =>
        (await Pegawai().GetFromJsonAsync<List<Amaran>>($"/api/amaran?syarikat={syarikat}&semua=true"))!;

    private async Task<int> HentianAsync(string kod, double lat, double lon, string jenis = "HENTIAN")
    {
        var res = await Pegawai().PostAsJsonAsync("/api/bas/hentian", new HentianMasuk(kod, $"Hentian {kod}", jenis, lat, lon, 60));
        Assert.True(res.IsSuccessStatusCode, await res.Content.ReadAsStringAsync());
        return (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
    }

    /// <summary>A route of three stops about 1.1 km apart, 10 minutes apart.</summary>
    private async Task<(int Laluan, string[] Kod)> LaluanAsync(string syarikat, HttpClient klien, double lat)
    {
        var kod = new[] { Unik("TA"), Unik("HB"), Unik("TC") };
        await HentianAsync(kod[0], lat, 101.70, "TERMINAL");
        await HentianAsync(kod[1], lat, 101.71);
        await HentianAsync(kod[2], lat, 101.72, "TERMINAL");
        var res = await klien.PostAsJsonAsync("/api/bas/laluan", new LaluanMasuk(syarikat, Unik("T"), "Terminal A - Terminal C", "BB"));
        Assert.True(res.StatusCode == HttpStatusCode.Created, await res.Content.ReadAsStringAsync());
        var id = (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        var h = await klien.PutAsJsonAsync($"/api/bas/laluan/{id}/hentian",
            new[] { new HentianLaluanMasuk(kod[0], 0), new HentianLaluanMasuk(kod[1], 10), new HentianLaluanMasuk(kod[2], 20) });
        Assert.True(h.StatusCode == HttpStatusCode.NoContent, await h.Content.ReadAsStringAsync());
        return (id, kod);
    }

    private static string Hhmm(DateTimeOffset t) => PenilaiOperasi.Tempatan(t).ToString("HH:mm", CultureInfo.InvariantCulture);

    // ------------------------------------------------------------------ Mod Bas

    [Fact]
    public async Task Bop_ke_perjalanan_dinilai_tepat_masa_dan_patuh()
    {
        var syarikat = await SyarikatAsync();
        var lain = await SyarikatAsync();
        var bas = await KenderaanAsync(syarikat, new KenderaanMasuk(Unik("BAS"), "", "BAS_HENTI", null, KategoriPermit: "BB", KapasitiPenumpang: 44));
        var (laluan, kod) = await LaluanAsync(syarikat, Operator(syarikat), 3.10);

        // Departure 25 minutes ago (whole minute, Malaysia time); trips are generated for that service day.
        var kini = Kini();
        var d = PenilaiOperasi.Tempatan(kini.AddMinutes(-25));
        d = new DateTimeOffset(d.Year, d.Month, d.Day, d.Hour, d.Minute, 0, d.Offset);
        var tarikh = DateOnly.FromDateTime(d.DateTime);
        var j = await Operator(syarikat).PostAsJsonAsync($"/api/bas/laluan/{laluan}/jadual",
            new JadualMasuk("T1", Hhmm(d), [1, 2, 3, 4, 5, 6, 7], tarikh.AddDays(-1), null, bas));
        Assert.True(j.StatusCode == HttpStatusCode.Created, await j.Content.ReadAsStringAsync());
        var jana = await Operator(syarikat).PostAsync($"/api/bas/perjalanan/jana?tarikh={tarikh:yyyy-MM-dd}", null);
        // Generation covers every company's timetable, so other tests' timetables for the same day can be counted too
        // (seen just after midnight Malaysia time, when the Malaysian and UTC dates differ).
        Assert.True((await jana.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("dijana").GetInt32() >= 1);

        // Waits at A, leaves one minute late, drives through B to C.
        var fix = new List<KedudukanMasuk>();
        for (var m = -5; m <= 1; m++) fix.Add(new(d.AddMinutes(m), bas, syarikat, 3.10, 101.70, 0, 90));
        for (var s = 1; s <= 21; s++) fix.Add(new(d.AddMinutes(1 + s), bas, syarikat, 3.10, 101.70 + s * 0.001, 30, 90));
        await HantarAsync(fix);

        await Penilai.JalankanAsync(kini, CancellationToken.None);

        var senarai = await Operator(syarikat).GetFromJsonAsync<List<PerjalananRingkas>>($"/api/bas/perjalanan?tarikh={tarikh:yyyy-MM-dd}");
        var p = Assert.Single(senarai!);
        Assert.Equal(PenilaiPerjalanan.Selesai, p.Status);
        Assert.Equal(120, p.LewatBertolakSaat);
        Assert.True(p.TepatMasa);
        Assert.True(p.Patuh);
        Assert.Equal(3, p.HentianDilawati);
        Assert.Equal(bas, p.NoPendaftaran);
        Assert.InRange(p.JarakRancangKm!.Value, 2.0, 2.4);

        var butiran = await Operator(syarikat).GetFromJsonAsync<PerjalananButiran>($"/api/bas/perjalanan/{p.Id}");
        Assert.All(butiran!.Hentian, h => Assert.NotNull(h.Sebenar));
        Assert.Equal(HttpStatusCode.NotFound, (await Operator(lain).GetAsync($"/api/bas/perjalanan/{p.Id}")).StatusCode);
        Assert.Empty((await Operator(lain).GetFromJsonAsync<List<PerjalananRingkas>>($"/api/bas/perjalanan?tarikh={tarikh:yyyy-MM-dd}&syarikat={syarikat}"))!);

        // Ridership from the ticket machine lands on the trip the bus was running.
        var etm = await Telematik().PostAsJsonAsync("/api/bas/penumpang", new[] { new PenumpangEtmMasuk(bas, d.AddMinutes(12), 17, 2550) });
        Assert.Equal(1, (await etm.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("dipadankan").GetInt32());

        var pematuhan = await Pegawai().GetFromJsonAsync<JsonElement>($"/api/bas/pematuhan?dari={tarikh:yyyy-MM-dd}&hingga={tarikh:yyyy-MM-dd}&syarikat={syarikat}");
        var row = Assert.Single(pematuhan.GetProperty("laluan").EnumerateArray());
        Assert.Equal(1, row.GetProperty("tepatMasa").GetInt32());
        Assert.Equal(100, row.GetProperty("peratusPatuh").GetDouble());
        Assert.Equal(17, row.GetProperty("penumpang").GetInt64());
        Assert.Equal(2550, row.GetProperty("kutipanTambangSen").GetInt64());

        // A finished trip cannot be reassigned; operators cannot touch another company's route.
        Assert.Equal(HttpStatusCode.BadRequest, (await Operator(syarikat).PutAsJsonAsync($"/api/bas/perjalanan/{p.Id}/tugasan", new TugasanMasuk(bas, null))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Operator(lain).PutAsJsonAsync($"/api/bas/laluan/{laluan}/hentian",
            new[] { new HentianLaluanMasuk(kod[0], 0), new HentianLaluanMasuk(kod[2], 5) })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Operator(syarikat).PostAsJsonAsync("/api/bas/hentian", new HentianMasuk("XX1", "X", "HENTIAN", 3, 101, 50))).StatusCode);
    }

    [Fact]
    public async Task Hari_cuti_umum_ikut_tetapan_cuti_setiap_jadual()
    {
        var syarikat = await SyarikatAsync();
        var (laluan, _) = await LaluanAsync(syarikat, Admin(), 3.25);
        // A Monday far ahead, so no other test's holidays or trips get in the way.
        var tarikh = new DateOnly(2031, 3, 3);
        Assert.Equal(DayOfWeek.Monday, tarikh.DayOfWeek);
        short[] hariKerja = [1, 2, 3, 4, 5];
        foreach (var (kod, hari, cuti) in new[]
        {
            ("C-BIASA", hariKerja, "BIASA"), ("C-AHAD-X", hariKerja, "IKUT_AHAD"), ("C-AHAD", new short[] { 7 }, "IKUT_AHAD"),
            ("C-TIDAK", new short[] { 1, 2, 3, 4, 5, 6, 7 }, "TIDAK"),
        })
        {
            Assert.Equal(HttpStatusCode.Created, (await Admin().PostAsJsonAsync($"/api/bas/laluan/{laluan}/jadual",
                new JadualMasuk(kod, "08:00", hari, tarikh.AddDays(-7), Cuti: cuti))).StatusCode);
        }
        Assert.Equal(HttpStatusCode.BadRequest, (await Admin().PostAsJsonAsync($"/api/bas/laluan/{laluan}/jadual",
            new JadualMasuk("C-SALAH", "08:00", hariKerja, tarikh, Cuti: "KADANG"))).StatusCode);

        // An ordinary Monday first: weekday schedules only.
        var isnin = tarikh.AddDays(-7);
        await Penilai.JanaPerjalananAsync(isnin, CancellationToken.None);
        Assert.Equal(["C-AHAD-X", "C-BIASA", "C-TIDAK"], await KodPerjalananAsync(syarikat, isnin));

        var res = await Admin().PostAsJsonAsync("/api/pentadbiran/cuti-umum", new CutiUmumMasuk(tarikh, "Cuti ujian"));
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Admin().PostAsJsonAsync("/api/pentadbiran/cuti-umum", new CutiUmumMasuk(tarikh, "Cuti ujian"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Pegawai().GetAsync("/api/pentadbiran/cuti-umum")).StatusCode);
        Assert.Contains((await Admin().GetFromJsonAsync<List<CutiUmum>>("/api/pentadbiran/cuti-umum?tahun=2031"))!, c => c.Tarikh == tarikh);

        await Penilai.JanaPerjalananAsync(tarikh, CancellationToken.None);
        Assert.Equal(["C-AHAD", "C-BIASA"], await KodPerjalananAsync(syarikat, tarikh));
    }

    private async Task<List<string>> KodPerjalananAsync(string syarikat, DateOnly tarikh) =>
        (await Pegawai().GetFromJsonAsync<List<PerjalananRingkas>>($"/api/bas/perjalanan?tarikh={tarikh:yyyy-MM-dd}&syarikat={syarikat}"))!
            .Select(p => p.KodJadual).Order(StringComparer.Ordinal).ToList();

    [Fact]
    public async Task Perjalanan_tanpa_pergerakan_ditanda_tidak_dijalankan_dengan_amaran()
    {
        var syarikat = await SyarikatAsync();
        var bas = await KenderaanAsync(syarikat, new KenderaanMasuk(Unik("BAS"), "", "BAS_EKSPRES", null, KategoriPermit: "BE"));
        var (laluan, _) = await LaluanAsync(syarikat, Admin(), 3.20);
        var kini = Kini();
        var d = PenilaiOperasi.Tempatan(kini.AddMinutes(-45));
        var tarikh = DateOnly.FromDateTime(d.DateTime);
        Assert.Equal(HttpStatusCode.Created, (await Admin().PostAsJsonAsync($"/api/bas/laluan/{laluan}/jadual",
            new JadualMasuk("P1", Hhmm(d), [1, 2, 3, 4, 5, 6, 7], tarikh, null, bas))).StatusCode);
        Assert.True(await Penilai.JanaPerjalananAsync(tarikh, CancellationToken.None) >= 1); // other tests' BOP trips may be generated too
        Assert.Equal(0, await Penilai.JanaPerjalananAsync(tarikh, CancellationToken.None));

        await HantarAsync(Enumerable.Range(0, 40).Select(m => new KedudukanMasuk(kini.AddMinutes(-50 + m), bas, syarikat, 3.20, 101.70, 0, 0)));
        await Penilai.JalankanAsync(kini, CancellationToken.None);

        var p = Assert.Single((await Pegawai().GetFromJsonAsync<List<PerjalananRingkas>>($"/api/bas/perjalanan?tarikh={tarikh:yyyy-MM-dd}&syarikat={syarikat}"))!);
        Assert.Equal(PenilaiPerjalanan.TidakDijalankan, p.Status);
        var amaran = await AmaranAsync(syarikat);
        Assert.Contains(amaran, a => a.Jenis == JenisAmaranBas.TidakDijalankan && a.NoPendaftaran == bas);
        Assert.Contains(amaran, a => a.Jenis == JenisAmaranBas.LewatBertolak);

        // Evaluating again raises nothing new.
        await Penilai.JalankanAsync(kini.AddMinutes(1), CancellationToken.None);
        Assert.Equal(amaran.Count, (await AmaranAsync(syarikat)).Count);
    }

    [Fact]
    public async Task Gtfs_statik_dan_masa_nyata()
    {
        var syarikat = await SyarikatAsync();
        var (laluan, kod) = await LaluanAsync(syarikat, Admin(), 3.30);
        var hari = PenilaiOperasi.TarikhTempatan(Kini());
        Assert.Equal(HttpStatusCode.Created, (await Admin().PostAsJsonAsync($"/api/bas/laluan/{laluan}/jadual",
            new JadualMasuk("23-50", "23:50", [1, 2, 3, 4, 5], hari, hari.AddMonths(6)))).StatusCode);

        var awam = factory.CreateClient();
        var zip = await awam.GetAsync($"/api/bas/gtfs.zip?syarikat={syarikat}");
        Assert.Equal(HttpStatusCode.OK, zip.StatusCode);
        using var arkib = new ZipArchive(await zip.Content.ReadAsStreamAsync());
        string Baca(string n)
        {
            using var r = new StreamReader(arkib.GetEntry(n)!.Open());
            return r.ReadToEnd();
        }
        Assert.Contains(kod[1], Baca("stops.txt"), StringComparison.Ordinal);
        var trips = GtfsEndpoints.BacaCsv(Baca("trips.txt"));
        var tripId = Assert.Single(trips)["trip_id"];
        var stopTimes = GtfsEndpoints.BacaCsv(Baca("stop_times.txt")).Where(s => s["trip_id"] == tripId).ToList();
        Assert.Equal(["23:50:00", "24:00:00", "24:10:00"], stopTimes.Select(s => s["departure_time"]));
        Assert.Equal("1", GtfsEndpoints.BacaCsv(Baca("calendar.txt"))[0]["friday"]);
        Assert.Equal("0", GtfsEndpoints.BacaCsv(Baca("calendar.txt"))[0]["sunday"]);

        var rt = await awam.GetAsync("/api/bas/gtfs-rt/kedudukan-kenderaan");
        Assert.Equal(GtfsEndpoints.JenisProtobuf, rt.Content.Headers.ContentType?.MediaType);
        var feed = FeedMessage.Parser.ParseFrom(await rt.Content.ReadAsByteArrayAsync());
        Assert.Equal("2.0", feed.Header.GtfsRealtimeVersion);
        Assert.Equal(HttpStatusCode.OK, (await awam.GetAsync("/api/bas/gtfs-rt/kemas-kini-perjalanan?format=json")).StatusCode);
    }

    [Fact]
    public async Task Import_gtfs_mencipta_hentian_laluan_dan_bop()
    {
        var syarikat = await SyarikatAsync();
        static byte[] Zip(params (string Nama, string Isi)[] fail)
        {
            var ms = new MemoryStream();
            using (var z = new ZipArchive(ms, ZipArchiveMode.Create, true))
            {
                foreach (var (nama, isi) in fail)
                {
                    using var w = new StreamWriter(z.CreateEntry(nama).Open());
                    w.Write(isi);
                }
            }
            return ms.ToArray();
        }
        var gtfs = Zip(
            ("stops.txt", "stop_id,stop_name,stop_lat,stop_lon\nS1,Pasar Seni,3.1425,101.6964\nS2,\"Masjid Jamek, KL\",3.1496,101.6964\nS3,Titiwangsa,3.1736,101.6953\n"),
            ("routes.txt", "route_id,route_short_name,route_long_name,route_type\nR1,402,Pasar Seni - Titiwangsa,3\n"),
            ("trips.txt", "route_id,service_id,trip_id,direction_id\nR1,WD,T0700,0\nR1,WD,T0730,0\nR1,WD,T0800X,0\n"),
            ("stop_times.txt", "trip_id,arrival_time,departure_time,stop_id,stop_sequence\n" +
                "T0700,07:00:00,07:00:00,S1,1\nT0700,07:08:00,07:08:00,S2,2\nT0700,07:20:00,07:20:00,S3,3\n" +
                "T0730,07:30:00,07:30:00,S1,1\nT0730,07:38:00,07:38:00,S2,2\nT0730,07:50:00,07:50:00,S3,3\n" +
                "T0800X,08:00:00,08:00:00,S1,1\nT0800X,08:15:00,08:15:00,S3,2\n"),
            ("calendar.txt", "service_id,monday,tuesday,wednesday,thursday,friday,saturday,sunday,start_date,end_date\nWD,1,1,1,1,1,0,0,20260101,20271231\n"));

        using var borang = new MultipartFormDataContent { { new ByteArrayContent(gtfs), "fail", "gtfs.zip" } };
        var res = await Operator(syarikat).PostAsync("/api/bas/gtfs/import?syarikat=LAIN", borang);
        var body = await res.Content.ReadAsStringAsync();
        Assert.True(res.IsSuccessStatusCode, body);
        var h = JsonSerializer.Deserialize<HasilImportGtfs>(body, JsonSerializerOptions.Web)!;
        Assert.Equal(3, h.HentianBaharu);
        Assert.Equal(1, h.Laluan);
        Assert.Equal(2, h.Jadual);
        Assert.Contains(h.Dilangkau, x => x.Contains("T0800X", StringComparison.Ordinal));

        // Imported into the operator's own company regardless of ?syarikat=.
        var laluan = Assert.Single((await Operator(syarikat).GetFromJsonAsync<List<LaluanRingkas>>("/api/bas/laluan"))!);
        Assert.Equal("402", laluan.Kod);
        var b = await Operator(syarikat).GetFromJsonAsync<LaluanButiran>($"/api/bas/laluan/{laluan.Id}");
        Assert.Equal([0, 8, 20], b!.Hentian.Select(x => x.MinitDariMula));
        Assert.Equal("Masjid Jamek, KL", b.Hentian[1].Nama);
        Assert.Equal(["07:00", "07:30"], b.Jadual.Select(x => x.MasaBertolak));
        Assert.Equal([1, 2, 3, 4, 5], b.Jadual[0].Hari.Select(x => (int)x));
    }

    // ------------------------------------------------------------------ Mod Barangan

    [Fact]
    public async Task Penghantaran_lebih_muatan_eta_tiba_dan_puspakom_tamat()
    {
        var syarikat = await SyarikatAsync();
        var semalam = PenilaiOperasi.TarikhTempatan(Kini()).AddDays(-1);
        var lori = await KenderaanAsync(syarikat, new KenderaanMasuk(Unik("LRI"), "", "BARANGAN", null, KategoriPermit: "LA", NoPermit: "LA-123",
            PermitLuput: semalam.AddYears(1), BtmKg: 8000, BdmKg: 16000, PuspakomLuput: semalam, PuspakomKeputusan: "LULUS"));
        var bas = await KenderaanAsync(syarikat, new KenderaanMasuk(Unik("BAS"), "", "BAS_HENTI", null));

        var bukanLori = await Operator(syarikat).PostAsJsonAsync("/api/barangan/penghantaran",
            new PenghantaranMasuk(bas, "AM", 100, "Gudang", null, null, "Kedai", 3.0, 101.8));
        Assert.Equal(HttpStatusCode.BadRequest, bukanLori.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Operator(syarikat).PostAsJsonAsync("/api/barangan/penghantaran",
            new PenghantaranMasuk(lori, "BERBAHAYA", 100, "Gudang", null, null, "Kedai", 3.0, 101.8))).StatusCode); // no UN number

        var kini = Kini();
        var res = await Operator(syarikat).PostAsJsonAsync("/api/barangan/penghantaran",
            new PenghantaranMasuk(lori, "PUKAL", 9000, "Kuari Rawang", 3.30, 101.50, "Tapak Bina Cyberjaya", 3.30, 101.80,
                kini.AddMinutes(-30), kini.AddMinutes(30), "Batu baur"));
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        var dicipta = await res.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(dicipta.GetProperty("lebihMuatan").GetBoolean());
        var id = dicipta.GetProperty("id").GetInt64();

        // Leaves the quarry 20 minutes ago at 60 km/h towards the east.
        var fix = new List<KedudukanMasuk> { new(kini.AddMinutes(-22), lori, syarikat, 3.30, 101.50, 0, 90) };
        for (var m = 1; m <= 20; m++) fix.Add(new(kini.AddMinutes(-21 + m), lori, syarikat, 3.30, 101.50 + m * 0.009, 60, 90));
        await HantarAsync(fix);
        await Penilai.JalankanAsync(kini, CancellationToken.None);

        var p = await Operator(syarikat).GetFromJsonAsync<Penghantaran>($"/api/barangan/penghantaran/{id}");
        Assert.Equal(PenilaiPenghantaran.DalamPerjalanan, p!.Status);
        Assert.NotNull(p.SebenarBertolak);
        Assert.InRange(p.JarakBakiKm!.Value, 10, 20);
        Assert.NotNull(p.EtaSemasa);

        var amaran = await AmaranAsync(syarikat);
        Assert.Contains(amaran, a => a.Jenis == JenisAmaranBas.LebihMuatan && a.NoPendaftaran == lori);
        Assert.Single(amaran, a => a.Jenis == JenisAmaranBas.PuspakomTamat);
        await Penilai.JalankanAsync(kini.AddSeconds(30), CancellationToken.None);
        Assert.Single(await AmaranAsync(syarikat), a => a.Jenis == JenisAmaranBas.PuspakomTamat);

        var pematuhan = await Operator(syarikat).GetFromJsonAsync<List<KenderaanBarangan>>("/api/barangan/pematuhan-kenderaan?kumpulan=BARANGAN");
        var k = Assert.Single(pematuhan!);
        Assert.Equal("TAMAT", k.StatusPuspakom);
        Assert.Equal("SAH", k.StatusPermit);
        Assert.Equal(p.NoRujukan, k.PenghantaranSemasa);

        await HantarAsync([new KedudukanMasuk(kini.AddSeconds(10), lori, syarikat, 3.30, 101.799, 5, 90)]);
        await Penilai.JalankanAsync(kini.AddSeconds(20), CancellationToken.None);
        Assert.Equal(PenilaiPenghantaran.Tiba, (await Operator(syarikat).GetFromJsonAsync<Penghantaran>($"/api/barangan/penghantaran/{id}"))!.Status);
    }

    [Fact]
    public async Task Semak_puspakom_stub_mengemas_kini_kenderaan()
    {
        var syarikat = await SyarikatAsync();
        var lori = await KenderaanAsync(syarikat, new KenderaanMasuk("LRI" + Random.Shared.Next(100, 999) + "2", "", "BARANGAN", null));
        var res = await Pegawai().PostAsync($"/api/barangan/kenderaan/{lori}/semak-puspakom", null);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal("GAGAL", (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("keputusan").GetString());
        var k = (await Admin().GetFromJsonAsync<List<Kenderaan>>($"/api/pentadbiran/kenderaan?carian={lori}"))!.Single();
        Assert.Equal("GAGAL", k.PuspakomKeputusan);
        Assert.Equal(HttpStatusCode.Forbidden, (await Operator(syarikat).PostAsync($"/api/barangan/kenderaan/{lori}/semak-puspakom", null)).StatusCode);
    }

    [Fact]
    public async Task Kenderaan_bdm_mesti_melebihi_btm()
    {
        var syarikat = await SyarikatAsync();
        var res = await Admin().PostAsJsonAsync("/api/pentadbiran/kenderaan",
            new KenderaanMasuk(Unik("LRI"), syarikat, "BARANGAN", null, BtmKg: 9000, BdmKg: 8000));
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.Contains("BDM", await res.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Zon_larangan_lori_ikut_bdm_waktu_dan_muatan_berbahaya()
    {
        var syarikat = await SyarikatAsync();
        var berat = await KenderaanAsync(syarikat, new KenderaanMasuk(Unik("BRT"), "", "BARANGAN", null, BtmKg: 9000, BdmKg: 24000));
        var ringan = await KenderaanAsync(syarikat, new KenderaanMasuk(Unik("RGN"), "", "BARANGAN", null, BtmKg: 2000, BdmKg: 5000));
        var tangki = await KenderaanAsync(syarikat, new KenderaanMasuk(Unik("TGK"), "", "BARANGAN", null, BtmKg: 9000, BdmKg: 12000));

        static string Kotak(double lat, double lon) => string.Create(CultureInfo.InvariantCulture,
            $$"""{"type":"Polygon","coordinates":[[[{{lon - 0.005}},{{lat - 0.005}}],[{{lon + 0.005}},{{lat - 0.005}}],[{{lon + 0.005}},{{lat + 0.005}}],[{{lon - 0.005}},{{lat + 0.005}}],[{{lon - 0.005}},{{lat - 0.005}}]]]}""");
        var kini = Kini();
        var tempatan = PenilaiOperasi.Tempatan(kini);
        // In force now (window wraps midnight safely), heavy vehicles only.
        var zonBerat = await Admin().PostAsJsonAsync("/api/pentadbiran/zon", new ZonMasuk(Unik("Larangan Lori Waktu Puncak "), JenisZon.Larangan, ["BARANGAN"], null,
            Kotak(4.0, 101.0), true, BdmMinimumKg: 10000, WaktuMula: tempatan.AddHours(-1).ToString("HH:mm", CultureInfo.InvariantCulture),
            WaktuTamat: tempatan.AddHours(1).ToString("HH:mm", CultureInfo.InvariantCulture)));
        Assert.True(zonBerat.StatusCode == HttpStatusCode.Created, await zonBerat.Content.ReadAsStringAsync());
        // Not in force now.
        Assert.Equal(HttpStatusCode.Created, (await Admin().PostAsJsonAsync("/api/pentadbiran/zon", new ZonMasuk(Unik("Larangan Petang "), JenisZon.Larangan, null, null,
            Kotak(4.1, 101.0), true, WaktuMula: tempatan.AddHours(2).ToString("HH:mm", CultureInfo.InvariantCulture),
            WaktuTamat: tempatan.AddHours(3).ToString("HH:mm", CultureInfo.InvariantCulture)))).StatusCode);
        // Dangerous goods only.
        Assert.Equal(HttpStatusCode.Created, (await Admin().PostAsJsonAsync("/api/pentadbiran/zon", new ZonMasuk(Unik("Terowong "), JenisZon.Larangan, null, null,
            Kotak(4.2, 101.0), true, MuatanBerbahayaSahaja: true))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Admin().PostAsJsonAsync("/api/pentadbiran/zon", new ZonMasuk("Zon salah", JenisZon.Larangan, null, null,
            Kotak(4.3, 101.0), true, WaktuMula: "25:00", WaktuTamat: "07:00"))).StatusCode);

        var p = await Operator(syarikat).PostAsJsonAsync("/api/barangan/penghantaran",
            new PenghantaranMasuk(tangki, "BERBAHAYA", 2000, "Depoh minyak", null, null, "Stesen", 5.0, 102.0, NoUn: "UN1203"));
        var pid = (await p.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt64();
        Assert.Equal(HttpStatusCode.NoContent, (await Operator(syarikat).PostAsync($"/api/barangan/penghantaran/{pid}/mula", null)).StatusCode);

        var t0 = kini.AddMinutes(-2);
        KedudukanMasuk F(string no, DateTimeOffset m, double lat) => new(m, no, syarikat, lat, 101.0, 30, 0);
        await HantarAsync([
            F(berat, t0, 3.98), F(ringan, t0, 3.98), F(tangki, t0, 4.18), F(berat, t0.AddSeconds(5), 4.08),
            F(berat, t0.AddSeconds(30), 4.0), F(ringan, t0.AddSeconds(30), 4.0), F(tangki, t0.AddSeconds(30), 4.2),
            F(berat, t0.AddSeconds(60), 4.1),
        ]);

        var amaran = (await AmaranAsync(syarikat)).Where(a => a.Jenis == JenisAmaran.MasukZonLarangan).ToList();
        Assert.Single(amaran, a => a.NoPendaftaran == berat);
        Assert.DoesNotContain(amaran, a => a.NoPendaftaran == ringan);
        Assert.Single(amaran, a => a.NoPendaftaran == tangki && a.Mesej.Contains("Terowong", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Fungsi_zon_berkuat_kuasa_merentas_tengah_malam()
    {
        await using var conn = new NpgsqlConnection(factory.ConnectionString);
        async Task<bool> Q(string masa, string? mula, string? tamat, short[]? hari = null) => await conn.ExecuteScalarAsync<bool>(
            "SELECT telematik.zon_berkuat_kuasa(@mula::time, @tamat::time, @hari, NULL, NULL, @m::timestamptz)",
            new { mula, tamat, hari, m = masa });
        Assert.True(await Q("2026-12-21T15:30:00Z", "23:00", "06:00"));   // 23:30 Monday in Malaysia
        Assert.True(await Q("2026-12-21T21:00:00Z", "23:00", "06:00"));   // 05:00 Tuesday
        Assert.False(await Q("2026-12-21T23:00:00Z", "23:00", "06:00"));  // 07:00
        Assert.True(await Q("2026-12-21T00:00:00Z", "07:00", "09:00", [1])); // 08:00 Monday
        Assert.False(await Q("2026-12-21T00:00:00Z", "07:00", "09:00", [6, 7]));
    }
}
