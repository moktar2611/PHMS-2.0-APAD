using System.Text.Json;
using System.Text.RegularExpressions;
using Dapper;
using Npgsql;
using Pmhs.Api.Pentadbiran;

namespace Pmhs.Api.Telematik;

/// <summary>Init properties, not a positional record: Dapper converts text[] to string[] only for properties.</summary>
public sealed record Zon
{
    public int Id { get; init; }
    public string Nama { get; init; } = "";
    public string Jenis { get; init; } = "";
    public string[]? ModKod { get; init; }
    public int? HadLajuKmj { get; init; }
    public bool Aktif { get; init; }
    public string GeoJson { get; init; } = "";
    public double LuasKm2 { get; init; }
    public DateTimeOffset DiciptaPada { get; init; }
    public DateTimeOffset DikemasKiniPada { get; init; }
    public int? BdmMinimumKg { get; init; }
    public bool MuatanBerbahayaSahaja { get; init; }
    public string? WaktuMula { get; init; }
    public string? WaktuTamat { get; init; }
    public short[]? Hari { get; init; }
    public DateOnly? TarikhMula { get; init; }
    public DateOnly? TarikhTamat { get; init; }
}

/// <summary>GeoJson: a GeoJSON Polygon or MultiPolygon geometry in WGS84 (longitude, latitude).
/// <para>Mod Barangan rules (all optional): BdmMinimumKg limits the zone to heavy vehicles; MuatanBerbahayaSahaja to vehicles on a
/// dangerous-goods delivery; WaktuMula/WaktuTamat ("HH:mm", Malaysia time, may wrap midnight), Hari (ISO 1-7) and
/// TarikhMula/TarikhTamat limit when it is in force (peak-hour or festive lorry bans).</para></summary>
public sealed record ZonMasuk(string Nama, string Jenis, string[]? ModKod, int? HadLajuKmj, string GeoJson, bool Aktif = true,
    int? BdmMinimumKg = null, bool MuatanBerbahayaSahaja = false, string? WaktuMula = null, string? WaktuTamat = null,
    short[]? Hari = null, DateOnly? TarikhMula = null, DateOnly? TarikhTamat = null);

public sealed record PenyediaMasuk(
    string Kod, string Nama, string? KlienId, string? UrlTarik, string? UrlToken, string? KlienTarik, int SelangTarikSaat = 30, bool Aktif = true);

/// <summary>Modul Pentadbiran screens for SF-TB: geofence zones and telematics providers.</summary>
public static partial class PentadbiranTelematikEndpoints
{
    public static RouteGroupBuilder MapPentadbiranTelematik(this RouteGroupBuilder admin)
    {
        admin.MapGet("/zon", SenaraiZon);
        admin.MapPost("/zon", CiptaZon);
        admin.MapPut("/zon/{id:int}", KemasKiniZon);

        admin.MapGet("/penyedia", SenaraiPenyedia);
        admin.MapPost("/penyedia", CiptaPenyedia);
        admin.MapPut("/penyedia/{kod}", KemasKiniPenyedia);
        admin.MapPost("/penyedia/{kod}/tarik", TarikSekarang);
        return admin;
    }

    // ------------------------------------------------------------------ zon

    private const string PilihZon = """
        SELECT id AS Id, nama AS Nama, jenis AS Jenis, mod_kod AS ModKod, had_laju_kmj::int AS HadLajuKmj, aktif AS Aktif,
               ST_AsGeoJSON(sempadan, 6) AS GeoJson, round((ST_Area(sempadan::geography) / 1e6)::numeric, 3)::float8 AS LuasKm2,
               dicipta_pada AS DiciptaPada, dikemas_kini_pada AS DikemasKiniPada,
               bdm_minimum_kg AS BdmMinimumKg, muatan_berbahaya_sahaja AS MuatanBerbahayaSahaja,
               to_char(waktu_mula, 'HH24:MI') AS WaktuMula, to_char(waktu_tamat, 'HH24:MI') AS WaktuTamat, hari AS Hari,
               tarikh_mula AS TarikhMula, tarikh_tamat AS TarikhTamat
        FROM telematik.zon_geofence

        """;

