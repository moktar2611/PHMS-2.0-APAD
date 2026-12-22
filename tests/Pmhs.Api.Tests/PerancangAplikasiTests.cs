using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Pmhs.Api.AplikasiPemandu;
using Pmhs.Api.Auth;
using Pmhs.Api.Bas;
using Pmhs.Api.Pemandu;
using Pmhs.Api.Pentadbiran;
using Pmhs.Api.Perancang;

namespace Pmhs.Api.Tests;

/// <summary>The journey search engine on its own (no database).</summary>
public sealed class PerancangPerjalananTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 19, 8, 0, 0, TimeSpan.FromHours(8));

    // Stops along a line of latitude 3.1, roughly 1.1 km apart (0.01 degree of longitude).
    private static readonly HentianJp[] Hentian =
    [
        new(1, "A", "Hentian A", 3.10, 101.70),
        new(2, "B", "Hentian B", 3.10, 101.71),
        new(3, "C", "Hentian C", 3.10, 101.72),
        new(4, "D", "Hentian D", 3.10, 101.73),
        new(5, "E", "Hentian E", 3.10, 101.74),
        new(6, "C2", "Hentian C (seberang jalan)", 3.1015, 101.72),
    ];

    private static TripJp Trip(long id, string laluan, params (int Hentian, int Minit)[] h) =>
        new(id, (int)id, laluan, $"Laluan {laluan}", "BAS_HENTI", "SYK", $"BAS{id}", "DIJADUALKAN", 0,
            h.Select((x, i) => new WaktuHentian(x.Hentian, i + 1, T0.AddMinutes(x.Minit), T0.AddMinutes(x.Minit))).ToList());

    private static readonly TetapanJp Tetapan = new(JalanMaksM: 500, RadiusTukarM: 300, LajuJalanMMinit: 75, FaktorJalan: 1.3m, MinitTukar: 3,
        MaksTukar: 2, Bilangan: 3, JamTetingkap: 3);

    private static TitikJp Di(double lon, string nama) => new(3.1003, lon, nama);

    [Fact]
    public void Bas_terus_dengan_jalan_kaki_di_kedua_hujung()
    {
        var trip = new[] { Trip(1, "100", (1, 10), (2, 14), (3, 18), (4, 22)) };
        var c = PerancangPerjalanan.Cari(Di(101.7002, "Rumah"), Di(101.7302, "Pejabat"), T0, Hentian, trip, Tetapan);
        var x = Assert.Single(c);
        Assert.Equal(["JALAN", "BAS", "JALAN"], x.Kaki.Select(k => k.Jenis));
        Assert.Equal(0, x.Pertukaran);
        Assert.Equal("Hentian A", x.Kaki[1].DariNama);
        Assert.Equal("Hentian D", x.Kaki[1].KeNama);
        Assert.Equal(4, x.Kaki[1].Hentian!.Count);
        Assert.Equal(T0.AddMinutes(22), x.Kaki[1].Tamat);
        Assert.True(x.Kaki[0].Tamat <= x.Kaki[1].Mula);                // walk ends before the bus leaves
    }

    [Fact]
    public void Tukar_bas_dengan_jalan_ke_hentian_seberang()
    {
        var trip = new[]
        {
            Trip(1, "100", (1, 10), (2, 14), (3, 18)),
            Trip(2, "200", (6, 25), (4, 30), (5, 35)),               // leaves from C2, 170 m from C
            Trip(3, "200", (6, 19), (4, 24), (5, 29)),               // too soon after arriving at C (3 min transfer + walk)
        };
        var c = PerancangPerjalanan.Cari(Di(101.7002, "Rumah"), Di(101.7402, "Hospital"), T0, Hentian, trip, Tetapan);
        var x = c[0];
        Assert.Equal(1, x.Pertukaran);
        Assert.Equal(["JALAN", "BAS", "JALAN", "BAS", "JALAN"], x.Kaki.Select(k => k.Jenis));
        Assert.Equal(2, x.Kaki[3].PerjalananId);
        Assert.Equal(T0.AddMinutes(35), x.Kaki[3].Tamat);
    }

    [Fact]
    public void Tiada_pertukaran_jika_maks_sifar_dan_jalan_kaki_terus_jika_dekat()
    {
        var trip = new[] { Trip(1, "100", (1, 10), (3, 18)), Trip(2, "200", (3, 25), (5, 35)) };
        Assert.Empty(PerancangPerjalanan.Cari(Di(101.7002, "Rumah"), Di(101.7402, "Hospital"), T0, Hentian, trip, Tetapan with { MaksTukar = 0 }));

        var dekat = PerancangPerjalanan.Cari(Di(101.7002, "Rumah"), Di(101.7030, "Kedai"), T0, Hentian, trip, Tetapan);
        var j = Assert.Single(dekat);
        Assert.Equal("JALAN", Assert.Single(j.Kaki).Jenis);
    }

    [Fact]
    public void Hentian_yang_sudah_dilalui_bas_tidak_boleh_dinaiki()
    {
        var lalu = new TripJp(1, 1, "100", "L100", "BAS_HENTI", "SYK", "BAS1", "BERJALAN", 120,
        [
            new(1, 1, T0.AddMinutes(-5), T0.AddMinutes(-3), Dilawati: true),
            new(2, 2, T0.AddMinutes(-1), T0.AddMinutes(1)),
            new(4, 3, T0.AddMinutes(7), T0.AddMinutes(9)),
        ]);
        Assert.Empty(PerancangPerjalanan.Cari(Di(101.7002, "Rumah"), Di(101.7302, "Pejabat"), T0, Hentian, [lalu], Tetapan));
    }

    [Fact]
    public void Beberapa_cadangan_berturutan_dan_tiba_sebelum()
    {
        var trip = Enumerable.Range(0, 5).Select(i => Trip(10 + i, "100", (1, 10 + i * 15), (4, 22 + i * 15))).ToArray();
        var c = PerancangPerjalanan.Cari(Di(101.7002, "Rumah"), Di(101.7302, "Pejabat"), T0, Hentian, trip, Tetapan);
        Assert.Equal([10L, 11L, 12L], c.Select(x => x.Kaki[1].PerjalananId!.Value));

        // Arrive at the office by 09:00: the latest bus that makes it is the 08:55 arrival (trip 12 leaves 08:40, arrives 08:52).
        var tiba = PerancangPerjalanan.Cari(Di(101.7002, "Rumah"), Di(101.7302, "Pejabat"), T0, Hentian, trip, Tetapan,
            tibaSebelum: T0.AddMinutes(60));
        Assert.All(tiba, x => Assert.True(x.Tiba <= T0.AddMinutes(60)));
        Assert.Equal(12L, tiba[0].Kaki[1].PerjalananId);
    }

    [Fact]
    public void Keutamaan_kurang_jalan_dan_kurang_pertukaran()
    {
        var trip = new[]
        {
            Trip(1, "100", (1, 10), (3, 18)), Trip(2, "200", (3, 22), (5, 30)),   // fast with a transfer
            Trip(3, "300", (1, 12), (5, 40)),                                     // slower, direct
        };
        var asal = Di(101.7002, "Rumah");
        var dest = Di(101.7402, "Hospital");
        Assert.Equal(1, PerancangPerjalanan.Cari(asal, dest, T0, Hentian, trip, Tetapan)[0].Pertukaran);
        Assert.Equal(0, PerancangPerjalanan.Cari(asal, dest, T0, Hentian, trip, Tetapan, Keutamaan.KurangPertukaran)[0].Pertukaran);
    }

    [Fact]
    public void Eta_membawa_kelewatan_terakhir_ke_hentian_seterusnya()
    {
        var r = new[] { T0, T0.AddMinutes(5), T0.AddMinutes(10), T0.AddMinutes(15) };
        var (masa, lewat) = AnggaranEta.Kira(r, [T0.AddMinutes(1), T0.AddMinutes(8), null, null]);
        Assert.Equal(180, lewat);
        Assert.Equal(T0.AddMinutes(13), masa[2]);
        Assert.Equal(T0.AddMinutes(18), masa[3]);

        var (awal, l2) = AnggaranEta.Kira(r, [T0.AddMinutes(-2), null, null, null]);   // early bus waits for the timetable
        Assert.Equal(0, l2);
        Assert.Equal(T0.AddMinutes(5), awal[1]);
    }
}

