namespace Pmhs.Api.Teksi;

/// <summary>A metered tariff row (teksi.tarif).</summary>
public sealed record Tarif(int TambangPermulaanSen, decimal KmTermasuk, int SenPerKm, int SenPerMinitMenunggu, int SurcajMalamPeratus);

/// <summary>Thresholds for the per-trip checks (parameters tek.*).</summary>
public sealed record TetapanSemakan(int ToleransiTambangPeratus = 10, int ToleransiJarakPeratus = 25, int ToleransiJarakMinimumM = 1000,
    int MalamMulaJam = 0, int MalamTamatJam = 6, int BundarSen = 1,
    string TahapTambang = "SEDERHANA", string TahapJarak = "RENDAH", string TahapPemandu = "TINGGI", string TahapEvp = "TINGGI",
    bool PemanduWajibEh = true, int HariMaksLewat = 30, int JamMaksPerjalanan = 24);

/// <summary>
/// Expected metered fare (SF-TEK "tambang"). Pure, so the tariff rules are unit tested without a database.
/// GUESS (APAD to confirm): flag fall covers the first km_termasuk km; distance and waiting are rounded up to the sen;
/// the night surcharge is a percentage of the whole metered fare and depends on the local time the hire started; the total
/// is then rounded up to the next multiple of bundarSen (parameter tek.bundar_tambang_sen, 1 = to the sen).
/// </summary>
public static class KalkulatorTambang
{
    public static int Kira(Tarif t, decimal jarakKm, int menungguSaat, DateTimeOffset mula, int malamMulaJam = 0, int malamTamatJam = 6, int bundarSen = 1)
    {
        var km = Math.Max(0m, jarakKm - t.KmTermasuk);
        var jarak = (int)Math.Ceiling(km * t.SenPerKm);
        var tunggu = (int)Math.Ceiling(Math.Max(0, menungguSaat) / 60m * t.SenPerMinitMenunggu);
        var asas = t.TambangPermulaanSen + jarak + tunggu;
        var jam = mula.ToOffset(TimeSpan.FromHours(8)).Hour;
        var jumlah = Malam(jam, malamMulaJam, malamTamatJam)
            ? asas + (int)Math.Round(asas * t.SurcajMalamPeratus / 100m, MidpointRounding.AwayFromZero)
            : asas;
        var unit = Math.Max(1, bundarSen);
        return (jumlah + unit - 1) / unit * unit;
    }

    /// <summary>True when the local hour falls in [mula, tamat); the window may wrap past midnight. mula == tamat means no surcharge.</summary>
    public static bool Malam(int jam, int mula, int tamat) =>
        mula != tamat && (mula < tamat ? jam >= mula && jam < tamat : jam >= mula || jam < tamat);
}

/// <summary>The exceptional triggers that are judged per trip rather than per GPS fix.</summary>
public static class SemakanPerjalanan
{
    /// <summary>Fare charged more than the tolerance above the tariff. No tariff (coupon, intercity, e-hailing) = no check.</summary>
    public static bool TambangBerlebihan(int? tambangSen, int? jangkaanSen, int toleransiPeratus) =>
        tambangSen is { } a && jangkaanSen is { } j && a * 100L > j * (100L + toleransiPeratus);

    /// <summary>
    /// Reported distance (meter or platform) differs from the GPS track by more than the tolerance, measured against the
    /// GPS distance, and by at least the minimum in metres (GPS sampling makes short trips noisy). No track = no check.
    /// </summary>
    public static bool JarakTidakSepadan(decimal dilaporKm, decimal? gpsKm, TetapanSemakan t)
    {
        if (gpsKm is not { } g) return false;
        var beza = Math.Abs(dilaporKm - g);
        if (beza * 1000m < t.ToleransiJarakMinimumM) return false;
        return beza * 100m > Math.Max(g, 0.1m) * t.ToleransiJarakPeratus;
    }
}
