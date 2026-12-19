using Pmhs.Api.Bas;

namespace Pmhs.Api.Perancang;

/// <summary>A stop the planner may use.</summary>
public sealed record HentianJp(int Id, string Kod, string Nama, double Latitud, double Longitud, bool MesraOku = false);

/// <summary>One call of a trip at a stop. <see cref="Masa"/> is the expected time (schedule plus live delay).</summary>
public sealed record WaktuHentian(int HentianId, int Urutan, DateTimeOffset Rancang, DateTimeOffset Masa, bool Dilawati = false);

/// <summary>One bus trip of the day with its calls in stop order.</summary>
public sealed record TripJp(long Id, int LaluanId, string KodLaluan, string NamaLaluan, string Mod, string SyarikatId, string? NoPendaftaran,
    string Status, int LewatSaat, IReadOnlyList<WaktuHentian> Hentian);

/// <summary>Planner settings (parameters jp.*). Defaults match the seeded values.</summary>
public sealed record TetapanJp(int JalanMaksM = 800, int RadiusTukarM = 300, int LajuJalanMMinit = 75, decimal FaktorJalan = 1.3m,
    int MinitTukar = 3, int MaksTukar = 2, int Bilangan = 3, int JamTetingkap = 3);

public sealed record TitikJp(double Latitud, double Longitud, string Nama);

/// <summary>A stop passed on a bus leg.</summary>
public sealed record HentianKaki(string Kod, string Nama, double Latitud, double Longitud, DateTimeOffset Rancang, DateTimeOffset Masa);

/// <summary>A leg: JALAN (walk) or BAS. Bus legs carry the trip, its live delay and the stops ridden.</summary>
public sealed record Kaki(string Jenis, string DariNama, double DariLat, double DariLon, string KeNama, double KeLat, double KeLon,
    DateTimeOffset Mula, DateTimeOffset Tamat, int JarakM, long? PerjalananId = null, int? LaluanId = null, string? KodLaluan = null,
    string? NamaLaluan = null, string? Mod = null, string? NoPendaftaran = null, int LewatSaat = 0, IReadOnlyList<HentianKaki>? Hentian = null);

public sealed record Cadangan(DateTimeOffset Bertolak, DateTimeOffset Tiba, int MinitJumlah, int Pertukaran, int JalanM, IReadOnlyList<Kaki> Kaki);

public static class Keutamaan
{
    public const string Pantas = "PANTAS";
    public const string KurangPertukaran = "KURANG_PERTUKARAN";
    public const string KurangJalan = "KURANG_JALAN";
    public static readonly IReadOnlySet<string> Semua = new HashSet<string>(StringComparer.Ordinal) { Pantas, KurangPertukaran, KurangJalan };
}

/// <summary>
/// Journey search over the day's bus trips (SF-JP). A small round-based search in the style of RAPTOR: round k finds the
/// earliest arrival at every stop using at most k buses, with walking from the origin, between nearby stops (transfers)
/// and to the destination. Pure (no database), so it is unit tested directly. Walking distance is straight-line distance
/// times a detour factor; there is no street network yet (GUESS: good enough until APAD picks a routing engine such as
/// OpenTripPlanner or Valhalla on MyGovCloud).
/// </summary>
public static class PerancangPerjalanan
{
    private sealed record Label(DateTimeOffset Masa, int Pusingan, string Jenis, int Trip = -1, int Naik = -1, int Turun = -1, int DariHentian = -1);

    public static int JarakJalanM(double lat1, double lon1, double lat2, double lon2, TetapanJp t) =>
        (int)Math.Round(PenilaiPerjalanan.JarakM(lat1, lon1, lat2, lon2) * (double)t.FaktorJalan);

    public static TimeSpan MasaJalan(int jarakM, TetapanJp t) =>
        TimeSpan.FromMinutes(Math.Ceiling(jarakM / (double)Math.Max(1, t.LajuJalanMMinit)));

