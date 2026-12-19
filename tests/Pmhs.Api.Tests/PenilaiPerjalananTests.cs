using Pmhs.Api.Barangan;
using Pmhs.Api.Bas;

namespace Pmhs.Api.Tests;

/// <summary>Pure rules of Mod Bas (trip compliance, punctuality, deviation) and Mod Barangan (ETA, overload).</summary>
public sealed class PenilaiPerjalananTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 21, 0, 0, 0, TimeSpan.Zero); // 08:00 in Malaysia
    private static readonly TetapanBas Tetapan = new();

    // Three stops about 1.1 km apart along a line of latitude.
    private static readonly HentianRancang[] Hentian =
    [
        new(1, 1, "Terminal A", 3.0000, 101.7000, 60, T0),
        new(2, 2, "Hentian B", 3.0000, 101.7100, 50, T0.AddMinutes(10)),
        new(3, 3, "Terminal C", 3.0000, 101.7200, 60, T0.AddMinutes(20)),
    ];

    private static readonly (double, double)[] Garis = [(3.0, 101.70), (3.0, 101.71), (3.0, 101.72)];

    private static PerjalananSemasa Semasa(bool kenderaan = true) => new(T0, T0.AddMinutes(20), kenderaan, false, false);

    /// <summary>Waits at the first stop, leaves at T0 + lewat minutes, drives along the line at 1 km per 5 minutes.</summary>
    private static List<Titik> Jejak(int lewatMinit, bool langkauB = false, double latLencong = 0)
    {
        var t = new List<Titik>();
        for (var m = -10; m <= lewatMinit; m++) t.Add(new Titik(T0.AddMinutes(m), 3.0, 101.7, 0));
        var mula = T0.AddMinutes(lewatMinit);
        for (var s = 1; s <= 22; s++)
        {
            var lon = 101.7 + s * 0.001;
            var lat = 3.0 + (langkauB && lon is > 101.705 and < 101.715 ? 0.01 : 0) + latLencong;
            t.Add(new Titik(mula.AddMinutes(s), lat, lon, 30));
        }
        return t;
    }

    [Fact]
    public void Perjalanan_tepat_masa_dan_patuh()
    {
        var h = PenilaiPerjalanan.Nilai(Semasa(), Hentian, Jejak(2), Garis, T0.AddHours(1), Tetapan);
        Assert.Equal(PenilaiPerjalanan.Selesai, h.Status);
        Assert.Equal(T0.AddMinutes(3), h.SebenarBertolak);
        Assert.Equal(180, h.LewatBertolakSaat);
        Assert.True(h.TepatMasa);
        Assert.True(h.Patuh);
        Assert.Equal(3, h.HentianDilawati);
        Assert.NotNull(h.SebenarTiba);
        Assert.InRange(h.JarakSebenarKm!.Value, 1.9, 2.4);
        Assert.Empty(h.Amaran);
    }

    [Fact]
    public void Lewat_bertolak_dicetus_sekali_dan_tidak_tepat_masa()
    {
        var h = PenilaiPerjalanan.Nilai(Semasa(), Hentian, Jejak(9), Garis, T0.AddMinutes(12), Tetapan);
        Assert.Equal(PenilaiPerjalanan.Berjalan, h.Status);
        Assert.False(h.TepatMasa);
        var a = Assert.Single(h.Amaran);
        Assert.Equal(JenisAmaranBas.LewatBertolak, a.Jenis);
        Assert.True(h.LewatDiamaran);

        var lagi = PenilaiPerjalanan.Nilai(Semasa() with { LewatDiamaran = true }, Hentian, Jejak(9), Garis, T0.AddMinutes(14), Tetapan);
        Assert.Empty(lagi.Amaran);
    }

    [Fact]
    public void Hentian_dilangkau_tidak_patuh()
    {
        var h = PenilaiPerjalanan.Nilai(Semasa() with { SisihanDiamaran = true }, Hentian, Jejak(0, langkauB: true), Garis, T0.AddHours(1), Tetapan);
        Assert.Equal(PenilaiPerjalanan.Selesai, h.Status);
        Assert.Equal(2, h.HentianDilawati);
        Assert.Null(h.TibaHentian[1]);
        Assert.False(h.Patuh);
        Assert.Contains(h.Amaran, a => a.Jenis == JenisAmaranBas.HentianDilangkau && a.Mesej.Contains("Hentian B", StringComparison.Ordinal));
    }

    [Fact]
    public void Tidak_dijalankan_apabila_tiada_pergerakan()
    {
        var diam = Enumerable.Range(-10, 50).Select(m => new Titik(T0.AddMinutes(m), 3.0, 101.7, 0)).ToList();
        var awal = PenilaiPerjalanan.Nilai(Semasa(), Hentian, diam, Garis, T0.AddMinutes(3), Tetapan);
        Assert.Equal(PenilaiPerjalanan.Dijadualkan, awal.Status);
        Assert.Empty(awal.Amaran);

        var h = PenilaiPerjalanan.Nilai(Semasa(), Hentian, diam, Garis, T0.AddMinutes(31), Tetapan);
        Assert.Equal(PenilaiPerjalanan.TidakDijalankan, h.Status);
        Assert.False(h.Patuh);
        Assert.Contains(h.Amaran, a => a.Jenis == JenisAmaranBas.TidakDijalankan);
        Assert.Contains(h.Amaran, a => a.Jenis == JenisAmaranBas.LewatBertolak);

        var tanpaBas = PenilaiPerjalanan.Nilai(Semasa(kenderaan: false), Hentian, [], Garis, T0.AddMinutes(31), Tetapan);
        Assert.Equal("Tiada kenderaan ditugaskan", tanpaBas.SebabTutup);
        Assert.DoesNotContain(tanpaBas.Amaran, a => a.Jenis == JenisAmaranBas.LewatBertolak);
    }

    [Fact]
    public void Sisihan_laluan_selepas_tempoh_berterusan()
    {
        // 1.1 km north of the route for the whole run.
        var jejak = Jejak(0).Select(x => x.KelajuanKmj > 0 ? x with { Latitud = 3.01 } : x).ToList();
        var h = PenilaiPerjalanan.Nilai(Semasa(), Hentian, jejak, Garis, T0.AddMinutes(8), Tetapan);
        Assert.Equal(PenilaiPerjalanan.Berjalan, h.Status);
        Assert.Contains(h.Amaran, a => a.Jenis == JenisAmaranBas.SisihanLaluan);
        Assert.True(h.SisihanDiamaran);

        var dekat = PenilaiPerjalanan.Nilai(Semasa(), Hentian, Jejak(0), Garis, T0.AddMinutes(8), Tetapan);
        Assert.DoesNotContain(dekat.Amaran, a => a.Jenis == JenisAmaranBas.SisihanLaluan);
    }

    [Fact]
    public void Jarak_ke_laluan()
    {
        Assert.InRange(PenilaiPerjalanan.JarakKeLaluan(new Titik(T0, 3.0, 101.705, 0), Garis), 0, 1);
        Assert.InRange(PenilaiPerjalanan.JarakKeLaluan(new Titik(T0, 3.001, 101.705, 0), Garis), 105, 117);
    }

    // ------------------------------------------------------------------ Mod Barangan

    private static readonly PenghantaranSemasa Lori = new(PenilaiPenghantaran.Dirancang, 3.0, 101.6, 3.0, 102.0, T0, T0.AddHours(1), false);

    [Fact]
    public void Penghantaran_bertolak_eta_dan_tiba()
    {
        var t = new TetapanBarangan();
        var jejak = new List<Titik> { new(T0, 3.0, 101.6, 0) };
        for (var m = 1; m <= 10; m++) jejak.Add(new Titik(T0.AddMinutes(m), 3.0, 101.6 + m * 0.01, 60));

        var h = PenilaiPenghantaran.Nilai(Lori, jejak, T0.AddMinutes(10), t);
        Assert.Equal(PenilaiPenghantaran.DalamPerjalanan, h.Status);
        Assert.NotNull(h.Bertolak);
        // ~33 km left x 1.3 = ~43 km at 60 km/h ≈ 43 minutes
        Assert.InRange(h.JarakBakiKm!.Value, 40, 46);
        Assert.InRange((h.EtaSemasa!.Value - T0.AddMinutes(10)).TotalMinutes, 38, 48);
        Assert.False(h.LewatTiba);

        jejak.Add(new Titik(T0.AddMinutes(50), 3.0, 101.999, 10));
        var tiba = PenilaiPenghantaran.Nilai(Lori with { Status = PenilaiPenghantaran.DalamPerjalanan }, jejak, T0.AddMinutes(51), t);
        Assert.Equal(PenilaiPenghantaran.Tiba, tiba.Status);
        Assert.Equal(T0.AddMinutes(50), tiba.Tiba);
    }

    [Fact]
    public void Lewat_tiba_apabila_eta_melebihi_rancangan()
    {
        var t = new TetapanBarangan();
        var jejak = new List<Titik> { new(T0, 3.0, 101.6, 0), new(T0.AddMinutes(50), 3.0, 101.62, 20) };
        var h = PenilaiPenghantaran.Nilai(Lori, jejak, T0.AddMinutes(50), t);
        Assert.True(h.LewatTiba);
        Assert.True(h.LewatDiamaran);
        Assert.False(PenilaiPenghantaran.Nilai(Lori with { LewatDiamaran = true }, jejak, T0.AddMinutes(51), t).LewatTiba);
    }

    [Theory]
    [InlineData(5000, 4000, 9000, false)]
    [InlineData(5001, 4000, 9000, true)]
    public void Lebih_muatan_ikut_btm_dan_bdm(int muatan, int btm, int bdm, bool lebih) =>
        Assert.Equal(lebih, PenilaiPenghantaran.LebihMuatan(muatan, btm, bdm));

    [Fact]
    public void Lebih_muatan_tidak_diketahui_tanpa_berat_kenderaan() => Assert.Null(PenilaiPenghantaran.LebihMuatan(5000, null, 9000));

    // ------------------------------------------------------------------ GTFS helpers

    [Fact]
    public void Csv_dengan_petikan_dan_bom()
    {
        var r = GtfsEndpoints.BacaCsv("\uFEFFstop_id,stop_name\r\nS1,\"Hentian \"\"Utama\"\", KL\"\r\nS2,Pasar\n");
        Assert.Equal(2, r.Count);
        Assert.Equal("Hentian \"Utama\", KL", r[0]["stop_name"]);
        Assert.Equal("S2", r[1]["stop_id"]);
    }

    [Fact]
    public void Masa_gtfs_melepasi_tengah_malam()
    {
        Assert.Equal("25:10:00", GtfsEndpoints.MasaGtfs(TimeSpan.FromMinutes(25 * 60 + 10)));
        Assert.Equal(90600, GtfsEndpoints.SaatGtfs("25:10:00"));
        Assert.Null(GtfsEndpoints.SaatGtfs("8:00"));
    }
}
