using System.Security.Claims;
using Dapper;
using Npgsql;
using Pmhs.Api.Auth;

namespace Pmhs.Api.Telematik;

public sealed record KedudukanMasuk(
    DateTimeOffset Masa,
    string NoPendaftaran,
    string SyarikatId,
    double Latitud,
    double Longitud,
    float? KelajuanKmj,
    float? ArahDarjah);

public sealed record KedudukanTerkini(
    string NoPendaftaran,
    string SyarikatId,
    DateTimeOffset Masa,
    double Latitud,
    double Longitud,
    float? KelajuanKmj);

public static class TelematikEndpoints
{
    public static RouteGroupBuilder MapTelematik(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/telematik").WithTags("Telematik");

        group.MapPost("/kedudukan", HantarKedudukan).RequireAuthorization(Polisi.HantarTelematik);
        group.MapGet("/kedudukan-terkini", KedudukanTerkiniAsync).RequireAuthorization(Polisi.PemantauanTelematik);

        return group;
    }

    internal static IReadOnlyList<string> Sahkan(KedudukanMasuk k)
    {
        var ralat = new List<string>();
        if (string.IsNullOrWhiteSpace(k.NoPendaftaran)) ralat.Add("NoPendaftaran wajib diisi.");
        if (string.IsNullOrWhiteSpace(k.SyarikatId)) ralat.Add("SyarikatId wajib diisi.");
        if (k.Latitud is < -90 or > 90) ralat.Add("Latitud mesti antara -90 dan 90.");
        if (k.Longitud is < -180 or > 180) ralat.Add("Longitud mesti antara -180 dan 180.");
        if (k.KelajuanKmj is < 0) ralat.Add("KelajuanKmj tidak boleh negatif.");
        return ralat;
    }

    private static async Task<IResult> HantarKedudukan(
        KedudukanMasuk[] kedudukan, ClaimsPrincipal user, NpgsqlDataSource db, CancellationToken ct)
    {
        if (kedudukan.Length is 0 or > 1000)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                ["kedudukan"] = ["Hantar antara 1 dan 1000 rekod setiap permintaan."],
            });
        }

        var ralat = kedudukan
            .Select((k, i) => (i, mesej: Sahkan(k)))
            .Where(x => x.mesej.Count > 0)
            .ToDictionary(x => $"[{x.i}]", x => x.mesej.ToArray());
        if (ralat.Count > 0) return TypedResults.ValidationProblem(ralat);

        // The client id of the provider's service account identifies the data source.
        var sumber = user.FindFirstValue("azp") ?? "tidak-diketahui";

        const string sql = """
            INSERT INTO telematik.kedudukan (masa, no_pendaftaran, syarikat_id, lokasi, kelajuan_kmj, arah_darjah, sumber)
            VALUES (@Masa, @NoPendaftaran, @SyarikatId,
                    ST_SetSRID(ST_MakePoint(@Longitud, @Latitud), 4326)::geography,
                    @KelajuanKmj, @ArahDarjah, @Sumber)
            """;

        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition(sql,
            kedudukan.Select(k => new { k.Masa, k.NoPendaftaran, k.SyarikatId, k.Longitud, k.Latitud, k.KelajuanKmj, k.ArahDarjah, Sumber = sumber }),
            tx, cancellationToken: ct));
        await tx.CommitAsync(ct);

        return TypedResults.Accepted((string?)null, new { diterima = kedudukan.Length });
    }

    private static async Task<IResult> KedudukanTerkiniAsync(
        ClaimsPrincipal user, NpgsqlDataSource db, CancellationToken ct)
    {
        // Row-level rule from the proposal: company users only see their own company's vehicles.
        string? syarikat = null;
        if (!user.BolehLihatSemuaSyarikat())
        {
            syarikat = user.SyarikatId();
            if (string.IsNullOrEmpty(syarikat)) return TypedResults.Forbid();
        }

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
}
