using System.Globalization;

namespace Pmhs.Api.Telematik;

/// <summary>Trigger engine state for one vehicle (row of telematik.keadaan_kenderaan).</summary>
public sealed class KeadaanKenderaan
{
    public required string NoPendaftaran { get; init; }
    public DateTimeOffset? Masa { get; set; }
    public float? KelajuanKmj { get; set; }
    public float? ArahDarjah { get; set; }
    public DateTimeOffset? LebihLajuSejak { get; set; }
    public float? LebihLajuMaks { get; set; }
    public bool LebihLajuDiamaran { get; set; }
    public int[] Zon { get; set; } = [];
    public DateTimeOffset? MemanduSejak { get; set; }
    public DateTimeOffset? BerhentiSejak { get; set; }
    public bool KeletihanDiamaran { get; set; }
    public Dictionary<string, DateTimeOffset> AmaranTerakhir { get; init; } = new(StringComparer.Ordinal);
}

/// <summary>Engine thresholds, read from tadbir.parameter on every batch so admin changes apply at once.</summary>
public sealed record TetapanEnjin(
    int LajuBerterusanSaat = 10,
    int SenyapLajuMinit = 5,
    int BrekKasarMg = 400,
    int PecutanKasarMg = 300,
    int BelokanKasarMg = 400,
    int HentamanDisyakiMg = 1000,
    int SelangMaksKasarSaat = 5,
    int SenyapPeristiwaSaat = 60,
    int HadMemanduMinit = 240,
    int RehatMinit = 30,
    int LajuBergerakKmj = 5,
    int LajuKritikalLebihKmj = 30);

public sealed record ZonInfo(int Id, string Nama, string Jenis, int? HadLajuKmj);

public sealed record AmaranBaharu(
    DateTimeOffset Masa, string Jenis, string Tahap, string Mesej, double Latitud, double Longitud,
    float? Nilai, float? Had, object? Butiran, bool BukaRakaman = false);

/// <summary>
/// Exceptional trigger engine (SF-TB). Pure functions over one vehicle's state, so the rules can be tested
/// without a database. <see cref="PemprosesTelematik"/> loads and saves the state around it.
/// </summary>
public static class EnjinPencetus
{
    private const double G = 9.80665;

    /// <summary>
    /// Evaluates one fix and updates <paramref name="s"/>. Fixes not newer than the last evaluated one
    /// (late store-and-forward data, duplicates) are stored by the caller but not evaluated here.
    /// </summary>
    /// <param name="hadKenderaan">Vehicle limit: its own, else its mode default, else the unregistered-vehicle parameter.</param>
    /// <param name="zonDiDalam">Active zones that contain the fix and apply to the vehicle's mode.</param>
    /// <param name="semuaZon">All active zones, to name a zone the vehicle has just left.</param>
    public static IReadOnlyList<AmaranBaharu> Nilai(
        KeadaanKenderaan s, KedudukanMasuk k, float hadKenderaan,
        IReadOnlyList<ZonInfo> zonDiDalam, IReadOnlyDictionary<int, ZonInfo> semuaZon, TetapanEnjin t)
    {
        if (s.Masa is { } akhir && k.Masa <= akhir) return [];

        var amaran = new List<AmaranBaharu>();
        LajuBerlebihan(s, k, hadKenderaan, zonDiDalam, t, amaran);
        PeristiwaKasar(s, k, t, amaran);
        Geofence(s, k, zonDiDalam, semuaZon, t, amaran);
        Keletihan(s, k, t, amaran);

        s.Masa = k.Masa;
        s.KelajuanKmj = k.KelajuanKmj;
        s.ArahDarjah = k.ArahDarjah;
        return amaran;
    }

