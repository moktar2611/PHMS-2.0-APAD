using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Dapper;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Pmhs.Api.Auth;
using Pmhs.Api.PapanPemuka;
using Pmhs.Api.Pentadbiran;
using Pmhs.Api.Telematik;

namespace Pmhs.Api.Tests;

/// <summary>SF-TB end to end against a real PostGIS/TimescaleDB: ingestion channels, triggers, playback.</summary>
public sealed class TelematikBerpusatTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private HttpClient Admin() => factory.ClientAs("pentadbir", [Peranan.PentadbirSistem]);
    private HttpClient Pegawai() => factory.ClientAs("bppp", [Peranan.PegawaiBppp]);
    private HttpClient Telematik() => factory.ClientAs("penyedia", [Peranan.SistemTelematik]);

    /// <summary>Now, to the whole second: PostgreSQL keeps microseconds, .NET ticks are finer.</summary>
    private static DateTimeOffset Kini() => DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());

    private static string Unik(string awalan) => $"{awalan}{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}";

    // A box around Terminal Bersepadu Selatan (rough, for tests only).
    private const string KotakTbs = """{"type":"Polygon","coordinates":[[[101.708,3.0745],[101.7135,3.0745],[101.7135,3.079],[101.708,3.079],[101.708,3.0745]]]}""";
    private const double LatTbs = 3.0767, LonTbs = 101.7107;

    private async Task<(string Syarikat, string No)> SediaAsync(string mod = "BAS_EKSPRES", int? had = 90)
    {
        var syarikat = Unik("T-");
        var no = Unik("V");
        Assert.Equal(HttpStatusCode.Created,
            (await Admin().PostAsJsonAsync("/api/pentadbiran/syarikat", new SyarikatMasuk(syarikat, "Syarikat Telematik", null))).StatusCode);
        Assert.Equal(HttpStatusCode.Created,
            (await Admin().PostAsJsonAsync("/api/pentadbiran/kenderaan", new KenderaanMasuk(no, syarikat, mod, had))).StatusCode);
        return (syarikat, no);
    }

    private async Task<JsonElement> HantarAsync(params KedudukanMasuk[] k)
    {
        var res = await Telematik().PostAsJsonAsync("/api/telematik/kedudukan", k);
        Assert.Equal(HttpStatusCode.Accepted, res.StatusCode);
        return await res.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static KedudukanMasuk Fix(string no, string syarikat, DateTimeOffset masa, float laju, double lat = 3.2, double lon = 101.6, float? arah = 90) =>
        new(masa, no, syarikat, lat, lon, laju, arah);

    private async Task<List<Amaran>> AmaranAsync(string syarikat) =>
        (await Pegawai().GetFromJsonAsync<List<Amaran>>($"/api/amaran?syarikat={syarikat}&semua=true"))!;

    // ------------------------------------------------------------------ geofence

    [Fact]
    public async Task Zon_larangan_mengikut_mod_cetus_amaran_masuk()
    {
        var nama = Unik("Zon Larangan TBS ");
        var res = await Admin().PostAsJsonAsync("/api/pentadbiran/zon", new ZonMasuk(nama, JenisZon.Larangan, ["BARANGAN"], null, KotakTbs));
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);

        var (sLori, lori) = await SediaAsync("BARANGAN", 80);
        var (sBas, bas) = await SediaAsync("BAS_EKSPRES", 90);
        var t0 = DateTimeOffset.UtcNow.AddMinutes(-3);
        await HantarAsync(Fix(lori, sLori, t0, 30, 3.07, 101.70), Fix(bas, sBas, t0, 30, 3.07, 101.70));
        var h = await HantarAsync(Fix(lori, sLori, t0.AddSeconds(30), 30, LatTbs, LonTbs), Fix(bas, sBas, t0.AddSeconds(30), 30, LatTbs, LonTbs));
        Assert.Equal(1, h.GetProperty("amaran").GetInt32()); // the bus is allowed in

        var a = Assert.Single(await AmaranAsync(sLori));
        Assert.Equal(JenisAmaran.MasukZonLarangan, a.Jenis);
        Assert.Equal("PMHS", a.Sumber);
        Assert.Contains(nama, a.Mesej, StringComparison.Ordinal);
        Assert.Empty(await AmaranAsync(sBas));

        var geo = await Pegawai().GetFromJsonAsync<JsonElement>("/api/telematik/zon");
        Assert.Contains(geo.GetProperty("features").EnumerateArray(), f => f.GetProperty("properties").GetProperty("nama").GetString() == nama);

        // Admin list and update; a deactivated zone stops triggering and leaves the map.
        var zon = (await Admin().GetFromJsonAsync<List<Zon>>("/api/pentadbiran/zon"))!.Single(z => z.Nama == nama);
        Assert.Equal(["BARANGAN"], zon.ModKod!);
        Assert.InRange(zon.LuasKm2, 0.2, 0.4);
        Assert.Equal(HttpStatusCode.NoContent, (await Admin().PutAsJsonAsync($"/api/pentadbiran/zon/{zon.Id}",
            new ZonMasuk(nama, JenisZon.Larangan, ["BARANGAN"], 30, zon.GeoJson, Aktif: false))).StatusCode);
        var selepas = (await Admin().GetFromJsonAsync<List<Zon>>("/api/pentadbiran/zon"))!.Single(z => z.Id == zon.Id);
        Assert.False(selepas.Aktif);
        Assert.Equal(30, selepas.HadLajuKmj);
        geo = await Pegawai().GetFromJsonAsync<JsonElement>("/api/telematik/zon");
        Assert.DoesNotContain(geo.GetProperty("features").EnumerateArray(), f => f.GetProperty("properties").GetProperty("nama").GetString() == nama);
        var audit = await Admin().GetFromJsonAsync<JsonElement>($"/api/pentadbiran/audit?tindakan=ZON_DIKEMAS_KINI&sasaran={zon.Id}");
        Assert.Equal(1, audit.GetProperty("rekod").GetArrayLength());
    }

    [Fact]
    public async Task Zon_tidak_sah_ditolak_dan_hanya_pentadbir_boleh_cipta()
    {
        const string bentukLapan = """{"type":"Polygon","coordinates":[[[101.0,3.0],[101.1,3.1],[101.1,3.0],[101.0,3.1],[101.0,3.0]]]}""";
        var res = await Admin().PostAsJsonAsync("/api/pentadbiran/zon", new ZonMasuk("Zon Salah", JenisZon.Larangan, null, null, bentukLapan));
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.Contains("Poligon tidak sah", await res.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        res = await Admin().PostAsJsonAsync("/api/pentadbiran/zon", new ZonMasuk("Zon Titik", JenisZon.Larangan, null, null, """{"type":"Point","coordinates":[101,3]}"""));
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);

        res = await Admin().PostAsJsonAsync("/api/pentadbiran/zon", new ZonMasuk("Zon Mod", JenisZon.Permit, ["KAPAL_TERBANG"], null, KotakTbs));
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);

        res = await Pegawai().PostAsJsonAsync("/api/pentadbiran/zon", new ZonMasuk("Zon Pegawai", JenisZon.Larangan, null, null, KotakTbs));
        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
    }

    // ------------------------------------------------------------------ harsh events, crash recording, playback

    [Fact]
    public async Task Hentaman_disyaki_buka_rakaman_dengan_main_semula_dan_kenderaan_berdekatan()
    {
        var (syarikat, no) = await SediaAsync(had: 110);
        var (syarikatLain, saksi) = await SediaAsync();
        var hentaman = Kini().AddMinutes(-10);

        // 4 minutes of 1 Hz data at 80 km/h, then 80 -> 20 km/h in one second.
        var jejak = Enumerable.Range(0, 240)
            .Select(s => Fix(no, syarikat, hentaman.AddSeconds(s - 240), 80, 3.2 + s * 0.0002, 101.6))
            .Append(Fix(no, syarikat, hentaman, 20, 3.2 + 240 * 0.0002, 101.6))
            .ToArray();
        await HantarAsync(Fix(saksi, syarikatLain, hentaman.AddSeconds(20), 0, 3.2 + 240 * 0.0002 + 0.001, 101.6));
        await HantarAsync(jejak);

        var a = (await AmaranAsync(syarikat)).Single(x => x.Jenis == JenisAmaran.HentamanDisyaki);
        Assert.Equal("KRITIKAL", a.Tahap);
        Assert.NotNull(a.RakamanId);

        var m = await Pegawai().GetFromJsonAsync<MainSemula>($"/api/telematik/rakaman/{a.RakamanId}");
        Assert.Equal("GPS_HUB", m!.SumberSampel);
        Assert.Equal(hentaman.AddSeconds(-180), m.Dari);
        Assert.Equal(181, m.Sampel.Count);                      // 180 s before, the impact second, nothing after yet
        Assert.Contains(m.Amaran, x => x.Id == a.Id);
        var b = Assert.Single(m.Berdekatan);
        Assert.Equal(saksi, b.NoPendaftaran);
        Assert.InRange(b.JarakM, 50, 200);

        // Company users cannot open another company's recording.
        var lain = factory.ClientAs("op", [Peranan.PengendaliSyarikat], syarikatLain);
        Assert.Equal(HttpStatusCode.NotFound, (await lain.GetAsync($"/api/telematik/rakaman/{a.RakamanId}")).StatusCode);
    }

    [Fact]
    public async Task Peristiwa_penyedia_dinyahduplikasi_dan_rakaman_peranti_dimainkan_semula()
    {
        var (syarikat, no) = await SediaAsync();
        var masa = Kini().AddMinutes(-5);
        var idPeristiwa = Unik("EV-");
        PeristiwaMasuk[] peristiwa =
        [
            new(idPeristiwa, no, syarikat, "COLLISION", masa, 3.15, 101.7, 62, null, 3.1f, null, true),
            new(Unik("EV-"), no, syarikat, "IGNITION_ON", masa.AddMinutes(-30), 3.15, 101.7),
            new(Unik("EV-"), no, syarikat, "HARSH_BRAKE", masa.AddSeconds(-2), 3.15, 101.7, 70, null, 0.6f),
        ];

        var res = await Telematik().PostAsJsonAsync("/api/telematik/peristiwa", peristiwa);
        Assert.Equal(HttpStatusCode.Accepted, res.StatusCode);
        var h = await res.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(2, h.GetProperty("amaran").GetInt32());
        Assert.Equal(1, h.GetProperty("diabaikan").GetInt32());

        // Re-sending the same events creates nothing new.
        h = await (await Telematik().PostAsJsonAsync("/api/telematik/peristiwa", peristiwa)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(0, h.GetProperty("amaran").GetInt32());

        var amaran = await AmaranAsync(syarikat);
        var hentaman = amaran.Single(x => x.Jenis == JenisAmaran.Hentaman);
        Assert.Equal("klien-ujian", hentaman.Sumber); // the client id, as this client is not a registered provider
        Assert.NotNull(hentaman.RakamanId);
        Assert.Contains(amaran, x => x.Jenis == JenisAmaran.BrekKasar);

        // The device uploads 3 minutes of 1 Hz data for the same event: it joins the same recording.
        var sampel = Enumerable.Range(0, 200)
            .Select(s => new SampelMasuk(masa.AddSeconds(s - 190), 3.15, 101.7 - (190 - s) * 0.0002, 62, 270, 0.1f, 0f, 1f, s >= 188))
            .ToArray();
        res = await Telematik().PostAsJsonAsync("/api/telematik/rakaman", new RakamanMasuk(idPeristiwa, no, syarikat, masa, sampel));
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        Assert.Equal(hentaman.RakamanId, (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt64());

        var m = await Pegawai().GetFromJsonAsync<MainSemula>($"/api/telematik/rakaman/{hentaman.RakamanId}");
        Assert.Equal("PERANTI", m!.SumberSampel);
        Assert.Equal(190, m.Sampel.Count);                       // window starts 180 s before; data ends 9 s after
        Assert.True(m.Sampel[^1].Brek);
        Assert.Equal(1f, m.Sampel[0].PecutanZ);

        var senarai = await Pegawai().GetFromJsonAsync<List<RakamanRingkas>>($"/api/telematik/rakaman?syarikat={syarikat}");
        Assert.Equal(200, Assert.Single(senarai!).BilanganSampel);
    }

    [Fact]
    public async Task Rakaman_manual_hanya_pegawai_berkuasa_dan_diaudit()
    {
        var (syarikat, no) = await SediaAsync();
        var masuk = new RakamanManualMasuk(no.ToLowerInvariant(), DateTimeOffset.UtcNow.AddMinutes(-1), "Aduan awam: bas dipandu laju");

        var op = factory.ClientAs("op", [Peranan.PengendaliSyarikat], syarikat);
        Assert.Equal(HttpStatusCode.Forbidden, (await op.PostAsJsonAsync("/api/telematik/rakaman/manual", masuk)).StatusCode);

        var uppl = factory.ClientAs("uppl1", [Peranan.PegawaiUppl]);
        var res = await uppl.PostAsJsonAsync("/api/telematik/rakaman/manual", masuk);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        var id = (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt64();

        // The company user can view it (own vehicle) but not create one.
        var r = await op.GetFromJsonAsync<MainSemula>($"/api/telematik/rakaman/{id}");
        Assert.Equal("MANUAL", r!.Rakaman!.Punca);
        Assert.Equal("uppl1", r.Rakaman.DiciptaOleh);

        var audit = await Admin().GetFromJsonAsync<JsonElement>($"/api/pentadbiran/audit?tindakan=RAKAMAN_DIBUKA&sasaran={id}");
        Assert.Equal("uppl1", audit.GetProperty("rekod")[0].GetProperty("pelaku").GetString());

        Assert.Equal(HttpStatusCode.BadRequest,
            (await uppl.PostAsJsonAsync("/api/telematik/rakaman/manual", masuk with { NoPendaftaran = "TIADA999" })).StatusCode);
    }

    [Fact]
    public async Task Jejak_sejarah_ikut_skop_syarikat_dan_had_24_jam()
    {
        var (syarikat, no) = await SediaAsync();
        var t0 = DateTimeOffset.UtcNow.AddMinutes(-20);
        await HantarAsync(Enumerable.Range(0, 10).Select(i => Fix(no, syarikat, t0.AddMinutes(i), 40 + i)).ToArray());

        var q = $"/api/telematik/jejak?no={no}&dari={Uri.EscapeDataString(t0.AddMinutes(-1).ToString("O"))}&hingga={Uri.EscapeDataString(t0.AddMinutes(5).ToString("O"))}";
        var m = await Pegawai().GetFromJsonAsync<MainSemula>(q);
        Assert.Equal(6, m!.Sampel.Count);
        Assert.Equal(syarikat, m.SyarikatId);

        var lain = factory.ClientAs("op-lain", [Peranan.PengendaliSyarikat], "SYARIKAT-LAIN");
        Assert.Equal(HttpStatusCode.NotFound, (await lain.GetAsync(q)).StatusCode);

        var panjang = $"/api/telematik/jejak?no={no}&dari={Uri.EscapeDataString(t0.AddDays(-2).ToString("O"))}&hingga={Uri.EscapeDataString(t0.ToString("O"))}";
        Assert.Equal(HttpStatusCode.BadRequest, (await Pegawai().GetAsync(panjang)).StatusCode);
    }

    [Fact]
    public async Task Carian_kenderaan_berdekatan_ikut_radius_dan_zon()
    {
        var (syarikat, dekat) = await SediaAsync();
        var (_, jauh) = await SediaAsync();
        var masa = DateTimeOffset.UtcNow.AddMinutes(-2);
        await HantarAsync(Fix(dekat, syarikat, masa, 0, LatTbs, LonTbs), Fix(jauh, syarikat, masa, 0, 3.5, 101.9));

        var q = $"/api/telematik/berdekatan?lat={LatTbs + 0.001}&lon={LonTbs}&radius=300&masa={Uri.EscapeDataString(masa.ToString("O"))}";
        var hasil = await Pegawai().GetFromJsonAsync<List<KenderaanBerdekatan>>(q);
        Assert.Contains(hasil!, k => k.NoPendaftaran == dekat);
        Assert.DoesNotContain(hasil!, k => k.NoPendaftaran == jauh);

        var zonRes = await Admin().PostAsJsonAsync("/api/pentadbiran/zon", new ZonMasuk(Unik("Terminal "), JenisZon.Pemantauan, null, null, KotakTbs));
        var zon = (await zonRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        hasil = await Pegawai().GetFromJsonAsync<List<KenderaanBerdekatan>>($"/api/telematik/berdekatan?zon={zon}&masa={Uri.EscapeDataString(masa.ToString("O"))}");
        Assert.Contains(hasil!, k => k.NoPendaftaran == dekat);
        Assert.DoesNotContain(hasil!, k => k.NoPendaftaran == jauh);
    }

    // ------------------------------------------------------------------ REST pull

    [Fact]
    public async Task Tarik_daripada_penyedia_dengan_kursor_peristiwa_dan_rakaman()
    {
        var (syarikat, no) = await SediaAsync(had: 60);
        var res = await Admin().PostAsJsonAsync("/api/pentadbiran/penyedia",
            new PenyediaMasuk("palsu", "Telematik Palsu Sdn Bhd", null, "https://palsu.test/pmhs/v1", "https://palsu.test/oauth/token", "apad-pmhs", 30));
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);

        var p = factory.Penyedia;
        p.Kenderaan.Add(new { providerVehicleRef = "dev-1", registrationNo = no[..3].ToLowerInvariant() + " " + no[3..], operatorSsmNo = "1", deviceInstalledAt = DateTimeOffset.UtcNow, status = "ACTIVE" });
        var t0 = DateTimeOffset.UtcNow.AddMinutes(-5);
        p.HalamanKedudukan.Enqueue(
        [
            new { providerVehicleRef = "dev-1", recordedAt = t0, lat = 3.1, lon = 101.6, speedKmh = 70, headingDeg = 10, engineStatus = "ON" },
            new { providerVehicleRef = "dev-1", recordedAt = t0.AddSeconds(30), lat = 3.11, lon = 101.6, speedKmh = 75, headingDeg = 10, engineStatus = "ON" },
        ]);
        p.HalamanKedudukan.Enqueue(
        [
            new { providerVehicleRef = "dev-1", recordedAt = t0.AddSeconds(60), lat = 3.12, lon = 101.6, speedKmh = 0, headingDeg = 10, engineStatus = "IDLE" },
            new { providerVehicleRef = "tidak-dikenali", recordedAt = t0, lat = 3.1, lon = 101.6, speedKmh = 10, engineStatus = "ON" },
        ]);
        p.HalamanPeristiwa.Enqueue(
        [
            new { eventId = "ev-1", providerVehicleRef = "dev-1", type = "COLLISION", occurredAt = t0.AddSeconds(59), lat = 3.12, lon = 101.6, speedKmh = 40, hasRecording = true },
        ]);
        p.Rakaman["ev-1"] = null; // still uploading on the first pull

        var h = await (await Admin().PostAsync("/api/pentadbiran/penyedia/palsu/tarik", null)).Content.ReadFromJsonAsync<HasilTarik>();
        Assert.Equal(new HasilTarik(3, 1, 2, 0, 1), h); // overspeed (70/75 over 60 for 30 s) + collision; 0 recordings yet
        Assert.Equal(1, p.TokenDikeluarkan);
        Assert.Contains(p.Permintaan, r => r.Contains("/positions?limit=1000&cursor=k", StringComparison.Ordinal)); // second page used the cursor

        p.Rakaman["ev-1"] = new
        {
            eventId = "ev-1",
            providerVehicleRef = "dev-1",
            impactAt = t0.AddSeconds(59),
            samples = Enumerable.Range(0, 181).Select(s => new { t = t0.AddSeconds(s - 121), lat = 3.1, lon = 101.6, speedKmh = 40, brake = false }).ToArray(),
        };
        h = await (await Admin().PostAsync("/api/pentadbiran/penyedia/palsu/tarik", null)).Content.ReadFromJsonAsync<HasilTarik>();
        Assert.Equal(new HasilTarik(0, 0, 0, 1, 0), h);
        Assert.Equal(1, p.TokenDikeluarkan); // token reused until it expires

        var amaran = await AmaranAsync(syarikat);
        Assert.Contains(amaran, a => a.Jenis == JenisAmaran.LajuBerlebihan && a.Sumber == "PMHS");
        var hentaman = amaran.Single(a => a.Jenis == JenisAmaran.Hentaman);
        Assert.Equal("palsu", hentaman.Sumber);
        var m = await Pegawai().GetFromJsonAsync<MainSemula>($"/api/telematik/rakaman/{hentaman.RakamanId}");
        Assert.Equal("PERANTI", m!.SumberSampel);

        var penyedia = await Admin().GetFromJsonAsync<List<Penyedia>>("/api/pentadbiran/penyedia");
        var baris = penyedia!.Single(x => x.Kod == "palsu");
        Assert.Equal(3, baris.RekodSejamLepas);
        Assert.Null(baris.RalatTarik);
        Assert.NotNull(baris.TerakhirTarikOk);

        await using var conn = new NpgsqlConnection(factory.ConnectionString);
        Assert.Equal("IDLE", await conn.ExecuteScalarAsync<string>(
            "SELECT status_enjin FROM telematik.kedudukan WHERE no_pendaftaran = @no ORDER BY masa DESC LIMIT 1", new { no }));
    }

    [Fact]
    public async Task Tarik_gagal_direkod_pada_penyedia()
    {
        Assert.Equal(HttpStatusCode.Created, (await Admin().PostAsJsonAsync("/api/pentadbiran/penyedia",
            new PenyediaMasuk("tanpa-rahsia", "Penyedia Tanpa Rahsia", null, "https://palsu.test/pmhs/v1", "https://palsu.test/oauth/token", "x", 30))).StatusCode);
        var res = await Admin().PostAsync("/api/pentadbiran/penyedia/tanpa-rahsia/tarik", null);
        Assert.Equal(HttpStatusCode.BadGateway, res.StatusCode);
        var baris = (await Admin().GetFromJsonAsync<List<Penyedia>>("/api/pentadbiran/penyedia"))!.Single(x => x.Kod == "tanpa-rahsia");
        Assert.Contains("RahsiaPenyedia", baris.RalatTarik, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.BadRequest, (await Admin().PostAsJsonAsync("/api/pentadbiran/penyedia",
            new PenyediaMasuk("Kod Salah", "X", null, "ftp://x", null, null, 5))).StatusCode);
    }

    // ------------------------------------------------------------------ MQTT message handling (broker test in PelangganMqttTests)

    [Fact]
    public async Task Mesej_mqtt_guna_topik_untuk_penyedia_dan_kenderaan()
    {
        var (syarikat, no) = await SediaAsync();
        var mqtt = factory.Services.GetRequiredService<PelangganMqtt>();
        var muatan = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new[]
        {
            new { masa = DateTimeOffset.UtcNow.AddSeconds(-20), latitud = 3.1, longitud = 101.6, kelajuanKmj = 50, noPendaftaran = "LAIN123" },
            new { masa = DateTimeOffset.UtcNow.AddSeconds(-10), latitud = 3.1, longitud = 101.6, kelajuanKmj = 55, noPendaftaran = "" },
        }, JsonSerializerOptions.Web));

        Assert.Null(await mqtt.TerimaAsync($"pmhs/telematik/tiada-daftar/{no}", muatan, default));

        Assert.Equal(HttpStatusCode.Created, (await Admin().PostAsJsonAsync("/api/pentadbiran/penyedia",
            new PenyediaMasuk("mqtt-ujian", "Penyedia MQTT", null, null, null, null))).StatusCode);
        var h = await mqtt.TerimaAsync($"pmhs/telematik/mqtt-ujian/{no}", muatan, default);
        Assert.Equal(2, h!.Diterima);

        await using var conn = new NpgsqlConnection(factory.ConnectionString);
        var rows = (await conn.QueryAsync<(string No, string Syarikat, string Sumber)>(
            "SELECT no_pendaftaran, syarikat_id, sumber FROM telematik.kedudukan WHERE sumber = 'mqtt-ujian'")).ToList();
        Assert.Equal(2, rows.Count);
        Assert.All(rows, r => Assert.Equal((no, syarikat, "mqtt-ujian"), r)); // topic vehicle wins; company from the register
    }

    [Fact]
    public async Task Penyedia_berdaftar_jadi_sumber_bagi_data_rest()
    {
        Assert.Equal(HttpStatusCode.Created, (await Admin().PostAsJsonAsync("/api/pentadbiran/penyedia",
            new PenyediaMasuk("tolak-ujian", "Penyedia REST", "klien-ujian-lain", null, null, null))).StatusCode);
        // Duplicate Keycloak client on another provider is refused.
        var res = await Admin().PostAsJsonAsync("/api/pentadbiran/penyedia", new PenyediaMasuk("tolak-dua", "Penyedia Dua", "klien-ujian-lain", null, null, null));
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);

        await using var conn = new NpgsqlConnection(factory.ConnectionString);
        await conn.OpenAsync();
        Assert.Equal("tolak-ujian", await PemprosesTelematik.SumberAsync(conn, "klien-ujian-lain", default));
        Assert.Equal("klien-x", await PemprosesTelematik.SumberAsync(conn, "klien-x", default));
    }
}
