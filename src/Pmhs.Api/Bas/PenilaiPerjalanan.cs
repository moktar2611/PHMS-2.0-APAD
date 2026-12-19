namespace Pmhs.Api.Bas;

/// <summary>One GPS fix of the trip's vehicle.</summary>
public sealed record Titik(DateTimeOffset Masa, double Latitud, double Longitud, float? KelajuanKmj);

/// <summary>A stop of the trip with its planned time.</summary>
public sealed record HentianRancang(int Urutan, int HentianId, string Nama, double Latitud, double Longitud, int RadiusM, DateTimeOffset Rancang);

/// <summary>Punctuality and compliance thresholds, read from tadbir.parameter (bas.*).</summary>
public sealed record TetapanBas(
    int TepatMasaAwalMinit = 1,
    int TepatMasaLewatMinit = 5,
    int TidakDijalankanMinit = 30,
    int TamatSelepasMinit = 60,
    int PeratusHentianPatuh = 90,
    int SisihanLaluanM = 300,
    int SisihanLaluanMinit = 3);

/// <summary>What the evaluator knows about a trip before this round.</summary>
public sealed record PerjalananSemasa(
    DateTimeOffset RancangBertolak,
    DateTimeOffset RancangTiba,
    bool AdaKenderaan,
    bool LewatDiamaran,
    bool SisihanDiamaran);

public sealed record AmaranBas(string Jenis, string Tahap, string Mesej, DateTimeOffset Masa, double? Latitud, double? Longitud, object? Butiran);

public sealed record HasilPenilaian(
    string Status,
    DateTimeOffset? SebenarBertolak,
    DateTimeOffset? SebenarTiba,
    int? LewatBertolakSaat,
    IReadOnlyList<DateTimeOffset?> TibaHentian,
    int HentianDilawati,
    double? JarakSebenarKm,
    bool? TepatMasa,
    bool? Patuh,
    bool LewatDiamaran,
    bool SisihanDiamaran,
    string? SebabTutup,
    IReadOnlyList<AmaranBas> Amaran);

/// <summary>
/// Trip compliance and punctuality (SF-BAS "pematuhan jadual &amp; BOP"). Pure function over one trip, its stops and
/// the vehicle's fixes, so the rules can be tested without a database; <see cref="PerkhidmatanBas"/> loads and saves.
/// <list type="bullet">
/// <item>Departure: the first fix outside the first stop after the bus was seen inside it, not earlier than
/// (planned - 30 min). GUESS: a bus never seen at the first stop has no departure time, so punctuality is unknown.</item>
/// <item>Stops: a stop is served by the first fix within its radius, in route order; stops may be skipped.</item>
/// <item>End: arriving at the last stop, or the planned arrival plus TamatSelepasMinit passing.</item>
/// <item>Compliance: stops served / stops ≥ PeratusHentianPatuh. Punctuality: departure within
/// [-TepatMasaAwalMinit, +TepatMasaLewatMinit] of the plan.</item>
/// </list>
/// </summary>
public static class PenilaiPerjalanan
{
    public const string Dijadualkan = "DIJADUALKAN";
    public const string Berjalan = "BERJALAN";
    public const string Selesai = "SELESAI";
    public const string TidakDijalankan = "TIDAK_DIJALANKAN";
    public const string Dibatalkan = "DIBATALKAN";

    /// <summary>How long before the planned departure fixes are considered.</summary>
    public static readonly TimeSpan TetingkapAwal = TimeSpan.FromMinutes(30);

