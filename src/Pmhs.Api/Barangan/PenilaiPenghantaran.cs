using Pmhs.Api.Bas;

namespace Pmhs.Api.Barangan;

public sealed record TetapanBarangan(int RadiusTibaM = 300, int LajuPurataKmj = 60, int FaktorJalanPeratus = 130, int LewatTibaMinit = 30);

public sealed record PenghantaranSemasa(
    string Status,
    double? AsalLat, double? AsalLon,
    double DestinasiLat, double DestinasiLon,
    DateTimeOffset? RancangBertolak,
    DateTimeOffset? EtaRancang,
    bool LewatDiamaran);

public sealed record HasilPenghantaran(
    string Status,
    DateTimeOffset? Bertolak,
    DateTimeOffset? Tiba,
    DateTimeOffset? EtaSemasa,
    double? JarakBakiKm,
    bool LewatDiamaran,
    bool LewatTiba);

/// <summary>
/// Delivery tracking (SF-BRG "ETA"): departure when the vehicle leaves the origin radius, arrival when it enters the
/// destination radius, and a live ETA. GUESS: there is no routing engine yet, so the remaining road distance is the
/// straight-line distance times brg.faktor_jalan_peratus, and the speed is the average of moving fixes in the last
/// 30 minutes (falling back to brg.laju_purata_kmj). A self-hosted OSRM (BSD-2) or Valhalla (MIT) would replace this.
/// </summary>
public static class PenilaiPenghantaran
{
    public const string Dirancang = "DIRANCANG";
    public const string DalamPerjalanan = "DALAM_PERJALANAN";
    public const string Tiba = "TIBA";
    public const string Dibatalkan = "DIBATALKAN";

    public static HasilPenghantaran Nilai(PenghantaranSemasa p, IReadOnlyList<Titik> titikMasuk, DateTimeOffset kini, TetapanBarangan t)
    {
        var titik = titikMasuk.OrderBy(x => x.Masa).ToList();
        DateTimeOffset? bertolak = null;
        DateTimeOffset? tiba = null;
        var status = p.Status;

        if (status == Dirancang)
        {
            foreach (var x in titik)
            {
                if (p.RancangBertolak is { } r && x.Masa < r - TimeSpan.FromHours(2)) continue;
                var keluarAsal = p.AsalLat is { } la && p.AsalLon is { } lo
                    ? PenilaiPerjalanan.JarakM(x.Latitud, x.Longitud, la, lo) > t.RadiusTibaM
                    : (x.KelajuanKmj ?? 0) >= 5;
                if (!keluarAsal) continue;
                bertolak = x.Masa;
                status = DalamPerjalanan;
                break;
            }
        }

        if (status == DalamPerjalanan)
        {
            foreach (var x in titik.Where(x => bertolak is null || x.Masa >= bertolak))
            {
                if (PenilaiPerjalanan.JarakM(x.Latitud, x.Longitud, p.DestinasiLat, p.DestinasiLon) > t.RadiusTibaM) continue;
                tiba = x.Masa;
                status = Tiba;
                break;
            }
        }

        if (status != DalamPerjalanan || titik.Count == 0)
        {
            return new HasilPenghantaran(status, bertolak, tiba, status == Tiba ? tiba : null, status == Tiba ? 0 : null, p.LewatDiamaran, false);
        }

        var akhir = titik[^1];
        var baki = PenilaiPerjalanan.JarakM(akhir.Latitud, akhir.Longitud, p.DestinasiLat, p.DestinasiLon) / 1000 * t.FaktorJalanPeratus / 100.0;
        var bergerak = titik.Where(x => x.Masa >= akhir.Masa - TimeSpan.FromMinutes(30) && (x.KelajuanKmj ?? 0) >= 5).ToList();
        double laju = bergerak.Count >= 3 ? bergerak.Average(x => x.KelajuanKmj!.Value) : t.LajuPurataKmj;
        laju = Math.Clamp(laju, 10, 110);
        var eta = (akhir.Masa > kini ? kini : akhir.Masa) + TimeSpan.FromHours(baki / laju);
        // The vehicle cannot arrive before now.
        if (eta < kini) eta = kini;

        var lewat = !p.LewatDiamaran && p.EtaRancang is { } er && eta > er + TimeSpan.FromMinutes(t.LewatTibaMinit);
        return new HasilPenghantaran(status, bertolak, null, eta, Math.Round(baki, 1), p.LewatDiamaran || lewat, lewat);
    }

    /// <summary>Payload check against the vehicle's BTM/BDM. Null when the vehicle has no weights on record.</summary>
    public static bool? LebihMuatan(int beratMuatanKg, int? btmKg, int? bdmKg) =>
        btmKg is { } btm && bdmKg is { } bdm ? btm + beratMuatanKg > bdm : null;
}
