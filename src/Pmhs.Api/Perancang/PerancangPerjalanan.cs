using Pmhs.Api.Bas;

namespace Pmhs.Api.Perancang;

/// <summary>A stop the planner may use. PMHS bus stops have positive ids, imported (GTFS) stops negative ids.</summary>
public sealed record HentianJp(int Id, string Kod, string Nama, double Latitud, double Longitud, bool MesraOku = false);

/// <summary>One call of a trip at a stop. <see cref="Masa"/> is the expected time (schedule plus live delay).</summary>
public sealed record WaktuHentian(int HentianId, int Urutan, DateTimeOffset Rancang, DateTimeOffset Masa, bool Dilawati = false);

/// <summary>
/// One trip of the day with its calls in stop order. Sumber PMHS = a bus monitored by PMHS (live delays, timeline);
/// GTFS = an imported timetable (rail, Rapid bus, ferry), scheduled times only.
/// </summary>
public sealed record TripJp(long Id, int LaluanId, string KodLaluan, string NamaLaluan, string Mod, string SyarikatId, string? NoPendaftaran,
    string Status, int LewatSaat, IReadOnlyList<WaktuHentian> Hentian, string Sumber = "PMHS", string? Warna = null, string? WarnaTeks = null,
    string? PapanTanda = null);

/// <summary>
/// Taxi or e-hailing as the first leg (origin to a station) or the last leg (station to destination). Only stops in
/// <see cref="HentianLayak"/> (stations of the modes in "Stesen untuk teksi / e-hailing") are used, the nearest
/// <see cref="BilanganStesen"/> of them, and only where walking is too far. The car leg may cover at most
/// <see cref="MaksPeratus"/> percent of the whole trip's road distance, so it stays a first/last-mile link (otherwise a car
/// to the station next to the destination would always win). <see cref="Tambang"/> gives the fare in sen for a road
/// distance in metres and a driving time in minutes.
/// </summary>
public sealed record AksesKereta(string Jenis, int MaksM, decimal FaktorJalanRaya, int LajuKmj, int MinitMenunggu, int BilanganStesen,
    IReadOnlySet<int> HentianLayak, Func<int, int, int>? Tambang = null, int MaksPeratus = 60, int MinitKeutamaanJalan = 3);

/// <summary>Planner settings (parameters jp.*). Defaults match the seeded values.</summary>
public sealed record TetapanJp(int JalanMaksM = 800, int RadiusTukarM = 300, int LajuJalanMMinit = 75, decimal FaktorJalan = 1.3m,
    int MinitTukar = 3, int MaksTukar = 2, int Bilangan = 3, int JamTetingkap = 3, AksesKereta? Kereta = null);

public sealed record TitikJp(double Latitud, double Longitud, string Nama);

/// <summary>A stop passed on a ride.</summary>
public sealed record HentianKaki(string Kod, string Nama, double Latitud, double Longitud, DateTimeOffset Rancang, DateTimeOffset Masa);

/// <summary>
/// A leg. Jenis: JALAN (walk), BAS (PMHS bus, live), TRANSIT (imported timetable: rail, Rapid bus, ferry), TEKSI or EHAILING
/// (first/last leg by car, with an estimated fare and the waiting time included in Mula..Tamat).
/// </summary>
public sealed record Kaki(string Jenis, string DariNama, double DariLat, double DariLon, string KeNama, double KeLat, double KeLon,
    DateTimeOffset Mula, DateTimeOffset Tamat, int JarakM, long? PerjalananId = null, int? LaluanId = null, string? KodLaluan = null,
    string? NamaLaluan = null, string? Mod = null, string? NoPendaftaran = null, int LewatSaat = 0, IReadOnlyList<HentianKaki>? Hentian = null,
    string? Sumber = null, string? Pengendali = null, string? Warna = null, string? WarnaTeks = null, string? PapanTanda = null,
    int? TambangSen = null, int MinitMenunggu = 0)
{
    /// <summary>True for a ride on a scheduled service (bus, rail, ferry).</summary>
    public bool Kenderaan => Jenis is JenisKaki.Bas or JenisKaki.Transit;

    /// <summary>True for a taxi or e-hailing leg.</summary>
    public bool Kereta => Jenis is JenisKaki.Teksi or JenisKaki.Ehailing;
}

