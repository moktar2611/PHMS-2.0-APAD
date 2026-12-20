using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Dapper;
using Npgsql;
using NpgsqlTypes;

namespace Pmhs.Api.Perancang.Gtfs;

/// <summary>Result of one import, also stored on jp.suapan_gtfs.</summary>
public sealed record HasilImport(bool Berjaya, string Mesej, int Hentian = 0, int Laluan = 0, int Perjalanan = 0, bool TiadaPerubahan = false);

/// <summary>A GTFS file that cannot be imported. The message is shown to APAD in Rangkaian &amp; mod.</summary>
public sealed class RalatGtfs(string mesej) : Exception(mesej);

/// <summary>
/// Reads a GTFS static zip (stops, routes, trips, stop_times, calendar / calendar_dates, optional frequencies) and replaces
/// one feed's rows in jp.g_* in a single transaction, so the planner never sees half a timetable. Stop times without a time
/// (non-timepoints) are interpolated from their neighbours. Routes get their mode from jp.peraturan_mod_gtfs.
/// </summary>
public static class PengimportGtfs
{
    private const int MaksEntri = 64;

    public static string Cincang(byte[] zip) => Convert.ToHexStringLower(SHA256.HashData(zip));

    public static async Task<HasilImport> ImportAsync(NpgsqlDataSource db, int suapanId, byte[] zip, string oleh, CancellationToken ct,
        bool paksa = true)
    {
        var cincang = Cincang(zip);
        await using var conn = await db.OpenConnectionAsync(ct);
        if (!paksa)
        {
            var lama = await conn.ExecuteScalarAsync<string?>(new CommandDefinition(
                "SELECT cincang_sha256 FROM jp.suapan_gtfs WHERE id = @suapanId AND status_import = 'BERJAYA'", new { suapanId }, cancellationToken: ct));
            if (lama == cincang)
            {
                await conn.ExecuteAsync(new CommandDefinition("UPDATE jp.suapan_gtfs SET disemak_pada = now() WHERE id = @suapanId",
                    new { suapanId }, cancellationToken: ct));
                return new HasilImport(true, "Tiada perubahan sejak import terakhir.", TiadaPerubahan: true);
            }
        }

        DataGtfs data;
        try
        {
            data = Baca(zip);
        }
        catch (Exception e) when (e is RalatGtfs or InvalidDataException or FormatException)
        {
            await RekodGagalAsync(conn, suapanId, e.Message, ct);
            return new HasilImport(false, e.Message);
        }

        try
        {
            await using var tx = await conn.BeginTransactionAsync(ct);
            // Lock the feed row so two imports of the same feed cannot interleave.
            await conn.ExecuteAsync(new CommandDefinition("SELECT 1 FROM jp.suapan_gtfs WHERE id = @suapanId FOR UPDATE", new { suapanId }, tx,
                cancellationToken: ct));
            foreach (var jadual in new[] { "g_perjalanan", "g_laluan", "g_hentian", "g_kalendar", "g_kalendar_tarikh" })
            {
                await conn.ExecuteAsync(new CommandDefinition($"DELETE FROM jp.{jadual} WHERE suapan_id = @suapanId", new { suapanId }, tx,
                    commandTimeout: 600, cancellationToken: ct));
            }
            await TulisAsync(conn, suapanId, data, ct);
            await conn.ExecuteAsync(new CommandDefinition("SELECT jp.terap_peraturan_mod(@suapanId)", new { suapanId }, tx, cancellationToken: ct));
            var (tDari, tHingga) = data.Tempoh();
            var dari = tDari?.ToDateTime(TimeOnly.MinValue);
            var hingga = tHingga?.ToDateTime(TimeOnly.MinValue);
            var mesej = data.Amaran.Count == 0 ? "Import berjaya." : "Import berjaya. " + string.Join(" ", data.Amaran.Take(5));
            await conn.ExecuteAsync(new CommandDefinition("""
                UPDATE jp.suapan_gtfs SET diimport_pada = now(), disemak_pada = now(), status_import = 'BERJAYA', mesej_import = @mesej,
                       cincang_sha256 = @cincang, bil_hentian = @h, bil_laluan = @l, bil_perjalanan = @p, sah_dari = @dari::date, sah_hingga = @hingga::date,
                       dikemas_kini_oleh = @oleh, dikemas_kini_pada = now()
                WHERE id = @suapanId
                """, new { suapanId, mesej, cincang, h = data.Hentian.Count, l = data.Laluan.Count, p = data.Perjalanan.Count, dari, hingga, oleh }, tx,
                cancellationToken: ct));
            await tx.CommitAsync(ct);
            return new HasilImport(true, mesej, data.Hentian.Count, data.Laluan.Count, data.Perjalanan.Count);
        }
        catch (PostgresException e)
        {
            await using var conn2 = await db.OpenConnectionAsync(ct);
            var mesej = "Data GTFS tidak dapat disimpan: " + e.MessageText;
            await RekodGagalAsync(conn2, suapanId, mesej, ct);
            return new HasilImport(false, mesej);
        }
    }