    /// <summary>
    /// Suggestions leaving at or after <paramref name="bertolak"/> (or arriving by <paramref name="tibaSebelum"/> when set),
    /// sorted by <paramref name="keutamaan"/>, at most <see cref="TetapanJp.Bilangan"/>.
    /// </summary>
    public static IReadOnlyList<Cadangan> Cari(TitikJp asal, TitikJp destinasi, DateTimeOffset bertolak, IReadOnlyList<HentianJp> hentian,
        IReadOnlyList<TripJp> trip, TetapanJp t, string keutamaan = Keutamaan.Pantas, DateTimeOffset? tibaSebelum = null)
    {
        var semua = new List<Cadangan>();
        var jalanTerus = JarakJalanM(asal.Latitud, asal.Longitud, destinasi.Latitud, destinasi.Longitud, t);

        var mula = tibaSebelum is { } tb ? tb - TimeSpan.FromHours(t.JamTetingkap) : bertolak;
        var had = tibaSebelum ?? bertolak + TimeSpan.FromHours(t.JamTetingkap) + TimeSpan.FromHours(6);
        // Each pass finds the best journeys from "mula"; the next pass starts just after the first bus of the fastest one,
        // which yields the following departures. Arrive-by searches need more passes to reach the deadline.
        var pusinganMaks = tibaSebelum is null ? t.Bilangan * 2 + 2 : 40;
        var kunci = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < pusinganMaks; i++)
        {
            var hasil = SatuCarian(asal, destinasi, mula, hentian, trip, t);
            if (hasil.Count == 0) break;
            foreach (var c in hasil)
            {
                var k = string.Join('>', c.Kaki.Where(x => x.Jenis == "BAS").Select(x => x.PerjalananId));
                if (kunci.Add(k)) semua.Add(c);
            }
            var pertama = hasil.Select(c => c.Kaki.First(x => x.Jenis == "BAS").Mula).Min();
            var jalanAwal = hasil.Select(c => c.Kaki[0].Jenis == "JALAN" ? c.Kaki[0].Tamat - c.Kaki[0].Mula : TimeSpan.Zero).Min();
            var seterusnya = pertama - jalanAwal + TimeSpan.FromMinutes(1);
            if (seterusnya <= mula) seterusnya = mula + TimeSpan.FromMinutes(1);
            mula = seterusnya;
            if (mula > had) break;
            if (tibaSebelum is null && semua.Count >= t.Bilangan * 2) break;
        }

        if (jalanTerus <= t.JalanMaksM)
        {
            var m = tibaSebelum is { } a ? a - MasaJalan(jalanTerus, t) : bertolak;
            semua.Add(new Cadangan(m, m + MasaJalan(jalanTerus, t), (int)MasaJalan(jalanTerus, t).TotalMinutes, 0, jalanTerus,
                [new Kaki("JALAN", asal.Nama, asal.Latitud, asal.Longitud, destinasi.Nama, destinasi.Latitud, destinasi.Longitud,
                    m, m + MasaJalan(jalanTerus, t), jalanTerus)]));
        }

