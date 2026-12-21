using System.Security.Claims;
using Dapper;
using Npgsql;
using Pmhs.Api.Auth;
using Pmhs.Api.PapanPemuka;
using Pmhs.Api.Pentadbiran;

namespace Pmhs.Api.Telematik;

public sealed record Sampel(
    DateTimeOffset Masa, double Latitud, double Longitud, float? KelajuanKmj, float? ArahDarjah,
    float? PecutanX, float? PecutanY, float? PecutanZ, bool? Brek);

public sealed record KenderaanBerdekatan(
    string NoPendaftaran, string SyarikatId, DateTimeOffset Masa, double Latitud, double Longitud, float? KelajuanKmj, double JarakM);

public sealed record RakamanRingkas(
    long Id, string NoPendaftaran, string SyarikatId, DateTimeOffset MasaHentaman, string Punca, string? PenyediaKod,
    string? Catatan, string DiciptaOleh, DateTimeOffset DiciptaPada, int BilanganSampel, double? Latitud, double? Longitud);

/// <summary>Data for the playback screen: a vehicle's track over a window, plus the alerts in it.</summary>
public sealed record MainSemula(
    string NoPendaftaran, string? SyarikatId, DateTimeOffset Dari, DateTimeOffset Hingga, DateTimeOffset? MasaHentaman,
    string SumberSampel, IReadOnlyList<Sampel> Sampel, IReadOnlyList<Amaran> Amaran,
    IReadOnlyList<KenderaanBerdekatan> Berdekatan, RakamanRingkas? Rakaman);

/// <summary>Telematik Berpusat (SF-TB): provider push endpoints and the monitoring queries.</summary>
public static class TelematikEndpoints
{
    public static RouteGroupBuilder MapTelematik(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/telematik").WithTags("Telematik");

        // Providers (client credentials, role sistem-telematik).
        group.MapPost("/kedudukan", HantarKedudukan).RequireAuthorization(Polisi.HantarTelematik);
        group.MapPost("/peristiwa", HantarPeristiwa).RequireAuthorization(Polisi.HantarTelematik);
        group.MapPost("/rakaman", HantarRakaman).RequireAuthorization(Polisi.HantarTelematik);

        // Monitoring roles; company users see only their own company.
        var pantau = group.MapGroup("").RequireAuthorization(Polisi.PemantauanTelematik);
        pantau.MapGet("/kedudukan-terkini", KedudukanTerkiniAsync);
        pantau.MapGet("/zon", ZonGeoJson);
        pantau.MapGet("/jejak", Jejak);
        pantau.MapGet("/berdekatan", Berdekatan);
        pantau.MapGet("/rakaman", SenaraiRakaman);
        pantau.MapGet("/rakaman/{id:long}", Rakaman);
        group.MapPost("/rakaman/manual", BukaRakamanManual).RequireAuthorization(Polisi.BukaRakaman);

        return group;
    }

    // ================================================================== push (providers)