    private static Task RekodGagalAsync(NpgsqlConnection conn, int suapanId, string mesej, CancellationToken ct) =>
        conn.ExecuteAsync(new CommandDefinition("""
            UPDATE jp.suapan_gtfs SET disemak_pada = now(), status_import = 'GAGAL', mesej_import = left(@mesej, 2000) WHERE id = @suapanId
            """, new { suapanId, mesej }, cancellationToken: ct));

    // ---------------------------------------------------------------------------------------------------------------
    // Parsing
    // ---------------------------------------------------------------------------------------------------------------

    public sealed record GHentian(string StopId, string? Kod, string Nama, double Lat, double Lon, short Jenis, string? Induk, bool Oku);
    public sealed record GLaluan(string RouteId, string? Agensi, string? Pendek, string? Panjang, short Jenis, string? Warna, string? WarnaTeks);
    public sealed record GPerjalanan(string TripId, string RouteId, string ServiceId, string? PapanTanda, short? Arah);
    public sealed record GWaktu(string TripId, int Urutan, string StopId, int Tiba, int Bertolak);
    public sealed record GKalendar(string ServiceId, short Hari, DateOnly Mula, DateOnly Tamat);
    public sealed record GKalendarTarikh(string ServiceId, DateOnly Tarikh, short Jenis);
    public sealed record GFrekuensi(string TripId, int Mula, int Tamat, int Sela);

    public sealed class DataGtfs
    {
        public List<GHentian> Hentian { get; } = [];
        public List<GLaluan> Laluan { get; } = [];
        public List<GPerjalanan> Perjalanan { get; } = [];
        public List<GWaktu> Waktu { get; } = [];
        public List<GKalendar> Kalendar { get; } = [];
        public List<GKalendarTarikh> KalendarTarikh { get; } = [];
        public List<GFrekuensi> Frekuensi { get; } = [];
        public List<string> Amaran { get; } = [];

        public (DateOnly? Dari, DateOnly? Hingga) Tempoh()
        {
            var tarikh = Kalendar.SelectMany(k => new[] { k.Mula, k.Tamat }).Concat(KalendarTarikh.Where(k => k.Jenis == 1).Select(k => k.Tarikh)).ToList();
            return tarikh.Count == 0 ? (null, null) : (tarikh.Min(), tarikh.Max());
        }
    }

