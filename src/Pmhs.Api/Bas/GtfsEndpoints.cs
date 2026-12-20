using System.Globalization;
using System.IO.Compression;
using System.Security.Claims;
using System.Text;
using Dapper;
using Google.Protobuf;
using Npgsql;
using Pmhs.Api.Auth;
using Pmhs.Api.Pemandu;
using Pmhs.Api.Pentadbiran;
using TransitRealtime;

namespace Pmhs.Api.Bas;

public sealed record HasilImportGtfs(int HentianBaharu, int HentianSedia, int Laluan, int Jadual, IReadOnlyList<string> Dilangkau, int HentianMenunggu = 0);

/// <summary>
/// GTFS (static) and GTFS-Realtime for Mod Bas (SF-BAS, BF-AS-07). The feeds are public open data for journey planners
/// (SF-JP in Phase 2) and carry no personal data: no driver names, only plates of commercial buses.
/// GUESS: published without login, rate limited per IP like the public portal; APAD to confirm.
/// IDs: route_id = "{company}-{route}", trip_id = "{company}-{route}-{BOP trip}", service_id = "J{BOP id}".
/// </summary>
public static class GtfsEndpoints
{
    public const string JenisProtobuf = "application/x-protobuf";

    public static IEndpointRouteBuilder MapGtfs(this IEndpointRouteBuilder app)
    {
        var awam = app.MapGroup("/api/bas").WithTags("GTFS").AllowAnonymous().RequireRateLimiting(AwamEndpoints.PolisiHadKadar);
        awam.MapGet("/gtfs.zip", Eksport);
        awam.MapGet("/gtfs-rt/kedudukan-kenderaan", KedudukanKenderaan);
        awam.MapGet("/gtfs-rt/kemas-kini-perjalanan", KemasKiniPerjalanan);

        app.MapPost("/api/bas/gtfs/import", Import).WithTags("GTFS").RequireAuthorization(Polisi.UrusOperasi).DisableAntiforgery();
        return app;
    }

    public static string IdLaluan(string syarikat, string kodLaluan) => $"{syarikat}-{kodLaluan}";

    public static string IdTrip(string syarikat, string kodLaluan, string kodJadual) => $"{syarikat}-{kodLaluan}-{kodJadual}";

    // ------------------------------------------------------------------ static export

    private sealed class BarisJadual
    {
        public int Id { get; init; }
        public string Syarikat { get; init; } = "";
        public int LaluanId { get; init; }
        public string KodLaluan { get; init; } = "";
        public string KodJadual { get; init; } = "";
        public TimeOnly MasaBertolak { get; init; }
        public short[] Hari { get; init; } = [];
        public DateOnly SahDari { get; init; }
        public DateOnly? SahHingga { get; init; }
        public bool AdaBentuk { get; init; }
    }

