using Pmhs.Api.Telematik;

namespace Pmhs.Api.Tests;

public class PengesahanKedudukanTests
{
    private static KedudukanMasuk Sah() =>
        new(DateTimeOffset.UtcNow, "WXY1234", "SYK001", 3.139, 101.6869, 40f, 90f);

    [Fact]
    public void Rekod_sah_tiada_ralat() => Assert.Empty(PemprosesTelematik.Sahkan(Sah(), DateTimeOffset.UtcNow));

    [Theory]
    [InlineData(91, 101)]
    [InlineData(-91, 101)]
    [InlineData(3, 181)]
    [InlineData(3, -181)]
    public void Koordinat_luar_julat_ditolak(double lat, double lon) =>
        Assert.NotEmpty(PemprosesTelematik.Sahkan(Sah() with { Latitud = lat, Longitud = lon }, DateTimeOffset.UtcNow));

    [Fact]
    public void Medan_wajib_dan_kelajuan_negatif_ditolak()
    {
        var ralat = PemprosesTelematik.Sahkan(Sah() with { NoPendaftaran = " ", SyarikatId = "", KelajuanKmj = -1 }, DateTimeOffset.UtcNow);
        Assert.Equal(3, ralat.Count);
    }

    [Fact]
    public void Masa_hadapan_dan_status_enjin_salah_ditolak()
    {
        var kini = DateTimeOffset.UtcNow;
        Assert.NotEmpty(PemprosesTelematik.Sahkan(Sah() with { Masa = kini.AddMinutes(10) }, kini));
        Assert.NotEmpty(PemprosesTelematik.Sahkan(Sah() with { StatusEnjin = "HIDUP" }, kini));
        Assert.Empty(PemprosesTelematik.Sahkan(Sah() with { StatusEnjin = "IDLE", Masa = kini.AddMinutes(2) }, kini));
    }
}