public static class JenisKaki
{
    public const string Jalan = "JALAN";
    public const string Bas = "BAS";
    public const string Transit = "TRANSIT";
    public const string Teksi = "TEKSI";
    public const string Ehailing = "EHAILING";
}

public sealed record Cadangan(DateTimeOffset Bertolak, DateTimeOffset Tiba, int MinitJumlah, int Pertukaran, int JalanM, IReadOnlyList<Kaki> Kaki,
    int? TambangKeretaSen = null);

public static class Keutamaan
{
    public const string Pantas = "PANTAS";
    public const string KurangPertukaran = "KURANG_PERTUKARAN";
    public const string KurangJalan = "KURANG_JALAN";
    public static readonly IReadOnlySet<string> Semua = new HashSet<string>(StringComparer.Ordinal) { Pantas, KurangPertukaran, KurangJalan };
}

/// <summary>
/// Journey search over the day's trips of every mode (SF-JP): PMHS buses with live delays and imported timetables (MRT,
/// LRT, Monorel, BRT, ERL, KTM, Rapid bus, ferries). A small round-based search in the style of RAPTOR: round k finds the
/// earliest arrival at every stop using at most k rides, with walking (or taxi / e-hailing) from the origin, walking between
/// nearby stops (transfers, also bus to rail) and walking (or taxi / e-hailing) to the destination. Pure (no database), so
/// it is unit tested directly. Distances are straight lines times a detour factor; there is no street network yet (GUESS:
/// good enough until APAD picks a routing engine such as OpenTripPlanner or Valhalla on MyGovCloud).
/// </summary>
public static class PerancangPerjalanan
{
    private sealed record Label(DateTimeOffset Masa, int Pusingan, string Jenis, int Trip = -1, int Naik = -1, int Turun = -1, int DariHentian = -1,
        int JarakKereta = 0);

    private sealed record Konteks(IReadOnlyList<HentianJp> Hentian, Dictionary<int, int> Indeks, List<(int Ke, int Jarak)>[] Jiran);

    public static int JarakJalanM(double lat1, double lon1, double lat2, double lon2, TetapanJp t) =>
        (int)Math.Round(PenilaiPerjalanan.JarakM(lat1, lon1, lat2, lon2) * (double)t.FaktorJalan);

    public static TimeSpan MasaJalan(int jarakM, TetapanJp t) =>
        TimeSpan.FromMinutes(Math.Ceiling(jarakM / (double)Math.Max(1, t.LajuJalanMMinit)));

    public static int JarakJalanRayaM(double lat1, double lon1, double lat2, double lon2, AksesKereta k) =>
        (int)Math.Round(PenilaiPerjalanan.JarakM(lat1, lon1, lat2, lon2) * (double)k.FaktorJalanRaya);

    /// <summary>Driving time only (no waiting).</summary>
    public static int MinitPandu(int jarakM, AksesKereta k) => (int)Math.Ceiling(jarakM / 1000d / Math.Max(1, k.LajuKmj) * 60);

    private static TimeSpan MasaKereta(int jarakM, AksesKereta k) => TimeSpan.FromMinutes(k.MinitMenunggu + MinitPandu(jarakM, k));