    private static async Task<IResult> SenaraiZon(NpgsqlDataSource db, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return TypedResults.Ok(await conn.QueryAsync<Zon>(new CommandDefinition(PilihZon + "ORDER BY nama", cancellationToken: ct)));
    }

    private static async Task<Dictionary<string, string[]>> SahkanZonAsync(NpgsqlConnection conn, ZonMasuk z, CancellationToken ct)
    {
        var ralat = new Dictionary<string, string[]>();
        if ((z.Nama?.Trim().Length ?? 0) is < 2 or > 200) ralat["nama"] = ["Nama zon mesti 2 hingga 200 aksara."];
        if (!JenisZon.Semua.Contains(z.Jenis ?? "")) ralat["jenis"] = ["Jenis zon mesti LARANGAN, PERMIT atau PEMANTAUAN."];
        if (z.HadLajuKmj is < 10 or > 200) ralat["hadLajuKmj"] = ["Had laju zon mesti antara 10 dan 200 km/j."];
        if (z.BdmMinimumKg is < 500 or > 80000) ralat["bdmMinimumKg"] = ["BDM minimum mesti antara 500 dan 80,000 kg."];
        var mula = Waktu(z.WaktuMula);
        var tamat = Waktu(z.WaktuTamat);
        if ((z.WaktuMula is not null && mula is null) || (z.WaktuTamat is not null && tamat is null))
            ralat["waktuMula"] = ["Waktu mesti dalam format JJ:MM (24 jam)."];
        else if ((mula is null) != (tamat is null) || (mula is not null && mula == tamat))
            ralat["waktuMula"] = ["Isi kedua-dua waktu mula dan tamat (berbeza), atau kosongkan kedua-duanya."];
        if (z.Hari is { } hari && (hari.Length == 0 || hari.Any(h => h is < 1 or > 7))) ralat["hari"] = ["Hari mesti 1 (Isnin) hingga 7 (Ahad)."];
        if (z.TarikhMula is { } tm && z.TarikhTamat is { } tt && tt < tm) ralat["tarikhTamat"] = ["Tarikh tamat mesti selepas tarikh mula."];
        if (z.ModKod is { Length: > 0 })
        {
            var sah = (await conn.QueryAsync<string>(new CommandDefinition("SELECT kod FROM teras.mod_kenderaan", cancellationToken: ct))).ToHashSet(StringComparer.Ordinal);
            var salah = z.ModKod.Where(m => !sah.Contains(m)).ToList();
            if (salah.Count > 0) ralat["modKod"] = [$"Mod kenderaan tidak dikenali: {string.Join(", ", salah)}."];
        }

        string? jenisGeometri = null;
        try
        {
            using var doc = JsonDocument.Parse(z.GeoJson ?? "");
            jenisGeometri = doc.RootElement.TryGetProperty("type", out var t) ? t.GetString() : null;
        }
        catch (JsonException)
        {
            // reported below
        }
        if (jenisGeometri is not ("Polygon" or "MultiPolygon"))
        {
            ralat["geoJson"] = ["Sempadan mesti geometri GeoJSON jenis Polygon atau MultiPolygon."];
            return ralat;
        }

        try
        {
            var semak = await conn.QuerySingleAsync<(bool Sah, string? Sebab, double Luas, bool DalamJulat)>(new CommandDefinition("""
                WITH g AS (SELECT ST_SetSRID(ST_GeomFromGeoJSON(@GeoJson), 4326) AS g)
                SELECT ST_IsValid(g), ST_IsValidReason(g), ST_Area(g::geography) / 1e6,
                       ST_XMin(g) >= -180 AND ST_XMax(g) <= 180 AND ST_YMin(g) >= -90 AND ST_YMax(g) <= 90
                FROM g
                """, new { z.GeoJson }, cancellationToken: ct));
            if (!semak.DalamJulat) ralat["geoJson"] = ["Koordinat di luar julat. Gunakan susunan [longitud, latitud]."];
            else if (!semak.Sah) ralat["geoJson"] = [$"Poligon tidak sah: {semak.Sebab}."];
            // GUESS: 50,000 km² cap catches swapped coordinates and runaway drawings; adjust if APAD needs state-sized zones.
            else if (semak.Luas > 50_000) ralat["geoJson"] = ["Zon terlalu besar (melebihi 50,000 km²)."];
        }
        catch (PostgresException)
        {
            ralat["geoJson"] = ["GeoJSON tidak dapat dibaca."];
        }
        return ralat;
    }

