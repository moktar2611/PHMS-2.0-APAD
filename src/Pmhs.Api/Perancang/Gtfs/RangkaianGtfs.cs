using System.Collections.Concurrent;
using Dapper;
using Npgsql;

namespace Pmhs.Api.Perancang.Gtfs;

/// <summary>A scheduled departure from an imported (GTFS) station, for the station departure board.</summary>
public sealed record PelepasanGtfs(long PerjalananId, string KodLaluan, string NamaLaluan, string Mod, string? Warna, string Destinasi,
    DateTimeOffset Masa, string? Platform);

/// <summary>
/// In-memory copy of the imported timetables, shared by all planner requests. Rebuilt when a feed is imported, switched
/// on/off or its mode rules change (checked with one small query per request). Trips of a service day are expanded
/// (calendar, calendar_dates, frequencies) once and kept for that day.
/// </summary>
public sealed class RangkaianGtfs(NpgsqlDataSource db)
{
    public static readonly TimeSpan ZonMalaysia = TimeSpan.FromHours(8);

    private readonly SemaphoreSlim _kunci = new(1, 1);
    private Gambaran _semasa = Gambaran.Kosong;

    /// <summary>The current snapshot, rebuilt first if the data changed.</summary>
    public async Task<Gambaran> AmbilAsync(CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var versi = await VersiAsync(conn, ct);
        if (versi == _semasa.Versi) return _semasa;
        await _kunci.WaitAsync(ct);
        try
        {
            if (versi != _semasa.Versi) _semasa = await BinaAsync(conn, versi, ct);
            return _semasa;
        }
        finally
        {
            _kunci.Release();
        }
    }

    private static Task<string> VersiAsync(NpgsqlConnection conn, CancellationToken ct) =>
        conn.ExecuteScalarAsync<string>(new CommandDefinition("""
            SELECT coalesce((SELECT string_agg(id || ':' || aktif || ':' || coalesce(extract(epoch FROM diimport_pada)::text, '-') || ':'
                                               || extract(epoch FROM dikemas_kini_pada)::text, ',' ORDER BY id) FROM jp.suapan_gtfs), '')
                || '|' || coalesce((SELECT max(dikemas_kini_pada)::text || count(*) FROM jp.peraturan_mod_gtfs), '')
                || '|' || coalesce((SELECT string_agg(kod || aktif::text, ',' ORDER BY kod) FROM tadbir.senarai_kod WHERE kategori = 'mod_akses_kereta_jp'), '')
            """, cancellationToken: ct))!;

    private sealed record BarisHentian(int Id, int SuapanId, string SuapanKod, string StopId, string? Kod, string Nama, double Latitud, double Longitud,
        short Jenis, string? Induk, bool MesraOku);

    private sealed record BarisLaluan(int Id, int SuapanId, string RouteId, string? Agensi, string? NamaPendek, string? NamaPanjang, string Mod,
        string? Warna, string? WarnaTeks, string Pengendali);

    private sealed record BarisPerjalanan(long Id, int LaluanId, int SuapanId, string ServiceId, string? PapanTanda);

    private sealed record BarisWaktu(long PerjalananId, int HentianId, int TibaS, int BertolakS);

    private sealed record BarisFrekuensi(long PerjalananId, int MulaS, int TamatS, int SelaS);

    private sealed record BarisKalendar(int SuapanId, string ServiceId, short Hari, DateOnly Mula, DateOnly Tamat);

    private sealed record BarisTarikh(int SuapanId, string ServiceId, DateOnly Tarikh, short Jenis);

