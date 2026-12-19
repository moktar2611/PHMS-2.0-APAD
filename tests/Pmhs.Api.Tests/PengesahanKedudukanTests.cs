using Pmhs.Api.Telematik;

namespace Pmhs.Api.Tests;

public class PengesahanKedudukanTests
{
    private static KedudukanMasuk Sah() =>
        new(DateTimeOffset.UtcNow, "WXY1234", "SYK001", 3.139, 101.6869, 40f, 90f);

    [Fact]
    public void Rekod_sah_tiada_ralat() => Assert.Empty(TelematikEndpoints.Sahkan(Sah()));

    [Theory]
    [InlineData(91, 101)]
    [InlineData(-91, 101)]
    [InlineData(3, 181)]
    [InlineData(3, -181)]
    public void Koordinat_luar_julat_ditolak(double lat, double lon) =>
        Assert.NotEmpty(TelematikEndpoints.Sahkan(Sah() with { Latitud = lat, Longitud = lon }));

    [Fact]
    public void Medan_wajib_dan_kelajuan_negatif_ditolak()
    {
        var ralat = TelematikEndpoints.Sahkan(Sah() with { NoPendaftaran = " ", SyarikatId = "", KelajuanKmj = -1 });
        Assert.Equal(3, ralat.Count);
    }
}