    /// <summary>Parses and checks a GTFS zip. Pure (no database) so it is unit tested directly.</summary>
    public static DataGtfs Baca(byte[] zip)
    {
        using var arkib = new ZipArchive(new MemoryStream(zip), ZipArchiveMode.Read);
        if (arkib.Entries.Count > MaksEntri) throw new RalatGtfs($"Fail zip mengandungi lebih daripada {MaksEntri} fail.");
        // Some feeds put the files in a folder inside the zip.
        var fail = arkib.Entries.Where(e => e.Name.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
            .GroupBy(e => e.Name.ToLowerInvariant()).ToDictionary(g => g.Key, g => g.First());
        foreach (var wajib in new[] { "stops.txt", "routes.txt", "trips.txt", "stop_times.txt" })
        {
            if (!fail.ContainsKey(wajib)) throw new RalatGtfs($"Fail {wajib} tiada dalam zip GTFS.");
        }
        if (!fail.ContainsKey("calendar.txt") && !fail.ContainsKey("calendar_dates.txt"))
            throw new RalatGtfs("Fail calendar.txt atau calendar_dates.txt diperlukan.");

        var d = new DataGtfs();
        var agensiLalai = (string?)null;
        if (fail.TryGetValue("agency.txt", out var ag))
        {
            foreach (var r in Baris(ag)) { agensiLalai ??= r.Ambil("agency_name"); }
        }

        foreach (var r in Baris(fail["stops.txt"]))
        {
            var id = r.Wajib("stop_id");
            var jenis = (short)(r.Integer("location_type") ?? 0);
            if (jenis is 3 or 4) continue;   // generic nodes and boarding areas are not used
            var lat = r.Perpuluhan("stop_lat");
            var lon = r.Perpuluhan("stop_lon");
            if (lat is not { } la || lon is not { } lo || la is < -90 or > 90 || lo is < -180 or > 180 || (la == 0 && lo == 0))
            {
                if (jenis == 0) d.Amaran.Add($"Hentian {id} tanpa koordinat sah diabaikan.");
                continue;
            }
            d.Hentian.Add(new GHentian(id, r.Ambil("stop_code"), r.Ambil("stop_name") ?? id, la, lo, jenis, r.Ambil("parent_station"),
                r.Integer("wheelchair_boarding") == 1));
        }
        var adaHentian = d.Hentian.Select(h => h.StopId).ToHashSet(StringComparer.Ordinal);

        foreach (var r in Baris(fail["routes.txt"]))
        {
            d.Laluan.Add(new GLaluan(r.Wajib("route_id"), r.Ambil("agency_id") is { } a && agensiLalai is null ? a : agensiLalai,
                r.Ambil("route_short_name"), r.Ambil("route_long_name"), (short)(r.Integer("route_type") ?? 3), Warna(r.Ambil("route_color")),
                Warna(r.Ambil("route_text_color"))));
        }
        var adaLaluan = d.Laluan.Select(l => l.RouteId).ToHashSet(StringComparer.Ordinal);

        foreach (var r in Baris(fail["trips.txt"]))
        {
            var route = r.Wajib("route_id");
            if (!adaLaluan.Contains(route)) { d.Amaran.Add($"Perjalanan {r.Ambil("trip_id")} merujuk laluan {route} yang tiada."); continue; }
            d.Perjalanan.Add(new GPerjalanan(r.Wajib("trip_id"), route, r.Wajib("service_id"), r.Ambil("trip_headsign"), (short?)r.Integer("direction_id")));
        }
        var adaTrip = d.Perjalanan.Select(p => p.TripId).ToHashSet(StringComparer.Ordinal);

        // stop_times: group per trip, sort by stop_sequence, interpolate missing times.
        var mentah = new Dictionary<string, List<(int Seq, string Stop, int? Tiba, int? Bertolak)>>(StringComparer.Ordinal);
        foreach (var r in Baris(fail["stop_times.txt"]))
        {
            var trip = r.Wajib("trip_id");
            if (!adaTrip.Contains(trip)) continue;
            var stop = r.Wajib("stop_id");
            if (!adaHentian.Contains(stop)) continue;
            var tiba = Masa(r.Ambil("arrival_time"));
            var tolak = Masa(r.Ambil("departure_time"));
            if (!mentah.TryGetValue(trip, out var l)) mentah[trip] = l = [];
            l.Add((r.Integer("stop_sequence") ?? l.Count, stop, tiba ?? tolak, tolak ?? tiba));
        }
        foreach (var (trip, senarai) in mentah)
        {
            senarai.Sort((a, b) => a.Seq.CompareTo(b.Seq));
            if (senarai.Count < 2 || senarai[0].Bertolak is null || senarai[^1].Tiba is null)
            {
                d.Amaran.Add($"Perjalanan {trip} tanpa masa di hentian pertama/terakhir diabaikan.");
                continue;
            }
            var tiba = senarai.Select(x => x.Tiba).ToArray();
            var tolak = senarai.Select(x => x.Bertolak).ToArray();
            Interpolasi(tiba, tolak);
            for (var i = 0; i < senarai.Count; i++) d.Waktu.Add(new GWaktu(trip, i + 1, senarai[i].Stop, tiba[i]!.Value, tolak[i]!.Value));
        }
        if (d.Waktu.Count == 0) throw new RalatGtfs("Tiada waktu perjalanan yang sah dalam stop_times.txt.");
        var tripSah = d.Waktu.Select(w => w.TripId).ToHashSet(StringComparer.Ordinal);
        d.Perjalanan.RemoveAll(p => !tripSah.Contains(p.TripId));

        if (fail.TryGetValue("calendar.txt", out var kal))
        {
            foreach (var r in Baris(kal))
            {
                var hari = 0;
                string[] nama = ["monday", "tuesday", "wednesday", "thursday", "friday", "saturday", "sunday"];
                for (var i = 0; i < 7; i++) if (r.Integer(nama[i]) == 1) hari |= 1 << i;
                d.Kalendar.Add(new GKalendar(r.Wajib("service_id"), (short)hari, Tarikh(r.Wajib("start_date")), Tarikh(r.Wajib("end_date"))));
            }
        }
        if (fail.TryGetValue("calendar_dates.txt", out var kt))
        {
            var unik = new HashSet<(string, DateOnly)>();
            foreach (var r in Baris(kt))
            {
                var s = r.Wajib("service_id");
                var t = Tarikh(r.Wajib("date"));
                var j = (short)(r.Integer("exception_type") ?? 0);
                if (j is not (1 or 2) || !unik.Add((s, t))) continue;
                d.KalendarTarikh.Add(new GKalendarTarikh(s, t, j));
            }
        }
        if (fail.TryGetValue("frequencies.txt", out var fr))
        {
            foreach (var r in Baris(fr))
            {
                var trip = r.Wajib("trip_id");
                if (!tripSah.Contains(trip)) continue;
                var mula = Masa(r.Wajib("start_time"));
                var tamat = Masa(r.Wajib("end_time"));
                var sela = r.Integer("headway_secs");
                if (mula is null || tamat is null || sela is not > 0 || tamat <= mula) continue;
                d.Frekuensi.Add(new GFrekuensi(trip, mula.Value, tamat.Value, sela.Value));
            }
            // A trip may list the same start twice; keep the first.
            var dilihat = new HashSet<(string, int)>();
            d.Frekuensi.RemoveAll(f => !dilihat.Add((f.TripId, f.Mula)));
        }
        var laluanDipakai = d.Perjalanan.Select(p => p.RouteId).ToHashSet(StringComparer.Ordinal);
        d.Laluan.RemoveAll(l => !laluanDipakai.Contains(l.RouteId));
        return d;
    }

    /// <summary>Fills missing stop times linearly by position between the nearest known times.</summary>
    internal static void Interpolasi(int?[] tiba, int?[] tolak)
    {
        var n = tiba.Length;
        var i = 0;
        while (i < n)
        {
            if (tiba[i] is not null) { i++; continue; }
            var a = i - 1;
            var b = i;
            while (b < n && tiba[b] is null) b++;
            var masaA = tolak[a]!.Value;
            var masaB = tiba[b]!.Value;
            for (var k = i; k < b; k++)
            {
                var v = masaA + (int)Math.Round((masaB - masaA) * (k - a) / (double)(b - a));
                tiba[k] = v;
                tolak[k] = v;
            }
            i = b;
        }
    }

    private static string? Warna(string? s) => s is { Length: 6 } && s.All(Uri.IsHexDigit) ? s.ToUpperInvariant() : null;

    /// <summary>HH:MM:SS (hours may pass 24) to seconds.</summary>
    public static int? Masa(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        var p = s.Trim().Split(':');
        if (p.Length != 3 || !int.TryParse(p[0], NumberStyles.None, CultureInfo.InvariantCulture, out var h)
            || !int.TryParse(p[1], NumberStyles.None, CultureInfo.InvariantCulture, out var m)
            || !int.TryParse(p[2], NumberStyles.None, CultureInfo.InvariantCulture, out var d) || h > 48 || m > 59 || d > 59)
            throw new RalatGtfs($"Masa \"{s}\" tidak sah (format HH:MM:SS).");
        return h * 3600 + m * 60 + d;
    }

    private static DateOnly Tarikh(string s) =>
        DateOnly.TryParseExact(s.Trim(), "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t)
            ? t : throw new RalatGtfs($"Tarikh \"{s}\" tidak sah (format YYYYMMDD).");

    /// <summary>One CSV row with its header, for lookups by column name.</summary>
    public readonly struct BarisCsv(Dictionary<string, int> lajur, List<string> nilai, string fail)
    {
        public string? Ambil(string nama) =>
            lajur.TryGetValue(nama, out var i) && i < nilai.Count && nilai[i].Trim() is { Length: > 0 } v ? v : null;

        public string Wajib(string nama) => Ambil(nama) ?? throw new RalatGtfs($"Lajur {nama} kosong atau tiada dalam {fail}.");

        public int? Integer(string nama) => Ambil(nama) is { } v
            ? int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var x) ? x : throw new RalatGtfs($"Nilai {nama} \"{v}\" dalam {fail} bukan nombor.")
            : null;

        public double? Perpuluhan(string nama) => Ambil(nama) is { } v
            ? double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var x) ? x : throw new RalatGtfs($"Nilai {nama} \"{v}\" dalam {fail} bukan nombor.")
            : null;
    }