    private static object ParamZon(ZonMasuk z, int? id = null) => new
    {
        Id = id,
        Nama = z.Nama.Trim(),
        z.Jenis,
        ModKod = z.ModKod is { Length: > 0 } ? z.ModKod.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray() : null,
        z.HadLajuKmj,
        z.GeoJson,
        z.Aktif,
        z.BdmMinimumKg,
        z.MuatanBerbahayaSahaja,
        WaktuMula = Waktu(z.WaktuMula),
        WaktuTamat = Waktu(z.WaktuTamat),
        Hari = z.Hari is { Length: > 0 } ? z.Hari.Distinct().Order().ToArray() : null,
        z.TarikhMula,
        z.TarikhTamat,
    };

    private static TimeOnly? Waktu(string? s) =>
        TimeOnly.TryParseExact(s?.Trim(), ["HH:mm", "H:mm", "HH:mm:ss"], System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out var t) ? t : null;

    private static async Task<IResult> CiptaZon(ZonMasuk masuk, NpgsqlDataSource db, JejakAudit audit, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var ralat = await SahkanZonAsync(conn, masuk, ct);
        if (ralat.Count > 0) return TypedResults.ValidationProblem(ralat);

        await using var tx = await conn.BeginTransactionAsync(ct);
        var id = await conn.ExecuteScalarAsync<int>(new CommandDefinition("""
            INSERT INTO telematik.zon_geofence (nama, jenis, mod_kod, had_laju_kmj, sempadan, aktif,
                bdm_minimum_kg, muatan_berbahaya_sahaja, waktu_mula, waktu_tamat, hari, tarikh_mula, tarikh_tamat)
            VALUES (@Nama, @Jenis, @ModKod, @HadLajuKmj, ST_Multi(ST_SetSRID(ST_GeomFromGeoJSON(@GeoJson), 4326)), @Aktif,
                @BdmMinimumKg, @MuatanBerbahayaSahaja, @WaktuMula, @WaktuTamat, @Hari, @TarikhMula, @TarikhTamat)
            RETURNING id
            """, ParamZon(masuk), tx, cancellationToken: ct));
        await audit.RekodAsync(TindakanAudit.ZonDicipta, id.ToString(System.Globalization.CultureInfo.InvariantCulture),
            masuk with { GeoJson = $"({masuk.GeoJson.Length} aksara)" }, ct, conn, tx);
        await tx.CommitAsync(ct);
        return TypedResults.Created($"/api/pentadbiran/zon/{id}", new { id });
    }

    private static async Task<IResult> KemasKiniZon(int id, ZonMasuk masuk, NpgsqlDataSource db, JejakAudit audit, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var ralat = await SahkanZonAsync(conn, masuk, ct);
        if (ralat.Count > 0) return TypedResults.ValidationProblem(ralat);

        await using var tx = await conn.BeginTransactionAsync(ct);
        var sebelum = await conn.QuerySingleOrDefaultAsync<Zon>(new CommandDefinition(PilihZon + "WHERE id = @id FOR UPDATE",
            new { id }, tx, cancellationToken: ct));
        if (sebelum is null) return TypedResults.NotFound();

        await conn.ExecuteAsync(new CommandDefinition("""
            UPDATE telematik.zon_geofence SET nama = @Nama, jenis = @Jenis, mod_kod = @ModKod, had_laju_kmj = @HadLajuKmj,
                   sempadan = ST_Multi(ST_SetSRID(ST_GeomFromGeoJSON(@GeoJson), 4326)), aktif = @Aktif,
                   bdm_minimum_kg = @BdmMinimumKg, muatan_berbahaya_sahaja = @MuatanBerbahayaSahaja, waktu_mula = @WaktuMula,
                   waktu_tamat = @WaktuTamat, hari = @Hari, tarikh_mula = @TarikhMula, tarikh_tamat = @TarikhTamat,
                   dikemas_kini_pada = now()
            WHERE id = @Id
            """, ParamZon(masuk, id), tx, cancellationToken: ct));
        await audit.RekodAsync(TindakanAudit.ZonDikemasKini, id.ToString(System.Globalization.CultureInfo.InvariantCulture),
            new
            {
                sebelum = sebelum with { GeoJson = $"({sebelum.GeoJson.Length} aksara)" },
                selepas = masuk with { GeoJson = $"({masuk.GeoJson.Length} aksara)" },
                sempadanBerubah = sebelum.GeoJson != masuk.GeoJson,
            }, ct, conn, tx);
        await tx.CommitAsync(ct);
        return TypedResults.NoContent();
    }

