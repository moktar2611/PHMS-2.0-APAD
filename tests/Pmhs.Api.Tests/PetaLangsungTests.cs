using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Pmhs.Api.Auth;
using Pmhs.Api.Pentadbiran;
using Pmhs.Api.PetaLangsung;
using Pmhs.Api.Telematik;

namespace Pmhs.Api.Tests;

/// <summary>Peta penjejakan langsung: snapshot, Server-Sent Events push, details and the playback range setting.</summary>
public sealed class PetaLangsungTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private HttpClient Admin() => factory.ClientAs("pentadbir", [Peranan.PentadbirSistem]);
    private HttpClient Pegawai() => factory.ClientAs("bppp", [Peranan.PegawaiBppp]);
    private HttpClient Operator(string syarikat) => factory.ClientAs("op-" + syarikat, [Peranan.PengendaliSyarikat], syarikat);
    private HttpClient Telematik() => factory.ClientAs("penyedia", [Peranan.SistemTelematik]);

    private static string Unik(string awalan) => $"{awalan}{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}";

    private async Task<(string Syarikat, string No)> SediaAsync(string mod = "BAS_EKSPRES")
    {
        var syarikat = Unik("L-");
        var no = Unik("PL");
        Assert.Equal(HttpStatusCode.Created,
            (await Admin().PostAsJsonAsync("/api/pentadbiran/syarikat", new SyarikatMasuk(syarikat, "Syarikat Peta " + syarikat, null))).StatusCode);
        Assert.Equal(HttpStatusCode.Created,
            (await Admin().PostAsJsonAsync("/api/pentadbiran/kenderaan", new KenderaanMasuk(no, syarikat, mod, 80))).StatusCode);
        return (syarikat, no);
    }

    private async Task HantarAsync(string no, string syarikat, double lat, double lon, float laju, DateTimeOffset masa)
    {
        var res = await Telematik().PostAsJsonAsync("/api/telematik/kedudukan", new[] { new KedudukanMasuk(masa, no, syarikat, lat, lon, laju, 45f) });
        Assert.Equal(HttpStatusCode.Accepted, res.StatusCode);
    }

    [Fact]
    public async Task Snapshot_bawa_tetapan_pilihan_dan_skop_syarikat()
    {
        var (a, noA) = await SediaAsync();
        var (b, noB) = await SediaAsync("BARANGAN");
        await HantarAsync(noA, a, 3.15, 101.70, 42, DateTimeOffset.UtcNow.AddSeconds(-5));
        await HantarAsync(noB, b, 3.16, 101.71, 0, DateTimeOffset.UtcNow.AddSeconds(-5));

        var semua = await Pegawai().GetFromJsonAsync<DataPetaLangsung>("/api/peta-langsung", Json);
        Assert.NotNull(semua);
        Assert.Equal(2, semua.Tetapan.SelangTolakSaat);       // V0012 defaults
        Assert.Equal(24, semua.Tetapan.JulatMainSemulaMaksJam);
        Assert.True(semua.Tetapan.Kluster);
        Assert.Contains(semua.Mod, m => m.Kod == "BARANGAN");
        Assert.Contains(semua.Syarikat, s => s.Kod == a);
        var va = Assert.Single(semua.Kenderaan, k => k.No == noA);
        Assert.Equal("BAS_EKSPRES", va.Mod);
        Assert.Equal(42f, va.Laju);
        Assert.Equal(45f, va.Arah);
        Assert.Contains(semua.Kenderaan, k => k.No == noB);

        // A company user sees only its own company, also in the company filter list.
        var op = await Operator(a).GetFromJsonAsync<DataPetaLangsung>("/api/peta-langsung", Json);
        Assert.All(op!.Kenderaan, k => Assert.Equal(a, k.Syarikat));
        Assert.Contains(op.Kenderaan, k => k.No == noA);
        Assert.Equal([a], op.Syarikat.Select(s => s.Kod));

        // Settings are admin-editable: the snapshot follows Parameter sistem.
        Assert.Equal(HttpStatusCode.OK, (await Admin().PutAsJsonAsync($"/api/pentadbiran/parameter/{KunciPetaLangsung.MinitJejak}", new ParameterMasuk(30m))).StatusCode);
        var lepas = await Pegawai().GetFromJsonAsync<DataPetaLangsung>("/api/peta-langsung", Json);
        Assert.Equal(30, lepas!.Tetapan.MinitJejak);
        await Admin().PutAsJsonAsync($"/api/pentadbiran/parameter/{KunciPetaLangsung.MinitJejak}", new ParameterMasuk(15m));
    }

    [Fact]
    public async Task Butiran_kenderaan_dan_404_bagi_syarikat_lain()
    {
        var (a, noA) = await SediaAsync();
        var (b, _) = await SediaAsync();
        await HantarAsync(noA, a, 3.15, 101.70, 55, DateTimeOffset.UtcNow.AddSeconds(-3));

        var d = await Pegawai().GetFromJsonAsync<ButiranKenderaanLangsung>($"/api/peta-langsung/kenderaan/{noA.ToLowerInvariant()}", Json);
        Assert.NotNull(d);
        Assert.Equal(noA, d.No);
        Assert.Equal(a, d.Syarikat);
        Assert.Equal(80, d.HadLajuKmj);
        Assert.Equal(55f, d.Laju);
        Assert.Null(d.Pemandu);

        Assert.Equal(HttpStatusCode.OK, (await Operator(a).GetAsync($"/api/peta-langsung/kenderaan/{noA}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Operator(b).GetAsync($"/api/peta-langsung/kenderaan/{noA}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Pegawai().GetAsync("/api/peta-langsung/kenderaan/TIADA999")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Telematik().GetAsync("/api/peta-langsung")).StatusCode);
    }

    [Fact]
    public async Task Strim_hantar_snapshot_kemudian_kedudukan_baharu_mengikut_skop()
    {
        var (a, noA) = await SediaAsync();
        var (b, noB) = await SediaAsync();

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        using var pegawai = await BukaStrimAsync(Pegawai(), cts.Token);
        using var operatorB = await BukaStrimAsync(Operator(b), cts.Token);

        var pertama = await pegawai.SeterusnyaAsync(cts.Token);
        Assert.Equal("snapshot", pertama.Jenis);
        Assert.Equal("snapshot", (await operatorB.SeterusnyaAsync(cts.Token)).Jenis);

        await HantarAsync(noA, a, 3.20, 101.60, 61, DateTimeOffset.UtcNow);

        var k = await pegawai.TungguKedudukanAsync(noA, cts.Token);
        Assert.Equal(61f, k.Laju);
        Assert.Equal(3.20, k.Lat, 5);

        // The other company's stream gets B's fix but never A's.
        await HantarAsync(noB, b, 3.21, 101.61, 10, DateTimeOffset.UtcNow);
        var kb = await operatorB.TungguKedudukanAsync(noB, cts.Token);
        Assert.Equal(b, kb.Syarikat);
        Assert.DoesNotContain(operatorB.Dilihat, x => x.No == noA);
    }

    [Fact]
    public async Task Julat_main_semula_ikut_parameter()
    {
        var (a, noA) = await SediaAsync();
        await HantarAsync(noA, a, 3.15, 101.70, 30, DateTimeOffset.UtcNow.AddMinutes(-1));
        var hingga = DateTimeOffset.UtcNow;
        string Url(int jam) => $"/api/telematik/jejak?no={noA}&dari={Uri.EscapeDataString(hingga.AddHours(-jam).ToString("O"))}&hingga={Uri.EscapeDataString(hingga.ToString("O"))}";

        Assert.Equal(HttpStatusCode.BadRequest, (await Pegawai().GetAsync(Url(30))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Admin().PutAsJsonAsync($"/api/pentadbiran/parameter/{KunciPetaLangsung.JulatMainSemulaMaksJam}", new ParameterMasuk(48m))).StatusCode);
        try
        {
            Assert.Equal(HttpStatusCode.OK, (await Pegawai().GetAsync(Url(30))).StatusCode);
        }
        finally
        {
            await Admin().PutAsJsonAsync($"/api/pentadbiran/parameter/{KunciPetaLangsung.JulatMainSemulaMaksJam}", new ParameterMasuk(24m));
        }
    }

    // ------------------------------------------------------------------ SSE reader

    private static async Task<PembacaStrim> BukaStrimAsync(HttpClient http, CancellationToken ct)
    {
        var req = new HttpRequestMessage(HttpMethod.Get, "/api/peta-langsung/strim");
        var res = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.StartsWith("text/event-stream", res.Content.Headers.ContentType?.ToString());
        return new PembacaStrim(res, new StreamReader(await res.Content.ReadAsStreamAsync(ct)));
    }

    private sealed class PembacaStrim(HttpResponseMessage res, StreamReader pembaca) : IDisposable
    {
        public List<KedudukanLangsung> Dilihat { get; } = [];

        public async Task<(string Jenis, string Data)> SeterusnyaAsync(CancellationToken ct)
        {
            string? jenis = null;
            var data = new System.Text.StringBuilder();
            while (true)
            {
                var baris = await pembaca.ReadLineAsync(ct) ?? throw new EndOfStreamException();
                if (baris.Length == 0)
                {
                    if (jenis is not null) return (jenis, data.ToString());
                    continue;
                }
                if (baris.StartsWith("event: ", StringComparison.Ordinal)) jenis = baris[7..];
                else if (baris.StartsWith("data: ", StringComparison.Ordinal)) data.Append(baris[6..]);
            }
        }

        public async Task<KedudukanLangsung> TungguKedudukanAsync(string no, CancellationToken ct)
        {
            while (true)
            {
                var (jenis, data) = await SeterusnyaAsync(ct);
                if (jenis != "kedudukan") continue;
                var senarai = JsonSerializer.Deserialize<List<KedudukanLangsung>>(data, Json)!;
                Dilihat.AddRange(senarai);
                var k = senarai.FirstOrDefault(x => x.No == no);
                if (k is not null) return k;
            }
        }

        public void Dispose()
        {
            pembaca.Dispose();
            res.Dispose();
        }
    }

    [Fact]
    public async Task Peta_haba_insiden_ikut_skop_dan_jenis()
    {
        var (a, noA) = await SediaAsync();
        var (b, _) = await SediaAsync();
        // 130 km/j for a minute in an 80 km/j vehicle raises LAJU_BERLEBIHAN at the second fix's location.
        await HantarAsync(noA, a, 3.165, 101.715, 130, DateTimeOffset.UtcNow.AddSeconds(-64));
        await HantarAsync(noA, a, 3.17, 101.72, 130, DateTimeOffset.UtcNow.AddSeconds(-4));

        DataHaba? semua = null;
        for (var i = 0; i < 40 && (semua is null || !semua.Titik.Any(t => Math.Abs(t[0] - 101.72) < 1e-6)); i++)
        {
            if (i > 0) await Task.Delay(250);
            semua = await Pegawai().GetFromJsonAsync<DataHaba>("/api/peta-langsung/haba", Json);
        }
        Assert.NotNull(semua);
        Assert.Equal(24, semua.Jam);                    // V0013 default
        var t = Assert.Single(semua.Titik, t => Math.Abs(t[0] - 101.72) < 1e-6 && Math.Abs(t[1] - 3.17) < 1e-6);
        Assert.Equal("LAJU_BERLEBIHAN", semua.Jenis[(int)t[2]].Kod);
        Assert.Equal("Laju berlebihan", semua.Jenis[(int)t[2]].Nama);

        var hanyaLaju = await Pegawai().GetFromJsonAsync<DataHaba>("/api/peta-langsung/haba?jenis=laju_berlebihan&jam=2", Json);
        Assert.Equal(2, hanyaLaju!.Jam);
        Assert.All(hanyaLaju.Titik, x => Assert.Equal("LAJU_BERLEBIHAN", hanyaLaju.Jenis[(int)x[2]].Kod));
        Assert.Contains(hanyaLaju.Titik, x => Math.Abs(x[0] - 101.72) < 1e-6);

        // Another company's operator does not see company A's incidents.
        var opB = await Operator(b).GetFromJsonAsync<DataHaba>("/api/peta-langsung/haba", Json);
        Assert.DoesNotContain(opB!.Titik, x => Math.Abs(x[0] - 101.72) < 1e-6 && Math.Abs(x[1] - 3.17) < 1e-6);

        var snap = await Pegawai().GetFromJsonAsync<DataPetaLangsung>("/api/peta-langsung", Json);
        Assert.Equal(24, snap!.Tetapan.HabaJam);
        Assert.Equal(30, snap.Tetapan.KioskSelangSaat);
        Assert.True(snap.Tetapan.KioskKekalAktif);
    }

    [Fact]
    public async Task Eksport_jejak_gpx_dan_kml_diaudit_dan_ikut_skop()
    {
        var (a, noA) = await SediaAsync();
        var (b, _) = await SediaAsync();
        var mula = DateTimeOffset.UtcNow.AddMinutes(-10);
        await HantarAsync(noA, a, 3.10, 101.60, 30, mula.AddMinutes(1));
        await HantarAsync(noA, a, 3.11, 101.61, 35, mula.AddMinutes(2));
        var q = $"no={noA}&dari={Uri.EscapeDataString(mula.ToString("o"))}&hingga={Uri.EscapeDataString(DateTimeOffset.UtcNow.ToString("o"))}";

        var gpx = await Pegawai().GetAsync("/api/peta-langsung/eksport?" + q);
        Assert.Equal(HttpStatusCode.OK, gpx.StatusCode);
        Assert.Equal("application/gpx+xml", gpx.Content.Headers.ContentType?.MediaType);
        var teks = await gpx.Content.ReadAsStringAsync();
        Assert.Contains("<gpx version=\"1.1\"", teks);
        Assert.Contains("<trkpt lat=\"3.1\" lon=\"101.6\">", teks);
        Assert.Contains("<trkpt lat=\"3.11\" lon=\"101.61\">", teks);
        Assert.Contains(".gpx", gpx.Content.Headers.ContentDisposition?.FileName ?? "");

        var kml = await Operator(a).GetAsync("/api/peta-langsung/eksport?" + q + "&format=kml");
        Assert.Equal(HttpStatusCode.OK, kml.StatusCode);
        var k = await kml.Content.ReadAsStringAsync();
        Assert.Contains("<gx:coord>101.61 3.11 0</gx:coord>", k);
        Assert.Equal(2, k.Split("<when>").Length - 1);

        Assert.Equal(HttpStatusCode.NotFound, (await Operator(b).GetAsync("/api/peta-langsung/eksport?" + q)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Pegawai().GetAsync("/api/peta-langsung/eksport?" + q + "&format=shp")).StatusCode);
        var jauh = $"no={noA}&dari={Uri.EscapeDataString(DateTimeOffset.UtcNow.AddDays(-3).ToString("o"))}&hingga={Uri.EscapeDataString(DateTimeOffset.UtcNow.ToString("o"))}";
        Assert.Equal(HttpStatusCode.BadRequest, (await Pegawai().GetAsync("/api/peta-langsung/eksport?" + jauh)).StatusCode);

        var audit = await Admin().GetStringAsync($"/api/pentadbiran/audit?tindakan=EKSPORT_JEJAK&sasaran={noA}");
        Assert.Contains("EKSPORT_JEJAK", audit);
        Assert.Contains("kml", audit);
    }
}