    private static IEnumerable<BarisCsv> Baris(ZipArchiveEntry e)
    {
        using var s = e.Open();
        using var r = new StreamReader(s, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        var kepala = BacaRekod(r);
        if (kepala is null) yield break;
        var lajur = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < kepala.Count; i++) lajur.TryAdd(kepala[i].Trim().Trim('\uFEFF'), i);
        while (BacaRekod(r) is { } rekod)
        {
            if (rekod.Count == 1 && rekod[0].Length == 0) continue;
            yield return new BarisCsv(lajur, rekod, e.Name);
        }
    }

    /// <summary>RFC 4180 record reader: quoted fields may hold commas, quotes ("") and line breaks.</summary>
    internal static List<string>? BacaRekod(TextReader r)
    {
        var c = r.Read();
        if (c == -1) return null;
        var medan = new List<string>();
        var sb = new StringBuilder();
        var petik = false;
        while (true)
        {
            if (c == -1) { medan.Add(sb.ToString()); return medan; }
            var ch = (char)c;
            if (petik)
            {
                if (ch == '"')
                {
                    if (r.Peek() == '"') { sb.Append('"'); r.Read(); }
                    else petik = false;
                }
                else sb.Append(ch);
            }
            else if (ch == '"' && sb.Length == 0) petik = true;
            else if (ch == ',') { medan.Add(sb.ToString()); sb.Clear(); }
            else if (ch == '\n') { medan.Add(sb.ToString()); return medan; }
            else if (ch != '\r') sb.Append(ch);
            c = r.Read();
        }
    }