    public static HasilPenilaian Nilai(PerjalananSemasa p, IReadOnlyList<HentianRancang> hentian, IReadOnlyList<Titik> titikMasuk,
        IReadOnlyList<(double Lat, double Lon)> laluan, DateTimeOffset kini, TetapanBas t)
    {
        var amaran = new List<AmaranBas>();
        var titik = titikMasuk.Where(x => x.Masa >= p.RancangBertolak - TetingkapAwal && x.Masa <= kini).OrderBy(x => x.Masa).ToList();
        var tiba = new DateTimeOffset?[hentian.Count];
        var lewatDiamaran = p.LewatDiamaran;
        var sisihanDiamaran = p.SisihanDiamaran;

        // ---- departure from the first stop
        DateTimeOffset? bertolak = null;
        var mulaSelepas = 0;
        if (hentian.Count > 0)
        {
            var asal = hentian[0];
            for (var i = 0; i < titik.Count; i++)
            {
                var dalam = Jarak(titik[i], asal) <= asal.RadiusM;
                if (dalam)
                {
                    tiba[0] ??= titik[i].Masa;
                }
                else if (tiba[0] is not null)
                {
                    bertolak = titik[i].Masa;
                    mulaSelepas = i;
                    break;
                }
            }
        }

        // ---- stops served after departure, in route order (skips allowed)
        var j = 1;
        if (bertolak is not null)
        {
            for (var i = mulaSelepas; i < titik.Count && j < hentian.Count; i++)
            {
                for (var k = j; k < hentian.Count; k++)
                {
                    if (Jarak(titik[i], hentian[k]) > hentian[k].RadiusM) continue;
                    tiba[k] ??= titik[i].Masa;
                    j = k;
                    // Only move past a stop once the bus has reached a later one; dwelling keeps j.
                    break;
                }
                if (tiba[^1] is not null) break;
            }
        }

        int? lewat = bertolak is { } b ? (int)Math.Round((b - p.RancangBertolak).TotalSeconds) : null;
        bool? tepat = lewat is { } l ? l >= -t.TepatMasaAwalMinit * 60 && l <= t.TepatMasaLewatMinit * 60 : null;
        var hadLewat = p.RancangBertolak + TimeSpan.FromMinutes(t.TepatMasaLewatMinit);

        // ---- late departure: once per trip, either when it leaves late or when it still has not left
        if (!lewatDiamaran && p.AdaKenderaan && ((lewat is { } lw && lw > t.TepatMasaLewatMinit * 60) || (bertolak is null && kini > hadLewat)))
        {
            lewatDiamaran = true;
            var minit = (int)Math.Round(((bertolak ?? kini) - p.RancangBertolak).TotalMinutes);
            var tempat = titik.Count > 0 ? titik[^1] : null;
            amaran.Add(new AmaranBas(JenisAmaranBas.LewatBertolak, "SEDERHANA",
                bertolak is null ? $"Belum bertolak {minit} minit selepas jadual" : $"Bertolak lewat {minit} minit",
                bertolak ?? kini, tempat?.Latitud, tempat?.Longitud, new { rancang = p.RancangBertolak, sebenar = bertolak, minit }));
        }

        // ---- not run
        if (bertolak is null)
        {
            if (kini > p.RancangBertolak + TimeSpan.FromMinutes(t.TidakDijalankanMinit))
            {
                var sebab = p.AdaKenderaan ? "Tiada pergerakan dari hentian pertama dikesan" : "Tiada kenderaan ditugaskan";
                amaran.Add(new AmaranBas(JenisAmaranBas.TidakDijalankan, "TINGGI", $"Perjalanan tidak dijalankan: {sebab}",
                    kini, null, null, new { rancang = p.RancangBertolak }));
                return new HasilPenilaian(TidakDijalankan, null, null, null, tiba, tiba.Count(x => x is not null), null, false, false,
                    lewatDiamaran, sisihanDiamaran, sebab, amaran);
            }
            return new HasilPenilaian(Dijadualkan, null, null, null, tiba, tiba.Count(x => x is not null), null, null, null,
                lewatDiamaran, sisihanDiamaran, null, amaran);
        }

        // ---- route deviation while running: every fix over the last SisihanLaluanMinit is off the route
        var selepasBertolak = titik.Where(x => x.Masa >= bertolak).ToList();
        var akhirTiba = tiba[^1];
        if (!sisihanDiamaran && laluan.Count >= 2 && akhirTiba is null)
        {
            var tempoh = TimeSpan.FromMinutes(t.SisihanLaluanMinit);
            var semasa = selepasBertolak.Count > 0 ? selepasBertolak[^1].Masa : (DateTimeOffset?)null;
            if (semasa is { } s)
            {
                var akhir = selepasBertolak.Where(x => x.Masa >= s - tempoh).ToList();
                var cukup = akhir.Count >= 2 && akhir[^1].Masa - akhir[0].Masa >= tempoh * 0.9;
                if (cukup && akhir.All(x => JarakKeLaluan(x, laluan) > t.SisihanLaluanM))
                {
                    sisihanDiamaran = true;
                    var x = akhir[^1];
                    var m = JarakKeLaluan(x, laluan);
                    amaran.Add(new AmaranBas(JenisAmaranBas.SisihanLaluan, "SEDERHANA",
                        $"Menyimpang dari laluan sejauh {Math.Round(m)} m selama {t.SisihanLaluanMinit} minit", x.Masa, x.Latitud, x.Longitud,
                        new { jarakM = Math.Round(m), had = t.SisihanLaluanM }));
                }
            }
        }

        var selesai = akhirTiba is not null || kini > p.RancangTiba + TimeSpan.FromMinutes(t.TamatSelepasMinit);
        var dilawati = tiba.Count(x => x is not null);
        var hingga = akhirTiba ?? (selepasBertolak.Count > 0 ? selepasBertolak[^1].Masa : bertolak.Value);
        var jarak = PanjangJejak(titik.Where(x => x.Masa >= bertolak && x.Masa <= hingga).ToList());

        if (!selesai)
        {
            return new HasilPenilaian(Berjalan, bertolak, null, lewat, tiba, dilawati, jarak, tepat, null, lewatDiamaran, sisihanDiamaran, null, amaran);
        }

        var patuh = hentian.Count > 0 && dilawati * 100 >= t.PeratusHentianPatuh * hentian.Count;
        var dilangkau = hentian.Where((h, i) => tiba[i] is null).Select(h => h.Nama).ToList();
        if (dilangkau.Count > 0)
        {
            amaran.Add(new AmaranBas(JenisAmaranBas.HentianDilangkau, patuh ? "RENDAH" : "SEDERHANA",
                $"{dilangkau.Count} daripada {hentian.Count} hentian tidak dilawati: {string.Join(", ", dilangkau.Take(5))}{(dilangkau.Count > 5 ? ", …" : "")}",
                akhirTiba ?? kini, null, null, new { dilangkau }));
        }
        return new HasilPenilaian(Selesai, bertolak, akhirTiba, lewat, tiba, dilawati, jarak, tepat, patuh, lewatDiamaran, sisihanDiamaran,
            akhirTiba is null ? "Tidak tiba di hentian akhir dalam tempoh" : null, amaran);
    }