        IEnumerable<Cadangan> q = semua;
        if (tibaSebelum is { } sebelum)
        {
            q = q.Where(c => c.Tiba <= sebelum && c.Bertolak >= bertolak.AddHours(-24)).OrderByDescending(c => c.Bertolak);
            q = q.Take(Math.Max(t.Bilangan * 2, t.Bilangan));
        }
        q = keutamaan switch
        {
            Keutamaan.KurangPertukaran => q.OrderBy(c => c.Pertukaran).ThenBy(c => c.Tiba).ThenBy(c => c.JalanM),
            Keutamaan.KurangJalan => q.OrderBy(c => c.JalanM).ThenBy(c => c.Tiba).ThenBy(c => c.Pertukaran),
            _ => tibaSebelum is null
                ? q.OrderBy(c => c.Tiba).ThenBy(c => c.Pertukaran).ThenByDescending(c => c.Bertolak)
                : q.OrderByDescending(c => c.Bertolak).ThenBy(c => c.Tiba),
        };
        return q.Take(t.Bilangan).ToList();
    }

    /// <summary>One round-based search from a fixed start time. Returns the Pareto set (fewer buses vs earlier arrival).</summary>
    private static List<Cadangan> SatuCarian(TitikJp asal, TitikJp destinasi, DateTimeOffset mula, IReadOnlyList<HentianJp> hentian,
        IReadOnlyList<TripJp> trip, TetapanJp t)
    {
        var indeks = new Dictionary<int, int>(hentian.Count);
        for (var i = 0; i < hentian.Count; i++) indeks[hentian[i].Id] = i;
        var n = hentian.Count;

        // Walking from the origin (round 0).
        var terbaik = new Label?[n];
        for (var i = 0; i < n; i++)
        {
            var j = JarakJalanM(asal.Latitud, asal.Longitud, hentian[i].Latitud, hentian[i].Longitud, t);
            if (j <= t.JalanMaksM) terbaik[i] = new Label(mula + MasaJalan(j, t), 0, "ASAL");
        }

        // Walking to the destination, per stop.
        var keDestinasi = new int?[n];
        for (var i = 0; i < n; i++)
        {
            var j = JarakJalanM(hentian[i].Latitud, hentian[i].Longitud, destinasi.Latitud, destinasi.Longitud, t);
            if (j <= t.JalanMaksM) keDestinasi[i] = j;
        }
        if (!terbaik.Any(x => x is not null) || !keDestinasi.Any(x => x is not null)) return [];

        // Nearby stop pairs for transfers.
        var jiran = new List<(int Ke, int Jarak)>[n];
        for (var i = 0; i < n; i++)
        {
            jiran[i] = [];
            if (t.RadiusTukarM <= 0) continue;
            for (var k = 0; k < n; k++)
            {
                if (k == i) continue;
                var j = JarakJalanM(hentian[i].Latitud, hentian[i].Longitud, hentian[k].Latitud, hentian[k].Longitud, t);
                if (j <= t.RadiusTukarM) jiran[i].Add((k, j));
            }
        }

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
                            var l = new Label(w.Masa, k, "BAS", ti, naik, si);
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

            // Transfers on foot from stops reached by bus in this round.
            for (var s = 0; s < n; s++)
            {
                if (pusingan[s] is not { Jenis: "BAS" } b) continue;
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

            // Best arrival at the destination using exactly this round's bus arrivals.
            (int Hentian, DateTimeOffset Tiba)? baik = null;
            for (var s = 0; s < n; s++)
            {
                if (pusingan[s] is not { Jenis: "BAS" } b || keDestinasi[s] is not { } j) continue;
                var tiba = b.Masa + MasaJalan(j, t);
                if (baik is null || tiba < baik.Value.Tiba) baik = (s, tiba);
            }
            if (baik is { } x && (tibaTerbaik is null || x.Tiba < tibaTerbaik))
            {
                tibaTerbaik = x.Tiba;
                keputusan.Add(Bina(asal, destinasi, mula, x.Hentian, keDestinasi[x.Hentian]!.Value, label, hentian, trip, t));
            }
        }
        return keputusan;
    }

    /// <summary>Walks the labels back from the last stop to the origin and builds the legs.</summary>
    private static Cadangan Bina(TitikJp asal, TitikJp destinasi, DateTimeOffset mula, int akhir, int jalanAkhir, List<Label?[]> label,
        IReadOnlyList<HentianJp> hentian, IReadOnlyList<TripJp> trip, TetapanJp t)
    {
        var kaki = new List<Kaki>();
        var s = akhir;
        var k = label.Count - 1;
        while (label[k][s] is null || label[k][s]!.Jenis != "BAS") k--;   // the round that produced the final bus arrival

        var langkah = 0;
        while (langkah++ < 50)
        {
            var l = FindLabel(label, s, k);
            if (l.Jenis == "ASAL")
            {
                var h = hentian[s];
                var j = JarakJalanM(asal.Latitud, asal.Longitud, h.Latitud, h.Longitud, t);
                var tibaHentian = kaki.Count > 0 ? kaki[0].Mula : l.Masa;
                // Leave as late as possible so the walk ends shortly before the first bus.
                var mulaJalan = tibaHentian - MasaJalan(j, t);
                if (mulaJalan < mula) mulaJalan = mula;
                if (j > 0) kaki.Insert(0, new Kaki("JALAN", asal.Nama, asal.Latitud, asal.Longitud, h.Nama, h.Latitud, h.Longitud,
                    mulaJalan, mulaJalan + MasaJalan(j, t), j));
                break;
            }
            if (l.Jenis == "JALAN")
            {
                var dari = hentian[l.DariHentian];
                var ke = hentian[s];
                var j = JarakJalanM(dari.Latitud, dari.Longitud, ke.Latitud, ke.Longitud, t);
                var m = l.Masa - MasaJalan(j, t);
                kaki.Insert(0, new Kaki("JALAN", dari.Nama, dari.Latitud, dari.Longitud, ke.Nama, ke.Latitud, ke.Longitud, m, l.Masa, j));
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
                var h = hentian.First(x => x.Id == w.HentianId);
                lalu.Add(new HentianKaki(h.Kod, h.Nama, h.Latitud, h.Longitud, w.Rancang, w.Masa));
            }
            var ha = hentian.First(x => x.Id == a.HentianId);
            var hb = hentian.First(x => x.Id == b.HentianId);
            var jarakBas = 0d;
            for (var i = 1; i < lalu.Count; i++) jarakBas += PenilaiPerjalanan.JarakM(lalu[i - 1].Latitud, lalu[i - 1].Longitud, lalu[i].Latitud, lalu[i].Longitud);
            kaki.Insert(0, new Kaki("BAS", ha.Nama, ha.Latitud, ha.Longitud, hb.Nama, hb.Latitud, hb.Longitud, a.Masa, b.Masa,
                (int)Math.Round(jarakBas), tr.Id, tr.LaluanId, tr.KodLaluan, tr.NamaLaluan, tr.Mod, tr.NoPendaftaran, tr.LewatSaat, lalu));
            s = hentian.ToList().FindIndex(x => x.Id == a.HentianId);
            k = l.Pusingan - 1;
        }

        var hAkhir = hentian[akhir];
        var tibaBas = kaki[^1].Tamat;
        if (jalanAkhir > 0)
        {
            kaki.Add(new Kaki("JALAN", hAkhir.Nama, hAkhir.Latitud, hAkhir.Longitud, destinasi.Nama, destinasi.Latitud, destinasi.Longitud,
                tibaBas, tibaBas + MasaJalan(jalanAkhir, t), jalanAkhir));
        }
        var bertolak = kaki[0].Mula;
        var tiba = kaki[^1].Tamat;
        var bas = kaki.Count(x => x.Jenis == "BAS");
        return new Cadangan(bertolak, tiba, (int)Math.Ceiling((tiba - bertolak).TotalMinutes), Math.Max(0, bas - 1),
            kaki.Where(x => x.Jenis == "JALAN").Sum(x => x.JarakM), kaki);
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