    // ------------------------------------------------------------------ penyedia

    private const string PilihPenyedia = """
        SELECT p.kod AS Kod, p.nama AS Nama, p.klien_id AS KlienId, p.url_tarik AS UrlTarik, p.url_token AS UrlToken,
               p.klien_tarik AS KlienTarik, p.selang_tarik_saat AS SelangTarikSaat, p.aktif AS Aktif,
               p.terakhir_tarik AS TerakhirTarik, p.terakhir_tarik_ok AS TerakhirTarikOk, p.ralat_tarik AS RalatTarik,
               s.terakhir AS TerakhirDiterima, COALESCE(s.bil, 0) AS RekodSejamLepas
        FROM telematik.penyedia p
        LEFT JOIN LATERAL (
            SELECT max(masa) AS terakhir, count(*) FILTER (WHERE masa > now() - INTERVAL '1 hour') AS bil
            FROM telematik.kedudukan k WHERE k.sumber = p.kod AND k.masa > now() - INTERVAL '1 day'
        ) s ON true

        """;

    private static async Task<IResult> SenaraiPenyedia(NpgsqlDataSource db, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return TypedResults.Ok(await conn.QueryAsync<Penyedia>(new CommandDefinition(PilihPenyedia + "ORDER BY p.kod", cancellationToken: ct)));
    }

    [GeneratedRegex("^[a-z0-9-]{2,32}$")]
    private static partial Regex KodSah();

