using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Pmhs.Api.Auth;
using Pmhs.Api.Bas;
using Pmhs.Api.Ehailing;
using Pmhs.Api.PapanPemuka;
using Pmhs.Api.Pemandu;
using Pmhs.Api.Pentadbiran;
using Pmhs.Api.Teksi;
using Pmhs.Api.Telematik;

namespace Pmhs.Api.Tests;

/// <summary>Tariff and per-trip checks on their own, without a database.</summary>
public sealed class KalkulatorTambangTests
{
    private static readonly Tarif Bajet = new(300, 1m, 125, 42, 50);
    private static readonly DateTimeOffset Siang = new(2026, 12, 18, 10, 0, 0, TimeSpan.FromHours(8));

    [Fact]
    public void Tambang_ikut_jarak_menunggu_dan_surcaj_malam()
    {
        Assert.Equal(300, KalkulatorTambang.Kira(Bajet, 0.8m, 0, Siang));                     // within the flag fall
        Assert.Equal(800, KalkulatorTambang.Kira(Bajet, 5m, 0, Siang));                       // RM3 + 4 km x RM1.25
        Assert.Equal(926, KalkulatorTambang.Kira(Bajet, 5m, 180, Siang));                     // + 3 min x 42 sen
        Assert.Equal(1200, KalkulatorTambang.Kira(Bajet, 5m, 0, Siang.AddHours(-9)));         // 01:00: +50%
        Assert.Equal(800, KalkulatorTambang.Kira(Bajet, 5m, 0, Siang.AddHours(-9), 0, 0));    // surcharge switched off
        Assert.Equal(503, KalkulatorTambang.Kira(Bajet, 2.62m, 0, Siang));                    // distance rounded up to the sen
        Assert.Equal(510, KalkulatorTambang.Kira(Bajet, 2.62m, 0, Siang, 0, 6, 10));          // total rounded up to 10 sen
    }

    [Theory]
    [InlineData(0, 0, 6, true)]
    [InlineData(5, 0, 6, true)]
    [InlineData(6, 0, 6, false)]
    [InlineData(23, 22, 2, true)]
    [InlineData(1, 22, 2, true)]
    [InlineData(12, 22, 2, false)]
    [InlineData(3, 0, 0, false)]
    public void Tetingkap_malam_boleh_merentas_tengah_malam(int jam, int mula, int tamat, bool jangka) =>
        Assert.Equal(jangka, KalkulatorTambang.Malam(jam, mula, tamat));

    [Fact]
    public void Semakan_tambang_dan_jarak()
    {
        Assert.False(SemakanPerjalanan.TambangBerlebihan(880, 800, 10));
        Assert.True(SemakanPerjalanan.TambangBerlebihan(881, 800, 10));
        Assert.False(SemakanPerjalanan.TambangBerlebihan(5000, null, 10));     // no tariff: coupon / intercity / e-hailing
        Assert.False(SemakanPerjalanan.TambangBerlebihan(null, 800, 10));

        var t = new TetapanSemakan(ToleransiJarakPeratus: 25, ToleransiJarakMinimumM: 1000);
        Assert.False(SemakanPerjalanan.JarakTidakSepadan(15m, null, t));        // no GPS track
        Assert.False(SemakanPerjalanan.JarakTidakSepadan(1.8m, 1.0m, t));       // 80% off but under 1 km
        Assert.False(SemakanPerjalanan.JarakTidakSepadan(6.2m, 5.0m, t));       // 24%
        Assert.True(SemakanPerjalanan.JarakTidakSepadan(15m, 5.0m, t));
        Assert.True(SemakanPerjalanan.JarakTidakSepadan(2m, 5.0m, t));          // meter under-reading is flagged too
    }
}

