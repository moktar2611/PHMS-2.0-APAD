using Pmhs.Api.Telematik;

namespace Pmhs.Api.Tests;

/// <summary>Rules of the exceptional trigger engine, without a database.</summary>
public class EnjinPencetusTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 19, 0, 0, 0, TimeSpan.Zero);
    private static readonly TetapanEnjin Lalai = new();
    private static readonly IReadOnlyDictionary<int, ZonInfo> TiadaZon = new Dictionary<int, ZonInfo>();

    private static KeadaanKenderaan Baru() => new() { NoPendaftaran = "WXY1234" };

    private static KedudukanMasuk Fix(double saat, float laju, float? arah = 90, double lat = 3.1, double lon = 101.6) =>
        new(T0.AddSeconds(saat), "WXY1234", "SYK001", lat, lon, laju, arah);

    private static List<AmaranBaharu> Jalan(KeadaanKenderaan s, IEnumerable<KedudukanMasuk> fixes, float had = 80,
        TetapanEnjin? t = null, Func<KedudukanMasuk, IReadOnlyList<ZonInfo>>? zon = null, IReadOnlyDictionary<int, ZonInfo>? semua = null) =>
        fixes.SelectMany(k => EnjinPencetus.Nilai(s, k, had, zon?.Invoke(k) ?? [], semua ?? TiadaZon, t ?? Lalai)).ToList();

    [Fact]
    public void Laju_mesti_berterusan_sebelum_amaran()
    {
        var s = Baru();
        // A single 30 s spike is ignored when it is the only fix over the limit.
        Assert.Empty(Jalan(s, [Fix(0, 70), Fix(30, 120), Fix(60, 70)]));

        var a = Assert.Single(Jalan(s, [Fix(90, 90), Fix(95, 100), Fix(100, 95), Fix(130, 110)]));
        Assert.Equal(JenisAmaran.LajuBerlebihan, a.Jenis);
        Assert.Equal(T0.AddSeconds(100), a.Masa);   // 10 s after the episode began
        Assert.Equal(100f, a.Nilai);                // worst so far
        Assert.Equal("TINGGI", a.Tahap);
    }

    [Fact]
    public void Laju_episod_baharu_dalam_tempoh_senyap_tidak_diamaran()
    {
        var s = Baru();
        var t = Lalai with { LajuBerterusanSaat = 0, SenyapLajuMinit = 5 };
        Assert.Single(Jalan(s, [Fix(0, 100)], t: t));
        Assert.Empty(Jalan(s, [Fix(60, 50), Fix(120, 100)], t: t));      // new episode, 2 min later: quiet
        Assert.Single(Jalan(s, [Fix(400, 50), Fix(420, 100)], t: t));    // 7 min later: alert again
    }

    [Fact]
    public void Had_laju_zon_lebih_rendah_digunakan()
    {
        var zon = new ZonInfo(7, "Terminal Bersepadu Selatan", JenisZon.Pemantauan, 30);
        var s = Baru();
        var a = Assert.Single(Jalan(s, [Fix(0, 40), Fix(20, 45)], had: 90, zon: _ => [zon], semua: new Dictionary<int, ZonInfo> { [7] = zon }));
        Assert.Equal(30f, a.Had);
        Assert.Contains("Terminal Bersepadu Selatan", a.Mesej, StringComparison.Ordinal);
    }

    [Fact]
    public void Brek_kasar_pecutan_kasar_dan_hentaman_dikira_daripada_gps_kerap()
    {
        var s = Baru();
        var a = Jalan(s, [Fix(0, 60), Fix(1, 40)], had: 120);   // -20 km/h in 1 s = 0.57 g
        Assert.Equal(JenisAmaran.BrekKasar, Assert.Single(a).Jenis);

        a = Jalan(s, [Fix(10, 40), Fix(11, 55)], had: 120);     // +15 km/h in 1 s = 0.42 g
        Assert.Equal(JenisAmaran.PecutanKasar, Assert.Single(a).Jenis);

        a = Jalan(s, [Fix(20, 90), Fix(21, 40)], had: 120);     // -50 km/h in 1 s = 1.4 g
        var h = Assert.Single(a);
        Assert.Equal(JenisAmaran.HentamanDisyaki, h.Jenis);
        Assert.True(h.BukaRakaman);
        Assert.Equal("KRITIKAL", h.Tahap);
    }

    [Fact]
    public void Peristiwa_kasar_tidak_dikira_jika_selang_gps_jarang()
    {
        var s = Baru();
        Assert.Empty(Jalan(s, [Fix(0, 90), Fix(30, 0)], had: 120)); // 30 s apart: cannot tell harsh from gentle
    }

    [Fact]
    public void Belokan_kasar_daripada_perubahan_arah()
    {
        var s = Baru();
        // 50 km/h, 30 degrees in 1 s: 13.9 m/s * 0.524 rad/s = 7.3 m/s² = 0.74 g sideways.
        var a = Assert.Single(Jalan(s, [Fix(0, 50, 0), Fix(1, 50, 30)], had: 120));
        Assert.Equal(JenisAmaran.BelokanKasar, a.Jenis);
        // Wrapping through north counts as 20 degrees, not 340.
        Assert.Empty(Jalan(s, [Fix(100, 20, 350), Fix(102, 20, 10)], had: 120));
    }

    [Fact]
    public void Peristiwa_kasar_jenis_sama_ditahan_dalam_tempoh_senyap()
    {
        var s = Baru();
        Assert.Single(Jalan(s, [Fix(0, 60), Fix(1, 40)], had: 120));
        Assert.DoesNotContain(Jalan(s, [Fix(2, 60), Fix(3, 40)], had: 120), a => a.Jenis == JenisAmaran.BrekKasar);
    }

    [Fact]
    public void Geofence_masuk_larangan_dan_keluar_permit()
    {
        var larangan = new ZonInfo(1, "Zon Larangan KL", JenisZon.Larangan, null);
        var permit = new ZonInfo(2, "Zon Permit Putrajaya", JenisZon.Permit, null);
        var semua = new Dictionary<int, ZonInfo> { [1] = larangan, [2] = permit };
        IReadOnlyList<ZonInfo> Di(KedudukanMasuk k) => k.Latitud switch { 1 => [larangan], 2 => [permit], _ => [] };

        var s = Baru();
        // First fix inside the permit zone only records the state; then out of it, then into the ban zone.
        var a = Jalan(s, [Fix(0, 30, lat: 2), Fix(60, 30, lat: 2), Fix(120, 30, lat: 0), Fix(180, 30, lat: 1)], had: 120, zon: Di, semua: semua);
        Assert.Equal([JenisAmaran.KeluarZonPermit, JenisAmaran.MasukZonLarangan], a.Select(x => x.Jenis));
        Assert.Equal([1], s.Zon);
    }

    [Fact]
    public void Keletihan_selepas_memandu_berterusan_dan_set_semula_selepas_rehat()
    {
        var t = Lalai with { HadMemanduMinit = 240, RehatMinit = 30 };
        var s = Baru();
        // Drive 3 h 50 min with a fix every minute: no alert yet.
        Assert.Empty(Jalan(s, Enumerable.Range(0, 231).Select(m => Fix(m * 60, 60)), had: 120, t: t));
        // Ten more minutes: one alert, even if driving continues.
        var a = Assert.Single(Jalan(s, Enumerable.Range(231, 30).Select(m => Fix(m * 60, 60)), had: 120, t: t));
        Assert.Equal(JenisAmaran.Keletihan, a.Jenis);
        Assert.Equal(T0.AddMinutes(240), a.Masa);

        // A 30-minute stop resets the count; a 10-minute stop does not.
        Assert.Empty(Jalan(s, Enumerable.Range(261, 31).Select(m => Fix(m * 60, 0)), had: 120, t: t));
        Assert.Empty(Jalan(s, Enumerable.Range(292, 230).Select(m => Fix(m * 60, 60)), had: 120, t: t));
        Assert.Empty(Jalan(s, Enumerable.Range(522, 10).Select(m => Fix(m * 60, 0)), had: 120, t: t));
        Assert.Single(Jalan(s, Enumerable.Range(532, 30).Select(m => Fix(m * 60, 60)), had: 120, t: t));
    }

    [Fact]
    public void Jurang_data_panjang_dikira_rehat()
    {
        var t = Lalai with { HadMemanduMinit = 60, RehatMinit = 30 };
        var s = Baru();
        Assert.Empty(Jalan(s, [Fix(0, 60), Fix(50 * 60, 60)], had: 120, t: t));
        // 40 minutes without data, then 20 more minutes of driving: 20 min stint, no alert.
        Assert.Empty(Jalan(s, [Fix(90 * 60, 60), Fix(110 * 60, 60)], had: 120, t: t));
    }

    [Fact]
    public void Rekod_lewat_tidak_dinilai()
    {
        var s = Baru();
        Jalan(s, [Fix(100, 50)]);
        Assert.Empty(Jalan(s, [Fix(50, 200), Fix(100, 200)]));
        Assert.Equal(T0.AddSeconds(100), s.Masa);
        Assert.Equal(50f, s.KelajuanKmj);
    }
}