    /// <summary>
    /// Suggestions leaving at or after <paramref name="bertolak"/> (or arriving by <paramref name="tibaSebelum"/> when set),
    /// sorted by <paramref name="keutamaan"/>, at most <see cref="TetapanJp.Bilangan"/>. With <see cref="TetapanJp.Kereta"/>
    /// set, journeys with a taxi / e-hailing first or last leg are searched too and the best of them is always kept.
    /// </summary>
    public static IReadOnlyList<Cadangan> Cari(TitikJp asal, TitikJp destinasi, DateTimeOffset bertolak, IReadOnlyList<HentianJp> hentian,
        IReadOnlyList<TripJp> trip, TetapanJp t, string keutamaan = Keutamaan.Pantas, DateTimeOffset? tibaSebelum = null)
    {
        var ktx = BinaKonteks(hentian, t);
        var jalan = CariSatuJenis(asal, destinasi, bertolak, ktx, trip, t with { Kereta = null }, tibaSebelum);
        var kereta = t.Kereta is null ? [] : CariSatuJenis(asal, destinasi, bertolak, ktx, trip, t, tibaSebelum)
            .Where(c => c.Kaki.Any(k => k.Kereta)).ToList();

        var jalanTerus = JarakJalanM(asal.Latitud, asal.Longitud, destinasi.Latitud, destinasi.Longitud, t);
        if (jalanTerus <= t.JalanMaksM)
        {
            var m = tibaSebelum is { } a ? a - MasaJalan(jalanTerus, t) : bertolak;
            jalan.Add(new Cadangan(m, m + MasaJalan(jalanTerus, t), (int)MasaJalan(jalanTerus, t).TotalMinutes, 0, jalanTerus,
                [new Kaki(JenisKaki.Jalan, asal.Nama, asal.Latitud, asal.Longitud, destinasi.Nama, destinasi.Latitud, destinasi.Longitud,
                    m, m + MasaJalan(jalanTerus, t), jalanTerus)]));
        }

        var a1 = Susun(jalan, keutamaan, tibaSebelum, bertolak).ToList();
        var a2 = Susun(kereta, keutamaan, tibaSebelum, bertolak).ToList();
        if (a2.Count == 0) return a1.Take(t.Bilangan).ToList();
        if (a1.Count == 0) return a2.Take(t.Bilangan).ToList();
        // Mix: the best journeys overall, but always the best walking-only one and the best one with taxi / e-hailing.
        var gabung = Susun(a1.Concat(a2).ToList(), keutamaan, tibaSebelum, bertolak).Take(t.Bilangan).ToList();
        if (t.Bilangan < 2) return gabung;
        foreach (var wajib in new[] { a1[0], a2[0] })
        {
            if (gabung.Contains(wajib)) continue;
            if (gabung.Count >= t.Bilangan) gabung.RemoveAt(gabung.FindLastIndex(c => c != a1[0] && c != a2[0]));
            gabung.Add(wajib);
        }
        return Susun(gabung, keutamaan, tibaSebelum, bertolak).ToList();
    }

    private static IEnumerable<Cadangan> Susun(List<Cadangan> semua, string keutamaan, DateTimeOffset? tibaSebelum, DateTimeOffset bertolak)
    {
        IEnumerable<Cadangan> q = semua;
        if (tibaSebelum is { } sebelum)
        {
            q = q.Where(c => c.Tiba <= sebelum && c.Bertolak >= bertolak.AddHours(-24));
        }
        return keutamaan switch
        {
            Keutamaan.KurangPertukaran => q.OrderBy(c => c.Pertukaran).ThenBy(c => c.Tiba).ThenBy(c => c.JalanM),
            Keutamaan.KurangJalan => q.OrderBy(c => c.JalanM).ThenBy(c => c.Tiba).ThenBy(c => c.Pertukaran),
            _ => tibaSebelum is null
                ? q.OrderBy(c => c.Tiba).ThenBy(c => c.Pertukaran).ThenByDescending(c => c.Bertolak)
                : q.OrderByDescending(c => c.Bertolak).ThenBy(c => c.Tiba),
        };
    }