    // ---------------------------------------------------------------------------------------------------------------
    // Writing: COPY into temporary tables keyed by GTFS ids, then insert with joins to get the database ids.
    // ---------------------------------------------------------------------------------------------------------------

    private static async Task TulisAsync(NpgsqlConnection conn, int suapanId, DataGtfs d, CancellationToken ct)
    {
        await conn.ExecuteAsync(new CommandDefinition("""
            CREATE TEMP TABLE s_hentian (stop_id text, kod text, nama text, lat float8, lon float8, jenis int2, induk text, oku bool) ON COMMIT DROP;
            CREATE TEMP TABLE s_laluan (route_id text, agensi text, pendek text, panjang text, jenis int2, warna text, warna_teks text) ON COMMIT DROP;
            CREATE TEMP TABLE s_perjalanan (trip_id text, route_id text, service_id text, papan text, arah int2) ON COMMIT DROP;
            CREATE TEMP TABLE s_waktu (trip_id text, urutan int4, stop_id text, tiba int4, tolak int4) ON COMMIT DROP;
            CREATE TEMP TABLE s_frekuensi (trip_id text, mula int4, tamat int4, sela int4) ON COMMIT DROP;
            """, cancellationToken: ct));

        await using (var w = await conn.BeginBinaryImportAsync("COPY s_hentian FROM STDIN (FORMAT BINARY)", ct))
        {
            foreach (var h in d.Hentian)
            {
                await w.StartRowAsync(ct);
                await w.WriteAsync(h.StopId, NpgsqlDbType.Text, ct);
                await TulisTeks(w, h.Kod, ct);
                await w.WriteAsync(h.Nama.Length > 200 ? h.Nama[..200] : h.Nama, NpgsqlDbType.Text, ct);
                await w.WriteAsync(h.Lat, NpgsqlDbType.Double, ct);
                await w.WriteAsync(h.Lon, NpgsqlDbType.Double, ct);
                await w.WriteAsync(h.Jenis, NpgsqlDbType.Smallint, ct);
                await TulisTeks(w, h.Induk, ct);
                await w.WriteAsync(h.Oku, NpgsqlDbType.Boolean, ct);
            }
            await w.CompleteAsync(ct);
        }
        await using (var w = await conn.BeginBinaryImportAsync("COPY s_laluan FROM STDIN (FORMAT BINARY)", ct))
        {
            foreach (var l in d.Laluan)
            {
                await w.StartRowAsync(ct);
                await w.WriteAsync(l.RouteId, NpgsqlDbType.Text, ct);
                await TulisTeks(w, l.Agensi, ct);
                await TulisTeks(w, l.Pendek, ct);
                await TulisTeks(w, l.Panjang, ct);
                await w.WriteAsync(l.Jenis, NpgsqlDbType.Smallint, ct);
                await TulisTeks(w, l.Warna, ct);
                await TulisTeks(w, l.WarnaTeks, ct);
            }
            await w.CompleteAsync(ct);
        }
        await using (var w = await conn.BeginBinaryImportAsync("COPY s_perjalanan FROM STDIN (FORMAT BINARY)", ct))
        {
            foreach (var p in d.Perjalanan)
            {
                await w.StartRowAsync(ct);
                await w.WriteAsync(p.TripId, NpgsqlDbType.Text, ct);
                await w.WriteAsync(p.RouteId, NpgsqlDbType.Text, ct);
                await w.WriteAsync(p.ServiceId, NpgsqlDbType.Text, ct);
                await TulisTeks(w, p.PapanTanda, ct);
                if (p.Arah is { } a) await w.WriteAsync(a, NpgsqlDbType.Smallint, ct); else await w.WriteNullAsync(ct);
            }
            await w.CompleteAsync(ct);
        }
        await using (var w = await conn.BeginBinaryImportAsync("COPY s_waktu FROM STDIN (FORMAT BINARY)", ct))
        {
            foreach (var x in d.Waktu)
            {
                await w.StartRowAsync(ct);
                await w.WriteAsync(x.TripId, NpgsqlDbType.Text, ct);
                await w.WriteAsync(x.Urutan, NpgsqlDbType.Integer, ct);
                await w.WriteAsync(x.StopId, NpgsqlDbType.Text, ct);
                await w.WriteAsync(x.Tiba, NpgsqlDbType.Integer, ct);
                await w.WriteAsync(x.Bertolak, NpgsqlDbType.Integer, ct);
            }
            await w.CompleteAsync(ct);
        }
        await using (var w = await conn.BeginBinaryImportAsync("COPY s_frekuensi FROM STDIN (FORMAT BINARY)", ct))
        {
            foreach (var f in d.Frekuensi)
            {
                await w.StartRowAsync(ct);
                await w.WriteAsync(f.TripId, NpgsqlDbType.Text, ct);
                await w.WriteAsync(f.Mula, NpgsqlDbType.Integer, ct);
                await w.WriteAsync(f.Tamat, NpgsqlDbType.Integer, ct);
                await w.WriteAsync(f.Sela, NpgsqlDbType.Integer, ct);
            }
            await w.CompleteAsync(ct);
        }

        await conn.ExecuteAsync(new CommandDefinition("""
            INSERT INTO jp.g_hentian (suapan_id, stop_id, kod, nama, lokasi, jenis, induk_stop_id, mesra_oku)
            SELECT DISTINCT ON (stop_id) @suapanId, stop_id, kod, nama, ST_SetSRID(ST_MakePoint(lon, lat), 4326)::geography, jenis, induk, oku FROM s_hentian;
            INSERT INTO jp.g_laluan (suapan_id, route_id, agensi, nama_pendek, nama_panjang, jenis_gtfs, warna, warna_teks)
            SELECT DISTINCT ON (route_id) @suapanId, route_id, agensi, pendek, panjang, jenis, warna, warna_teks FROM s_laluan;
            INSERT INTO jp.g_perjalanan (suapan_id, trip_id, laluan_id, service_id, papan_tanda, arah)
            SELECT DISTINCT ON (s.trip_id) @suapanId, s.trip_id, l.id, s.service_id, s.papan, s.arah
            FROM s_perjalanan s JOIN jp.g_laluan l ON l.suapan_id = @suapanId AND l.route_id = s.route_id;
            INSERT INTO jp.g_waktu (perjalanan_id, urutan, hentian_id, tiba_s, bertolak_s)
            SELECT p.id, s.urutan, h.id, s.tiba, s.tolak
            FROM s_waktu s
            JOIN jp.g_perjalanan p ON p.suapan_id = @suapanId AND p.trip_id = s.trip_id
            JOIN jp.g_hentian h ON h.suapan_id = @suapanId AND h.stop_id = s.stop_id;
            INSERT INTO jp.g_frekuensi (perjalanan_id, mula_s, tamat_s, sela_s)
            SELECT p.id, s.mula, s.tamat, s.sela FROM s_frekuensi s JOIN jp.g_perjalanan p ON p.suapan_id = @suapanId AND p.trip_id = s.trip_id;
            """, new { suapanId }, commandTimeout: 900, cancellationToken: ct));

        if (d.Kalendar.Count > 0)
        {
            await conn.ExecuteAsync(new CommandDefinition("""
                INSERT INTO jp.g_kalendar (suapan_id, service_id, hari, mula, tamat)
                SELECT @suapanId, x.s, x.h, x.m, x.t FROM unnest(@s::text[], @h::int2[], @m::date[], @t::date[]) AS x(s, h, m, t)
                ON CONFLICT DO NOTHING
                """, new
            {
                suapanId,
                s = d.Kalendar.Select(k => k.ServiceId).ToArray(),
                h = d.Kalendar.Select(k => k.Hari).ToArray(),
                m = d.Kalendar.Select(k => k.Mula.ToDateTime(TimeOnly.MinValue)).ToArray(),
                t = d.Kalendar.Select(k => k.Tamat.ToDateTime(TimeOnly.MinValue)).ToArray(),
            }, cancellationToken: ct));
        }
        if (d.KalendarTarikh.Count > 0)
        {
            await conn.ExecuteAsync(new CommandDefinition("""
                INSERT INTO jp.g_kalendar_tarikh (suapan_id, service_id, tarikh, jenis)
                SELECT @suapanId, x.s, x.t, x.j FROM unnest(@s::text[], @t::date[], @j::int2[]) AS x(s, t, j)
                ON CONFLICT DO NOTHING
                """, new
            {
                suapanId,
                s = d.KalendarTarikh.Select(k => k.ServiceId).ToArray(),
                t = d.KalendarTarikh.Select(k => k.Tarikh.ToDateTime(TimeOnly.MinValue)).ToArray(),
                j = d.KalendarTarikh.Select(k => k.Jenis).ToArray(),
            }, cancellationToken: ct));
        }
    }

    private static async Task TulisTeks(NpgsqlBinaryImporter w, string? s, CancellationToken ct)
    {
        if (s is null) await w.WriteNullAsync(ct);
        else await w.WriteAsync(s.Length > 300 ? s[..300] : s, NpgsqlDbType.Text, ct);
    }
}
