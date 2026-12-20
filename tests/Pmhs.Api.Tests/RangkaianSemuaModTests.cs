using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Pmhs.Api.Auth;
using Pmhs.Api.Perancang;
using Pmhs.Api.Perancang.Gtfs;

namespace Pmhs.Api.Tests;

/// <summary>Journey search across PMHS buses, imported rail timetables and taxi / e-hailing legs (no database).</summary>
public sealed class PerancangSemuaModTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 19, 8, 0, 0, TimeSpan.FromHours(8));

    // Bus stops (positive ids) along latitude 3.10; rail stations (negative ids) along latitude 3.12, 0.02 degrees (~2.2 km) apart.
    private static readonly HentianJp[] Hentian =
    [
        new(1, "A", "Hentian A", 3.100, 101.700),
        new(2, "B", "Hentian B", 3.100, 101.710),
        new(3, "C", "Hentian C (dekat stesen)", 3.1185, 101.720),
        new(-11, "REL:S1", "Stesen Satu", 3.120, 101.720),
        new(-12, "REL:S2", "Stesen Dua", 3.120, 101.740),
        new(-13, "REL:S3", "Stesen Tiga", 3.120, 101.760),
        new(-14, "REL:S4", "Stesen Empat", 3.120, 101.780),
    ];

    private static TripJp Bas(long id, params (int Hentian, int Minit)[] h) =>
        new(id, (int)id, "T" + id, "Bas perantara", "BAS_HENTI", "SYK", "BAS" + id, "DIJADUALKAN", 0,
            h.Select((x, i) => new WaktuHentian(x.Hentian, i + 1, T0.AddMinutes(x.Minit), T0.AddMinutes(x.Minit))).ToList());

    private static TripJp Rel(long id, params (int Hentian, int Minit)[] h) =>
        new(-id, -7, "KJ", "LRT Laluan Kelana Jaya", "LRT", "Rapid Rail", null, "DIJADUALKAN", 0,
            h.Select((x, i) => new WaktuHentian(x.Hentian, i + 1, T0.AddMinutes(x.Minit), T0.AddMinutes(x.Minit))).ToList(),
            Sumber: "GTFS", Warna: "#E0115F", PapanTanda: "Gombak");

    private static readonly TetapanJp Tetapan = new(JalanMaksM: 800, RadiusTukarM: 300, LajuJalanMMinit: 75, FaktorJalan: 1.3m, MinitTukar: 3,
        MaksTukar: 2, Bilangan: 3, JamTetingkap: 3);

    private static AksesKereta Ehailing() => new(JenisKaki.Ehailing, 15_000, 1.4m, 30, 5, 3, new HashSet<int> { -11, -12, -13, -14 },
        (m, minit) => DataJp.TambangEhailing(m, minit, 200, 80, 25, 600), MaksPeratus: 60);

    [Fact]
    public void Bas_kemudian_rel_dengan_jalan_kaki_pertukaran()
    {
        var trip = new[]
        {
            Bas(1, (1, 5), (2, 10), (3, 16)),
            Rel(100, (-11, 22), (-12, 25), (-13, 28), (-14, 31)),
            Rel(101, (-11, 32), (-12, 35), (-13, 38), (-14, 41)),
        };
        var c = PerancangPerjalanan.Cari(new TitikJp(3.1003, 101.7002, "Rumah"), new TitikJp(3.1203, 101.7802, "Pejabat"), T0, Hentian, trip, Tetapan);
        var j = c[0];
        Assert.Equal([JenisKaki.Jalan, JenisKaki.Bas, JenisKaki.Jalan, JenisKaki.Transit, JenisKaki.Jalan], j.Kaki.Select(k => k.Jenis));
        var rel = j.Kaki[3];
        Assert.Equal("LRT", rel.Mod);
        Assert.Equal("GTFS", rel.Sumber);
        Assert.Equal("Rapid Rail", rel.Pengendali);
        Assert.Equal("#E0115F", rel.Warna);
        Assert.Equal("Gombak", rel.PapanTanda);
        Assert.Equal(T0.AddMinutes(22), rel.Mula);
        Assert.Equal(1, j.Pertukaran);
        Assert.Null(j.TambangKeretaSen);
    }

    [Fact]
    public void Ehailing_ke_stesen_apabila_terlalu_jauh_untuk_berjalan()
    {
        var trip = new[] { Rel(100, (-11, 30), (-12, 33), (-13, 36), (-14, 39)) };
        var asal = new TitikJp(3.1400, 101.7000, "Taman jauh");          // ~3 km from Stesen Satu, no bus
        var dest = new TitikJp(3.1203, 101.7802, "Pejabat");
        Assert.Empty(PerancangPerjalanan.Cari(asal, dest, T0, Hentian, trip, Tetapan));

        var c = PerancangPerjalanan.Cari(asal, dest, T0, Hentian, trip, Tetapan with { Kereta = Ehailing() });
        var j = Assert.Single(c);
        Assert.Equal(JenisKaki.Ehailing, j.Kaki[0].Jenis);
        Assert.Equal("Stesen Satu", j.Kaki[0].KeNama);
        Assert.Equal(5, j.Kaki[0].MinitMenunggu);
        Assert.True(j.Kaki[0].Tamat <= T0.AddMinutes(30));               // the car reaches the station before the train
        Assert.True(j.Kaki[0].TambangSen >= 600);
        Assert.Equal(j.Kaki[0].TambangSen, j.TambangKeretaSen);
        Assert.Equal(JenisKaki.Transit, j.Kaki[1].Jenis);
        Assert.Equal(0, j.Pertukaran);                                    // car legs are not transfers
    }

    [Fact]
    public void Ehailing_dari_stesen_terakhir_dan_cadangan_jalan_kaki_kekal()
    {
        var trip = new[] { Rel(100, (-11, 10), (-12, 13), (-13, 16), (-14, 19)), Rel(101, (-11, 20), (-12, 23), (-13, 26), (-14, 29)) };
        var asal = new TitikJp(3.1203, 101.7202, "Dekat Stesen Satu");
        var jauh = new TitikJp(3.1600, 101.7800, "Kawasan perumahan");    // ~4.5 km north of Stesen Empat
        var c = PerancangPerjalanan.Cari(asal, jauh, T0, Hentian, trip, Tetapan with { Kereta = Ehailing() });
        Assert.NotEmpty(c);
        Assert.All(c, x => Assert.Equal(JenisKaki.Ehailing, x.Kaki[^1].Jenis));
        Assert.StartsWith("Stesen", c[0].Kaki[^1].DariNama);                // whichever station gets there first by car

        // Destination within walking distance: a walking-only journey is kept even with e-hailing on.
        var dekat = new TitikJp(3.1203, 101.7802, "Pejabat");
        var d = PerancangPerjalanan.Cari(asal, dekat, T0, Hentian, trip, Tetapan with { Kereta = Ehailing() });
        Assert.Contains(d, x => x.Kaki.All(k => !k.Kereta));
    }

    [Fact]
    public void Tambang_ehailing_minimum_dan_dibundarkan()
    {
        Assert.Equal(600, DataJp.TambangEhailing(1000, 2, 200, 80, 25, 600));
        Assert.Equal(1080, DataJp.TambangEhailing(10_000, 3, 200, 80, 25, 600));   // 200 + 800 + 75 = 1075, up to 10 sen
    }
}