    private static async Task<IResult> HantarKedudukan(
        KedudukanMasuk[] kedudukan, ClaimsPrincipal user, NpgsqlDataSource db, CancellationToken ct)
    {
        if (kedudukan.Length is 0 or > 1000) return Had("kedudukan", 1000);

        var kini = DateTimeOffset.UtcNow;
        var ralat = kedudukan
            .Select((k, i) => (i, mesej: PemprosesTelematik.Sahkan(k, kini)))
            .Where(x => x.mesej.Count > 0)
            .ToDictionary(x => $"[{x.i}]", x => x.mesej.ToArray());
        if (ralat.Count > 0) return TypedResults.ValidationProblem(ralat);

        await using var conn = await db.OpenConnectionAsync(ct);
        var sumber = await PemprosesTelematik.SumberAsync(conn, user.FindFirstValue("azp"), ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var hasil = await PemprosesTelematik.ProsesKedudukanAsync(conn, tx, sumber,
            kedudukan.Select(PemprosesTelematik.Normalkan).ToList(), ct);
        await tx.CommitAsync(ct);

        return TypedResults.Accepted((string?)null, new { diterima = hasil.Diterima, amaran = hasil.Amaran, pendua = hasil.Pendua });
    }

    private static async Task<IResult> HantarPeristiwa(
        PeristiwaMasuk[] peristiwa, ClaimsPrincipal user, NpgsqlDataSource db, CancellationToken ct)
    {
        if (peristiwa.Length is 0 or > 500) return Had("peristiwa", 500);

        var kini = DateTimeOffset.UtcNow;
        var ralat = peristiwa
            .Select((p, i) => (i, mesej: PemprosesTelematik.Sahkan(p, kini)))
            .Where(x => x.mesej.Count > 0)
            .ToDictionary(x => $"[{x.i}]", x => x.mesej.ToArray());
        if (ralat.Count > 0) return TypedResults.ValidationProblem(ralat);

        await using var conn = await db.OpenConnectionAsync(ct);
        var sumber = await PemprosesTelematik.SumberAsync(conn, user.FindFirstValue("azp"), ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var hasil = await PemprosesTelematik.ProsesPeristiwaAsync(conn, tx, sumber, peristiwa, ct);
        await tx.CommitAsync(ct);
        return TypedResults.Accepted((string?)null, new { diterima = hasil.Diterima, amaran = hasil.Amaran, diabaikan = hasil.Diabaikan });
    }

    private static async Task<IResult> HantarRakaman(RakamanMasuk rakaman, ClaimsPrincipal user, NpgsqlDataSource db, CancellationToken ct)
    {
        var ralat = PemprosesTelematik.Sahkan(rakaman);
        if (ralat.Count > 0) return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["rakaman"] = [.. ralat] });

        await using var conn = await db.OpenConnectionAsync(ct);
        var sumber = await PemprosesTelematik.SumberAsync(conn, user.FindFirstValue("azp"), ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var (id, bil) = await PemprosesTelematik.SimpanRakamanAsync(conn, tx, sumber, rakaman, ct);
        await tx.CommitAsync(ct);
        return TypedResults.Created($"/api/telematik/rakaman/{id}", new { id, sampel = bil });
    }

    private static IResult Had(string medan, int maks) => TypedResults.ValidationProblem(new Dictionary<string, string[]>
    {
        [medan] = [$"Hantar antara 1 dan {maks} rekod setiap permintaan."],
    });

    // ================================================================== monitoring

    private static async Task<IResult> KedudukanTerkiniAsync(ClaimsPrincipal user, NpgsqlDataSource db, CancellationToken ct)
    {
        if (!PapanPemukaEndpoints.SkopSyarikat(user, null, out var syarikat)) return TypedResults.Forbid();

        const string sql = """
            SELECT DISTINCT ON (no_pendaftaran)
                   no_pendaftaran AS NoPendaftaran, syarikat_id AS SyarikatId, masa AS Masa,
                   ST_Y(lokasi::geometry) AS Latitud, ST_X(lokasi::geometry) AS Longitud,
                   kelajuan_kmj AS KelajuanKmj
            FROM telematik.kedudukan
            WHERE masa > now() - INTERVAL '1 day'
              AND (@Syarikat::text IS NULL OR syarikat_id = @Syarikat)
            ORDER BY no_pendaftaran, masa DESC
            LIMIT 5000
            """;

        await using var conn = await db.OpenConnectionAsync(ct);
        var rows = await conn.QueryAsync<KedudukanTerkini>(new CommandDefinition(sql, new { Syarikat = syarikat }, cancellationToken: ct));
        return TypedResults.Ok(rows);
    }

    /// <summary>Active zones as GeoJSON for the map overlay.</summary>
    private static async Task<IResult> ZonGeoJson(NpgsqlDataSource db, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var json = await conn.ExecuteScalarAsync<string>(new CommandDefinition("""
            SELECT json_build_object('type', 'FeatureCollection', 'features', COALESCE(json_agg(json_build_object(
                'type', 'Feature', 'id', id, 'geometry', ST_AsGeoJSON(sempadan, 6)::json,
                'properties', json_build_object('id', id, 'nama', nama, 'jenis', jenis, 'modKod', mod_kod, 'hadLajuKmj', had_laju_kmj))
                ORDER BY id), '[]'::json))::text
            FROM telematik.zon_geofence WHERE aktif
            """, cancellationToken: ct));
        return Results.Content(json, "application/geo+json");
    }

    /// <summary>
    /// Track history of one vehicle (jejak sejarah). Default: the last hour. The longest range is the admin setting
    /// peta_langsung.julat_main_semula_maks_jam (V0012, default 24 hours).
    /// </summary>
    private static async Task<IResult> Jejak(string no, DateTimeOffset? dari, DateTimeOffset? hingga, ClaimsPrincipal user, NpgsqlDataSource db, CancellationToken ct)
    {
        if (!PapanPemukaEndpoints.SkopSyarikat(user, null, out var skop)) return TypedResults.Forbid();
        no = RujukanEndpoints.NormalkanNoPendaftaran(no);
        var h = (hingga ?? DateTimeOffset.UtcNow).ToUniversalTime();
        var d = dari?.ToUniversalTime() ?? h.AddHours(-1);

        await using var conn = await db.OpenConnectionAsync(ct);
        var maksJam = (await ParameterSistem.BacaAsync(conn, ct)).GetValueOrDefault(PetaLangsung.KunciPetaLangsung.JulatMainSemulaMaksJam, 24);
        if (d >= h || h - d > TimeSpan.FromHours(maksJam))
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["dari"] = [$"Julat masa mesti antara 1 saat dan {maksJam} jam."] });
        }

        var sampel = await SampelGpsAsync(conn, no, skop, d, h, ct);
        if (sampel.Syarikat is null && skop is not null) return TypedResults.NotFound();
        var amaran = await AmaranDalamTempohAsync(conn, no, skop, d, h, ct);
        return TypedResults.Ok(new MainSemula(no, sampel.Syarikat, d, h, null, "GPS_HUB", sampel.Sampel, amaran, [], null));
    }

    internal static async Task<(IReadOnlyList<Sampel> Sampel, string? Syarikat)> SampelGpsAsync(
        NpgsqlConnection conn, string no, string? skop, DateTimeOffset dari, DateTimeOffset hingga, CancellationToken ct)
    {
        var rows = (await conn.QueryAsync<(DateTimeOffset Masa, double Lat, double Lon, float? Laju, float? Arah, string Syarikat)>(new CommandDefinition("""
            SELECT DISTINCT ON (masa) masa, ST_Y(lokasi::geometry), ST_X(lokasi::geometry), kelajuan_kmj, arah_darjah, syarikat_id
            FROM telematik.kedudukan
            WHERE no_pendaftaran = @No AND masa BETWEEN @Dari AND @Hingga
              AND (@Syarikat::text IS NULL OR syarikat_id = @Syarikat)
            ORDER BY masa, diterima_pada DESC
            LIMIT 50000
            """, new { No = no, Dari = dari.UtcDateTime, Hingga = hingga.UtcDateTime, Syarikat = skop }, cancellationToken: ct))).ToList();
        return (rows.Select(r => new Sampel(r.Masa, r.Lat, r.Lon, r.Laju, r.Arah, null, null, null, null)).ToList(),
            rows.Count > 0 ? rows[^1].Syarikat : null);
    }

    private static async Task<IReadOnlyList<Amaran>> AmaranDalamTempohAsync(
        NpgsqlConnection conn, string no, string? skop, DateTimeOffset dari, DateTimeOffset hingga, CancellationToken ct) =>
        (await conn.QueryAsync<Amaran>(new CommandDefinition(PapanPemukaEndpoints.PilihAmaran + """
            WHERE no_pendaftaran = @No AND masa BETWEEN @Dari AND @Hingga AND (@Syarikat::text IS NULL OR syarikat_id = @Syarikat)
            ORDER BY masa
            LIMIT 500
            """, new { No = no, Dari = dari.UtcDateTime, Hingga = hingga.UtcDateTime, Syarikat = skop }, cancellationToken: ct))).ToList();

    /// <summary>
    /// "Carian kenderaan berdekatan berdasarkan geofence": vehicles near a point (radius) or inside a zone around a
    /// moment, each at its fix closest to that moment. Company users only find their own company's vehicles.
    /// </summary>
    private static async Task<IResult> Berdekatan(double? lat, double? lon, int? radius, int? zon, DateTimeOffset? masa, int? minit,
        ClaimsPrincipal user, NpgsqlDataSource db, CancellationToken ct)
    {
        if (!PapanPemukaEndpoints.SkopSyarikat(user, null, out var skop)) return TypedResults.Forbid();
        if (zon is null && (lat is null or < -90 or > 90 || lon is null or < -180 or > 180))
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["lokasi"] = ["Beri lat dan lon yang sah, atau zon."] });
        }

        await using var conn = await db.OpenConnectionAsync(ct);
        var rows = await BerdekatanAsync(conn, lat ?? 0, lon ?? 0, Math.Clamp(radius ?? 500, 10, 50_000), zon,
            masa ?? DateTimeOffset.UtcNow, Math.Clamp(minit ?? 5, 1, 120), skop, null, ct);
        return TypedResults.Ok(rows);
    }

    private static async Task<IReadOnlyList<KenderaanBerdekatan>> BerdekatanAsync(NpgsqlConnection conn, double lat, double lon,
        int radius, int? zon, DateTimeOffset masa, int minit, string? skop, string? kecuali, CancellationToken ct)
    {
        var rows = await conn.QueryAsync<KenderaanBerdekatan>(new CommandDefinition("""
            WITH titik AS (SELECT ST_SetSRID(ST_MakePoint(@Lon, @Lat), 4326)::geography AS g),
                 z AS (SELECT sempadan FROM telematik.zon_geofence WHERE id = @Zon)
            SELECT DISTINCT ON (k.no_pendaftaran)
                   k.no_pendaftaran AS NoPendaftaran, k.syarikat_id AS SyarikatId, k.masa AS Masa,
                   ST_Y(k.lokasi::geometry) AS Latitud, ST_X(k.lokasi::geometry) AS Longitud, k.kelajuan_kmj AS KelajuanKmj,
                   CASE WHEN @Zon::int IS NULL THEN ST_Distance(k.lokasi, (SELECT g FROM titik)) ELSE 0 END AS JarakM
            FROM telematik.kedudukan k
            WHERE k.masa BETWEEN @Masa - make_interval(mins => @Minit) AND @Masa + make_interval(mins => @Minit)
              AND (@Syarikat::text IS NULL OR k.syarikat_id = @Syarikat)
              AND (@Kecuali::text IS NULL OR k.no_pendaftaran <> @Kecuali)
              AND CASE WHEN @Zon::int IS NULL THEN ST_DWithin(k.lokasi, (SELECT g FROM titik), @Radius)
                       ELSE ST_Covers((SELECT sempadan FROM z), k.lokasi::geometry) END
            ORDER BY k.no_pendaftaran, abs(extract(epoch FROM k.masa - @Masa))
            LIMIT 1000
            """, new { Lat = lat, Lon = lon, Radius = (double)radius, Zon = zon, Masa = masa.UtcDateTime, Minit = minit, Syarikat = skop, Kecuali = kecuali },
            cancellationToken: ct));
        return rows.OrderBy(r => r.JarakM).ThenBy(r => r.NoPendaftaran, StringComparer.Ordinal).ToList();
    }

    private const string PilihRakaman = """
        SELECT r.id AS Id, r.no_pendaftaran AS NoPendaftaran, r.syarikat_id AS SyarikatId, r.masa_hentaman AS MasaHentaman,
               r.punca AS Punca, r.penyedia_kod AS PenyediaKod, r.catatan AS Catatan, r.dicipta_oleh AS DiciptaOleh,
               r.dicipta_pada AS DiciptaPada,
               (SELECT count(*)::int FROM telematik.sampel_rakaman s WHERE s.rakaman_id = r.id) AS BilanganSampel,
               ST_Y(r.lokasi::geometry) AS Latitud, ST_X(r.lokasi::geometry) AS Longitud
        FROM telematik.rakaman_hentaman r

        """;

    private static async Task<IResult> SenaraiRakaman(string? syarikat, ClaimsPrincipal user, NpgsqlDataSource db, CancellationToken ct)
    {
        if (!PapanPemukaEndpoints.SkopSyarikat(user, syarikat, out var skop)) return TypedResults.Forbid();
        await using var conn = await db.OpenConnectionAsync(ct);
        return TypedResults.Ok(await conn.QueryAsync<RakamanRingkas>(new CommandDefinition(PilihRakaman + """
            WHERE (@Syarikat::text IS NULL OR r.syarikat_id = @Syarikat)
            ORDER BY r.masa_hentaman DESC
            LIMIT 200
            """, new { Syarikat = skop }, cancellationToken: ct)));
    }

    /// <summary>
    /// Playback of a crash recording: RakamanSaatSebelum (≥ 180 s) before the impact to RakamanSaatSelepas after.
    /// Device samples when the provider sent them, otherwise the hub's own GPS fixes for the same window.
    /// </summary>
    private static async Task<IResult> Rakaman(long id, ClaimsPrincipal user, NpgsqlDataSource db, CancellationToken ct)
    {
        if (!PapanPemukaEndpoints.SkopSyarikat(user, null, out var skop)) return TypedResults.Forbid();

        await using var conn = await db.OpenConnectionAsync(ct);
        var r = await conn.QuerySingleOrDefaultAsync<RakamanRingkas>(new CommandDefinition(PilihRakaman + """
            WHERE r.id = @id AND (@Syarikat::text IS NULL OR r.syarikat_id = @Syarikat)
            """, new { id, Syarikat = skop }, cancellationToken: ct));
        if (r is null) return TypedResults.NotFound();

        var p = await ParameterSistem.BacaAsync(conn, ct);
        var dari = r.MasaHentaman.AddSeconds(-p.GetValueOrDefault(KunciParameter.RakamanSaatSebelum, 180));
        var hingga = r.MasaHentaman.AddSeconds(p.GetValueOrDefault(KunciParameter.RakamanSaatSelepas, 30));

        IReadOnlyList<Sampel> sampel = (await conn.QueryAsync<Sampel>(new CommandDefinition("""
            SELECT masa AS Masa, latitud AS Latitud, longitud AS Longitud, kelajuan_kmj AS KelajuanKmj, arah_darjah AS ArahDarjah,
                   pecutan_x AS PecutanX, pecutan_y AS PecutanY, pecutan_z AS PecutanZ, brek AS Brek
            FROM telematik.sampel_rakaman
            WHERE rakaman_id = @id AND masa BETWEEN @Dari AND @Hingga
            ORDER BY masa
            """, new { id, Dari = dari.UtcDateTime, Hingga = hingga.UtcDateTime }, cancellationToken: ct))).ToList();
        var sumber = "PERANTI";
        if (sampel.Count == 0)
        {
            sumber = "GPS_HUB";
            sampel = (await SampelGpsAsync(conn, r.NoPendaftaran, r.SyarikatId, dari, hingga, ct)).Sampel;
        }

        var amaran = await AmaranDalamTempohAsync(conn, r.NoPendaftaran, r.SyarikatId, dari, hingga, ct);

        IReadOnlyList<KenderaanBerdekatan> berdekatan = [];
        var titik = r.Latitud is not null ? (r.Latitud.Value, r.Longitud!.Value)
            : sampel.Count > 0 ? sampel.MinBy(s => Math.Abs((s.Masa - r.MasaHentaman).Ticks)) is { } s ? (s.Latitud, s.Longitud) : default((double, double)?)
            : null;
        if (titik is { } t)
        {
            berdekatan = await BerdekatanAsync(conn, t.Item1, t.Item2, p.GetValueOrDefault(KunciParameter.RadiusBerdekatanM, 500), null,
                r.MasaHentaman, 1, skop, r.NoPendaftaran, ct);
        }

        return TypedResults.Ok(new MainSemula(r.NoPendaftaran, r.SyarikatId, dari, hingga, r.MasaHentaman, sumber, sampel, amaran, berdekatan, r));
    }

    /// <summary>
    /// Manual recording by an authorised officer ("pencetusan rakaman secara manual oleh pihak berkuasa").
    /// It marks the moment and shows the hub's GPS data around it. Asking the device itself to upload
    /// high-rate data needs a provider command API that is not in the draft contract yet.
    /// </summary>
    private static async Task<IResult> BukaRakamanManual(RakamanManualMasuk masuk, ClaimsPrincipal user, NpgsqlDataSource db, JejakAudit audit, CancellationToken ct)
    {
        var no = RujukanEndpoints.NormalkanNoPendaftaran(masuk.NoPendaftaran);
        if (no.Length is < 2 or > 15) return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["noPendaftaran"] = ["No. pendaftaran tidak sah."] });
        if (masuk.MasaHentaman > DateTimeOffset.UtcNow.AddMinutes(5))
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["masaHentaman"] = ["Masa tidak boleh pada masa hadapan."] });
        }
        if (masuk.Catatan?.Length > 500) return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["catatan"] = ["Catatan maksimum 500 aksara."] });

        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        // The company comes from the vehicle register, else from its latest fix.
        var syarikat = await conn.ExecuteScalarAsync<string?>(new CommandDefinition("""
            SELECT COALESCE(
                (SELECT syarikat_id FROM teras.kenderaan WHERE no_pendaftaran = @no),
                (SELECT syarikat_id FROM telematik.kedudukan WHERE no_pendaftaran = @no ORDER BY masa DESC LIMIT 1))
            """, new { no }, tx, cancellationToken: ct));
        if (syarikat is null) return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["noPendaftaran"] = [$"Tiada rekod bagi kenderaan {no}."] });

        var id = await PemprosesTelematik.BukaRakamanAsync(conn, tx, no, syarikat, masuk.MasaHentaman, "MANUAL", null, null, null, null,
            RujukanEndpoints.Kosong(masuk.Catatan), JejakAudit.Pelaku(user), ct);
        await audit.RekodAsync(TindakanAudit.RakamanDibuka, id.ToString(System.Globalization.CultureInfo.InvariantCulture),
            new { noPendaftaran = no, masuk.MasaHentaman, masuk.Catatan }, ct, conn, tx);
        await tx.CommitAsync(ct);
        return TypedResults.Created($"/api/telematik/rakaman/{id}", new { id });
    }
}