    private static async Task<Gambaran> BinaAsync(NpgsqlConnection conn, string versi, CancellationToken ct)
    {
        var hentian = (await conn.QueryAsync<BarisHentian>(new CommandDefinition("""
            SELECT h.id AS Id, h.suapan_id AS SuapanId, s.kod AS SuapanKod, h.stop_id AS StopId, h.kod AS Kod, h.nama AS Nama,
                   ST_Y(h.lokasi::geometry) AS Latitud, ST_X(h.lokasi::geometry) AS Longitud, h.jenis AS Jenis, h.induk_stop_id AS Induk,
                   h.mesra_oku AS MesraOku
            FROM jp.g_hentian h JOIN jp.suapan_gtfs s ON s.id = h.suapan_id
            WHERE s.aktif AND s.diimport_pada IS NOT NULL
            """, cancellationToken: ct))).ToList();
        var laluan = (await conn.QueryAsync<BarisLaluan>(new CommandDefinition("""
            SELECT l.id AS Id, l.suapan_id AS SuapanId, l.route_id AS RouteId, l.agensi AS Agensi, l.nama_pendek AS NamaPendek,
                   l.nama_panjang AS NamaPanjang, l.mod AS Mod, l.warna AS Warna, l.warna_teks AS WarnaTeks, coalesce(s.pengendali, l.agensi, s.nama) AS Pengendali
            FROM jp.g_laluan l JOIN jp.suapan_gtfs s ON s.id = l.suapan_id
            WHERE s.aktif AND s.diimport_pada IS NOT NULL AND l.mod IS NOT NULL
            """, cancellationToken: ct))).ToDictionary(l => l.Id);
        var perjalanan = (await conn.QueryAsync<BarisPerjalanan>(new CommandDefinition("""
            SELECT p.id AS Id, p.laluan_id AS LaluanId, p.suapan_id AS SuapanId, p.service_id AS ServiceId, p.papan_tanda AS PapanTanda
            FROM jp.g_perjalanan p JOIN jp.g_laluan l ON l.id = p.laluan_id JOIN jp.suapan_gtfs s ON s.id = p.suapan_id
            WHERE s.aktif AND s.diimport_pada IS NOT NULL AND l.mod IS NOT NULL
            """, cancellationToken: ct))).ToList();
        var waktu = await conn.QueryAsync<BarisWaktu>(new CommandDefinition("""
            SELECT w.perjalanan_id AS PerjalananId, w.hentian_id AS HentianId, w.tiba_s AS TibaS, w.bertolak_s AS BertolakS
            FROM jp.g_waktu w JOIN jp.g_perjalanan p ON p.id = w.perjalanan_id JOIN jp.g_laluan l ON l.id = p.laluan_id
            JOIN jp.suapan_gtfs s ON s.id = p.suapan_id
            WHERE s.aktif AND s.diimport_pada IS NOT NULL AND l.mod IS NOT NULL
            ORDER BY w.perjalanan_id, w.urutan
            """, commandTimeout: 300, cancellationToken: ct));
        var frekuensi = (await conn.QueryAsync<BarisFrekuensi>(new CommandDefinition("""
            SELECT f.perjalanan_id AS PerjalananId, f.mula_s AS MulaS, f.tamat_s AS TamatS, f.sela_s AS SelaS FROM jp.g_frekuensi f
            """, cancellationToken: ct))).ToLookup(f => f.PerjalananId);
        var kalendar = (await conn.QueryAsync<BarisKalendar>(new CommandDefinition("""
            SELECT suapan_id AS SuapanId, service_id AS ServiceId, hari AS Hari, mula AS Mula, tamat AS Tamat FROM jp.g_kalendar
            """, cancellationToken: ct))).ToDictionary(k => (k.SuapanId, k.ServiceId));
        var tarikh = (await conn.QueryAsync<BarisTarikh>(new CommandDefinition("""
            SELECT suapan_id AS SuapanId, service_id AS ServiceId, tarikh AS Tarikh, jenis AS Jenis FROM jp.g_kalendar_tarikh
            """, cancellationToken: ct))).ToDictionary(k => (k.SuapanId, k.ServiceId, k.Tarikh), k => k.Jenis);
        var modAkses = (await conn.QueryAsync<string>(new CommandDefinition(
            "SELECT kod FROM tadbir.senarai_kod WHERE kategori = 'mod_akses_kereta_jp' AND aktif", cancellationToken: ct))).ToHashSet(StringComparer.Ordinal);

        var masa = waktu.GroupBy(w => w.PerjalananId).ToDictionary(g => g.Key, g => g.ToArray());
        var laluanInfo = laluan.Values.ToDictionary(l => l.Id, l => new LaluanGtfs(-l.Id, l.NamaPendek ?? l.RouteId,
            l.NamaPanjang ?? l.NamaPendek ?? l.RouteId, l.Mod, l.Warna is null ? null : "#" + l.Warna, l.WarnaTeks is null ? null : "#" + l.WarnaTeks,
            l.Pengendali));
        var templat = new List<TemplatTrip>(perjalanan.Count);
        foreach (var p in perjalanan)
        {
            if (!masa.TryGetValue(p.Id, out var w) || w.Length < 2 || !laluanInfo.TryGetValue(p.LaluanId, out var li)) continue;
            templat.Add(new TemplatTrip(p.Id, li, p.SuapanId, p.ServiceId, p.PapanTanda, w.Select(x => x.HentianId).ToArray(),
                w.Select(x => x.TibaS).ToArray(), w.Select(x => x.BertolakS).ToArray(),
                frekuensi[p.Id].Select(f => (f.MulaS, f.TamatS, f.SelaS)).ToArray()));
        }

        // Stops that some trip calls at are the planner's stops; stations (location_type 1) are only for search.
        var dipakai = templat.SelectMany(t => t.Hentian).ToHashSet();
        var modHentian = new Dictionary<int, HashSet<string>>();
        foreach (var t in templat)
        {
            foreach (var h in t.Hentian)
            {
                if (!modHentian.TryGetValue(h, out var s)) modHentian[h] = s = new HashSet<string>(StringComparer.Ordinal);
                s.Add(t.Laluan.Mod);
            }
        }
        var semuaHentian = hentian.ToDictionary(h => h.Id);
        var stesenInduk = hentian.Where(h => h.Jenis == 1).ToDictionary(h => (h.SuapanId, h.StopId));
        var jp = new List<HentianJp>();
        var kod = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var akses = new HashSet<int>();
        foreach (var h in hentian)
        {
            if (!dipakai.Contains(h.Id)) continue;
            var nama = h.Induk is { } ind && stesenInduk.TryGetValue((h.SuapanId, ind), out var st) ? st.Nama : h.Nama;
            var k = $"{h.SuapanKod}:{h.StopId}";
            jp.Add(new HentianJp(-h.Id, k, nama, h.Latitud, h.Longitud, h.MesraOku));
            kod[k] = h.Id;
            if (modHentian.TryGetValue(h.Id, out var m) && m.Overlaps(modAkses)) akses.Add(-h.Id);
        }
        // A station code (parent) resolves to its platforms for the departure board.
        var anak = new Dictionary<string, List<int>>(StringComparer.OrdinalIgnoreCase);
        foreach (var h in hentian.Where(h => dipakai.Contains(h.Id)))
        {
            var kunciInduk = h.Induk is { } i ? $"{h.SuapanKod}:{i}" : $"{h.SuapanKod}:{h.StopId}";
            if (!anak.TryGetValue(kunciInduk, out var l)) anak[kunciInduk] = l = [];
            l.Add(h.Id);
            var sendiri = $"{h.SuapanKod}:{h.StopId}";
            if (sendiri != kunciInduk)
            {
                if (!anak.TryGetValue(sendiri, out var l2)) anak[sendiri] = l2 = [];
                l2.Add(h.Id);
            }
        }
        var namaStesen = new Dictionary<string, (string Nama, double Lat, double Lon, bool Oku)>(StringComparer.OrdinalIgnoreCase);
        foreach (var h in hentian) namaStesen[$"{h.SuapanKod}:{h.StopId}"] = (h.Nama, h.Latitud, h.Longitud, h.MesraOku);

        return new Gambaran(versi, jp, templat, kalendar.ToDictionary(k => k.Key, k => (k.Value.Hari, k.Value.Mula, k.Value.Tamat)), tarikh, akses, anak, namaStesen,
            semuaHentian.ToDictionary(x => x.Key, x => x.Value.Nama));
    }