    internal static Dictionary<string, string[]> SahkanPenyedia(PenyediaMasuk p)
    {
        var ralat = new Dictionary<string, string[]>();
        if (!KodSah().IsMatch(p.Kod ?? "")) ralat["kod"] = ["Kod penyedia mesti 2 hingga 32 aksara: huruf kecil, nombor atau tanda sempang."];
        if ((p.Nama?.Trim().Length ?? 0) is < 2 or > 200) ralat["nama"] = ["Nama mesti 2 hingga 200 aksara."];
        if (p.SelangTarikSaat is < 10 or > 3600) ralat["selangTarikSaat"] = ["Selang tarikan mesti antara 10 dan 3600 saat."];
        foreach (var (medan, url) in new[] { ("urlTarik", p.UrlTarik), ("urlToken", p.UrlToken) })
        {
            if (string.IsNullOrWhiteSpace(url)) continue;
            if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme is not ("https" or "http"))
                ralat[medan] = ["URL mesti bermula dengan https://."];
        }
        if (!string.IsNullOrWhiteSpace(p.UrlToken) && string.IsNullOrWhiteSpace(p.UrlTarik))
            ralat["urlToken"] = ["URL token hanya digunakan bersama URL tarikan."];
        return ralat;
    }

    private static PenyediaMasuk Bersih(PenyediaMasuk p) => p with
    {
        Kod = p.Kod.Trim(),
        Nama = p.Nama.Trim(),
        KlienId = RujukanEndpoints.Kosong(p.KlienId),
        UrlTarik = RujukanEndpoints.Kosong(p.UrlTarik),
        UrlToken = RujukanEndpoints.Kosong(p.UrlToken),
        KlienTarik = RujukanEndpoints.Kosong(p.KlienTarik),
    };

    private static async Task<IResult> CiptaPenyedia(PenyediaMasuk masuk, NpgsqlDataSource db, JejakAudit audit, CancellationToken ct)
    {
        var ralat = SahkanPenyedia(masuk);
        if (ralat.Count > 0) return TypedResults.ValidationProblem(ralat);
        var p = Bersih(masuk);

        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        try
        {
            await conn.ExecuteAsync(new CommandDefinition("""
                INSERT INTO telematik.penyedia (kod, nama, klien_id, url_tarik, url_token, klien_tarik, selang_tarik_saat, aktif)
                VALUES (@Kod, @Nama, @KlienId, @UrlTarik, @UrlToken, @KlienTarik, @SelangTarikSaat, @Aktif)
                """, p, tx, cancellationToken: ct));
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                [e.ConstraintName?.Contains("klien", StringComparison.Ordinal) == true ? "klienId" : "kod"] =
                    [e.ConstraintName?.Contains("klien", StringComparison.Ordinal) == true ? "Klien Keycloak ini sudah digunakan oleh penyedia lain." : $"Penyedia {p.Kod} sudah wujud."],
            });
        }
        await audit.RekodAsync(TindakanAudit.PenyediaDicipta, p.Kod, p, ct, conn, tx);
        await tx.CommitAsync(ct);
        return TypedResults.Created($"/api/pentadbiran/penyedia/{p.Kod}", p);
    }

    private static async Task<IResult> KemasKiniPenyedia(string kod, PenyediaMasuk masuk, NpgsqlDataSource db, JejakAudit audit, CancellationToken ct)
    {
        var ralat = SahkanPenyedia(masuk with { Kod = kod });
        if (ralat.Count > 0) return TypedResults.ValidationProblem(ralat);
        var p = Bersih(masuk with { Kod = kod });

        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var sebelum = await conn.QuerySingleOrDefaultAsync<PenyediaMasuk>(new CommandDefinition("""
            SELECT kod AS Kod, nama AS Nama, klien_id AS KlienId, url_tarik AS UrlTarik, url_token AS UrlToken, klien_tarik AS KlienTarik,
                   selang_tarik_saat AS SelangTarikSaat, aktif AS Aktif
            FROM telematik.penyedia WHERE kod = @kod FOR UPDATE
            """, new { kod }, tx, cancellationToken: ct));
        if (sebelum is null) return TypedResults.NotFound();

        try
        {
            // A new pull URL starts from scratch: the old cursors belong to the old endpoint.
            await conn.ExecuteAsync(new CommandDefinition("""
                UPDATE telematik.penyedia SET nama = @Nama, klien_id = @KlienId, url_tarik = @UrlTarik, url_token = @UrlToken,
                       klien_tarik = @KlienTarik, selang_tarik_saat = @SelangTarikSaat, aktif = @Aktif, dikemas_kini_pada = now(),
                       kursor_kedudukan = CASE WHEN url_tarik IS DISTINCT FROM @UrlTarik THEN NULL ELSE kursor_kedudukan END,
                       kursor_peristiwa = CASE WHEN url_tarik IS DISTINCT FROM @UrlTarik THEN NULL ELSE kursor_peristiwa END
                WHERE kod = @Kod
                """, p, tx, cancellationToken: ct));
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["klienId"] = ["Klien Keycloak ini sudah digunakan oleh penyedia lain."] });
        }
        await audit.RekodAsync(TindakanAudit.PenyediaDikemasKini, kod, new { sebelum, selepas = p }, ct, conn, tx);
        await tx.CommitAsync(ct);
        return TypedResults.Ok(p);
    }

    private static async Task<IResult> TarikSekarang(string kod, PenarikTelematik penarik, JejakAudit audit, NpgsqlDataSource db, CancellationToken ct)
    {
        await using (var conn = await db.OpenConnectionAsync(ct))
        {
            var ada = await conn.ExecuteScalarAsync<bool>(new CommandDefinition(
                "SELECT EXISTS (SELECT 1 FROM telematik.penyedia WHERE kod = @kod AND url_tarik IS NOT NULL)", new { kod }, cancellationToken: ct));
            if (!ada) return TypedResults.NotFound();
        }

        await audit.RekodAsync(TindakanAudit.TarikManual, kod, null, ct);
        try
        {
            return TypedResults.Ok(await penarik.TarikAsync(kod, ct));
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or InvalidOperationException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status502BadGateway, title: "Tarikan gagal", detail: e.Message);
        }
    }
}