    private static List<Cadangan> CariSatuJenis(TitikJp asal, TitikJp destinasi, DateTimeOffset bertolak, Konteks ktx, IReadOnlyList<TripJp> trip,
        TetapanJp t, DateTimeOffset? tibaSebelum)
    {
        var semua = new List<Cadangan>();
        var mula = tibaSebelum is { } tb ? tb - TimeSpan.FromHours(t.JamTetingkap) : bertolak;
        var had = tibaSebelum ?? bertolak + TimeSpan.FromHours(t.JamTetingkap) + TimeSpan.FromHours(6);
        // Each pass finds the best journeys from "mula"; the next pass starts just after the first ride of the fastest one,
        // which yields the following departures. Arrive-by searches need more passes to reach the deadline.
        var pusinganMaks = tibaSebelum is null ? t.Bilangan * 2 + 2 : 40;
        var kunci = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < pusinganMaks; i++)
        {
            var hasil = SatuCarian(asal, destinasi, mula, ktx, trip, t);
            if (hasil.Count == 0) break;
            foreach (var c in hasil)
            {
                var k = string.Join('>', c.Kaki.Where(x => x.Kenderaan || x.Kereta).Select(x => x.Kereta ? x.Jenis : x.PerjalananId.ToString()));
                if (kunci.Add(k)) semua.Add(c);
            }
            var pertama = hasil.Select(c => c.Kaki.First(x => x.Kenderaan).Mula).Min();
            var jalanAwal = hasil.Select(c => !c.Kaki[0].Kenderaan ? c.Kaki[0].Tamat - c.Kaki[0].Mula : TimeSpan.Zero).Min();
            var seterusnya = pertama - jalanAwal + TimeSpan.FromMinutes(1);
            if (seterusnya <= mula) seterusnya = mula + TimeSpan.FromMinutes(1);
            mula = seterusnya;
            if (mula > had) break;
            if (tibaSebelum is null && semua.Count >= t.Bilangan * 2) break;
        }
        if (tibaSebelum is { } sebelum)
        {
            semua = semua.Where(c => c.Tiba <= sebelum).OrderByDescending(c => c.Bertolak).Take(t.Bilangan * 2).ToList();
        }
        return semua;
    }

    /// <summary>Stop index and the pairs of stops close enough to walk between (grid lookup, so thousands of stops stay fast).</summary>
    private static Konteks BinaKonteks(IReadOnlyList<HentianJp> hentian, TetapanJp t)
    {
        var n = hentian.Count;
        var indeks = new Dictionary<int, int>(n);
        for (var i = 0; i < n; i++) indeks[hentian[i].Id] = i;
        var jiran = new List<(int Ke, int Jarak)>[n];
        for (var i = 0; i < n; i++) jiran[i] = [];
        if (t.RadiusTukarM <= 0 || n == 0) return new Konteks(hentian, indeks, jiran);

        // Cell size in degrees big enough that every neighbour is in the 3x3 block around a stop.
        var sel = t.RadiusTukarM / (double)t.FaktorJalan / 111_000d * 1.2 + 1e-6;
        var grid = new Dictionary<(int, int), List<int>>();
        (int, int) Sel(HentianJp h) => ((int)Math.Floor(h.Latitud / sel), (int)Math.Floor(h.Longitud / sel / Math.Max(0.2, Math.Cos(h.Latitud * Math.PI / 180))));
        for (var i = 0; i < n; i++)
        {
            var c = Sel(hentian[i]);
            if (!grid.TryGetValue(c, out var l)) grid[c] = l = [];
            l.Add(i);
        }
        for (var i = 0; i < n; i++)
        {
            var (a, b) = Sel(hentian[i]);
            for (var da = -1; da <= 1; da++)
                for (var db = -1; db <= 1; db++)
                {
                    if (!grid.TryGetValue((a + da, b + db), out var l)) continue;
                    foreach (var k in l)
                    {
                        if (k == i) continue;
                        var j = JarakJalanM(hentian[i].Latitud, hentian[i].Longitud, hentian[k].Latitud, hentian[k].Longitud, t);
                        if (j <= t.RadiusTukarM) jiran[i].Add((k, j));
                    }
                }
        }
        return new Konteks(hentian, indeks, jiran);
    }

    /// <summary>Car access candidates: the nearest eligible stations that are too far to walk to but within the car limit.</summary>
    private static List<(int Hentian, int Jarak)> CalonKereta(TitikJp titik, TitikJp hujungLain, Konteks ktx, TetapanJp t)
    {
        var k = t.Kereta!;
        var had = Math.Min(k.MaksM, JarakJalanRayaM(titik.Latitud, titik.Longitud, hujungLain.Latitud, hujungLain.Longitud, k) * k.MaksPeratus / 100);
        var calon = new List<(int, int)>();
        foreach (var id in k.HentianLayak)
        {
            if (!ktx.Indeks.TryGetValue(id, out var i)) continue;
            var h = ktx.Hentian[i];
            if (JarakJalanM(titik.Latitud, titik.Longitud, h.Latitud, h.Longitud, t) <= t.JalanMaksM) continue;
            var j = JarakJalanRayaM(titik.Latitud, titik.Longitud, h.Latitud, h.Longitud, k);
            if (j <= had) calon.Add((i, j));
        }
        return calon.OrderBy(x => x.Item2).Take(k.BilanganStesen).ToList();
    }

    /// <summary>One round-based search from a fixed start time. Returns the Pareto set (fewer rides vs earlier arrival).</summary>
    private static List<Cadangan> SatuCarian(TitikJp asal, TitikJp destinasi, DateTimeOffset mula, Konteks ktx, IReadOnlyList<TripJp> trip, TetapanJp t)
    {
        var hentian = ktx.Hentian;
        var indeks = ktx.Indeks;
        var jiran = ktx.Jiran;
        var n = hentian.Count;

        // Walking (or a taxi / e-hailing ride) from the origin (round 0).
        var terbaik = new Label?[n];
        for (var i = 0; i < n; i++)
        {
            var j = JarakJalanM(asal.Latitud, asal.Longitud, hentian[i].Latitud, hentian[i].Longitud, t);
            if (j <= t.JalanMaksM) terbaik[i] = new Label(mula + MasaJalan(j, t), 0, "ASAL");
        }
        if (t.Kereta is { } kr)
        {
            foreach (var (i, j) in CalonKereta(asal, destinasi, ktx, t))
            {
                var m = mula + MasaKereta(j, kr);
                if (terbaik[i] is null || m < terbaik[i]!.Masa) terbaik[i] = new Label(m, 0, "ASAL", JarakKereta: j);
            }
        }

        // Walking (or taxi / e-hailing) to the destination, per stop: (metres, by car).
        var keDestinasi = new (int Jarak, bool Kereta)?[n];
        for (var i = 0; i < n; i++)
        {
            var j = JarakJalanM(hentian[i].Latitud, hentian[i].Longitud, destinasi.Latitud, destinasi.Longitud, t);
            if (j <= t.JalanMaksM) keDestinasi[i] = (j, false);
        }
        if (t.Kereta is not null)
        {
            foreach (var (i, j) in CalonKereta(destinasi, asal, ktx, t)) keDestinasi[i] ??= (j, true);
        }
        if (!terbaik.Any(x => x is not null) || !keDestinasi.Any(x => x is not null)) return [];
        TimeSpan MasaAkhir((int Jarak, bool Kereta) x) => x.Kereta ? MasaKereta(x.Jarak, t.Kereta!) : MasaJalan(x.Jarak, t);

        var label = new List<Label?[]> { (Label?[])terbaik.Clone() };
        var keputusan = new List<Cadangan>();
        DateTimeOffset? tibaTerbaik = null;

        for (var k = 1; k <= t.MaksTukar + 1; k++)
        {
            var pusingan = new Label?[n];
            var sebelum = (Label?[])terbaik.Clone();
            for (var ti = 0; ti < trip.Count; ti++)
            {
                var tr = trip[ti];
                var naik = -1;
                for (var si = 0; si < tr.Hentian.Count; si++)
                {
                    if (!indeks.TryGetValue(tr.Hentian[si].HentianId, out var s)) continue;
                    var w = tr.Hentian[si];
                    if (naik >= 0 && !w.Dilawati)
                    {
                        if (terbaik[s] is null || w.Masa < terbaik[s]!.Masa)
                        {
                            var l = new Label(w.Masa, k, "NAIK", ti, naik, si);
                            pusingan[s] = l;
                            terbaik[s] = l;
                        }
                    }
                    // Board at the first stop of this trip we can reach in time (from an earlier round), unless the bus has passed it.
                    if (naik < 0 && !w.Dilawati && si < tr.Hentian.Count - 1 && sebelum[s] is { } p && p.Pusingan < k)
                    {
                        var sedia = p.Masa + (p.Jenis == "ASAL" ? TimeSpan.Zero : TimeSpan.FromMinutes(t.MinitTukar));
                        if (sedia <= w.Masa) naik = si;
                    }
                }
            }

            // Transfers on foot from stops reached by a ride in this round.
            for (var s = 0; s < n; s++)
            {
                if (pusingan[s] is not { Jenis: "NAIK" } b) continue;
                foreach (var (ke, jarak) in jiran[s])
                {
                    var m = b.Masa + MasaJalan(jarak, t);
                    if (terbaik[ke] is null || m < terbaik[ke]!.Masa)
                    {
                        var l = new Label(m, k, "JALAN", DariHentian: s);
                        pusingan[ke] = l;
                        terbaik[ke] = l;
                    }
                }
            }
            label.Add(pusingan);
            if (pusingan.All(x => x is null)) break;

            // Best arrival at the destination using exactly this round's ride arrivals. A taxi / e-hailing last leg must beat
            // walking from another stop by more than MinitKeutamaanJalan minutes, so a short walk is not swapped for a car.
            (int Hentian, DateTimeOffset Tiba, DateTimeOffset Banding)? baik = null;
            var penalti = TimeSpan.FromMinutes(t.Kereta?.MinitKeutamaanJalan ?? 0);
            for (var s = 0; s < n; s++)
            {
                if (pusingan[s] is not { Jenis: "NAIK" } b || keDestinasi[s] is not { } j) continue;
                var tiba = b.Masa + MasaAkhir(j);
                var banding = j.Kereta ? tiba + penalti : tiba;
                if (baik is null || banding < baik.Value.Banding) baik = (s, tiba, banding);
            }
            if (baik is { } x && (tibaTerbaik is null || x.Tiba < tibaTerbaik))
            {
                tibaTerbaik = x.Tiba;
                keputusan.Add(Bina(asal, destinasi, mula, x.Hentian, keDestinasi[x.Hentian]!.Value, label, ktx, trip, t));
            }
        }
        return keputusan;
    }

    private static Kaki KakiKereta(AksesKereta k, string dariNama, double dLa, double dLo, string keNama, double kLa, double kLo,
        DateTimeOffset mula, int jarak)
    {
        var pandu = MinitPandu(jarak, k);
        return new Kaki(k.Jenis, dariNama, dLa, dLo, keNama, kLa, kLo, mula, mula + MasaKereta(jarak, k), jarak, Mod: k.Jenis,
            TambangSen: k.Tambang?.Invoke(jarak, pandu), MinitMenunggu: k.MinitMenunggu);
    }

    /// <summary>Walks the labels back from the last stop to the origin and builds the legs.</summary>
    private static Cadangan Bina(TitikJp asal, TitikJp destinasi, DateTimeOffset mula, int akhir, (int Jarak, bool Kereta) keAkhir,
        List<Label?[]> label, Konteks ktx, IReadOnlyList<TripJp> trip, TetapanJp t)
    {
        var hentian = ktx.Hentian;
        var kaki = new List<Kaki>();
        var s = akhir;
        var k = label.Count - 1;
        while (label[k][s] is null || label[k][s]!.Jenis != "NAIK") k--;   // the round that produced the final ride arrival

        var langkah = 0;
        while (langkah++ < 50)
        {
            var l = FindLabel(label, s, k);
            if (l.Jenis == "ASAL")
            {
                var h = hentian[s];
                var tibaHentian = kaki.Count > 0 ? kaki[0].Mula : l.Masa;
                if (l.JarakKereta > 0 && t.Kereta is { } kr)
                {
                    // Book the car so that it arrives at the station just before the first ride.
                    var m = tibaHentian - MasaKereta(l.JarakKereta, kr);
                    if (m < mula) m = mula;
                    kaki.Insert(0, KakiKereta(kr, asal.Nama, asal.Latitud, asal.Longitud, h.Nama, h.Latitud, h.Longitud, m, l.JarakKereta));
                    break;
                }
                var j = JarakJalanM(asal.Latitud, asal.Longitud, h.Latitud, h.Longitud, t);
                // Leave as late as possible so the walk ends shortly before the first ride.
                var mulaJalan = tibaHentian - MasaJalan(j, t);
                if (mulaJalan < mula) mulaJalan = mula;
                if (j > 0) kaki.Insert(0, new Kaki(JenisKaki.Jalan, asal.Nama, asal.Latitud, asal.Longitud, h.Nama, h.Latitud, h.Longitud,
                    mulaJalan, mulaJalan + MasaJalan(j, t), j));
                break;
            }
            if (l.Jenis == "JALAN")
            {
                var dari = hentian[l.DariHentian];
                var ke = hentian[s];
                var j = JarakJalanM(dari.Latitud, dari.Longitud, ke.Latitud, ke.Longitud, t);
                var m = l.Masa - MasaJalan(j, t);
                kaki.Insert(0, new Kaki(JenisKaki.Jalan, dari.Nama, dari.Latitud, dari.Longitud, ke.Nama, ke.Latitud, ke.Longitud, m, l.Masa, j));
                s = l.DariHentian;
                k = l.Pusingan;
                continue;
            }
            var tr = trip[l.Trip];
            var a = tr.Hentian[l.Naik];
            var b = tr.Hentian[l.Turun];
            var lalu = new List<HentianKaki>();
            for (var i = l.Naik; i <= l.Turun; i++)
            {
                var w = tr.Hentian[i];
                var h = hentian[ktx.Indeks[w.HentianId]];
                lalu.Add(new HentianKaki(h.Kod, h.Nama, h.Latitud, h.Longitud, w.Rancang, w.Masa));
            }
            var ha = hentian[ktx.Indeks[a.HentianId]];
            var hb = hentian[ktx.Indeks[b.HentianId]];
            var jarakNaik = 0d;
            for (var i = 1; i < lalu.Count; i++) jarakNaik += PenilaiPerjalanan.JarakM(lalu[i - 1].Latitud, lalu[i - 1].Longitud, lalu[i].Latitud, lalu[i].Longitud);
            var gtfs = tr.Sumber == "GTFS";
            kaki.Insert(0, new Kaki(gtfs ? JenisKaki.Transit : JenisKaki.Bas, ha.Nama, ha.Latitud, ha.Longitud, hb.Nama, hb.Latitud, hb.Longitud,
                a.Masa, b.Masa, (int)Math.Round(jarakNaik), tr.Id, tr.LaluanId, tr.KodLaluan, tr.NamaLaluan, tr.Mod, tr.NoPendaftaran, tr.LewatSaat, lalu,
                tr.Sumber, gtfs ? tr.SyarikatId : null, tr.Warna, tr.WarnaTeks, tr.PapanTanda));
            s = ktx.Indeks[a.HentianId];
            k = l.Pusingan - 1;
        }

        var hAkhir = hentian[akhir];
        var tibaNaik = kaki[^1].Tamat;
        if (keAkhir.Kereta && t.Kereta is { } kk)
        {
            kaki.Add(KakiKereta(kk, hAkhir.Nama, hAkhir.Latitud, hAkhir.Longitud, destinasi.Nama, destinasi.Latitud, destinasi.Longitud, tibaNaik,
                keAkhir.Jarak));
        }
        else if (keAkhir.Jarak > 0)
        {
            kaki.Add(new Kaki(JenisKaki.Jalan, hAkhir.Nama, hAkhir.Latitud, hAkhir.Longitud, destinasi.Nama, destinasi.Latitud, destinasi.Longitud,
                tibaNaik, tibaNaik + MasaJalan(keAkhir.Jarak, t), keAkhir.Jarak));
        }
        var bertolak = kaki[0].Mula;
        var tiba = kaki[^1].Tamat;
        var naik = kaki.Count(x => x.Kenderaan);
        var kereta = kaki.Where(x => x.Kereta).ToList();
        return new Cadangan(bertolak, tiba, (int)Math.Ceiling((tiba - bertolak).TotalMinutes), Math.Max(0, naik - 1),
            kaki.Where(x => x.Jenis == JenisKaki.Jalan).Sum(x => x.JarakM), kaki,
            kereta.Count == 0 || kereta.Any(x => x.TambangSen is null) ? null : kereta.Sum(x => x.TambangSen!.Value));
    }

    /// <summary>The label that reached stop <paramref name="s"/> in round <paramref name="k"/> or, failing that, the latest earlier round.</summary>
    private static Label FindLabel(List<Label?[]> label, int s, int k)
    {
        for (var i = Math.Min(k, label.Count - 1); i >= 0; i--)
        {
            if (label[i][s] is { } l) return l;
        }
        throw new InvalidOperationException("Label hilang semasa membina perjalanan.");
    }
}

/// <summary>Expected times along a trip from the stops already observed (same rule as the GTFS-RT feed).</summary>
public static class AnggaranEta
{
    /// <summary>
    /// Observed stops keep their actual time; later stops get the schedule plus the latest observed delay (never earlier than
    /// the schedule, since a bus waits at timing points). Returns the times and the delay in seconds.
    /// </summary>
    public static (DateTimeOffset[] Masa, int LewatSaat) Kira(IReadOnlyList<DateTimeOffset> rancang, IReadOnlyList<DateTimeOffset?> sebenar)
    {
        var hasil = new DateTimeOffset[rancang.Count];
        var lewat = 0;
        for (var i = 0; i < rancang.Count; i++)
        {
            if (sebenar[i] is { } s)
            {
                lewat = (int)(s - rancang[i]).TotalSeconds;
                hasil[i] = s;
            }
            else
            {
                hasil[i] = rancang[i] + TimeSpan.FromSeconds(Math.Max(0, lewat));
            }
        }
        return (hasil, Math.Max(0, lewat));
    }
}