    /// <summary>
    /// Overspeed: the speed must stay above the limit for LajuBerterusanSaat (absorbs GPS spikes), then one alert
    /// per episode. A new episode within SenyapLajuMinit of the last alert stays quiet. Inside a zone with its own
    /// lower limit, the zone limit applies.
    /// </summary>
    private static void LajuBerlebihan(KeadaanKenderaan s, KedudukanMasuk k, float hadKenderaan,
        IReadOnlyList<ZonInfo> zon, TetapanEnjin t, List<AmaranBaharu> amaran)
    {
        var had = hadKenderaan;
        string? zonHad = null;
        foreach (var z in zon)
        {
            if (z.HadLajuKmj is { } h && h < had)
            {
                had = h;
                zonHad = z.Nama;
            }
        }

        var laju = k.KelajuanKmj ?? 0;
        if (laju <= had)
        {
            s.LebihLajuSejak = null;
            s.LebihLajuMaks = null;
            s.LebihLajuDiamaran = false;
            return;
        }

        s.LebihLajuSejak ??= k.Masa;
        s.LebihLajuMaks = Math.Max(s.LebihLajuMaks ?? 0, laju);
        if (s.LebihLajuDiamaran || (k.Masa - s.LebihLajuSejak.Value).TotalSeconds < t.LajuBerterusanSaat) return;

        s.LebihLajuDiamaran = true;
        if (Senyap(s, JenisAmaran.LajuBerlebihan, k.Masa, TimeSpan.FromMinutes(t.SenyapLajuMinit))) return;

        var maks = s.LebihLajuMaks.Value;
        var tempoh = (int)(k.Masa - s.LebihLajuSejak.Value).TotalSeconds;
        var mesej = string.Create(CultureInfo.InvariantCulture,
            $"Laju berlebihan: {Math.Round(maks)} km/j (had {Math.Round(had)} km/j{(zonHad is null ? "" : $", zon {zonHad}")})");
        amaran.Add(new AmaranBaharu(k.Masa, JenisAmaran.LajuBerlebihan, maks >= had + t.LajuKritikalLebihKmj ? "KRITIKAL" : "TINGGI", mesej,
            k.Latitud, k.Longitud, maks, had, new { mula = s.LebihLajuSejak, tempohSaat = tempoh, zon = zonHad }));
    }

    /// <summary>
    /// Harsh braking, acceleration and turning derived from two consecutive fixes. Only meaningful for
    /// high-rate data, so pairs further apart than SelangMaksKasarSaat are ignored (providers' own device events
    /// cover 30-60 s sampling). A deceleration above HentamanDisyakiMg opens a crash recording.
    /// </summary>
    private static void PeristiwaKasar(KeadaanKenderaan s, KedudukanMasuk k, TetapanEnjin t, List<AmaranBaharu> amaran)
    {
        if (s.Masa is not { } m || s.KelajuanKmj is not { } v1 || k.KelajuanKmj is not { } v2) return;
        var dt = (k.Masa - m).TotalSeconds;
        if (dt <= 0 || dt > t.SelangMaksKasarSaat) return;

        var senyap = TimeSpan.FromSeconds(t.SenyapPeristiwaSaat);
        var mg = (v2 - v1) / 3.6 / dt / G * 1000;

        if (-mg >= t.HentamanDisyakiMg)
        {
            Tambah(JenisAmaran.HentamanDisyaki, "KRITIKAL", "Hentaman disyaki", -mg, t.HentamanDisyakiMg, bukaRakaman: true);
        }
        else if (-mg >= t.BrekKasarMg)
        {
            Tambah(JenisAmaran.BrekKasar, Tahap(-mg, t.BrekKasarMg), "Brek kasar", -mg, t.BrekKasarMg);
        }
        else if (mg >= t.PecutanKasarMg)
        {
            Tambah(JenisAmaran.PecutanKasar, Tahap(mg, t.PecutanKasarMg), "Pecutan kasar", mg, t.PecutanKasarMg);
        }

        // Lateral acceleration a = v * omega. Below 10 km/h the heading is GPS noise. GUESS: 10 km/h floor.
        var vPurata = (v1 + v2) / 2.0;
        if (s.ArahDarjah is { } h1 && k.ArahDarjah is { } h2 && vPurata >= 10)
        {
            var beza = Math.Abs(((h2 - h1 + 540) % 360) - 180);
            var sisi = vPurata / 3.6 * (beza * Math.PI / 180 / dt) / G * 1000;
            if (sisi >= t.BelokanKasarMg)
            {
                Tambah(JenisAmaran.BelokanKasar, Tahap(sisi, t.BelokanKasarMg), "Belokan kasar", sisi, t.BelokanKasarMg);
            }
        }

        void Tambah(string jenis, string tahap, string nama, double nilai, int had, bool bukaRakaman = false)
        {
            if (Senyap(s, jenis, k.Masa, senyap)) return;
            var mesej = string.Create(CultureInfo.InvariantCulture,
                $"{nama}: {nilai / 1000:0.00} g ({v1:0} → {v2:0} km/j dalam {dt:0.#} s)");
            amaran.Add(new AmaranBaharu(k.Masa, jenis, tahap, mesej, k.Latitud, k.Longitud, (float)nilai, had,
                new { kelajuanDari = v1, kelajuanKe = v2, selangSaat = dt }, bukaRakaman));
        }
    }

    private static string Tahap(double nilai, int had) => nilai >= had * 1.5 ? "TINGGI" : "SEDERHANA";