    private static async Task<IResult> Eksport(string? syarikat, NpgsqlDataSource db, IConfiguration config, CancellationToken ct)
    {
        var skop = RujukanEndpoints.Kosong(syarikat)?.ToUpperInvariant();
        await using var conn = await db.OpenConnectionAsync(ct);
        var urlPortal = config["PortalAwam:UrlAsas"] ?? "https://www.apad.gov.my";
        var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            var agensi = await conn.QueryAsync<(string Id, string Nama)>(new CommandDefinition("""
                SELECT s.id, s.nama FROM teras.syarikat s
                WHERE s.aktif AND EXISTS (SELECT 1 FROM bas.laluan l WHERE l.syarikat_id = s.id AND l.aktif) AND (@Skop::text IS NULL OR s.id = @Skop)
                ORDER BY s.id
                """, new { Skop = skop }, cancellationToken: ct));
            // GUESS: operators have no website on record, so agency_url points at the public portal.
            Tulis(zip, "agency.txt", ["agency_id", "agency_name", "agency_url", "agency_timezone", "agency_lang"],
                agensi.Select(a => new[] { a.Id, a.Nama, urlPortal, "Asia/Kuala_Lumpur", "ms" }));

            var laluan = (await conn.QueryAsync<(int Id, string Syarikat, string Kod, string Nama, string? Bentuk)>(new CommandDefinition("""
                SELECT l.id, l.syarikat_id, l.kod, l.nama, CASE WHEN l.bentuk IS NULL THEN NULL ELSE 'S' || l.id END
                FROM bas.laluan l JOIN teras.syarikat s ON s.id = l.syarikat_id
                WHERE l.aktif AND s.aktif AND (@Skop::text IS NULL OR l.syarikat_id = @Skop)
                  AND NOT EXISTS (SELECT 1 FROM bas.laluan_hentian lh JOIN bas.hentian h ON h.id = lh.hentian_id
                                  WHERE lh.laluan_id = l.id AND h.status_semakan <> 'LULUS')
                ORDER BY l.syarikat_id, l.kod
                """, new { Skop = skop }, cancellationToken: ct))).ToList();
            var idLaluan = laluan.Select(l => l.Id).ToArray();

            var hentian = await conn.QueryAsync<(string Kod, string Nama, double Lat, double Lon)>(new CommandDefinition("""
                SELECT DISTINCT h.kod, h.nama, ST_Y(h.lokasi::geometry), ST_X(h.lokasi::geometry)
                FROM bas.hentian h JOIN bas.laluan_hentian lh ON lh.hentian_id = h.id WHERE lh.laluan_id = ANY (@idLaluan) ORDER BY h.kod
                """, new { idLaluan }, cancellationToken: ct));
            Tulis(zip, "stops.txt", ["stop_id", "stop_name", "stop_lat", "stop_lon"],
                hentian.Select(h => new[] { h.Kod, h.Nama, Koord(h.Lat), Koord(h.Lon) }));

            Tulis(zip, "routes.txt", ["route_id", "agency_id", "route_short_name", "route_long_name", "route_type"],
                laluan.Select(l => new[] { IdLaluan(l.Syarikat, l.Kod), l.Syarikat, l.Kod, l.Nama, "3" }));

            var jadual = (await conn.QueryAsync<BarisJadual>(new CommandDefinition("""
                SELECT j.id AS Id, l.syarikat_id AS Syarikat, l.id AS LaluanId, l.kod AS KodLaluan, j.kod AS KodJadual, j.masa_bertolak AS MasaBertolak,
                       j.hari AS Hari, j.sah_dari AS SahDari, j.sah_hingga AS SahHingga, l.bentuk IS NOT NULL AS AdaBentuk
                FROM bas.jadual j JOIN bas.laluan l ON l.id = j.laluan_id
                WHERE j.aktif AND l.id = ANY (@idLaluan) ORDER BY l.syarikat_id, l.kod, j.masa_bertolak
                """, new { idLaluan }, cancellationToken: ct))).ToList();
            Tulis(zip, "trips.txt", ["route_id", "service_id", "trip_id", "shape_id"],
                jadual.Select(j => new[] { IdLaluan(j.Syarikat, j.KodLaluan), $"J{j.Id}", IdTrip(j.Syarikat, j.KodLaluan, j.KodJadual), j.AdaBentuk ? $"S{j.LaluanId}" : "" }));
            Tulis(zip, "calendar.txt", ["service_id", "monday", "tuesday", "wednesday", "thursday", "friday", "saturday", "sunday", "start_date", "end_date"],
                jadual.Select(j => new[] { $"J{j.Id}" }
                    .Concat(Enumerable.Range(1, 7).Select(h => j.Hari.Contains((short)h) ? "1" : "0"))
                    .Concat([Tarikh(j.SahDari), Tarikh(j.SahHingga ?? j.SahDari.AddYears(1))]).ToArray()));

            var hentianLaluan = (await conn.QueryAsync<(int Laluan, int Urutan, string Kod, int Minit)>(new CommandDefinition("""
                SELECT lh.laluan_id, lh.urutan::int, h.kod, lh.minit_dari_mula::int
                FROM bas.laluan_hentian lh JOIN bas.hentian h ON h.id = lh.hentian_id WHERE lh.laluan_id = ANY (@idLaluan) ORDER BY lh.laluan_id, lh.urutan
                """, new { idLaluan }, cancellationToken: ct))).ToLookup(x => x.Laluan);
            Tulis(zip, "stop_times.txt", ["trip_id", "arrival_time", "departure_time", "stop_id", "stop_sequence"],
                jadual.SelectMany(j => hentianLaluan[j.LaluanId].Select(h =>
                {
                    var masa = MasaGtfs(j.MasaBertolak.ToTimeSpan() + TimeSpan.FromMinutes(h.Minit));
                    return new[] { IdTrip(j.Syarikat, j.KodLaluan, j.KodJadual), masa, masa, h.Kod, h.Urutan.ToString(CultureInfo.InvariantCulture) };
                })));

            var bentuk = await conn.QueryAsync<(int Laluan, double Lat, double Lon, int Urutan)>(new CommandDefinition("""
                SELECT l.id, ST_Y(d.geom), ST_X(d.geom), d.path[1]
                FROM bas.laluan l, ST_DumpPoints(l.bentuk) d WHERE l.id = ANY (@idLaluan) AND l.bentuk IS NOT NULL ORDER BY l.id, d.path[1]
                """, new { idLaluan }, cancellationToken: ct));
            Tulis(zip, "shapes.txt", ["shape_id", "shape_pt_lat", "shape_pt_lon", "shape_pt_sequence"],
                bentuk.Select(b => new[] { $"S{b.Laluan}", Koord(b.Lat), Koord(b.Lon), b.Urutan.ToString(CultureInfo.InvariantCulture) }));

            Tulis(zip, "feed_info.txt", ["feed_publisher_name", "feed_publisher_url", "feed_lang", "feed_version"],
                [["Agensi Pengangkutan Awam Darat (PMHS 2.0)", urlPortal, "ms", DateTimeOffset.UtcNow.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture)]]);
        }
        return TypedResults.File(ms.ToArray(), "application/zip", "pmhs-gtfs.zip");
    }

    private static string Koord(double d) => d.ToString("0.######", CultureInfo.InvariantCulture);

    private static string Tarikh(DateOnly d) => d.ToString("yyyyMMdd", CultureInfo.InvariantCulture);

    /// <summary>GTFS times run past 24:00:00 for trips that cross midnight.</summary>
    public static string MasaGtfs(TimeSpan t) =>
        string.Create(CultureInfo.InvariantCulture, $"{(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00}");

    private static void Tulis(ZipArchive zip, string nama, string[] kepala, IEnumerable<string[]> baris)
    {
        var e = zip.CreateEntry(nama, CompressionLevel.Optimal);
        using var w = new StreamWriter(e.Open(), new UTF8Encoding(false));
        w.Write(string.Join(',', kepala.Select(Csv)));
        w.Write("\r\n");
        foreach (var b in baris)
        {
            w.Write(string.Join(',', b.Select(Csv)));
            w.Write("\r\n");
        }
    }

    private static string Csv(string s) => s.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? $"\"{s.Replace("\"", "\"\"", StringComparison.Ordinal)}\"" : s;

    // ------------------------------------------------------------------ realtime

    private sealed class BarisRt
    {
        public long Id { get; init; }
        public string Syarikat { get; init; } = "";
        public string KodLaluan { get; init; } = "";
        public string KodJadual { get; init; } = "";
        public DateOnly Tarikh { get; init; }
        public string Status { get; init; } = "";
        public string? NoPendaftaran { get; init; }
        public DateTimeOffset? Masa { get; init; }
        public double? Latitud { get; init; }
        public double? Longitud { get; init; }
        public float? KelajuanKmj { get; init; }
        public float? ArahDarjah { get; init; }
        public DateTimeOffset RancangBertolak { get; init; }
    }

    private static async Task<List<BarisRt>> PerjalananAktifAsync(NpgsqlConnection conn, CancellationToken ct) =>
        (await conn.QueryAsync<BarisRt>(new CommandDefinition("""
            SELECT p.id AS Id, p.syarikat_id AS Syarikat, l.kod AS KodLaluan, j.kod AS KodJadual, p.tarikh AS Tarikh, p.status AS Status,
                   p.no_pendaftaran AS NoPendaftaran, k.masa AS Masa, ST_Y(k.lokasi::geometry) AS Latitud, ST_X(k.lokasi::geometry) AS Longitud,
                   k.kelajuan_kmj AS KelajuanKmj, k.arah_darjah AS ArahDarjah, p.rancang_bertolak AS RancangBertolak
            FROM bas.perjalanan p
            JOIN bas.laluan l ON l.id = p.laluan_id
            JOIN bas.jadual j ON j.id = p.jadual_id
            LEFT JOIN LATERAL (SELECT masa, lokasi, kelajuan_kmj, arah_darjah FROM telematik.kedudukan d
                               WHERE d.no_pendaftaran = p.no_pendaftaran AND d.masa > now() - INTERVAL '15 minutes'
                               ORDER BY d.masa DESC LIMIT 1) k ON p.status = 'BERJALAN'
            WHERE (p.status = 'BERJALAN')
               OR (p.status = 'DIBATALKAN' AND p.rancang_tiba > now() AND p.tarikh >= (now() AT TIME ZONE 'Asia/Kuala_Lumpur')::date - 1)
            ORDER BY p.rancang_bertolak
            LIMIT 10000
            """, cancellationToken: ct))).ToList();

    private static FeedMessage Suapan() => new()
    {
        Header = new FeedHeader
        {
            GtfsRealtimeVersion = "2.0",
            Incrementality = FeedHeader.Types.Incrementality.FullDataset,
            Timestamp = (ulong)DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
        },
    };

    private static TripDescriptor Trip(BarisRt p) => new()
    {
        TripId = IdTrip(p.Syarikat, p.KodLaluan, p.KodJadual),
        RouteId = IdLaluan(p.Syarikat, p.KodLaluan),
        StartDate = Tarikh(p.Tarikh),
        StartTime = MasaGtfs(PenilaiOperasi.Tempatan(p.RancangBertolak).TimeOfDay),
        ScheduleRelationship = p.Status == PenilaiPerjalanan.Dibatalkan
            ? TripDescriptor.Types.ScheduleRelationship.Canceled
            : TripDescriptor.Types.ScheduleRelationship.Scheduled,
    };

    private static async Task<IResult> KedudukanKenderaan(string? format, NpgsqlDataSource db, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var f = Suapan();
        foreach (var p in (await PerjalananAktifAsync(conn, ct)).Where(p => p.Masa is not null && p.NoPendaftaran is not null))
        {
            var pos = new Position { Latitude = (float)p.Latitud!.Value, Longitude = (float)p.Longitud!.Value };
            if (p.KelajuanKmj is { } v) pos.Speed = v / 3.6f;
            if (p.ArahDarjah is { } a) pos.Bearing = a;
            f.Entity.Add(new FeedEntity
            {
                Id = $"v{p.Id}",
                Vehicle = new VehiclePosition
                {
                    Trip = Trip(p),
                    Vehicle = new VehicleDescriptor { Id = p.NoPendaftaran, Label = p.NoPendaftaran },
                    Position = pos,
                    Timestamp = (ulong)p.Masa!.Value.ToUnixTimeSeconds(),
                },
            });
        }
        return Hasil(f, format);
    }

    private static async Task<IResult> KemasKiniPerjalanan(string? format, NpgsqlDataSource db, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var f = Suapan();
        var aktif = await PerjalananAktifAsync(conn, ct);
        var ids = aktif.Select(p => p.Id).ToArray();
        var hentian = (await conn.QueryAsync<(long Id, int Urutan, string Kod, DateTime Rancang, DateTime? Sebenar)>(new CommandDefinition("""
            SELECT ph.perjalanan_id, ph.urutan::int, h.kod, ph.rancang, ph.sebenar
            FROM bas.perjalanan_hentian ph JOIN bas.hentian h ON h.id = ph.hentian_id
            WHERE ph.perjalanan_id = ANY (@ids) ORDER BY ph.perjalanan_id, ph.urutan
            """, new { ids }, cancellationToken: ct))).ToLookup(h => h.Id);

        foreach (var p in aktif)
        {
            var tu = new TripUpdate { Trip = Trip(p), Timestamp = (ulong)DateTimeOffset.UtcNow.ToUnixTimeSeconds() };
            if (p.NoPendaftaran is not null) tu.Vehicle = new VehicleDescriptor { Id = p.NoPendaftaran, Label = p.NoPendaftaran };
            if (p.Status == PenilaiPerjalanan.Berjalan)
            {
                // Observed stops carry their actual time; the rest carry the latest observed delay forward.
                var lewat = 0;
                foreach (var h in hentian[p.Id])
                {
                    var rancang = new DateTimeOffset(DateTime.SpecifyKind(h.Rancang, DateTimeKind.Utc));
                    var stu = new TripUpdate.Types.StopTimeUpdate { StopSequence = (uint)h.Urutan, StopId = h.Kod };
                    if (h.Sebenar is { } s)
                    {
                        var sebenar = new DateTimeOffset(DateTime.SpecifyKind(s, DateTimeKind.Utc));
                        lewat = (int)(sebenar - rancang).TotalSeconds;
                        stu.Arrival = new TripUpdate.Types.StopTimeEvent { Time = sebenar.ToUnixTimeSeconds(), Delay = lewat };
                    }
                    else
                    {
                        stu.Arrival = new TripUpdate.Types.StopTimeEvent { Time = (rancang + TimeSpan.FromSeconds(Math.Max(0, lewat))).ToUnixTimeSeconds(), Delay = Math.Max(0, lewat) };
                    }
                    tu.StopTimeUpdate.Add(stu);
                }
            }
            f.Entity.Add(new FeedEntity { Id = $"t{p.Id}", TripUpdate = tu });
        }
        return Hasil(f, format);
    }

    private static IResult Hasil(FeedMessage f, string? format) =>
        string.Equals(format, "json", StringComparison.OrdinalIgnoreCase)
            ? TypedResults.Content(JsonFormatter.Default.Format(f), "application/json")
            : TypedResults.Bytes(f.ToByteArray(), JenisProtobuf);

    // ------------------------------------------------------------------ static import

    /// <summary>
    /// Imports an operator's GTFS feed into stops, routes and the BOP. One PMHS route per GTFS route and direction,
    /// whose stop pattern is the most common one among its trips; trips with another pattern are skipped and listed.
    /// Only calendar.txt is read (calendar_dates.txt exceptions are ignored). Existing stops are reused by stop_id and
    /// never overwritten; their codes are prefixed with the company id. Operators can import only into their own company.
    /// </summary>
    private static async Task<IResult> Import(HttpRequest req, string? syarikat, string? kategori, ClaimsPrincipal user, NpgsqlDataSource db,
        JejakAudit audit, CancellationToken ct)
    {
        var sasaran = user.IsInRole(Peranan.PentadbirSistem) || user.IsInRole(Peranan.PegawaiBppp)
            ? RujukanEndpoints.Kosong(syarikat)?.ToUpperInvariant()
            : user.SyarikatId();
        if (sasaran is null) return BasEndpoints.Ralat("syarikat", "Pilih syarikat.");
        var kat = RujukanEndpoints.Kosong(kategori)?.ToUpperInvariant() ?? "BB";
        if (!req.HasFormContentType) return BasEndpoints.Ralat("fail", "Hantar fail GTFS (.zip) sebagai multipart/form-data.");
        var form = await req.ReadFormAsync(ct);
        var fail = form.Files.GetFile("fail") ?? form.Files.FirstOrDefault();
        if (fail is null || fail.Length == 0) return BasEndpoints.Ralat("fail", "Pilih fail GTFS (.zip).");
        if (fail.Length > 50 * 1024 * 1024) return BasEndpoints.Ralat("fail", "Fail melebihi 50 MB.");

        Dictionary<string, List<Dictionary<string, string>>> jadual;
        try
        {
            await using var s = fail.OpenReadStream();
            using var zip = new ZipArchive(s, ZipArchiveMode.Read);
            jadual = new(StringComparer.OrdinalIgnoreCase);
            long bakiNyahmampat = MaksNyahmampatMb * 1024L * 1024L;
            foreach (var nama in new[] { "stops.txt", "routes.txt", "trips.txt", "stop_times.txt", "calendar.txt", "shapes.txt" })
            {
                var e = zip.Entries.FirstOrDefault(x => string.Equals(Path.GetFileName(x.FullName), nama, StringComparison.OrdinalIgnoreCase));
                if (e is null) continue;
                // Zip bomb guard: a small upload must not expand into gigabytes in memory. Read at most what is left of the budget.
                if (e.Length > bakiNyahmampat) return BasEndpoints.Ralat("fail", $"Kandungan GTFS melebihi {MaksNyahmampatMb} MB selepas dinyahmampat.");
                var teks = await BacaTerhadAsync(e.Open(), bakiNyahmampat, ct);
                if (teks is null) return BasEndpoints.Ralat("fail", $"Kandungan GTFS melebihi {MaksNyahmampatMb} MB selepas dinyahmampat.");
                bakiNyahmampat -= Encoding.UTF8.GetByteCount(teks);
                jadual[nama] = BacaCsv(teks);
            }
        }
        catch (InvalidDataException)
        {
            return BasEndpoints.Ralat("fail", "Fail bukan arkib ZIP yang sah.");
        }
        foreach (var wajib in new[] { "stops.txt", "routes.txt", "trips.txt", "stop_times.txt", "calendar.txt" })
        {
            if (!jadual.ContainsKey(wajib)) return BasEndpoints.Ralat("fail", $"Fail GTFS tiada {wajib}.");
        }

        await using var conn = await db.OpenConnectionAsync(ct);
        if (!await conn.ExecuteScalarAsync<bool>(new CommandDefinition("SELECT EXISTS (SELECT 1 FROM teras.syarikat WHERE id = @sasaran)", new { sasaran }, cancellationToken: ct)))
            return BasEndpoints.Ralat("syarikat", $"Syarikat {sasaran} tidak wujud.");
        if (await conn.ExecuteScalarAsync<string?>(new CommandDefinition("SELECT kumpulan FROM teras.kategori_permit WHERE kod = @kat", new { kat }, cancellationToken: ct)) != "BAS")
            return BasEndpoints.Ralat("kategori", "Kategori permit bas tidak sah.");

        var dilangkau = new List<string>();
        // Optional BPPP approval: new stops from an operator's import stay hidden from the public until approved.
        var pegawai = user.IsInRole(Peranan.PentadbirSistem) || user.IsInRole(Peranan.PegawaiBppp);
        var perluLulus = !pegawai && (await ParameterSistem.BacaTetapanAsync(conn, ct)).Integer(KunciParameterBas.HentianImportPerluKelulusan, 0) == 1;
        await using var tx = await conn.BeginTransactionAsync(ct);

        // Stops
        int baharu = 0, sedia = 0;
        var kodHentian = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var s in jadual["stops.txt"])
        {
            var id = s.GetValueOrDefault("stop_id") ?? "";
            if (s.GetValueOrDefault("location_type") is "1" or "2" or "3" or "4") continue;
            // Prefixed with the company so one operator's "S1" never merges into another's.
            var kod = KodSelamat($"{sasaran}_{id}", 32);
            if (!double.TryParse(s.GetValueOrDefault("stop_lat"), NumberStyles.Float, CultureInfo.InvariantCulture, out var lat)
                || !double.TryParse(s.GetValueOrDefault("stop_lon"), NumberStyles.Float, CultureInfo.InvariantCulture, out var lon) || kod.Length < 2)
            {
                dilangkau.Add($"Hentian {id}: koordinat atau ID tidak sah");
                continue;
            }
            var nama = (s.GetValueOrDefault("stop_name") ?? kod).Trim();
            if (nama.Length < 2) nama = kod;
            var n = await conn.ExecuteAsync(new CommandDefinition("""
                INSERT INTO bas.hentian (kod, nama, lokasi, aktif, status_semakan, dicadang_oleh)
                VALUES (@kod, @nama, ST_SetSRID(ST_MakePoint(@lon, @lat), 4326)::geography, NOT @perluLulus,
                        CASE WHEN @perluLulus THEN 'MENUNGGU' ELSE 'LULUS' END, @sasaran)
                ON CONFLICT (kod) DO NOTHING
                """, new { kod, nama = nama.Length > 200 ? nama[..200] : nama, lat, lon, perluLulus, sasaran }, tx, cancellationToken: ct));
            if (n > 0) baharu++; else sedia++;
            kodHentian[id] = kod;
        }
        var idHentian = (await conn.QueryAsync<(string Kod, int Id)>(new CommandDefinition(
            "SELECT kod, id FROM bas.hentian WHERE kod = ANY (@k)", new { k = kodHentian.Values.Distinct().ToArray() }, tx, cancellationToken: ct)))
            .ToDictionary(x => x.Kod, x => x.Id, StringComparer.Ordinal);

        var routes = jadual["routes.txt"].ToDictionary(r => r.GetValueOrDefault("route_id") ?? "", StringComparer.Ordinal);
        var kalendar = jadual["calendar.txt"].ToDictionary(c => c.GetValueOrDefault("service_id") ?? "", StringComparer.Ordinal);
        var bentuk = jadual.GetValueOrDefault("shapes.txt", [])
            .GroupBy(x => x.GetValueOrDefault("shape_id") ?? "")
            .ToDictionary(g => g.Key, g => g.OrderBy(x => int.TryParse(x.GetValueOrDefault("shape_pt_sequence"), CultureInfo.InvariantCulture, out var q) ? q : 0)
                .Select(x => (Lat: Nombor(x.GetValueOrDefault("shape_pt_lat")), Lon: Nombor(x.GetValueOrDefault("shape_pt_lon")))).ToList(), StringComparer.Ordinal);
        var masaHentian = jadual["stop_times.txt"]
            .GroupBy(x => x.GetValueOrDefault("trip_id") ?? "", StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g
                .OrderBy(x => int.TryParse(x.GetValueOrDefault("stop_sequence"), CultureInfo.InvariantCulture, out var q) ? q : 0)
                .Select(x => (Stop: x.GetValueOrDefault("stop_id") ?? "", Saat: SaatGtfs(x.GetValueOrDefault("departure_time")) ?? SaatGtfs(x.GetValueOrDefault("arrival_time"))))
                .ToList(), StringComparer.Ordinal);

        int bilLaluan = 0, bilJadual = 0;
        var kumpulanTrip = jadual["trips.txt"].GroupBy(t => (Route: t.GetValueOrDefault("route_id") ?? "", Arah: t.GetValueOrDefault("direction_id") ?? ""));
        var arahPerRoute = kumpulanTrip.GroupBy(g => g.Key.Route).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        foreach (var g in kumpulanTrip)
        {
            if (!routes.TryGetValue(g.Key.Route, out var route))
            {
                dilangkau.Add($"Laluan {g.Key.Route}: tiada dalam routes.txt");
                continue;
            }
            var trips = g.Where(t => masaHentian.ContainsKey(t.GetValueOrDefault("trip_id") ?? "")).ToList();
            if (trips.Count == 0) continue;
            string Pola(Dictionary<string, string> t) => string.Join('|', masaHentian[t["trip_id"]].Select(x => x.Stop));
            var polaUtama = trips.GroupBy(Pola).OrderByDescending(x => x.Count()).First();
            var wakil = masaHentian[polaUtama.First()["trip_id"]];
            if (wakil.Count < 2 || wakil.Any(x => x.Saat is null || !kodHentian.ContainsKey(x.Stop)))
            {
                dilangkau.Add($"Laluan {g.Key.Route}: corak hentian tidak lengkap");
                continue;
            }

            var pendek = RujukanEndpoints.Kosong(route.GetValueOrDefault("route_short_name")) ?? g.Key.Route;
            var kodLaluan = KodSelamat(arahPerRoute[g.Key.Route] > 1 ? $"{pendek}-{(g.Key.Arah == "1" ? "B" : "A")}" : pendek, 32, kekalHurufKecil: true);
            var namaLaluan = RujukanEndpoints.Kosong(route.GetValueOrDefault("route_long_name")) ?? pendek;
            var shapeId = polaUtama.First().GetValueOrDefault("shape_id");
            string? geo = shapeId is not null && bentuk.TryGetValue(shapeId, out var pts) && pts.Count >= 2
                ? "{\"type\":\"LineString\",\"coordinates\":[" + string.Join(',', pts.Select(p => string.Create(CultureInfo.InvariantCulture, $"[{p.Lon},{p.Lat}]"))) + "]}"
                : null;

            var laluanId = await conn.ExecuteScalarAsync<int>(new CommandDefinition("""
                INSERT INTO bas.laluan (syarikat_id, kod, nama, kategori_permit, bentuk)
                VALUES (@sasaran, @kod, @nama, @kat, CASE WHEN @geo::text IS NULL THEN NULL ELSE ST_SetSRID(ST_GeomFromGeoJSON(@geo), 4326) END)
                ON CONFLICT (syarikat_id, kod) DO UPDATE SET nama = EXCLUDED.nama, bentuk = COALESCE(EXCLUDED.bentuk, bas.laluan.bentuk), dikemas_kini_pada = now()
                RETURNING id
                """, new { sasaran, kod = kodLaluan, nama = namaLaluan.Length > 200 ? namaLaluan[..200] : namaLaluan, kat, geo }, tx, cancellationToken: ct));
            bilLaluan++;

            var mula = wakil[0].Saat!.Value;
            await conn.ExecuteAsync(new CommandDefinition("DELETE FROM bas.laluan_hentian WHERE laluan_id = @laluanId", new { laluanId }, tx, cancellationToken: ct));
            await conn.ExecuteAsync(new CommandDefinition("""
                INSERT INTO bas.laluan_hentian (laluan_id, urutan, hentian_id, minit_dari_mula)
                SELECT @laluanId, u.o, u.h, u.m FROM unnest(@O::smallint[], @H::int[], @M::smallint[]) AS u(o, h, m)
                """, new
            {
                laluanId,
                O = Enumerable.Range(1, wakil.Count).Select(i => (short)i).ToArray(),
                H = wakil.Select(x => idHentian[kodHentian[x.Stop]]).ToArray(),
                M = wakil.Select(x => (short)Math.Clamp((int)Math.Round((x.Saat!.Value - mula) / 60.0), 0, 2880)).ToArray(),
            }, tx, cancellationToken: ct));

            foreach (var t in trips)
            {
                var tripId = t["trip_id"];
                if (Pola(t) != polaUtama.Key)
                {
                    dilangkau.Add($"Perjalanan {tripId}: corak hentian berbeza daripada laluan {kodLaluan}");
                    continue;
                }
                if (!kalendar.TryGetValue(t.GetValueOrDefault("service_id") ?? "", out var c))
                {
                    dilangkau.Add($"Perjalanan {tripId}: service_id tiada dalam calendar.txt");
                    continue;
                }
                var hari = new[] { "monday", "tuesday", "wednesday", "thursday", "friday", "saturday", "sunday" }
                    .Select((h, i) => (h, i)).Where(x => c.GetValueOrDefault(x.h) == "1").Select(x => (short)(x.i + 1)).ToArray();
                var dari = TarikhGtfs(c.GetValueOrDefault("start_date"));
                if (hari.Length == 0 || dari is null)
                {
                    dilangkau.Add($"Perjalanan {tripId}: kalendar tanpa hari atau tarikh mula");
                    continue;
                }
                // GUESS: a departure at or after 24:00 is kept as the same clock time on the listed days.
                var saat = masaHentian[tripId][0].Saat!.Value % 86400;
                await conn.ExecuteAsync(new CommandDefinition("""
                    INSERT INTO bas.jadual (laluan_id, kod, masa_bertolak, hari, sah_dari, sah_hingga)
                    VALUES (@laluanId, @kod, @masa::time, @hari, @dari, @hingga)
                    ON CONFLICT (laluan_id, kod) DO UPDATE SET masa_bertolak = EXCLUDED.masa_bertolak, hari = EXCLUDED.hari,
                        sah_dari = EXCLUDED.sah_dari, sah_hingga = EXCLUDED.sah_hingga, aktif = true, dikemas_kini_pada = now()
                    """, new { laluanId, kod = KodSelamat(tripId, 64, kekalHurufKecil: true, titikDua: true), masa = TimeOnly.FromTimeSpan(TimeSpan.FromSeconds(saat)), hari, dari, hingga = TarikhGtfs(c.GetValueOrDefault("end_date")) },
                    tx, cancellationToken: ct));
                bilJadual++;
            }
            await conn.ExecuteAsync(new CommandDefinition("""
                DELETE FROM bas.perjalanan WHERE laluan_id = @laluanId AND status = 'DIJADUALKAN' AND rancang_bertolak > now() + INTERVAL '30 minutes'
                """, new { laluanId }, tx, cancellationToken: ct));
        }

        var hasil = new HasilImportGtfs(baharu, sedia, bilLaluan, bilJadual, dilangkau.Take(200).ToList(), perluLulus ? baharu : 0);
        await audit.RekodAsync(TindakanAuditBas.GtfsDiimport, sasaran, hasil with { Dilangkau = [] }, ct, conn, tx);
        await tx.CommitAsync(ct);
        return TypedResults.Ok(hasil);
    }

    private static double Nombor(string? s) => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : 0;

    public static int? SaatGtfs(string? s)
    {
        var p = (s ?? "").Trim().Split(':');
        return p.Length == 3 && int.TryParse(p[0], CultureInfo.InvariantCulture, out var h) && int.TryParse(p[1], CultureInfo.InvariantCulture, out var m)
               && int.TryParse(p[2], CultureInfo.InvariantCulture, out var d) ? h * 3600 + m * 60 + d : null;
    }

    private static DateOnly? TarikhGtfs(string? s) =>
        DateOnly.TryParseExact(s?.Trim(), "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;

    /// <summary>Makes a GTFS id fit PMHS code rules: allowed characters only, trimmed to a length.</summary>
    /// <summary>Uncompressed size allowed for all GTFS files in one import (the upload itself is capped at 50 MB).</summary>
    public const int MaksNyahmampatMb = 300;

    /// <summary>Reads a UTF-8 text stream, or returns null once it passes <paramref name="maksBait"/> bytes.</summary>
    internal static async Task<string?> BacaTerhadAsync(Stream aliran, long maksBait, CancellationToken ct)
    {
        await using (aliran)
        {
            using var ms = new MemoryStream();
            var penimbal = new byte[81920];
            int n;
            while ((n = await aliran.ReadAsync(penimbal, ct)) > 0)
            {
                if (ms.Length + n > maksBait) return null;
                ms.Write(penimbal, 0, n);
            }
            ms.Position = 0;
            using var r = new StreamReader(ms, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            return await r.ReadToEndAsync(ct);
        }
    }

    public static string KodSelamat(string id, int maks, bool kekalHurufKecil = false, bool titikDua = false)
    {
        var sb = new StringBuilder();
        foreach (var ch in (kekalHurufKecil ? id : id.ToUpperInvariant()).Trim())
        {
            sb.Append(char.IsAsciiLetterOrDigit(ch) || ch is '_' or '-' || (kekalHurufKecil && ch == '.') || (titikDua && ch == ':') ? ch : '-');
        }
        var s = sb.ToString();
        return s.Length > maks ? s[..maks] : s;
    }

    /// <summary>Minimal RFC 4180 reader: quoted fields, doubled quotes, CRLF or LF, header row to dictionary.</summary>
    public static List<Dictionary<string, string>> BacaCsv(string teks)
    {
        var baris = new List<List<string>>();
        var semasa = new List<string>();
        var medan = new StringBuilder();
        var petik = false;
        for (var i = 0; i < teks.Length; i++)
        {
            var c = teks[i];
            if (petik)
            {
                if (c == '"' && i + 1 < teks.Length && teks[i + 1] == '"') { medan.Append('"'); i++; }
                else if (c == '"') petik = false;
                else medan.Append(c);
                continue;
            }
            switch (c)
            {
                case '"': petik = true; break;
                case ',': semasa.Add(medan.ToString()); medan.Clear(); break;
                case '\r': break;
                case '\n':
                    semasa.Add(medan.ToString()); medan.Clear();
                    baris.Add(semasa); semasa = [];
                    break;
                default: medan.Append(c); break;
            }
        }
        if (medan.Length > 0 || semasa.Count > 0)
        {
            semasa.Add(medan.ToString());
            baris.Add(semasa);
        }
        if (baris.Count == 0) return [];
        var kepala = baris[0].Select(h => h.Trim().TrimStart('\uFEFF')).ToList();
        return baris.Skip(1).Where(b => b.Count > 1 || (b.Count == 1 && b[0].Length > 0))
            .Select(b => kepala.Select((h, i) => (h, v: i < b.Count ? b[i].Trim() : "")).ToDictionary(x => x.h, x => x.v, StringComparer.Ordinal))
            .ToList();
    }
}