/// <summary>GTFS parsing on its own (no database).</summary>
public sealed class PengimportGtfsTests
{
    [Fact]
    public void Baca_csv_berpetik_interpolasi_dan_frekuensi()
    {
        var zip = ZipGtfs.Bina(new Dictionary<string, string>
        {
            ["agency.txt"] = "agency_id,agency_name,agency_url,agency_timezone\nRR,\"Rapid Rail, KL\",https://x,Asia/Kuala_Lumpur\n",
            ["stops.txt"] = "\uFEFFstop_id,stop_name,stop_lat,stop_lon,location_type,parent_station\n" +
                            "S1,\"Stesen \"\"Satu\"\"\",3.1,101.7,1,\nP1,Platform 1,3.1,101.7,0,S1\nP2,Dua,3.1,101.71,,\nP3,Tiga,3.1,101.72,,\nX,Tanpa koordinat,,,,\n",
            ["routes.txt"] = "route_id,route_short_name,route_long_name,route_type,route_color\nKJ,KJ,Laluan Kelana Jaya,1,e0115f\nKOSONG,K,Tiada trip,3,\n",
            ["trips.txt"] = "route_id,service_id,trip_id,trip_headsign\nKJ,HARIAN,T1,Gombak\n",
            ["stop_times.txt"] = "trip_id,arrival_time,departure_time,stop_id,stop_sequence\r\nT1,07:00:00,07:00:00,P1,1\r\nT1,,,P2,2\r\nT1,25:10:00,25:10:30,P3,3\r\n",
            ["calendar.txt"] = "service_id,monday,tuesday,wednesday,thursday,friday,saturday,sunday,start_date,end_date\nHARIAN,1,1,1,1,1,0,0,20260101,20261231\n",
            ["calendar_dates.txt"] = "service_id,date,exception_type\nHARIAN,20261220,1\n",
            ["frequencies.txt"] = "trip_id,start_time,end_time,headway_secs\nT1,06:00:00,09:00:00,600\n",
        });
        var d = PengimportGtfs.Baca(zip);
        Assert.Equal("Stesen \"Satu\"", d.Hentian.Single(h => h.StopId == "S1").Nama);
        Assert.Equal("S1", d.Hentian.Single(h => h.StopId == "P1").Induk);
        Assert.DoesNotContain(d.Hentian, h => h.StopId == "X");
        Assert.Equal("Rapid Rail, KL", d.Laluan.Single().Agensi);
        Assert.Equal("E0115F", d.Laluan.Single().Warna);                  // route without trips dropped
        var w = d.Waktu.OrderBy(x => x.Urutan).ToList();
        Assert.Equal(25200, w[0].Bertolak);
        Assert.Equal((25200 + 90600) / 2, w[1].Tiba);                     // interpolated halfway
        Assert.Equal(90600, w[2].Tiba);                                   // past midnight is allowed
        Assert.Equal(0b0011111, d.Kalendar.Single().Hari);                 // Monday to Friday
        Assert.Single(d.KalendarTarikh);
        Assert.Equal(600, d.Frekuensi.Single().Sela);
        Assert.Equal((new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 31)), d.Tempoh());
    }

    [Fact]
    public void Fail_wajib_tiada_atau_masa_rosak_ditolak()
    {
        var e = Assert.Throws<RalatGtfs>(() => PengimportGtfs.Baca(ZipGtfs.Bina(new Dictionary<string, string> { ["stops.txt"] = "stop_id\n" })));
        Assert.Contains("routes.txt", e.Message);
        Assert.Throws<RalatGtfs>(() => PengimportGtfs.Masa("7:61:00"));
        Assert.Equal(90000, PengimportGtfs.Masa("25:00:00"));
    }
}