    // ------------------------------------------------------------------ geometry (equirectangular; fine at stop and route scale)

    private const double R = 6_371_000;

    public static double JarakM(double lat1, double lon1, double lat2, double lon2)
    {
        var p1 = lat1 * Math.PI / 180;
        var p2 = lat2 * Math.PI / 180;
        var dp = p2 - p1;
        var dl = (lon2 - lon1) * Math.PI / 180;
        var a = Math.Sin(dp / 2) * Math.Sin(dp / 2) + Math.Cos(p1) * Math.Cos(p2) * Math.Sin(dl / 2) * Math.Sin(dl / 2);
        return 2 * R * Math.Asin(Math.Min(1, Math.Sqrt(a)));
    }

    private static double Jarak(Titik x, HentianRancang h) => JarakM(x.Latitud, x.Longitud, h.Latitud, h.Longitud);

    /// <summary>Shortest distance in metres from a fix to a polyline.</summary>
    public static double JarakKeLaluan(Titik x, IReadOnlyList<(double Lat, double Lon)> laluan)
    {
        var kosLat = Math.Cos(x.Latitud * Math.PI / 180);
        (double X, double Y) Ke((double Lat, double Lon) p) =>
            ((p.Lon - x.Longitud) * Math.PI / 180 * R * kosLat, (p.Lat - x.Latitud) * Math.PI / 180 * R);

        var min = double.MaxValue;
        for (var i = 0; i + 1 < laluan.Count; i++)
        {
            var a = Ke(laluan[i]);
            var b = Ke(laluan[i + 1]);
            var dx = b.X - a.X;
            var dy = b.Y - a.Y;
            var len2 = dx * dx + dy * dy;
            var u = len2 == 0 ? 0 : Math.Clamp(-(a.X * dx + a.Y * dy) / len2, 0, 1);
            var px = a.X + u * dx;
            var py = a.Y + u * dy;
            min = Math.Min(min, Math.Sqrt(px * px + py * py));
        }
        return min;
    }

    public static double? PanjangJejak(IReadOnlyList<Titik> titik)
    {
        if (titik.Count < 2) return null;
        double jumlah = 0;
        for (var i = 1; i < titik.Count; i++) jumlah += JarakM(titik[i - 1].Latitud, titik[i - 1].Longitud, titik[i].Latitud, titik[i].Longitud);
        return Math.Round(jumlah / 1000, 2);
    }
}

/// <summary>Alert codes raised by Mod Bas and Mod Barangan, stored in telematik.amaran.jenis.</summary>
public static class JenisAmaranBas
{
    public const string LewatBertolak = "LEWAT_BERTOLAK";
    public const string TidakDijalankan = "PERJALANAN_TIDAK_DIJALANKAN";
    public const string SisihanLaluan = "SISIHAN_LALUAN";
    public const string HentianDilangkau = "HENTIAN_DILANGKAU";
    public const string LebihMuatan = "LEBIH_MUATAN";
    public const string LewatTiba = "LEWAT_TIBA";
    public const string PuspakomTamat = "PUSPAKOM_TAMAT";
    public const string PermitTamat = "PERMIT_TAMAT";
    public const string TobtabTidakSah = "TOBTAB_TIDAK_SAH";
}
