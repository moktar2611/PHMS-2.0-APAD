using System.Security.Claims;
using Dapper;
using Npgsql;
using Pmhs.Api.Auth;
using Pmhs.Api.Pentadbiran;

namespace Pmhs.Api.PapanPemuka;

public static class StatusKenderaan
{
    public const string Bergerak = "BERGERAK";
    public const string Berhenti = "BERHENTI";
    public const string TiadaIsyarat = "TIADA_ISYARAT";
}

public sealed record KenderaanPapan(
    string NoPendaftaran, string SyarikatId, string? NamaSyarikat, string? ModKod, bool Berdaftar,
    DateTimeOffset? Masa, double? Latitud, double? Longitud, float? KelajuanKmj, string Status, int AmaranAktif);

public sealed record Ringkasan(
    int JumlahKenderaan, int Bergerak, int Berhenti, int TiadaIsyarat, int TidakBerdaftar,
    int AmaranBelumDiakui, int Syarikat, int MinitAktif);

public sealed record Amaran(
    long Id, DateTimeOffset Masa, string NoPendaftaran, string SyarikatId, string Jenis, string Tahap, string Mesej,
    double? Latitud, double? Longitud, float? Nilai, float? Had, DateTimeOffset? DiakuiPada, string? DiakuiOleh,
    string Sumber, long? RakamanId);

/// <summary>SelangSaat: how often screens should refresh this data (papan_pemuka.selang_muat_semula_saat).</summary>
public sealed record PapanPemukaData(DateTimeOffset Masa, Ringkasan Ringkasan, IReadOnlyList<KenderaanPapan> Kenderaan, IReadOnlyList<Amaran> Amaran,
    int SelangSaat = 30);

/// <summary>Dashboard Pemantauan (SF-DASH): fleet status, map positions and alerts, filtered by the caller's company.</summary>
public static class PapanPemukaEndpoints
{
    public static IEndpointRouteBuilder MapPapanPemuka(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/papan-pemuka", Data).RequireAuthorization(Polisi.PemantauanTelematik).WithTags("Papan Pemuka");

        var amaran = app.MapGroup("/api/amaran").RequireAuthorization(Polisi.PemantauanTelematik).WithTags("Amaran");
        amaran.MapGet("/", SenaraiAmaran);
        amaran.MapPost("/{id:long}/akui", AkuiAmaran);
        return app;
    }

    /// <summary>
    /// The company a caller may see: null means all. Company users are pinned to their own syarikat_id;
    /// officers may narrow the view with ?syarikat=. Returns false when a company user has no company.
    /// </summary>
    internal static bool SkopSyarikat(ClaimsPrincipal user, string? diminta, out string? syarikat)
    {
        if (user.BolehLihatSemuaSyarikat())
        {
            syarikat = RujukanEndpoints.Kosong(diminta)?.ToUpperInvariant();
            return true;
        }
        syarikat = user.SyarikatId();
        return !string.IsNullOrEmpty(syarikat);
    }

    private static async Task<IResult> Data(string? syarikat, ClaimsPrincipal user, NpgsqlDataSource db, CancellationToken ct)
    {
        if (!SkopSyarikat(user, syarikat, out var skop)) return TypedResults.Forbid();

        await using var conn = await db.OpenConnectionAsync(ct);
        var p = await ParameterSistem.BacaAsync(conn, ct);
        var minitAktif = p.GetValueOrDefault(KunciParameter.MinitAktif, 15);
        var lajuBergerak = p.GetValueOrDefault(KunciParameter.LajuBergerakKmj, 5);

        var kenderaan = (await conn.QueryAsync<KenderaanPapan>(new CommandDefinition("""
            WITH terkini AS (
                SELECT DISTINCT ON (no_pendaftaran) no_pendaftaran, syarikat_id, masa, lokasi, kelajuan_kmj
                FROM telematik.kedudukan
                WHERE masa > now() - INTERVAL '1 day'
                  AND (@Syarikat::text IS NULL OR syarikat_id = @Syarikat)
                ORDER BY no_pendaftaran, masa DESC
            ), berdaftar AS (
                SELECT no_pendaftaran, syarikat_id, mod_kod
                FROM teras.kenderaan
                WHERE aktif AND (@Syarikat::text IS NULL OR syarikat_id = @Syarikat)
            ), semua AS (
                SELECT COALESCE(b.no_pendaftaran, t.no_pendaftaran) AS no_pendaftaran,
                       COALESCE(b.syarikat_id, t.syarikat_id) AS syarikat_id,
                       b.mod_kod, b.no_pendaftaran IS NOT NULL AS berdaftar,
                       t.masa, t.lokasi, t.kelajuan_kmj
                FROM berdaftar b FULL JOIN terkini t ON t.no_pendaftaran = b.no_pendaftaran
            ), aktif AS (
                SELECT no_pendaftaran, count(*)::int AS bil
                FROM telematik.amaran
                WHERE diakui_pada IS NULL AND masa > now() - INTERVAL '1 day'
                GROUP BY no_pendaftaran
            )
            SELECT s.no_pendaftaran AS NoPendaftaran, s.syarikat_id AS SyarikatId, sy.nama AS NamaSyarikat,
                   s.mod_kod AS ModKod, s.berdaftar AS Berdaftar, s.masa AS Masa,
                   ST_Y(s.lokasi::geometry) AS Latitud, ST_X(s.lokasi::geometry) AS Longitud, s.kelajuan_kmj AS KelajuanKmj,
                   CASE WHEN s.masa IS NULL OR s.masa < now() - make_interval(mins => @MinitAktif) THEN 'TIADA_ISYARAT'
                        WHEN COALESCE(s.kelajuan_kmj, 0) >= @LajuBergerak THEN 'BERGERAK'
                        ELSE 'BERHENTI' END AS Status,
                   COALESCE(a.bil, 0) AS AmaranAktif
            FROM semua s
            LEFT JOIN teras.syarikat sy ON sy.id = s.syarikat_id
            LEFT JOIN aktif a ON a.no_pendaftaran = s.no_pendaftaran
            ORDER BY COALESCE(a.bil, 0) DESC, s.no_pendaftaran
            LIMIT 10000
            """, new { Syarikat = skop, MinitAktif = minitAktif, LajuBergerak = lajuBergerak }, cancellationToken: ct))).ToList();

        var amaran = await AmaranAsync(conn, skop, belumDiakuiSahaja: true, had: 50, ct);
        var bilAmaran = await conn.ExecuteScalarAsync<int>(new CommandDefinition("""
            SELECT count(*)::int FROM telematik.amaran
            WHERE diakui_pada IS NULL AND masa > now() - INTERVAL '1 day' AND (@Syarikat::text IS NULL OR syarikat_id = @Syarikat)
            """, new { Syarikat = skop }, cancellationToken: ct));

        var ringkasan = new Ringkasan(
            kenderaan.Count,
            kenderaan.Count(k => k.Status == StatusKenderaan.Bergerak),
            kenderaan.Count(k => k.Status == StatusKenderaan.Berhenti),
            kenderaan.Count(k => k.Status == StatusKenderaan.TiadaIsyarat),
            kenderaan.Count(k => !k.Berdaftar),
            bilAmaran,
            kenderaan.Select(k => k.SyarikatId).Distinct(StringComparer.Ordinal).Count(),
            minitAktif);

        return TypedResults.Ok(new PapanPemukaData(DateTimeOffset.UtcNow, ringkasan, kenderaan, amaran,
            p.GetValueOrDefault(KunciParameter.SelangMuatSemulaSaat, 30)));
    }