internal static class ZipGtfs
{
    public static byte[] Bina(IDictionary<string, string> fail)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (nama, isi) in fail)
            {
                using var w = new StreamWriter(zip.CreateEntry(nama).Open(), new UTF8Encoding(false));
                w.Write(isi);
            }
        }
        return ms.ToArray();
    }

    /// <summary>A small LRT line: station ALFA (platform PA), BETA, GAMA; a train every 5 minutes all day, every day.</summary>
    public static byte[] LrtUjian(double lat, double lon) => Bina(new Dictionary<string, string>
    {
        ["agency.txt"] = "agency_id,agency_name,agency_url,agency_timezone\nRU,Rel Ujian,https://contoh.my,Asia/Kuala_Lumpur\n",
        ["stops.txt"] = "stop_id,stop_name,stop_lat,stop_lon,location_type,parent_station,wheelchair_boarding\n"
            + $"ALFA,Stesen Ujian Alfa,{F(lat)},{F(lon)},1,,1\n"
            + $"PA,Alfa platform 1,{F(lat)},{F(lon + 0.0002)},0,ALFA,1\n"
            + $"BETA,Stesen Ujian Beta,{F(lat)},{F(lon + 0.02)},0,,0\n"
            + $"GAMA,Stesen Ujian Gama,{F(lat)},{F(lon + 0.04)},0,,0\n",
        ["routes.txt"] = "route_id,route_short_name,route_long_name,route_type,route_color\nKJ,KJ,LRT Laluan Kelana Jaya (ujian),1,E0115F\n",
        ["trips.txt"] = "route_id,service_id,trip_id,trip_headsign\nKJ,SEMUA,T1,Gama\n",
        ["stop_times.txt"] = "trip_id,arrival_time,departure_time,stop_id,stop_sequence\nT1,00:00:00,00:00:00,PA,1\nT1,00:04:00,00:04:30,BETA,2\nT1,00:08:00,00:08:00,GAMA,3\n",
        ["calendar.txt"] = "service_id,monday,tuesday,wednesday,thursday,friday,saturday,sunday,start_date,end_date\n"
            + $"SEMUA,1,1,1,1,1,1,1,{DateTime.UtcNow.AddDays(-3):yyyyMMdd},{DateTime.UtcNow.AddDays(30):yyyyMMdd}\n",
        ["frequencies.txt"] = "trip_id,start_time,end_time,headway_secs\nT1,00:00:00,47:59:00,300\n",
    });

    private static string F(double v) => v.ToString(CultureInfo.InvariantCulture);
}