public sealed class TeksiEhailingTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private HttpClient Admin() => factory.ClientAs("pentadbir", [Peranan.PentadbirSistem]);
    private HttpClient Bppp() => factory.ClientAs("bppp", [Peranan.PegawaiBppp]);
    private HttpClient Operator(string syarikat) => factory.ClientAs("op-" + syarikat, [Peranan.PengendaliSyarikat], syarikat);
    private HttpClient Telematik() => factory.ClientAs("penyedia", [Peranan.SistemTelematik]);
    private HttpClient Platform(string klien) => factory.ClientAs("service-account-" + klien, [Peranan.SistemEhailing], azp: klien);

    private static string Unik(string awalan) => $"{awalan}{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}";

    private static string Kp(char akhir) => $"8{Random.Shared.NextInt64(10_000_000_000, 99_999_999_999)}"[..11] + akhir;

    private static async Task Ok(HttpResponseMessage res, HttpStatusCode jangka = HttpStatusCode.OK) =>
        Assert.True(res.StatusCode == jangka, $"{(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()}");

    private async Task<string> SyarikatAsync(string nama = "Syarikat Teksi Ujian")
    {
        var id = Unik("T-");
        await Ok(await Admin().PostAsJsonAsync("/api/pentadbiran/syarikat", new SyarikatMasuk(id, nama, null)), HttpStatusCode.Created);
        return id;
    }

    private static object Kotak(string kod, string jenis, string nama, string? negeri, double lon1, double lat1, double lon2, double lat2) => new
    {
        type = "Feature",
        properties = new { kod, jenis, nama, negeri },
        geometry = new { type = "Polygon", coordinates = new[] { new[] { new[] { lon1, lat1 }, new[] { lon2, lat1 }, new[] { lon2, lat2 }, new[] { lon1, lat2 }, new[] { lon1, lat1 } } } },
    };

    /// <summary>A test state around Kuala Lumpur with one district; idempotent (codes are replaced).</summary>
    private async Task KawasanAsync()
    {
        var fc = new
        {
            type = "FeatureCollection",
            features = new[]
            {
                Kotak("UJ-DAERAH", "DAERAH", "Daerah Ujian", "UJ-NEGERI", 101.60, 3.05, 101.75, 3.20),
                Kotak("UJ-NEGERI", "NEGERI", "Negeri Ujian", null, 101.20, 2.60, 101.95, 3.60),
            },
        };
        await Ok(await Admin().PutAsJsonAsync("/api/pentadbiran/kawasan?sumber=UJIAN", fc));
    }

    private async Task<Guid> PemanduAsync(string syarikat, char akhirKp)
    {
        var res = await Admin().PostAsJsonAsync("/api/pemandu", new PemanduMasuk(Kp(akhirKp), "Pemandu Ujian " + akhirKp, null, syarikat));
        await Ok(res, HttpStatusCode.Created);
        return (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    [Fact]
    public async Task Kawasan_diimport_dan_ditolak_jika_tidak_sah()
    {
        await KawasanAsync();
        var senarai = await Bppp().GetFromJsonAsync<List<Kawasan>>("/api/teksi/kawasan");
        Assert.Contains(senarai!, k => k.Kod == "UJ-DAERAH" && k.NegeriKod == "UJ-NEGERI" && k.LuasKm2 > 100);
        var geo = await Bppp().GetFromJsonAsync<JsonElement>("/api/teksi/kawasan?format=geojson");
        Assert.True(geo.GetProperty("features").GetArrayLength() >= 2);

        var salah = new { type = "FeatureCollection", features = new[] { Kotak("UJ-X", "DAERAH", "Tiada negeri", null, 101, 3, 101.1, 3.1) } };
        Assert.Equal(HttpStatusCode.BadRequest, (await Admin().PutAsJsonAsync("/api/pentadbiran/kawasan", salah)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Bppp().PutAsJsonAsync("/api/pentadbiran/kawasan", salah)).StatusCode);
    }

    [Fact]
    public async Task Perjalanan_meter_teksi_semakan_tambang_jarak_dan_psv()
    {
        await KawasanAsync();
        // Night surcharge off so the expected fare does not depend on when the test runs.
        await Ok(await Admin().PutAsJsonAsync($"/api/pentadbiran/parameter/{KunciParameterTek.SurcajMalamTamatJam}", new ParameterMasuk(0)));
        var syarikat = await SyarikatAsync();
        var lain = await SyarikatAsync();
        var teksi = Unik("TX");
        var teksi2 = Unik("TY");
        var bas = Unik("BS");
        await Ok(await Admin().PostAsJsonAsync("/api/pentadbiran/kenderaan", new KenderaanMasuk(teksi, syarikat, "TEKSI", null, KategoriPermit: "TB",
            NoPermit: "TB-1", PermitLuput: DateOnly.FromDateTime(DateTime.UtcNow.AddDays(300)))), HttpStatusCode.Created);
        await Ok(await Admin().PostAsJsonAsync("/api/pentadbiran/kenderaan", new KenderaanMasuk(teksi2, syarikat, "TEKSI", null, KategoriPermit: "TB")), HttpStatusCode.Created);
        await Ok(await Admin().PostAsJsonAsync("/api/pentadbiran/kenderaan", new KenderaanMasuk(bas, syarikat, "BAS_HENTI", null)), HttpStatusCode.Created);

        var sah = await PemanduAsync(syarikat, '5');       // stub: valid PSV
        var gantung = await PemanduAsync(syarikat, '2');   // stub: suspended PSV
        await Ok(await Admin().PostAsJsonAsync("/api/penugasan", new PenugasanMasuk(sah, teksi)), HttpStatusCode.Created);
        await Ok(await Admin().PostAsJsonAsync("/api/penugasan", new PenugasanMasuk(gantung, teksi2)), HttpStatusCode.Created);
        await using (var conn = new NpgsqlConnection(factory.ConnectionString))
            await conn.ExecuteAsync("UPDATE pemandu.penugasan SET mula = now() - INTERVAL '1 day' WHERE no_pendaftaran = ANY (@n)", new { n = new[] { teksi, teksi2 } });

        // ~5 km north over 10 minutes inside the test district.
        var kini = DateTimeOffset.UtcNow;
        var mula = kini.AddMinutes(-20);
        var titik = Enumerable.Range(0, 11).Select(i => new KedudukanMasuk(mula.AddMinutes(i), teksi, syarikat, 3.100 + i * 0.0045, 101.70, 30, 0)).ToArray();
        await Ok(await Telematik().PostAsJsonAsync("/api/telematik/kedudukan", titik), HttpStatusCode.Accepted);

        PerjalananMeterMasuk Trip(string rujukan, string no, decimal km, int sen) =>
            new(rujukan, no, mula, mula.AddMinutes(10), 3.100, 101.70, 3.145, 101.70, km, sen, 0, "TUNAI");
        var r1 = Unik("M");
        var res = await Telematik().PostAsJsonAsync("/api/teksi/perjalanan", new[]
        {
            Trip(r1, teksi, 5.0m, 1500),                 // tariff RM8.00: overcharged
            Trip(Unik("M"), teksi, 15.0m, 2050),         // matches the tariff for 15 km, but GPS saw ~5 km
            Trip(Unik("M"), teksi2, 3.0m, 550),          // driver's PSV is suspended
            Trip(Unik("M"), teksi2, 3.0m, 550),          // second hire, same day: no second PSV alert
            Trip(r1, teksi, 5.0m, 1500),                 // re-sent
            Trip(Unik("M"), bas, 5.0m, 100),             // not a taxi
            Trip("", teksi, 1.0m, 100),                  // invalid
        });
        await Ok(res);
        var h = (await res.Content.ReadFromJsonAsync<HasilTerima>())!;
        Assert.Equal(4, h.Diterima);
        Assert.Equal(1, h.Diabaikan);
        Assert.Equal(2, h.Ditolak);
        Assert.Contains(h.Ralat, x => x.Indeks == 5 && x.Ralat[0].Contains("bukan teksi"));
        Assert.Equal(3, h.Amaran);

        var amaran = (await Bppp().GetFromJsonAsync<List<Amaran>>($"/api/amaran?syarikat={syarikat}&semua=true"))!;
        Assert.Single(amaran, a => a.Jenis == JenisAmaranTeksi.TambangBerlebihan && a.NoPendaftaran == teksi);
        Assert.Single(amaran, a => a.Jenis == JenisAmaranTeksi.JarakTidakSepadan && a.NoPendaftaran == teksi);
        Assert.Single(amaran, a => a.Jenis == JenisAmaranTeksi.PemanduTidakSah && a.NoPendaftaran == teksi2);

        var dari = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(8)).AddDays(-1);
        var data = await Operator(syarikat).GetFromJsonAsync<JsonElement>($"/api/teksi/perjalanan?modul=TEK&dari={dari:yyyy-MM-dd}");
        var ring = data.GetProperty("ringkasan").Deserialize<RingkasanPerjalanan>(JsonSerializerOptions.Web)!;
        Assert.Equal(4, ring.Perjalanan);
        Assert.Equal(1, ring.TambangBerlebihan);
        Assert.Equal(1, ring.JarakTidakSepadan);
        Assert.Equal(2, ring.PemanduTidakSah);
        var trip = data.GetProperty("perjalanan").Deserialize<List<PerjalananSewa>>(JsonSerializerOptions.Web)!;
        var t1 = trip.Single(x => x.Rujukan == r1);
        Assert.Equal(800, t1.TambangJangkaanSen);
        Assert.Equal(sah, t1.PemanduId);
        Assert.InRange(t1.JarakGpsKm!.Value, 4.8m, 5.2m);
        Assert.Equal("Negeri Ujian", t1.NegeriMula);
        Assert.Equal("Daerah Ujian", t1.DaerahMula);
        Assert.True(t1.TambangBerlebihan);
        var bendera = await Bppp().GetFromJsonAsync<JsonElement>($"/api/teksi/perjalanan?modul=TEK&syarikat={syarikat}&dari={dari:yyyy-MM-dd}&bendera=TAMBANG");
        Assert.Equal(1, bendera.GetProperty("perjalanan").GetArrayLength());
        var orangLain = await Operator(lain).GetFromJsonAsync<JsonElement>($"/api/teksi/perjalanan?modul=TEK&syarikat={syarikat}&dari={dari:yyyy-MM-dd}");
        Assert.Equal(0, orangLain.GetProperty("perjalanan").GetArrayLength());

        // Repository: the taxi's last fix places it in the test state; the bus is not listed.
        var repo = await Bppp().GetFromJsonAsync<JsonElement>($"/api/teksi/kenderaan?syarikat={syarikat}");
        var kend = repo.GetProperty("kenderaan").Deserialize<List<KenderaanTeksi>>(JsonSerializerOptions.Web)!;
        Assert.Equal(2, kend.Count);
        var k1 = kend.Single(k => k.NoPendaftaran == teksi);
        Assert.Equal("UJ-NEGERI", k1.NegeriKod);
        Assert.Equal("Daerah Ujian", k1.Daerah);
        Assert.Equal("SAH", k1.StatusPsv);
        Assert.Equal("DIGANTUNG", kend.Single(k => k.NoPendaftaran == teksi2).StatusPsv);
        var negeri = await Bppp().GetFromJsonAsync<JsonElement>($"/api/teksi/kenderaan?syarikat={syarikat}&negeri=UJ-NEGERI");
        Assert.Equal(1, negeri.GetProperty("kenderaan").GetArrayLength());

        // State and district report.
        var lap = await Bppp().GetFromJsonAsync<JsonElement>($"/api/teksi/kawasan/laporan?modul=TEK&syarikat={syarikat}&dari={dari:yyyy-MM-dd}");
        var barisNegeri = lap.GetProperty("baris").Deserialize<List<LaporanKawasanBaris>>(JsonSerializerOptions.Web)!.Single(b => b.Kod == "UJ-NEGERI");
        Assert.Equal(4, barisNegeri.Perjalanan);
        Assert.Equal(11, barisNegeri.TitikGps);
        Assert.Equal(4, barisNegeri.PerjalananBerbendera);
        var lapDaerah = await Bppp().GetFromJsonAsync<JsonElement>($"/api/teksi/kawasan/laporan?modul=TEK&syarikat={syarikat}&dari={dari:yyyy-MM-dd}&negeri=UJ-NEGERI");
        Assert.Contains(lapDaerah.GetProperty("baris").EnumerateArray(), b => b.GetProperty("kod").GetString() == "UJ-DAERAH" && b.GetProperty("perjalanan").GetInt32() == 4);

        // Fare calculator and tariff maintenance.
        var kira = await Operator(syarikat).GetFromJsonAsync<JsonElement>("/api/teksi/tarif/kira?kategori=TB&km=5");
        Assert.Equal(800, kira.GetProperty("tambangSen").GetInt32());
        Assert.Equal(HttpStatusCode.Forbidden, (await Operator(syarikat).PutAsJsonAsync("/api/teksi/tarif",
            new TarifMasuk("TB", null, 400, 1, 150, 50, 50, null))).StatusCode);
        await Ok(await Bppp().PutAsJsonAsync("/api/teksi/tarif", new TarifMasuk("TB", "UJ-NEGERI", 400, 1, 150, 50, 50, null)));
        kira = await Operator(syarikat).GetFromJsonAsync<JsonElement>("/api/teksi/tarif/kira?kategori=TB&km=5&negeri=UJ-NEGERI");
        Assert.Equal(1000, kira.GetProperty("tambangSen").GetInt32());
        var tarif = await Bppp().GetFromJsonAsync<List<TarifTeksi>>("/api/teksi/tarif");
        var negeriTarif = tarif!.Single(t => t.NegeriKod == "UJ-NEGERI");
        // In force today, so it is locked (tek.kunci_tarif_lalu): a change needs a new version with a later date.
        Assert.Equal("SEMASA", negeriTarif.Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await Bppp().DeleteAsync($"/api/teksi/tarif/{negeriTarif.Id}")).StatusCode);

        // Notice about the overcharged trip, acknowledged by the operator only.
        var nr = await Bppp().PostAsJsonAsync("/api/teksi/notifikasi", new NotifikasiTeksiMasuk(teksi, "Tambang melebihi tarif. Sila semak kalibrasi meter.", PerjalananId: t1.Id));
        await Ok(nr, HttpStatusCode.Created);
        var nid = (await nr.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt64();
        Assert.Equal(HttpStatusCode.NotFound, (await Operator(lain).PostAsync($"/api/teksi/notifikasi/{nid}/akui", null)).StatusCode);
        await Ok(await Operator(syarikat).PostAsync($"/api/teksi/notifikasi/{nid}/akui", null), HttpStatusCode.NoContent);
        var notis = await Operator(syarikat).GetFromJsonAsync<List<NotifikasiTeksi>>("/api/teksi/notifikasi?semua=true");
        Assert.NotNull(Assert.Single(notis!).DiakuiPada);
        Assert.Equal(HttpStatusCode.BadRequest, (await Bppp().PostAsJsonAsync("/api/teksi/notifikasi", new NotifikasiTeksiMasuk(bas, "Bukan kenderaan teksi"))).StatusCode);
    }

    private static object TitikKe(DateTimeOffset masa, double lat, double lon) => new { masa, latitud = lat, longitud = lon, altitudM = 40.0 };

    [Fact]
    public async Task Platform_ehailing_profil_evp_perjalanan_dan_eksport()
    {
        await KawasanAsync();
        var eho = await SyarikatAsync("EHO Ujian");
        var eho2 = await SyarikatAsync("EHO Ujian Kedua");
        var klien = Unik("plat-").ToLowerInvariant();
        var klien2 = Unik("plat-").ToLowerInvariant();
        Assert.Equal(HttpStatusCode.Forbidden, (await Platform(klien).PostAsJsonAsync("/api/ehailing/v1/pemandu", Array.Empty<object>())).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Bppp().PutAsJsonAsync("/api/ehailing/platform", new PlatformMasuk(eho, "RideUji", klien, "EHO-1", null))).StatusCode);
        await Ok(await Admin().PutAsJsonAsync("/api/ehailing/platform", new PlatformMasuk(eho, "RideUji", klien, "EHO-1", null)));
        await Ok(await Admin().PutAsJsonAsync("/api/ehailing/platform", new PlatformMasuk(eho2, "RideDua", klien2, "EHO-2", null)));
        Assert.Equal(HttpStatusCode.BadRequest, (await Admin().PutAsJsonAsync("/api/ehailing/platform", new PlatformMasuk(await SyarikatAsync(), "Salin", klien, null, null))).StatusCode);

        var p1 = Unik("EA");
        var p2 = Unik("EB");
        var kp1 = Kp('6');   // valid PSV
        var kp2 = Kp('1');   // expired PSV
        var hari = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(8));
        var res = await Platform(klien).PostAsJsonAsync("/api/ehailing/v1/pemandu", new[]
        {
            new PemanduPlatformMasuk(kp1, "Aminah Pemandu", p1, "EVP-" + p1, hari.AddDays(120), NoTelefon: "0123456789"),
            new PemanduPlatformMasuk(kp2, "Badrul Pemandu", p2, "EVP-" + p2, hari.AddDays(-3)),
            new PemanduPlatformMasuk("123", "IC salah", Unik("EC"), "EVP-X1", hari.AddDays(10)),
        });
        await Ok(res);
        var hp = (await res.Content.ReadFromJsonAsync<HasilPemandu>())!;
        Assert.True((hp.Diterima, hp.PemanduBaharu, hp.Ditolak) == (2, 2, 1), JsonSerializer.Serialize(hp));

        await using (var conn = new NpgsqlConnection(factory.ConnectionString))
        {
            Assert.Equal("E_HAILING", await conn.ExecuteScalarAsync<string>("SELECT mod_kod FROM teras.kenderaan WHERE no_pendaftaran = @p1", new { p1 }));
            Assert.Equal(1, await conn.ExecuteScalarAsync<int>("SELECT count(*)::int FROM pemandu.penugasan WHERE no_pendaftaran = @p1 AND tamat IS NULL", new { p1 }));
            Assert.Equal("SAH", await conn.ExecuteScalarAsync<string>(
                "SELECT l.status FROM pemandu.lesen l JOIN pemandu.pemandu p ON p.id = l.pemandu_id WHERE p.no_kp_indeks = pemandu.kp_indeks(@kp1) AND l.jenis = 'PSV'", new { kp1 }));
        }

        // The same driver and car also drive for a second platform: one vehicle, two registrations.
        await Ok(await Platform(klien2).PostAsJsonAsync("/api/ehailing/v1/pemandu", new[] { new PemanduPlatformMasuk(kp1, "Aminah Pemandu", p1, "EVP-" + p1, hari.AddDays(120)) }));

        // Live positions go through the telematics trigger engine.
        var kini = DateTimeOffset.UtcNow;
        var mula = kini.AddMinutes(-15);
        var kr = await Platform(klien).PostAsJsonAsync("/api/ehailing/v1/kedudukan", new object[]
        {
            new KedudukanPlatformMasuk(mula, p1, 3.10, 101.70, 40, 0),
            new KedudukanPlatformMasuk(mula.AddMinutes(1), p1, 3.11, 101.70, 45, 0),
            new KedudukanPlatformMasuk(mula, Unik("ZZ"), 3.10, 101.70),
        });
        await Ok(kr);
        var hk = (await kr.Content.ReadFromJsonAsync<HasilTerima>())!;
        Assert.Equal((2, 1), (hk.Diterima, hk.Ditolak));

        var r1 = Unik("RIDE-");
        var tr = await Platform(klien).PostAsJsonAsync("/api/ehailing/v1/perjalanan", new object[]
        {
            new { rujukan = r1, noKpPemandu = kp1, noPendaftaran = p1, bertolak = mula, tiba = mula.AddMinutes(8), jarakKm = 2.3m, tambangSen = 1150,
                  bilanganPenumpang = 2, kaedahBayaran = "EWALLET",
                  laluan = new[] { TitikKe(mula, 3.100, 101.700), TitikKe(mula.AddMinutes(4), 3.110, 101.700), TitikKe(mula.AddMinutes(8), 3.120, 101.700) } },
            new { rujukan = Unik("RIDE-"), noKpPemandu = kp2, noPendaftaran = p2, bertolak = mula, tiba = mula.AddMinutes(5), jarakKm = 1.5m, tambangSen = 800,
                  latitudMula = 3.15, longitudMula = 101.71, latitudTamat = 3.16, longitudTamat = 101.71 },
            new { rujukan = Unik("RIDE-"), noKpPemandu = kp1, noPendaftaran = Unik("ZZ"), bertolak = mula, tiba = mula.AddMinutes(5), jarakKm = 1m, tambangSen = 500,
                  latitudMula = 3.15, longitudMula = 101.71, latitudTamat = 3.16, longitudTamat = 101.71 },
            new { rujukan = Unik("RIDE-"), noKpPemandu = kp1, noPendaftaran = p1, bertolak = mula, tiba = mula.AddMinutes(5), jarakKm = 1m, tambangSen = 500 },
        });
        await Ok(tr);
        var ht = (await tr.Content.ReadFromJsonAsync<HasilTerima>())!;
        Assert.Equal(2, ht.Diterima);
        Assert.Equal(2, ht.Ditolak);
        Assert.Equal(2, ht.Amaran);    // p2: expired eVP and expired PSV

        var dari = hari.AddDays(-1);
        var data = await Operator(eho).GetFromJsonAsync<JsonElement>($"/api/teksi/perjalanan?modul=EH&dari={dari:yyyy-MM-dd}");
        var trip = data.GetProperty("perjalanan").Deserialize<List<PerjalananSewa>>(JsonSerializerOptions.Web)!;
        Assert.Equal(2, trip.Count);
        var t1 = trip.Single(t => t.Rujukan == r1);
        Assert.True(t1.AdaLaluan);
        Assert.InRange(t1.JarakGpsKm!.Value, 2.1m, 2.3m);
        Assert.False(t1.PemanduTidakSah || t1.EvpTidakSah || t1.JarakTidakSepadan || t1.TambangBerlebihan);
        Assert.Null(t1.TambangJangkaanSen);
        Assert.Equal("Daerah Ujian", t1.DaerahMula);
        var t2 = trip.Single(t => t.NoPendaftaran == p2);
        Assert.True(t2.EvpTidakSah && t2.PemanduTidakSah);
        Assert.Equal(0, (await Operator(eho2).GetFromJsonAsync<JsonElement>($"/api/teksi/perjalanan?modul=EH&dari={dari:yyyy-MM-dd}")).GetProperty("perjalanan").GetArrayLength());

        // Drivers and eVP.
        var pr = await Operator(eho).GetFromJsonAsync<JsonElement>("/api/ehailing/pemandu");
        var pemandu = pr.GetProperty("pemandu").Deserialize<List<PemanduEhailing>>(JsonSerializerOptions.Web)!;
        Assert.Equal(2, pemandu.Count);
        var a = pemandu.Single(x => x.NoPendaftaran == p1);
        Assert.Equal("SAH", a.StatusEvp);
        Assert.Equal(["RideDua"], a.PlatformLain);
        Assert.Equal(1, a.Perjalanan30Hari);
        Assert.StartsWith("******-**-", a.NoKpTopeng);
        Assert.Equal("TAMAT", pemandu.Single(x => x.NoPendaftaran == p2).StatusEvp);
        Assert.Equal("TAMAT", pemandu.Single(x => x.NoPendaftaran == p2).StatusPsv);
        var tidakSah = await Bppp().GetFromJsonAsync<JsonElement>($"/api/ehailing/pemandu?syarikat={eho}&evp=TIDAK_SAH");
        Assert.Equal(1, tidakSah.GetProperty("pemandu").GetArrayLength());
        Assert.Equal(1, (await Operator(eho2).GetFromJsonAsync<JsonElement>("/api/ehailing/pemandu")).GetProperty("pemandu").GetArrayLength());

        // Journey Planner export: route with altitude and per-point time, no driver data.
        var geo = await Operator(eho).GetFromJsonAsync<JsonElement>($"/api/ehailing/laluan.geojson?dari={dari:yyyy-MM-dd}");
        var f = Assert.Single(geo.GetProperty("features").EnumerateArray());
        Assert.Equal(3, f.GetProperty("geometry").GetProperty("coordinates").GetArrayLength());
        Assert.Equal(3, f.GetProperty("geometry").GetProperty("coordinates")[0].GetArrayLength());
        Assert.Equal(3, f.GetProperty("properties").GetProperty("masa").GetArrayLength());
        Assert.DoesNotContain(kp1, geo.GetRawText());

        // Integration status, and a moving vehicle with an expired eVP raises the daily document alert once.
        var plat = await Bppp().GetFromJsonAsync<List<PlatformEhailing>>("/api/ehailing/platform");
        var s1 = plat!.Single(x => x.SyarikatId == eho);
        Assert.Equal(3, s1.Kumpulan24Jam);    // drivers, positions, trips
        Assert.True(s1.Ditolak24Jam >= 3);
        Assert.NotNull(s1.TerakhirTerima);
        Assert.Equal(HttpStatusCode.Forbidden, (await Operator(eho).GetAsync("/api/ehailing/platform")).StatusCode);

        var openapi = await factory.CreateClient().GetStringAsync("/api/openapi/ehailing-v1.json");
        Assert.Contains("/api/ehailing/v1/perjalanan", openapi);
    }

    [Fact]
    public async Task Kenderaan_ehailing_bergerak_tanpa_evp_sah_dicetuskan_sekali_sehari()
    {
        var eho = await SyarikatAsync("EHO Dokumen");
        var klien = Unik("plat-").ToLowerInvariant();
        await Ok(await Admin().PutAsJsonAsync("/api/ehailing/platform", new PlatformMasuk(eho, "RideDok", klien, null, null)));
        var no = Unik("ED");
        var hari = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(8));
        await Ok(await Platform(klien).PostAsJsonAsync("/api/ehailing/v1/pemandu", new[]
            { new PemanduPlatformMasuk(Kp('7'), "Chong Pemandu", no, "EVP-" + no, hari.AddDays(30), StatusEvp: "DIGANTUNG") }));
        var kini = DateTimeOffset.UtcNow;
        await Ok(await Platform(klien).PostAsJsonAsync("/api/ehailing/v1/kedudukan", new[]
        {
            new KedudukanPlatformMasuk(kini.AddMinutes(-3), no, 3.10, 101.70, 50, 0),
            new KedudukanPlatformMasuk(kini.AddMinutes(-2), no, 3.11, 101.70, 50, 0),
        }));
        var penilai = factory.Services.GetRequiredService<Bas.PenilaiOperasi>();
        await penilai.SemakDokumenAsync(kini, CancellationToken.None);
        await penilai.SemakDokumenAsync(kini, CancellationToken.None);
        var amaran = (await Bppp().GetFromJsonAsync<List<Amaran>>($"/api/amaran?syarikat={eho}&semua=true"))!;
        var a = Assert.Single(amaran, x => x.Jenis == JenisAmaranTeksi.EvpTidakSah);
        Assert.Contains("digantung", a.Mesej);
    }

    [Fact]
    public async Task Kaedah_bayaran_baharu_dalam_senarai_kod_diterima()
    {
        var kod = "DN" + Unik("").ToUpperInvariant().Replace("-", "");
        object Meter() => new[]
        {
            new { rujukan = Unik("MTR-"), noPendaftaran = Unik("ZZ"), mula = DateTimeOffset.UtcNow.AddMinutes(-20), tamat = DateTimeOffset.UtcNow.AddMinutes(-10),
                  latitudMula = 3.15, longitudMula = 101.71, latitudTamat = 3.16, longitudTamat = 101.71, jarakKm = 1.2m, tambangSen = 600, kaedahBayaran = kod },
        };
        var h1 = (await (await Telematik().PostAsJsonAsync("/api/teksi/perjalanan", Meter())).Content.ReadFromJsonAsync<HasilTerima>())!;
        Assert.Contains(h1.Ralat.Single().Ralat, r => r.StartsWith("KaedahBayaran"));

        await Ok(await Admin().PostAsJsonAsync("/api/pentadbiran/kod/kaedah_bayaran", new KodMasuk(kod, "DuitNow QR")), HttpStatusCode.Created);
        var h2 = (await (await Telematik().PostAsJsonAsync("/api/teksi/perjalanan", Meter())).Content.ReadFromJsonAsync<HasilTerima>())!;
        Assert.DoesNotContain(h2.Ralat.Single().Ralat, r => r.StartsWith("KaedahBayaran"));   // now only "vehicle not found"

        var kat = (await Bppp().GetFromJsonAsync<List<KategoriTeksi>>("/api/teksi/kategori"))!;
        Assert.Contains(kat, k => k.Kod == "KS" && k.ModKod == "KERETA_SEWA");
        Assert.DoesNotContain(kat, k => k.Kod == "EH");
    }

    [Fact]
    public async Task Had_julat_laporan_dan_tahap_amaran_ikut_parameter()
    {
        var hari = PenilaiOperasi.TarikhTempatan(DateTimeOffset.UtcNow);
        await Ok(await Admin().PutAsJsonAsync($"/api/pentadbiran/parameter/{KunciParameterTek.HariMaksLaporan}", new ParameterMasuk(5)));
        try
        {
            var r = await Bppp().GetAsync($"/api/teksi/perjalanan?dari={hari.AddDays(-9):yyyy-MM-dd}&hingga={hari:yyyy-MM-dd}");
            Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
            Assert.Contains("maksimum 5 hari", await r.Content.ReadAsStringAsync());
            await Ok(await Bppp().GetAsync($"/api/teksi/perjalanan?dari={hari.AddDays(-4):yyyy-MM-dd}&hingga={hari:yyyy-MM-dd}"));
        }
        finally
        {
            await Ok(await Admin().PutAsJsonAsync($"/api/pentadbiran/parameter/{KunciParameterTek.HariMaksLaporan}", new ParameterMasuk(31)));
        }

        Assert.Equal("KRITIKAL", KunciParameterTek.Tahap(4, "RENDAH"));
        Assert.Equal("RENDAH", KunciParameterTek.Tahap(0, "RENDAH"));
        await using var conn = await factory.Services.GetRequiredService<NpgsqlDataSource>().OpenConnectionAsync();
        var t = await PemprosesPerjalanan.TetapanAsync(conn, null, default);
        Assert.Equal(("SEDERHANA", "RENDAH", "TINGGI", "TINGGI", 1, true), (t.TahapTambang, t.TahapJarak, t.TahapPemandu, t.TahapEvp, t.BundarSen, t.PemanduWajibEh));
    }
}
