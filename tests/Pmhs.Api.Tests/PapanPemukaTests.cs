using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Pmhs.Api.Auth;
using Pmhs.Api.PapanPemuka;
using Pmhs.Api.Pentadbiran;
using Pmhs.Api.Telematik;

namespace Pmhs.Api.Tests;

public sealed class PapanPemukaTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private HttpClient Admin() => factory.ClientAs("pentadbir", [Peranan.PentadbirSistem]);
    private HttpClient Pegawai() => factory.ClientAs("bppp", [Peranan.PegawaiBppp]);
    private HttpClient Telematik() => factory.ClientAs("penyedia", [Peranan.SistemTelematik]);

    private static string Unik(string awalan) => $"{awalan}{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}";

    /// <summary>A fresh company with one registered vehicle (limit 80 km/h).</summary>
    private async Task<(string Syarikat, string No)> SediaAsync()
    {
        var syarikat = Unik("P-");
        var no = Unik("V");
        Assert.Equal(HttpStatusCode.Created,
            (await Admin().PostAsJsonAsync("/api/pentadbiran/syarikat", new SyarikatMasuk(syarikat, "Syarikat Papan", null))).StatusCode);
        Assert.Equal(HttpStatusCode.Created,
            (await Admin().PostAsJsonAsync("/api/pentadbiran/kenderaan", new KenderaanMasuk(no, syarikat, "BAS_EKSPRES", 80))).StatusCode);
        return (syarikat, no);
    }

    private async Task<JsonElement> HantarAsync(params KedudukanMasuk[] k)
    {
        var res = await Telematik().PostAsJsonAsync("/api/telematik/kedudukan", k);
        Assert.Equal(HttpStatusCode.Accepted, res.StatusCode);
        return await res.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static KedudukanMasuk Fix(string no, string syarikat, float laju, DateTimeOffset? masa = null) =>
        new(masa ?? DateTimeOffset.UtcNow, no, syarikat, 3.1, 101.6, laju, 90f);

    [Fact]
    public async Task Laju_berlebihan_cetus_satu_amaran_dan_senyap_dalam_tempoh()
    {
        var (syarikat, no) = await SediaAsync();

        // Fixes 10 s apart: overspeed needs amaran.tempoh_laju_berterusan_saat (10 s), and gaps above
        // amaran.selang_maks_kasar_saat (5 s) keep the speed changes from counting as harsh acceleration.
        var t0 = DateTimeOffset.UtcNow.AddMinutes(-2);
        Assert.Equal(0, (await HantarAsync(Fix(no, syarikat, 79, t0))).GetProperty("amaran").GetInt32());
        Assert.Equal(1, (await HantarAsync(Fix(no, syarikat, 95, t0.AddSeconds(10)), Fix(no, syarikat, 120, t0.AddSeconds(20)))).GetProperty("amaran").GetInt32());
        Assert.Equal(0, (await HantarAsync(Fix(no, syarikat, 130, t0.AddSeconds(30)))).GetProperty("amaran").GetInt32());

        var amaran = await Pegawai().GetFromJsonAsync<List<Amaran>>($"/api/amaran?syarikat={syarikat}");
        var a = Assert.Single(amaran!);
        Assert.Equal("LAJU_BERLEBIHAN", a.Jenis);
        Assert.Equal(120f, a.Nilai);   // the worst fix of the episode so far
        Assert.Equal(80f, a.Had);      // the vehicle's own limit
        Assert.Equal("KRITIKAL", a.Tahap); // 30+ km/h over
    }

    [Fact]
    public async Task Kenderaan_tidak_berdaftar_guna_had_parameter()
    {
        var syarikat = Unik("U-");
        var no = Unik("X");
        var t0 = DateTimeOffset.UtcNow.AddMinutes(-1);
        Assert.Equal(0, (await HantarAsync(Fix(no, syarikat, 90, t0))).GetProperty("amaran").GetInt32());
        Assert.Equal(1, (await HantarAsync(Fix(no, syarikat, 91, t0.AddSeconds(10)), Fix(no, syarikat, 92, t0.AddSeconds(20)))).GetProperty("amaran").GetInt32());
    }

    [Fact]
    public async Task Papan_pemuka_kira_status_dan_tapis_syarikat()
    {
        var (syarikat, bergerak) = await SediaAsync();
        var berhenti = Unik("B");
        var senyap = Unik("S");
        var tanpaData = Unik("N");
        foreach (var no in new[] { berhenti, senyap, tanpaData })
        {
            await Admin().PostAsJsonAsync("/api/pentadbiran/kenderaan", new KenderaanMasuk(no, syarikat, "BAS_HENTI", null));
        }
        await HantarAsync(
            Fix(bergerak, syarikat, 60),
            Fix(berhenti, syarikat, 0),
            Fix(senyap, syarikat, 40, DateTimeOffset.UtcNow.AddHours(-2)));
        var luar = Unik("L");
        await HantarAsync(Fix(luar, syarikat, 10)); // sends data but is not registered

        var data = await Pegawai().GetFromJsonAsync<PapanPemukaData>($"/api/papan-pemuka?syarikat={syarikat.ToLowerInvariant()}");
        Assert.All(data!.Kenderaan, k => Assert.Equal(syarikat, k.SyarikatId));
        string Status(string no) => data.Kenderaan.Single(k => k.NoPendaftaran == no).Status;
        Assert.Equal(StatusKenderaan.Bergerak, Status(bergerak));
        Assert.Equal(StatusKenderaan.Berhenti, Status(berhenti));
        Assert.Equal(StatusKenderaan.TiadaIsyarat, Status(senyap));
        Assert.Equal(StatusKenderaan.TiadaIsyarat, Status(tanpaData));
        Assert.False(data.Kenderaan.Single(k => k.NoPendaftaran == luar).Berdaftar);
        Assert.Equal(5, data.Ringkasan.JumlahKenderaan);
        Assert.Equal(2, data.Ringkasan.Bergerak);
        Assert.Equal(1, data.Ringkasan.TidakBerdaftar);
    }

    [Fact]
    public async Task Pengendali_hanya_nampak_dan_akui_amaran_syarikat_sendiri()
    {
        var (a, noA) = await SediaAsync();
        var (b, noB) = await SediaAsync();
        var t0 = DateTimeOffset.UtcNow.AddMinutes(-1);
        await HantarAsync(Fix(noA, a, 100, t0), Fix(noB, b, 100, t0), Fix(noA, a, 100, t0.AddSeconds(10)), Fix(noB, b, 100, t0.AddSeconds(10)));

        var opA = factory.ClientAs("opA", [Peranan.PengendaliSyarikat], a);
        // ?syarikat= is ignored for company users: they are pinned to their own company.
        var data = await opA.GetFromJsonAsync<PapanPemukaData>($"/api/papan-pemuka?syarikat={b}");
        Assert.All(data!.Kenderaan, k => Assert.Equal(a, k.SyarikatId));
        Assert.All(data.Amaran, x => Assert.Equal(a, x.SyarikatId));

        var semua = await Pegawai().GetFromJsonAsync<List<Amaran>>("/api/amaran?had=500");
        var amaranA = semua!.Single(x => x.NoPendaftaran == noA);
        var amaranB = semua!.Single(x => x.NoPendaftaran == noB);

        Assert.Equal(HttpStatusCode.NotFound, (await opA.PostAsync($"/api/amaran/{amaranB.Id}/akui", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await opA.PostAsync($"/api/amaran/{amaranA.Id}/akui", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await opA.PostAsync($"/api/amaran/{amaranA.Id}/akui", null)).StatusCode);

        var selepas = await Pegawai().GetFromJsonAsync<List<Amaran>>($"/api/amaran?syarikat={a}&semua=true");
        var diakui = selepas!.Single(x => x.Id == amaranA.Id);
        Assert.Equal("opA", diakui.DiakuiOleh);
        Assert.NotNull(diakui.DiakuiPada);

        var audit = await Admin().GetFromJsonAsync<JsonElement>($"/api/pentadbiran/audit?tindakan=AMARAN_DIAKUI&sasaran={amaranA.Id}");
        Assert.Equal("opA", Assert.Single(audit.GetProperty("rekod").EnumerateArray()).GetProperty("pelaku").GetString());
    }

    [Fact]
    public async Task Penyedia_telematik_tidak_boleh_baca_papan_pemuka()
    {
        Assert.Equal(HttpStatusCode.Forbidden, (await Telematik().GetAsync("/api/papan-pemuka")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await factory.ClientAs("opX", [Peranan.PengendaliSyarikat]).GetAsync("/api/papan-pemuka")).StatusCode);
    }
}