    /// <summary>
    /// Geofence breach: entering a LARANGAN zone or leaving a PERMIT zone that applies to the vehicle's mode.
    /// The first fix of a vehicle only records where it is. GUESS: no alert for a vehicle first seen inside a
    /// restricted zone or outside its permit zone; APAD to confirm.
    /// </summary>
    private static void Geofence(KeadaanKenderaan s, KedudukanMasuk k, IReadOnlyList<ZonInfo> zon,
        IReadOnlyDictionary<int, ZonInfo> semuaZon, TetapanEnjin t, List<AmaranBaharu> amaran)
    {
        var kini = zon.Select(z => z.Id).Order().ToArray();
        if (s.Masa is not null)
        {
            var senyap = TimeSpan.FromSeconds(t.SenyapPeristiwaSaat);
            foreach (var z in zon.Where(z => z.Jenis == JenisZon.Larangan && !s.Zon.Contains(z.Id)))
            {
                if (Senyap(s, $"{JenisAmaran.MasukZonLarangan}:{z.Id}", k.Masa, senyap)) continue;
                amaran.Add(new AmaranBaharu(k.Masa, JenisAmaran.MasukZonLarangan, "TINGGI", $"Memasuki zon larangan: {z.Nama}",
                    k.Latitud, k.Longitud, k.KelajuanKmj, null, new { zonId = z.Id, zon = z.Nama }));
            }
            foreach (var id in s.Zon.Where(id => !kini.Contains(id)))
            {
                if (!semuaZon.TryGetValue(id, out var z) || z.Jenis != JenisZon.Permit) continue;
                if (Senyap(s, $"{JenisAmaran.KeluarZonPermit}:{z.Id}", k.Masa, senyap)) continue;
                amaran.Add(new AmaranBaharu(k.Masa, JenisAmaran.KeluarZonPermit, "SEDERHANA", $"Keluar zon permit: {z.Nama}",
                    k.Latitud, k.Longitud, k.KelajuanKmj, null, new { zonId = z.Id, zon = z.Nama }));
            }
        }
        s.Zon = kini;
    }

    /// <summary>
    /// Fatigue (per vehicle until the driver database SF-PDP links fixes to drivers): continuous driving longer
    /// than HadMemanduMinit without a stop of RehatMinit raises one alert per stint. A data gap of RehatMinit
    /// or more also counts as a rest. GUESS: gaps count as rest because the hub cannot prove the vehicle moved.
    /// </summary>
    private static void Keletihan(KeadaanKenderaan s, KedudukanMasuk k, TetapanEnjin t, List<AmaranBaharu> amaran)
    {
        var rehat = TimeSpan.FromMinutes(t.RehatMinit);
        var jurang = s.Masa is { } akhir && k.Masa - akhir >= rehat;
        if (jurang)
        {
            MulaSemula();
            s.BerhentiSejak = null;
        }

        if ((k.KelajuanKmj ?? 0) >= t.LajuBergerakKmj)
        {
            if (s.BerhentiSejak is { } henti && k.Masa - henti >= rehat) MulaSemula();
            s.BerhentiSejak = null;
            s.MemanduSejak ??= !jurang && s.Masa is { } sebelum && (s.KelajuanKmj ?? 0) >= t.LajuBergerakKmj ? sebelum : k.Masa;

            var tempoh = k.Masa - s.MemanduSejak.Value;
            if (!s.KeletihanDiamaran && tempoh >= TimeSpan.FromMinutes(t.HadMemanduMinit))
            {
                s.KeletihanDiamaran = true;
                var mesej = $"Dipandu berterusan {(int)tempoh.TotalHours} jam {tempoh.Minutes} minit tanpa rehat {t.RehatMinit} minit";
                amaran.Add(new AmaranBaharu(k.Masa, JenisAmaran.Keletihan, "TINGGI", mesej, k.Latitud, k.Longitud,
                    (float)tempoh.TotalMinutes, t.HadMemanduMinit, new { memanduSejak = s.MemanduSejak }));
            }
        }
        else
        {
            s.BerhentiSejak ??= k.Masa;
            if (k.Masa - s.BerhentiSejak.Value >= rehat) MulaSemula();
        }

        void MulaSemula()
        {
            s.MemanduSejak = null;
            s.KeletihanDiamaran = false;
        }
    }

    /// <summary>True when an alert with this key was raised less than <paramref name="tempoh"/> ago; otherwise records it.</summary>
    private static bool Senyap(KeadaanKenderaan s, string kunci, DateTimeOffset masa, TimeSpan tempoh)
    {
        if (s.AmaranTerakhir.TryGetValue(kunci, out var lepas) && masa - lepas < tempoh && masa >= lepas) return true;
        s.AmaranTerakhir[kunci] = masa;
        return false;
    }
}