/// <summary>Journey Planner API and the driver app end to end.</summary>
public sealed class PerancangAplikasiTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private HttpClient Admin() => factory.ClientAs("pentadbir", [Peranan.PentadbirSistem]);
    private HttpClient Pegawai() => factory.ClientAs("bppp", [Peranan.PegawaiBppp]);
    private HttpClient Operator(string syarikat) => factory.ClientAs("op-" + syarikat, [Peranan.PengendaliSyarikat], syarikat);
    private HttpClient Pemandu(string noKp) => factory.ClientAs(noKp, [Peranan.Pemandu]);
    private HttpClient Awam() => factory.CreateClient();

    private static DateTimeOffset Kini() => DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());

    private static string Unik(string awalan) => $"{awalan}{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}";

    private static string Kp(char akhir) => $"8{Random.Shared.NextInt64(10_000_000_000, 99_999_999_999)}"[..11] + akhir;

    private static async Task Ok(HttpResponseMessage res, HttpStatusCode jangka = HttpStatusCode.OK) =>
        Assert.True(res.StatusCode == jangka, $"{(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()}");

    private static string Hhmm(DateTimeOffset t) => PenilaiOperasi.Tempatan(t).ToString("HH:mm", CultureInfo.InvariantCulture);

    private async Task<string> SyarikatAsync()
    {
        var id = Unik("J-");
        await Ok(await Admin().PostAsJsonAsync("/api/pentadbiran/syarikat", new SyarikatMasuk(id, "Syarikat Bas Perancang", null)), HttpStatusCode.Created);
        return id;
    }

    private async Task<string> KenderaanAsync(string syarikat, string mod = "BAS_HENTI", string kategori = "BB")
    {
        var no = Unik("JP");
        await Ok(await Admin().PostAsJsonAsync("/api/pentadbiran/kenderaan",
            new KenderaanMasuk(no, syarikat, mod, null, KategoriPermit: kategori, KapasitiPenumpang: 40)), HttpStatusCode.Created);
        return RujukanEndpoints.NormalkanNoPendaftaran(no);
    }

    private async Task<string> HentianAsync(double lat, double lon, string jenis = "HENTIAN", bool oku = false)
    {
        var kod = Unik("JH");
        await Ok(await Pegawai().PostAsJsonAsync("/api/bas/hentian", new HentianMasuk(kod, $"Hentian {kod}", jenis, lat, lon, 60, true, oku)));
        return kod;
    }

    /// <summary>A route over the given stops, 8 minutes apart, with one trip leaving at <paramref name="bertolak"/>; trips generated.</summary>
    private async Task<int> LaluanAsync(string syarikat, string[] hentian, DateTimeOffset bertolak, string kategori = "BB", string? bas = null)
    {
        var res = await Operator(syarikat).PostAsJsonAsync("/api/bas/laluan", new LaluanMasuk(syarikat, Unik("R"), "Laluan ujian perancang", kategori));
        await Ok(res, HttpStatusCode.Created);
        var id = (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        await Ok(await Operator(syarikat).PutAsJsonAsync($"/api/bas/laluan/{id}/hentian",
            hentian.Select((h, i) => new HentianLaluanMasuk(h, i * 8)).ToArray()), HttpStatusCode.NoContent);
        var tarikh = PenilaiOperasi.TarikhTempatan(bertolak);
        await Ok(await Operator(syarikat).PostAsJsonAsync($"/api/bas/laluan/{id}/jadual",
            new JadualMasuk(Unik("J"), Hhmm(bertolak), [1, 2, 3, 4, 5, 6, 7], tarikh.AddDays(-1), null, bas)), HttpStatusCode.Created);
        await Ok(await Operator(syarikat).PostAsync($"/api/bas/perjalanan/jana?tarikh={tarikh:yyyy-MM-dd}", null));
        return id;
    }

    private static DateTimeOffset MinitPenuh(DateTimeOffset t)
    {
        var d = PenilaiOperasi.Tempatan(t);
        return new DateTimeOffset(d.Year, d.Month, d.Day, d.Hour, d.Minute, 0, d.Offset);
    }

    /// <summary>A time ahead that is still today in Malaysia, so tests about "today" also pass just before midnight.</summary>
    private static DateTimeOffset NantiHariIni(int minit)
    {
        var kini = MinitPenuh(Kini());
        var akhirHari = new DateTimeOffset(kini.Year, kini.Month, kini.Day, 23, 59, 0, kini.Offset);
        var nanti = kini.AddMinutes(minit);
        return nanti < akhirHari ? nanti : akhirHari;
    }

    private static string Q(double v) => v.ToString(CultureInfo.InvariantCulture);

    [Fact]
    public async Task Perancang_awam_cari_lokasi_ketibaan_dan_notis()
    {
        var syarikat = await SyarikatAsync();
        // A route far from other tests' stops (latitude 4.2x), leaving in 20 minutes, so it is still ahead of "now".
        var h = new[] { await HentianAsync(4.20, 101.50, "TERMINAL", oku: true), await HentianAsync(4.20, 101.51), await HentianAsync(4.20, 101.52) };
        var bertolak = MinitPenuh(Kini().AddMinutes(20));
        var laluan = await LaluanAsync(syarikat, h, bertolak);

        // A factory bus route (BAS_KILANG) is not a public mode and never appears.
        await LaluanAsync(syarikat, h, MinitPenuh(Kini().AddMinutes(18)), kategori: "BJ");

        var cari = await Awam().GetFromJsonAsync<List<LokasiCarian>>($"/api/jp/v1/cari?q={h[0]}", Json);
        Assert.Equal(h[0], cari![0].Kod);
        Assert.Empty((await Awam().GetFromJsonAsync<List<LokasiCarian>>("/api/jp/v1/cari?q=x", Json))!);

        var url = $"/api/jp/v1/perancang?dariLat={Q(4.2003)}&dariLon={Q(101.5002)}&dariNama=Rumah&keLat={Q(4.2003)}&keLon={Q(101.5202)}&keNama=Kedai"
                  + $"&masa={Uri.EscapeDataString(Kini().ToString("O"))}";
        var hasil = await Awam().GetFromJsonAsync<HasilPerancang>(url, Json);
        var c = hasil!.Cadangan.First(x => x.Kaki.Any(k => k.Jenis == "BAS"));
        var bas = c.Kaki.Single(k => k.Jenis == "BAS");
        Assert.Equal(laluan, bas.LaluanId);
        Assert.Equal("BAS_HENTI", bas.Mod);
        Assert.Equal(bertolak, bas.Mula);
        Assert.Equal(bertolak.AddMinutes(16), bas.Tamat);
        Assert.Equal("Rumah", c.Kaki[0].DariNama);
        Assert.NotEmpty(hasil.Teksi);                                           // fare estimate from the taxi tariffs
        Assert.All(hasil.Teksi, t => Assert.True(t.TambangSen > 0));

        // Switching taxi estimates off is a setting.
        await Ok(await Admin().PutAsJsonAsync("/api/pentadbiran/parameter/jp.anggaran_teksi", new { nilai = 0 }));
        Assert.All((await Awam().GetFromJsonAsync<HasilPerancang>(url, Json))!.Teksi, t => Assert.Equal(JenisKaki.Ehailing, t.Kategori));
        await Ok(await Admin().PutAsJsonAsync("/api/pentadbiran/parameter/jp.anggaran_teksi", new { nilai = 1 }));

        // The mode filter can exclude the only route.
        var tanpa = await Awam().GetFromJsonAsync<HasilPerancang>(url + "&mod=BAS_EKSPRES", Json);
        Assert.DoesNotContain(tanpa!.Cadangan, x => x.Kaki.Any(k => k.Jenis == "BAS"));

        var papan = await Awam().GetFromJsonAsync<PapanKetibaan>($"/api/jp/v1/hentian/{h[0]}/ketibaan", Json);
        Assert.True(papan!.MesraOku);
        var k = Assert.Single(papan.Ketibaan);
        Assert.Equal(bertolak, k.Jadual);
        Assert.Equal("TEPAT", k.Status);
        Assert.Equal($"Hentian {h[2]}", k.Destinasi);
        Assert.Empty((await Awam().GetFromJsonAsync<PapanKetibaan>($"/api/jp/v1/hentian/{h[2]}/ketibaan", Json))!.Ketibaan); // last stop

        var garis = await Awam().GetFromJsonAsync<GarisMasaPerjalanan>($"/api/jp/v1/perjalanan/{k.PerjalananId}", Json);
        Assert.Equal(3, garis!.Hentian.Count);

        // Notices: route notice shows with that route's search; general notices everywhere; ended ones nowhere.
        var kodLaluan = bas.KodLaluan;
        await Ok(await Pegawai().PostAsJsonAsync("/api/jp/urus/notis", new NotisMasuk("PERUBAHAN_LALUAN", "Lencongan sementara",
            "Laluan dilencongkan kerana kerja jalan.", Kini().AddHours(-1), Kini().AddHours(5), kodLaluan)), HttpStatusCode.Created);
        await Ok(await Pegawai().PostAsJsonAsync("/api/jp/urus/notis", new NotisMasuk("MAKLUMAN", "Notis lama", "Sudah tamat.",
            Kini().AddDays(-3), Kini().AddDays(-2))), HttpStatusCode.Created);
        var notis = (await Awam().GetFromJsonAsync<HasilPerancang>(url, Json))!.Notis;
        Assert.Contains(notis, n => n.Tajuk == "Lencongan sementara" && n.KodLaluan == kodLaluan);
        Assert.DoesNotContain(notis, n => n.Tajuk == "Notis lama");
        Assert.Equal(HttpStatusCode.BadRequest,
            (await Pegawai().PostAsJsonAsync("/api/jp/urus/notis", new NotisMasuk("TIADA", "Jenis salah", "x x x", Kini()))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await Operator(syarikat).PostAsJsonAsync("/api/jp/urus/notis", new NotisMasuk("MAKLUMAN", "Bukan APAD", "x x x", Kini()))).StatusCode);

        var tiada = await Awam().GetAsync("/api/jp/v1/perancang?dariLat=4.2");
        Assert.Equal(HttpStatusCode.BadRequest, tiada.StatusCode);
    }

    [Fact]
    public async Task Poi_diurus_apad_dan_muncul_dalam_carian()
    {
        var nama = Unik("Hospital Ujian ");
        var res = await Pegawai().PostAsJsonAsync("/api/jp/urus/poi", new PoiMasuk(nama, "HOSPITAL", 4.30, 101.60, "Jalan Ujian"));
        await Ok(res, HttpStatusCode.Created);
        var id = (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        var cari = await Awam().GetFromJsonAsync<List<LokasiCarian>>($"/api/jp/v1/cari?q={Uri.EscapeDataString(nama)}", Json);
        var x = Assert.Single(cari!);
        Assert.Equal("POI", x.Jenis);
        Assert.Equal("Hospital / klinik", x.Kategori);

        Assert.Equal(HttpStatusCode.BadRequest, (await Pegawai().PostAsJsonAsync("/api/jp/urus/poi", new PoiMasuk("X Y", "BUKAN_KOD", 4.3, 101.6))).StatusCode);
        await Ok(await Pegawai().PutAsJsonAsync($"/api/jp/urus/poi/{id}", new PoiMasuk(nama, "HOSPITAL", 4.30, 101.60, null, Aktif: false)),
            HttpStatusCode.NoContent);
        Assert.Empty((await Awam().GetFromJsonAsync<List<LokasiCarian>>($"/api/jp/v1/cari?q={Uri.EscapeDataString(nama)}", Json))!);
    }

    // ------------------------------------------------------------------ driver app

    private async Task<(Guid Id, string NoKp, string Syarikat, string Bas)> PemanduBertugasAsync()
    {
        var syarikat = await SyarikatAsync();
        var bas = await KenderaanAsync(syarikat);
        var kp = Kp('3');   // agency stubs: PSV valid
        var res = await Admin().PostAsJsonAsync("/api/pemandu", new PemanduMasuk(kp, "Ahmad Ujian", null, syarikat));
        await Ok(res, HttpStatusCode.Created);
        var id = (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        await Ok(await Operator(syarikat).PostAsJsonAsync("/api/penugasan", new PenugasanMasuk(id, bas)), HttpStatusCode.Created);
        return (id, kp, syarikat, bas);
    }

    private static string Png() => Convert.ToBase64String(
        Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg=="));

    private async Task<List<ItemSemakan>> ItemAsync(string kp, string jenis, string? gagal = null)
    {
        var item = await Pemandu(kp).GetFromJsonAsync<JsonElement>("/api/aplikasi-pemandu/v1/semakan/item");
        return item.GetProperty(jenis == "KENDERAAN" ? "kenderaan" : "pemandu").EnumerateArray()
            .Select(e => e.GetProperty("kod").GetString()!).Select(k => new ItemSemakan(k, k != gagal, k == gagal ? "Lampu brek kiri tidak menyala" : null))
            .ToList();
    }

    [Fact]
    public async Task Aplikasi_pemandu_semakan_tandatangan_sos_mesej_dan_mata()
    {
        var (id, kp, syarikat, bas) = await PemanduBertugasAsync();
        var app = Pemandu(kp);

        var saya = await app.GetFromJsonAsync<ProfilApl>("/api/aplikasi-pemandu/v1/saya", Json);
        Assert.Equal("Ahmad Ujian", saya!.Nama);
        Assert.Equal(bas, saya.NoPendaftaran);
        Assert.False(saya.SemakanKenderaanLulus);

        // An account whose username is not a registered driver gets a clear 403.
        Assert.Equal(HttpStatusCode.Forbidden, (await Pemandu("999999999999").GetAsync("/api/aplikasi-pemandu/v1/saya")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Operator(syarikat).GetAsync("/api/aplikasi-pemandu/v1/saya")).StatusCode);

        // Vehicle check with a failed item: stored, flagged, alert to the operator. Resending the same UUID is harmless.
        var uuid = Guid.NewGuid();
        var semakan = new SemakanMasuk(uuid, "KENDERAAN", Kini().AddMinutes(-2), await ItemAsync(kp, "KENDERAAN", gagal: "LAMPU"), Png(), null, 3.1, 101.7);
        var r1 = await app.PostAsJsonAsync("/api/aplikasi-pemandu/v1/semakan", semakan);
        await Ok(r1, HttpStatusCode.Created);
        var b1 = await r1.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(b1.GetProperty("lulus").GetBoolean());
        Assert.Equal(64, b1.GetProperty("cincangSha256").GetString()!.Length);
        var r2 = await app.PostAsJsonAsync("/api/aplikasi-pemandu/v1/semakan", semakan);
        await Ok(r2);
        Assert.True((await r2.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("ulangan").GetBoolean());

        var amaran = await Pegawai().GetFromJsonAsync<List<JsonElement>>($"/api/amaran?syarikat={syarikat}&semua=true");
        Assert.Contains(amaran!, a => a.GetProperty("jenis").GetString() == JenisAmaran2.SemakanKenderaanGagal);

        // Missing items and a non-PNG signature are rejected.
        var kurang = semakan with { UuidKlien = Guid.NewGuid(), Item = semakan.Item.Skip(1).ToList() };
        Assert.Equal(HttpStatusCode.BadRequest, (await app.PostAsJsonAsync("/api/aplikasi-pemandu/v1/semakan", kurang)).StatusCode);
        var bukanPng = semakan with { UuidKlien = Guid.NewGuid(), TandatanganPng = Convert.ToBase64String("bukan imej"u8.ToArray()) };
        Assert.Equal(HttpStatusCode.BadRequest, (await app.PostAsJsonAsync("/api/aplikasi-pemandu/v1/semakan", bukanPng)).StatusCode);
        var lama = semakan with { UuidKlien = Guid.NewGuid(), MasaKlien = Kini().AddDays(-10) };
        Assert.Equal(HttpStatusCode.BadRequest, (await app.PostAsJsonAsync("/api/aplikasi-pemandu/v1/semakan", lama)).StatusCode);

        // Both checklists pass: points once for the day.
        await Ok(await app.PostAsJsonAsync("/api/aplikasi-pemandu/v1/semakan",
            new SemakanMasuk(Guid.NewGuid(), "KENDERAAN", Kini(), await ItemAsync(kp, "KENDERAAN"), Png())), HttpStatusCode.Created);
        await Ok(await app.PostAsJsonAsync("/api/aplikasi-pemandu/v1/semakan",
            new SemakanMasuk(Guid.NewGuid(), "PEMANDU", Kini(), await ItemAsync(kp, "PEMANDU"), Png())), HttpStatusCode.Created);
        await Ok(await app.PostAsJsonAsync("/api/aplikasi-pemandu/v1/semakan",
            new SemakanMasuk(Guid.NewGuid(), "PEMANDU", Kini(), await ItemAsync(kp, "PEMANDU"), Png())), HttpStatusCode.Created);
        var mata = await app.GetFromJsonAsync<JsonElement>("/api/aplikasi-pemandu/v1/ganjaran");
        Assert.Equal(5, mata.GetProperty("jumlah").GetInt32());
        saya = await app.GetFromJsonAsync<ProfilApl>("/api/aplikasi-pemandu/v1/saya", Json);
        Assert.True(saya!.SemakanKenderaanLulus && saya.SemakanPemanduLulus);

        // The operator sees the checklists and the signature image; another company sees nothing.
        var senarai = await Operator(syarikat).GetFromJsonAsync<List<SemakanSenarai>>("/api/aplikasi-pemandu/urus/semakan", Json);
        Assert.Equal(4, senarai!.Count);
        var png = await Operator(syarikat).GetAsync($"/api/aplikasi-pemandu/urus/semakan/{senarai[0].Id}/tandatangan.png");
        Assert.Equal("image/png", png.Content.Headers.ContentType?.MediaType);
        var lain = await SyarikatAsync();
        Assert.Empty((await Operator(lain).GetFromJsonAsync<List<SemakanSenarai>>($"/api/aplikasi-pemandu/urus/semakan?syarikat={syarikat}", Json))!);
        Assert.Equal(HttpStatusCode.NotFound, (await Operator(lain).GetAsync($"/api/aplikasi-pemandu/urus/semakan/{senarai[0].Id}/tandatangan.png")).StatusCode);
        var kesediaan = await Operator(syarikat).GetFromJsonAsync<List<KesediaanPemandu>>("/api/aplikasi-pemandu/urus/kesediaan", Json);
        Assert.True(Assert.Single(kesediaan!).Kenderaan);

        // SOS: critical alert and a crash recording on the assigned vehicle, listed until handled.
        var sosUuid = Guid.NewGuid();
        var sos = await app.PostAsJsonAsync("/api/aplikasi-pemandu/v1/sos", new SosMasuk(sosUuid, Kini(), 3.1, 101.7, "Kemalangan kecil"));
        await Ok(sos, HttpStatusCode.Created);
        var sb = await sos.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(sb.GetProperty("rakamanId").GetInt64() > 0);
        await Ok(await app.PostAsJsonAsync("/api/aplikasi-pemandu/v1/sos", new SosMasuk(sosUuid, Kini())));
        amaran = await Pegawai().GetFromJsonAsync<List<JsonElement>>($"/api/amaran?syarikat={syarikat}&semua=true");
        Assert.Single(amaran!, a => a.GetProperty("jenis").GetString() == "SOS" && a.GetProperty("tahap").GetString() == "KRITIKAL");
        var sosList = await Operator(syarikat).GetFromJsonAsync<List<SosSenarai>>("/api/aplikasi-pemandu/urus/sos", Json);
        var s = Assert.Single(sosList!);
        await Ok(await Operator(syarikat).PostAsJsonAsync($"/api/aplikasi-pemandu/urus/sos/{s.Id}/tangani", new TanganiSos("Ambulans dihubungi")),
            HttpStatusCode.NoContent);
        Assert.Empty((await Operator(syarikat).GetFromJsonAsync<List<SosSenarai>>("/api/aplikasi-pemandu/urus/sos", Json))!);

        // Two-way messages.
        var mUuid = Guid.NewGuid();
        await Ok(await app.PostAsJsonAsync("/api/aplikasi-pemandu/v1/mesej", new MesejMasuk(mUuid, "Jalan ditutup di Jalan Ampang")));
        await Ok(await app.PostAsJsonAsync("/api/aplikasi-pemandu/v1/mesej", new MesejMasuk(mUuid, "Jalan ditutup di Jalan Ampang")));
        var benang = await Operator(syarikat).GetFromJsonAsync<List<BenangMesej>>("/api/aplikasi-pemandu/urus/mesej", Json);
        Assert.Equal(1, Assert.Single(benang!).BelumDibaca);
        await Ok(await Operator(syarikat).PostAsJsonAsync($"/api/aplikasi-pemandu/urus/mesej/{id}", new MesejKePemandu("Baik, guna lencongan")),
            HttpStatusCode.Created);
        var mesej = await app.GetFromJsonAsync<List<Mesej>>("/api/aplikasi-pemandu/v1/mesej", Json);
        Assert.Equal(["DARI_PEMANDU", "KE_PEMANDU"], mesej!.Select(m => m.Arah));
        Assert.Equal("PENGENDALI", mesej![1].Pihak);
        Assert.Equal(HttpStatusCode.NotFound, (await Operator(lain).GetAsync($"/api/aplikasi-pemandu/urus/mesej/{id}")).StatusCode);
        Assert.Equal(1, (await app.GetFromJsonAsync<ProfilApl>("/api/aplikasi-pemandu/v1/saya", Json))!.MesejBelumDibaca);
    }

    [Fact]
    public async Task Kemudahan_berdekatan_dan_tugasan_hari_ini()
    {
        var (_, kp, syarikat, bas) = await PemanduBertugasAsync();
        await Ok(await Pegawai().PostAsJsonAsync("/api/jp/urus/poi", new PoiMasuk(Unik("R&R Ujian "), "RNR", 4.501, 101.501)), HttpStatusCode.Created);
        await Ok(await Pegawai().PostAsJsonAsync("/api/jp/urus/poi", new PoiMasuk(Unik("Pejabat Ujian "), "PEJABAT_KERAJAAN", 4.502, 101.502)), HttpStatusCode.Created);
        var k = await Pemandu(kp).GetFromJsonAsync<JsonElement>($"/api/aplikasi-pemandu/v1/kemudahan?lat={Q(4.5)}&lon={Q(101.5)}");
        var senarai = k.GetProperty("kemudahan").EnumerateArray().ToList();
        Assert.Single(senarai);                                     // government office is not a driver facility
        Assert.Equal("RNR", senarai[0].GetProperty("kategori").GetString());

        var h = new[] { await HentianAsync(4.60, 101.50), await HentianAsync(4.60, 101.51) };
        await LaluanAsync(syarikat, h, NantiHariIni(30), bas: bas);
        var tugasan = await Pemandu(kp).GetFromJsonAsync<Tugasan>("/api/aplikasi-pemandu/v1/tugasan", Json);
        Assert.Single(tugasan!.Bas);
    }

    [Fact]
    public async Task Akaun_pemandu_mesti_no_kp_pemandu_berdaftar_dan_tanpa_peranan_lain()
    {
        var (_, kp, _, _) = await PemanduBertugasAsync();
        var ok = await Admin().PostAsJsonAsync("/api/pentadbiran/pengguna",
            new PenggunaMasuk(kp, "Ahmad", "Ujian", $"p{kp}@pmhs.invalid", null, [Peranan.Pemandu]));
        await Ok(ok, HttpStatusCode.Created);
        var bukanKp = await Admin().PostAsJsonAsync("/api/pentadbiran/pengguna",
            new PenggunaMasuk("pemandu.baru", "Ali", "", "ali@pmhs.invalid", null, [Peranan.Pemandu]));
        Assert.Equal(HttpStatusCode.BadRequest, bukanKp.StatusCode);
        var tiadaRekod = await Admin().PostAsJsonAsync("/api/pentadbiran/pengguna",
            new PenggunaMasuk("870101019990", "Ali", "", "ali2@pmhs.invalid", null, [Peranan.Pemandu]));
        Assert.Equal(HttpStatusCode.BadRequest, tiadaRekod.StatusCode);
        var gabung = await Admin().PostAsJsonAsync("/api/pentadbiran/pengguna",
            new PenggunaMasuk(kp + "x", "Ali", "", "ali3@pmhs.invalid", null, [Peranan.Pemandu, Peranan.PegawaiBppp]));
        Assert.Equal(HttpStatusCode.BadRequest, gabung.StatusCode);
    }

    [Fact]
    public async Task Perjalanan_tanpa_semakan_diamaran_dan_mata_harian_dikira()
    {
        var (id, kp, syarikat, bas) = await PemanduBertugasAsync();
        var penilai = factory.Services.GetRequiredService<PenilaiAplikasi>();
        var h = new[] { await HentianAsync(4.70, 101.50), await HentianAsync(4.70, 101.51) };
        await LaluanAsync(syarikat, h, NantiHariIni(40), bas: bas);

        // The trip starts (as the evaluator would record it) before the driver did any checklist.
        await using var conn = new NpgsqlConnection(factory.ConnectionString);
        await conn.ExecuteAsync("""
            UPDATE bas.perjalanan SET status = 'BERJALAN', sebenar_bertolak = now(), pemandu_id = @id WHERE no_pendaftaran = @bas
            """, new { id, bas });
        Assert.True(await penilai.SemakTanpaSemakanAsync(Kini(), CancellationToken.None) >= 1);
        Assert.Equal(0, await penilai.SemakTanpaSemakanAsync(Kini(), CancellationToken.None));   // once per driver per day
        var amaran = await Pegawai().GetFromJsonAsync<List<JsonElement>>($"/api/amaran?syarikat={syarikat}&semua=true");
        Assert.Contains(amaran!, a => a.GetProperty("jenis").GetString() == JenisAmaran2.TanpaSemakanHarian);

        // Yesterday on duty with no driving alerts and one on-time trip: 10 + 2 points, written once.
        var semalam = PenilaiOperasi.TarikhTempatan(Kini()).AddDays(-1);
        await conn.ExecuteAsync("UPDATE pemandu.penugasan SET mula = now() - interval '3 days' WHERE pemandu_id = @id", new { id });
        await conn.ExecuteAsync("""
            UPDATE bas.perjalanan SET tarikh = @semalam, status = 'SELESAI', tepat_masa = true WHERE no_pendaftaran = @bas
            """, new { semalam, bas });
        await penilai.KiraMataHarianAsync(semalam, CancellationToken.None);
        await penilai.KiraMataHarianAsync(semalam, CancellationToken.None);
        var mata = await Pemandu(kp).GetFromJsonAsync<JsonElement>("/api/aplikasi-pemandu/v1/ganjaran");
        Assert.Equal(12, mata.GetProperty("jumlah").GetInt32());
    }
}