/// <summary>Rangkaian &amp; mod (GTFS feeds) and the planner over imported rail, end to end.</summary>
public sealed class RangkaianSemuaModTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private HttpClient Pegawai() => factory.ClientAs("bppp", [Peranan.PegawaiBppp]);
    private HttpClient Admin() => factory.ClientAs("pentadbir", [Peranan.PentadbirSistem]);
    private HttpClient Awam() => factory.CreateClient();

    private static async Task Ok(HttpResponseMessage res, HttpStatusCode jangka = HttpStatusCode.OK) =>
        Assert.True(res.StatusCode == jangka, $"{(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()}");

    private static string Q(double v) => v.ToString(CultureInfo.InvariantCulture);

    private static string Masa() => Uri.EscapeDataString(DateTimeOffset.UtcNow.ToString("O"));

    private async Task<HttpResponseMessage> ImportAsync(int id, byte[] zip)
    {
        var kandungan = new ByteArrayContent(zip);
        kandungan.Headers.ContentType = new MediaTypeHeaderValue("application/zip");
        using var borang = new MultipartFormDataContent { { kandungan, "fail", "gtfs.zip" } };
        return await Pegawai().PostAsync($"/api/jp/urus/rangkaian/suapan/{id}/import", borang);
    }

    [Fact]
    public async Task Suapan_gtfs_diimport_dan_rel_digunakan_perancang()
    {
        const double lat = 5.55, lon = 100.30;
        var kod = "UJI_" + Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();
        var res = await Pegawai().PostAsJsonAsync("/api/jp/urus/rangkaian/suapan", new SuapanMasuk(kod, "Rel ujian", "Rel Ujian Bhd",
            Atribusi: "Data: Rel Ujian (lesen terbuka)"));
        await Ok(res, HttpStatusCode.Created);
        var id = (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();

        // Validation and access.
        Assert.Equal(HttpStatusCode.BadRequest, (await Pegawai().PostAsJsonAsync("/api/jp/urus/rangkaian/suapan",
            new SuapanMasuk("X_" + kod, "Salah", Url: "http://tidak-selamat.my/gtfs.zip"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await factory.ClientAs("op", [Peranan.PengendaliSyarikat], "S1")
            .GetAsync("/api/jp/urus/rangkaian/suapan")).StatusCode);
        var rosak = await ImportAsync(id, ZipGtfs.Bina(new Dictionary<string, string> { ["stops.txt"] = "stop_id\n" }));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, rosak.StatusCode);

        var import = await ImportAsync(id, ZipGtfs.LrtUjian(lat, lon));
        await Ok(import);
        var hasilImport = await import.Content.ReadFromJsonAsync<HasilImport>(Json);
        Assert.Equal((4, 1, 1), (hasilImport!.Hentian, hasilImport.Laluan, hasilImport.Perjalanan));
        var suapan = (await Pegawai().GetFromJsonAsync<List<SuapanGtfs>>("/api/jp/urus/rangkaian/suapan", Json))!.Single(s => s.Id == id);
        Assert.Equal("BERJAYA", suapan.StatusImport);
        Assert.Equal(0, suapan.LaluanTanpaMod);
        var laluan = await Pegawai().GetFromJsonAsync<List<LaluanGtfsSenarai>>($"/api/jp/urus/rangkaian/suapan/{id}/laluan", Json);
        Assert.Equal("LRT", Assert.Single(laluan!).Mod);                      // name rule beats route_type 1 (MRT)

        // Stations are searchable and have a departure board.
        var cari = await Awam().GetFromJsonAsync<List<LokasiCarian>>("/api/jp/v1/cari?q=Ujian%20Alfa", Json);
        var stesen = Assert.Single(cari!, c => c.Jenis == "STESEN");
        Assert.Equal($"{kod}:ALFA", stesen.Kod);
        var papan = await Awam().GetFromJsonAsync<PapanKetibaan>($"/api/jp/v1/hentian/{kod}:ALFA/ketibaan", Json);
        Assert.True(papan!.MesraOku);
        Assert.NotEmpty(papan.Ketibaan);
        Assert.All(papan.Ketibaan, k => Assert.Equal("LRT", k.Mod));
        Assert.Equal("Gama", papan.Ketibaan[0].Destinasi);
        var dekat = await Awam().GetFromJsonAsync<List<HentianBerdekatan>>($"/api/jp/v1/hentian/berdekatan?lat={Q(lat)}&lon={Q(lon + 0.02)}", Json);
        Assert.Contains(dekat!, h => h.Kod == $"{kod}:BETA" && h.Jenis == "STESEN");
        var mod = await Awam().GetFromJsonAsync<List<ModPaparan>>("/api/jp/v1/mod", Json);
        Assert.Contains(mod!, m => m.Kod == "LRT" && m.Kumpulan == "REL");

        // The planner rides the train.
        var url = $"/api/jp/v1/perancang?dariLat={Q(lat + 0.0003)}&dariLon={Q(lon)}&dariNama=Rumah&keLat={Q(lat + 0.0003)}&keLon={Q(lon + 0.04)}"
                  + $"&keNama=Pejabat&masa={Masa()}";
        var hasil = await Awam().GetFromJsonAsync<HasilPerancang>(url, Json);
        var rel = hasil!.Cadangan.SelectMany(c => c.Kaki).First(k => k.Jenis == JenisKaki.Transit);
        Assert.Equal("LRT", rel.Mod);
        Assert.Equal("#E0115F", rel.Warna);
        Assert.Equal("Stesen Ujian Alfa", rel.DariNama);                    // platform shown by its station name
        Assert.Equal(TimeSpan.FromMinutes(8), rel.Tamat - rel.Mula);
        Assert.Contains("Data: Rel Ujian (lesen terbuka)", hasil.Atribusi!);
        Assert.Contains(hasil.Teksi, t => t.Kategori == JenisKaki.Ehailing);
        Assert.DoesNotContain((await Awam().GetFromJsonAsync<HasilPerancang>(url + "&mod=BAS_HENTI", Json))!.Cadangan,
            c => c.Kaki.Any(k => k.Jenis == JenisKaki.Transit));

        // E-hailing to the station from 3 km away, with a fare estimate and booking links.
        await Ok(await Pegawai().PostAsJsonAsync("/api/jp/urus/rangkaian/tempahan",
            new PautanTempahanMasuk("Contoh EH", "EHAILING", "https://eh.contoh.my/tempah?lat={dari_lat}&lon={dari_lon}")), HttpStatusCode.Created);
        Assert.Equal(HttpStatusCode.BadRequest, (await Pegawai().PostAsJsonAsync("/api/jp/urus/rangkaian/tempahan",
            new PautanTempahanMasuk("Jahat", "EHAILING", "javascript:alert(1)"))).StatusCode);
        var jauh = $"/api/jp/v1/perancang?dariLat={Q(lat + 0.027)}&dariLon={Q(lon)}&dariNama=Taman&keLat={Q(lat + 0.0003)}&keLon={Q(lon + 0.04)}"
                   + $"&keNama=Pejabat&masa={Masa()}";
        Assert.DoesNotContain((await Awam().GetFromJsonAsync<HasilPerancang>(jauh, Json))!.Cadangan, c => c.Kaki.Any(k => k.Jenis == JenisKaki.Transit));
        var eh = await Awam().GetFromJsonAsync<HasilPerancang>(jauh + "&sambungan=EHAILING", Json);
        var c1 = eh!.Cadangan.First(c => c.Kaki.Any(k => k.Jenis == JenisKaki.Transit));
        Assert.Equal(JenisKaki.Ehailing, c1.Kaki[0].Jenis);
        Assert.True(c1.TambangKeretaSen >= 600);
        Assert.Contains(eh.Tempahan!, t => t.Nama == "Contoh EH");
        var teksi = await Awam().GetFromJsonAsync<HasilPerancang>(jauh + "&sambungan=TEKSI", Json);
        Assert.Equal(JenisKaki.Teksi, teksi!.Cadangan.First(c => c.Kaki.Any(k => k.Jenis == JenisKaki.Transit)).Kaki[0].Jenis);
        Assert.Equal(HttpStatusCode.BadRequest, (await Awam().GetAsync(jauh + "&sambungan=KAPAL")).StatusCode);
        var sambungan = await Awam().GetFromJsonAsync<List<PilihanSambungan>>("/api/jp/v1/sambungan", Json);
        Assert.Equal(["JALAN", "TEKSI", "EHAILING"], sambungan!.Select(s => s.Kod));

        // Switching car legs off is a setting.
        await Ok(await Admin().PutAsJsonAsync("/api/pentadbiran/parameter/jp.akses_kereta", new { nilai = 0 }));
        Assert.Single((await Awam().GetFromJsonAsync<List<PilihanSambungan>>("/api/jp/v1/sambungan", Json))!);
        Assert.DoesNotContain((await Awam().GetFromJsonAsync<HasilPerancang>(jauh + "&sambungan=EHAILING", Json))!.Cadangan,
            c => c.Kaki.Any(k => k.Kereta));
        await Ok(await Admin().PutAsJsonAsync("/api/pentadbiran/parameter/jp.akses_kereta", new { nilai = 1 }));

        // A feed-specific rule re-maps the route at once.
        var r = await Pegawai().PostAsJsonAsync("/api/jp/urus/rangkaian/peraturan", new PeraturanMasuk(id, null, "Kelana", "MRT", 1));
        await Ok(r, HttpStatusCode.Created);
        var idPeraturan = (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        Assert.Equal("MRT", (await Awam().GetFromJsonAsync<HasilPerancang>(url, Json))!.Cadangan.SelectMany(c => c.Kaki)
            .First(k => k.Jenis == JenisKaki.Transit).Mod);
        Assert.Equal(HttpStatusCode.BadRequest, (await Pegawai().PostAsJsonAsync("/api/jp/urus/rangkaian/peraturan",
            new PeraturanMasuk(id, null, "(", "MRT"))).StatusCode);
        await Ok(await Pegawai().DeleteAsync($"/api/jp/urus/rangkaian/peraturan/{idPeraturan}"), HttpStatusCode.NoContent);
        Assert.Equal("LRT", (await Awam().GetFromJsonAsync<HasilPerancang>(url, Json))!.Cadangan.SelectMany(c => c.Kaki)
            .First(k => k.Jenis == JenisKaki.Transit).Mod);

        // Colours are editable.
        await Ok(await Pegawai().PutAsJsonAsync("/api/jp/urus/rangkaian/paparan/LRT", new PaparanModMasuk("REL", "#123456", "LRT")), HttpStatusCode.NoContent);
        Assert.Contains((await Awam().GetFromJsonAsync<List<ModPaparan>>("/api/jp/v1/mod", Json))!, m => m.Kod == "LRT" && m.Warna == "#123456");

        // Switching the feed off removes its trains.
        await Ok(await Pegawai().PutAsJsonAsync($"/api/jp/urus/rangkaian/suapan/{id}", new SuapanMasuk(kod, "Rel ujian", Aktif: false)),
            HttpStatusCode.NoContent);
        Assert.DoesNotContain((await Awam().GetFromJsonAsync<HasilPerancang>(url, Json))!.Cadangan, c => c.Kaki.Any(k => k.Jenis == JenisKaki.Transit));
        await Ok(await Pegawai().DeleteAsync($"/api/jp/urus/rangkaian/suapan/{id}"), HttpStatusCode.NoContent);
    }
}