    public sealed record LaluanGtfs(int Id, string Kod, string Nama, string Mod, string? Warna, string? WarnaTeks, string Pengendali);

    public sealed record TemplatTrip(long Id, LaluanGtfs Laluan, int SuapanId, string ServiceId, string? PapanTanda, int[] Hentian, int[] Tiba,
        int[] Bertolak, (int Mula, int Tamat, int Sela)[] Frekuensi);

    /// <summary>One run of a trip on a service day: absolute seconds after that day's midnight.</summary>
    public sealed record TripHari(long Id, TemplatTrip Templat, int Anjakan)
    {
        public int Mula => Templat.Bertolak[0] + Anjakan;
        public int Tamat => Templat.Tiba[^1] + Anjakan;
    }

    public sealed class Gambaran(string versi, IReadOnlyList<HentianJp> hentian, IReadOnlyList<TemplatTrip> templat,
        Dictionary<(int, string), (short Hari, DateOnly Mula, DateOnly Tamat)> kalendar, Dictionary<(int, string, DateOnly), short> tarikh,
        IReadOnlySet<int> hentianAksesKereta, Dictionary<string, List<int>> anak,
        Dictionary<string, (string Nama, double Lat, double Lon, bool Oku)> stesen, Dictionary<int, string> namaHentian)
    {
        public static readonly Gambaran Kosong = new("", [], [], [], [], new HashSet<int>(), [], [], []);

        private readonly ConcurrentDictionary<DateOnly, TripHari[]> _hari = new();

        public string Versi { get; } = versi;

        /// <summary>Stops called at by an imported trip, with negative ids so they never clash with PMHS bus stop ids.</summary>
        public IReadOnlyList<HentianJp> Hentian { get; } = hentian;

        /// <summary>Planner stop ids (negative) whose modes are in "Stesen untuk teksi / e-hailing".</summary>
        public IReadOnlySet<int> HentianAksesKereta { get; } = hentianAksesKereta;

        public int BilanganTemplat => templat.Count;

        public bool Aktif(int suapan, string servis, DateOnly hari)
        {
            if (tarikh.TryGetValue((suapan, servis, hari), out var j)) return j == 1;
            if (!kalendar.TryGetValue((suapan, servis), out var k)) return false;
            var bit = ((int)hari.DayOfWeek + 6) % 7;   // Monday = 0
            return hari >= k.Mula && hari <= k.Tamat && (k.Hari & (1 << bit)) != 0;
        }

        public TripHari[] TripPadaHari(DateOnly hari) => _hari.GetOrAdd(hari, h =>
        {
            if (_hari.Count > 7) _hari.Clear();   // keep a few days only
            var senarai = new List<TripHari>();
            foreach (var t in templat)
            {
                if (!Aktif(t.SuapanId, t.ServiceId, h)) continue;
                if (t.Frekuensi.Length == 0)
                {
                    senarai.Add(new TripHari(t.Id * 1000, t, 0));
                    continue;
                }
                var n = 0;
                foreach (var (mula, tamat, sela) in t.Frekuensi)
                {
                    for (var s = mula; s < tamat && n < 999; s += sela, n++) senarai.Add(new TripHari(t.Id * 1000 + n, t, s - t.Bertolak[0]));
                }
            }
            return senarai.ToArray();
        });

        private static DateTimeOffset Mutlak(DateOnly hari, int saat) =>
            new DateTimeOffset(hari.ToDateTime(TimeOnly.MinValue), ZonMalaysia).AddSeconds(saat);

        private static IEnumerable<DateOnly> HariServis(DateTimeOffset dari, DateTimeOffset hingga)
        {
            var a = DateOnly.FromDateTime(dari.ToOffset(ZonMalaysia).DateTime).AddDays(-1);   // trips after midnight belong to the day before
            var b = DateOnly.FromDateTime(hingga.ToOffset(ZonMalaysia).DateTime);
            for (var d = a; d <= b; d = d.AddDays(1)) yield return d;
        }

        /// <summary>Trips of the chosen modes still running between the two times, as planner trips.</summary>
        public IReadOnlyList<TripJp> Trip(DateTimeOffset dari, DateTimeOffset hingga, IReadOnlySet<string> mod)
        {
            var hasil = new List<TripJp>();
            if (templat.Count == 0 || mod.Count == 0) return hasil;
            foreach (var hari in HariServis(dari, hingga))
            {
                var tengahMalam = Mutlak(hari, 0);
                var a = (int)(dari - tengahMalam).TotalSeconds;
                var b = (int)(hingga - tengahMalam).TotalSeconds;
                foreach (var tr in TripPadaHari(hari))
                {
                    if (tr.Tamat < a || tr.Mula > b || !mod.Contains(tr.Templat.Laluan.Mod)) continue;
                    var t = tr.Templat;
                    var w = new WaktuHentian[t.Hentian.Length];
                    for (var i = 0; i < w.Length; i++)
                    {
                        var m = tengahMalam.AddSeconds((i == w.Length - 1 ? t.Tiba[i] : t.Bertolak[i]) + tr.Anjakan);
                        w[i] = new WaktuHentian(-t.Hentian[i], i + 1, m, m);
                    }
                    var l = t.Laluan;
                    hasil.Add(new TripJp(-(tr.Id * 10 + hari.DayNumber % 10), l.Id, l.Kod, l.Nama, l.Mod, l.Pengendali, null, "DIJADUALKAN", 0, w,
                        Sumber: "GTFS", Warna: l.Warna, WarnaTeks: l.WarnaTeks, PapanTanda: t.PapanTanda));
                }
            }
            return hasil;
        }

        /// <summary>Station or platform by its public code (FEED:stop_id).</summary>
        public (string Nama, double Lat, double Lon, bool Oku)? Stesen(string kod) => stesen.TryGetValue(kod, out var s) ? s : null;

        /// <summary>Next scheduled departures at a station (all its platforms) or a single stop.</summary>
        public IReadOnlyList<PelepasanGtfs> Pelepasan(string kod, DateTimeOffset dari, DateTimeOffset hingga, IReadOnlySet<string> mod)
        {
            if (!anak.TryGetValue(kod, out var platform)) return [];
            var set = platform.ToHashSet();
            var hasil = new List<PelepasanGtfs>();
            foreach (var hari in HariServis(dari, hingga))
            {
                var tengahMalam = Mutlak(hari, 0);
                foreach (var tr in TripPadaHari(hari))
                {
                    var t = tr.Templat;
                    if (!mod.Contains(t.Laluan.Mod)) continue;
                    for (var i = 0; i < t.Hentian.Length - 1; i++)
                    {
                        if (!set.Contains(t.Hentian[i])) continue;
                        var m = tengahMalam.AddSeconds(t.Bertolak[i] + tr.Anjakan);
                        if (m < dari || m > hingga) continue;
                        var dest = t.PapanTanda ?? namaHentian.GetValueOrDefault(t.Hentian[^1], "-");
                        hasil.Add(new PelepasanGtfs(-(tr.Id * 10 + hari.DayNumber % 10), t.Laluan.Kod, t.Laluan.Nama, t.Laluan.Mod, t.Laluan.Warna, dest, m,
                            platform.Count > 1 ? namaHentian.GetValueOrDefault(t.Hentian[i]) : null));
                    }
                }
            }
            return hasil.OrderBy(p => p.Masa).ToList();
        }
    }
}
