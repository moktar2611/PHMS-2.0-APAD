using Dapper;
using Npgsql;

namespace Pmhs.Api.Pentadbiran;

public sealed record StatusSumber(string Sumber, DateTimeOffset TerakhirDiterima, long RekodSejamLepas, long KenderaanSejamLepas);

public sealed record StatusSistem(
    DateTimeOffset Masa,
    bool PangkalanData,
    bool Keycloak,
    string? MigrasiTerakhir,
    string? VersiPostgres,
    string? VersiTimescale,
    string? VersiPostgis,
    IReadOnlyList<StatusSumber> SumberTelematik);

/// <summary>System status page for administrators: dependencies and telematics feed health.</summary>
public static class StatusEndpoints
{
    public static RouteGroupBuilder MapStatus(this RouteGroupBuilder admin)
    {
        admin.MapGet("/status", Status);
        return admin;
    }

    private static async Task<IResult> Status(NpgsqlDataSource db, IPengurusanPengguna idp, CancellationToken ct)
    {
        var keycloak = idp.SediaAsync(ct);
        bool dbOk;
        string? migrasi = null, pg = null, ts = null, gis = null;
        IReadOnlyList<StatusSumber> sumber = [];
        try
        {
            await using var conn = await db.OpenConnectionAsync(ct);
            (migrasi, pg, ts, gis) = await conn.QuerySingleAsync<(string?, string?, string?, string?)>(new CommandDefinition("""
                SELECT (SELECT scriptname FROM public.schemaversions ORDER BY schemaversionsid DESC LIMIT 1),
                       current_setting('server_version'),
                       (SELECT extversion FROM pg_extension WHERE extname = 'timescaledb'),
                       (SELECT extversion FROM pg_extension WHERE extname = 'postgis')
                """, cancellationToken: ct));
            sumber = (await conn.QueryAsync<StatusSumber>(new CommandDefinition("""
                SELECT sumber AS Sumber, max(diterima_pada) AS TerakhirDiterima,
                       count(*) FILTER (WHERE diterima_pada > now() - INTERVAL '1 hour') AS RekodSejamLepas,
                       count(DISTINCT no_pendaftaran) FILTER (WHERE diterima_pada > now() - INTERVAL '1 hour') AS KenderaanSejamLepas
                FROM telematik.kedudukan
                WHERE masa > now() - INTERVAL '7 days'
                GROUP BY sumber
                ORDER BY sumber
                """, cancellationToken: ct))).ToList();
            dbOk = true;
        }
        catch (NpgsqlException)
        {
            dbOk = false;
        }

        return TypedResults.Ok(new StatusSistem(DateTimeOffset.UtcNow, dbOk, await keycloak, migrasi, pg, ts, gis, sumber));
    }
}