    private static async Task<IResult> SenaraiAmaran(string? syarikat, bool? semua, int? had, ClaimsPrincipal user, NpgsqlDataSource db, CancellationToken ct)
    {
        if (!SkopSyarikat(user, syarikat, out var skop)) return TypedResults.Forbid();
        await using var conn = await db.OpenConnectionAsync(ct);
        return TypedResults.Ok(await AmaranAsync(conn, skop, belumDiakuiSahaja: semua != true, Math.Clamp(had ?? 100, 1, 500), ct));
    }

    private static async Task<IResult> AkuiAmaran(long id, ClaimsPrincipal user, NpgsqlDataSource db, JejakAudit audit, CancellationToken ct)
    {
        if (!SkopSyarikat(user, null, out var skop)) return TypedResults.Forbid();

        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        // A company user cannot see, and so cannot acknowledge, another company's alert: both give 404.
        var dikemaskini = await conn.QuerySingleOrDefaultAsync<string?>(new CommandDefinition("""
            UPDATE telematik.amaran SET diakui_pada = now(), diakui_oleh = @Oleh
            WHERE id = @id AND diakui_pada IS NULL AND (@Syarikat::text IS NULL OR syarikat_id = @Syarikat)
            RETURNING no_pendaftaran
            """, new { id, Oleh = JejakAudit.Pelaku(user), Syarikat = skop }, tx, cancellationToken: ct));
        if (dikemaskini is null)
        {
            var wujud = await conn.ExecuteScalarAsync<bool>(new CommandDefinition("""
                SELECT EXISTS (SELECT 1 FROM telematik.amaran WHERE id = @id AND (@Syarikat::text IS NULL OR syarikat_id = @Syarikat))
                """, new { id, Syarikat = skop }, tx, cancellationToken: ct));
            return wujud ? TypedResults.Conflict(new { mesej = "Amaran ini sudah diakui." }) : TypedResults.NotFound();
        }

        await audit.RekodAsync(TindakanAudit.AmaranDiakui, id.ToString(System.Globalization.CultureInfo.InvariantCulture),
            new { noPendaftaran = dikemaskini }, ct, conn, tx);
        await tx.CommitAsync(ct);
        return TypedResults.NoContent();
    }

    /// <summary>SELECT list for <see cref="Amaran"/>; append a WHERE clause.</summary>
    internal const string PilihAmaran = """
        SELECT id AS Id, masa AS Masa, no_pendaftaran AS NoPendaftaran, syarikat_id AS SyarikatId, jenis AS Jenis, tahap AS Tahap,
               mesej AS Mesej, ST_Y(lokasi::geometry) AS Latitud, ST_X(lokasi::geometry) AS Longitud, nilai AS Nilai, had AS Had,
               diakui_pada AS DiakuiPada, diakui_oleh AS DiakuiOleh, sumber AS Sumber, rakaman_id AS RakamanId
        FROM telematik.amaran

        """;

    private static async Task<IReadOnlyList<Amaran>> AmaranAsync(NpgsqlConnection conn, string? syarikat, bool belumDiakuiSahaja, int had, CancellationToken ct) =>
        (await conn.QueryAsync<Amaran>(new CommandDefinition(PilihAmaran + """
            WHERE (@Syarikat::text IS NULL OR syarikat_id = @Syarikat)
              AND (NOT @BelumDiakui OR (diakui_pada IS NULL AND masa > now() - INTERVAL '1 day'))
            ORDER BY masa DESC
            LIMIT @Had
            """, new { Syarikat = syarikat, BelumDiakui = belumDiakuiSahaja, Had = had }, cancellationToken: ct))).ToList();
}
