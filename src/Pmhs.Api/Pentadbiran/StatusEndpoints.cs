using Dapper;
using Npgsql;
using Pmhs.Api.Sistem;

namespace Pmhs.Api.Pentadbiran;

public sealed record StatusSumber(string Sumber, DateTimeOffset TerakhirDiterima, long RekodSejamLepas, long KenderaanSejamLepas);

/// <summary>Backups: WAL archiving (pg_stat_archiver), standby replicas and the last runs reported by scripts/sandaran.</summary>
public sealed record StatusSandaran
{
    public string? ModArkib { get; init; }                  // archive_mode
    public DateTimeOffset? WalTerakhirDiarkib { get; init; }
    public long WalGagal { get; init; }
    public DateTimeOffset? WalGagalTerakhir { get; init; }
    public int Replika { get; init; }
    public double? LewatReplikaSaat { get; init; }
    public RekodSandaran? PenuhTerakhir { get; init; }
    public RekodSandaran? SandaranTerakhir { get; init; }
    public RekodSandaran? UjiPulihTerakhir { get; init; }
}

public sealed record RekodSandaran
{
    public string Jenis { get; init; } = "";
    public DateTimeOffset Mula { get; init; }
    public DateTimeOffset Tamat { get; init; }
    public bool Berjaya { get; init; }
    public long? SaizBait { get; init; }
    public string? Label { get; init; }
    public string? Mesej { get; init; }
}

public sealed record StatusEmel(bool Dikonfigurasi, long Menunggu, long Gagal24Jam, long Dihantar24Jam);

public sealed record StatusSistem(
    DateTimeOffset Masa,
    bool PangkalanData,
    bool Keycloak,
    string? MigrasiTerakhir,
    string? VersiPostgres,
    string? VersiTimescale,
    string? VersiPostgis,
    IReadOnlyList<StatusSumber> SumberTelematik,
    string PerananProses = "",
    IReadOnlyList<StatusKerja>? Kerja = null,
    StatusSandaran? Sandaran = null,
    StatusEmel? Emel = null);

/// <summary>System status page for administrators: dependencies and telematics feed health.</summary>
public static class StatusEndpoints
{
    public static RouteGroupBuilder MapStatus(this RouteGroupBuilder admin)
    {
        admin.MapGet("/status", Status);
        return admin;
    }

    private static async Task<IResult> Status(NpgsqlDataSource db, IPengurusanPengguna idp, PerananProses peranan,
        PetiNotifikasi.TetapanEmel tetapanEmel, CancellationToken ct)
    {
        var keycloak = idp.SediaAsync(ct);
        bool dbOk;
        string? migrasi = null, pg = null, ts = null, gis = null;
        IReadOnlyList<StatusSumber> sumber = [];
        IReadOnlyList<StatusKerja> kerja = [];
        StatusSandaran? sandaran = null;
        StatusEmel? emel = null;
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
            kerja = await PencatatKerja.SenaraiAsync(conn, ct);
            sandaran = await SandaranAsync(conn, ct);
            emel = await conn.QuerySingleAsync<StatusEmel>(new CommandDefinition("""
                SELECT @dikonfigurasi AS Dikonfigurasi,
                       count(*) FILTER (WHERE status = 'MENUNGGU') AS Menunggu,
                       count(*) FILTER (WHERE status = 'GAGAL' AND dicipta_pada > now() - interval '24 hours') AS Gagal24Jam,
                       count(*) FILTER (WHERE status = 'DIHANTAR' AND dihantar_pada > now() - interval '24 hours') AS Dihantar24Jam
                FROM notifikasi.emel_keluar
                """, new { dikonfigurasi = tetapanEmel.Dikonfigurasi }, cancellationToken: ct));
            dbOk = true;
        }
        catch (NpgsqlException)
        {
            dbOk = false;
        }

        return TypedResults.Ok(new StatusSistem(DateTimeOffset.UtcNow, dbOk, await keycloak, migrasi, pg, ts, gis, sumber,
            peranan.ToString(), kerja, sandaran, emel));
    }

    private static async Task<StatusSandaran> SandaranAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        var s = await conn.QuerySingleAsync<StatusSandaran>(new CommandDefinition("""
            SELECT current_setting('archive_mode') AS ModArkib,
                   a.last_archived_time AS WalTerakhirDiarkib, a.failed_count AS WalGagal, a.last_failed_time AS WalGagalTerakhir,
                   (SELECT count(*)::int FROM pg_stat_replication) AS Replika,
                   (SELECT extract(epoch FROM max(replay_lag))::float8 FROM pg_stat_replication) AS LewatReplikaSaat
            FROM pg_stat_archiver a
            """, cancellationToken: ct));
        const string pilih = """
            SELECT jenis AS Jenis, mula AS Mula, tamat AS Tamat, berjaya AS Berjaya, saiz_bait AS SaizBait, label AS Label, mesej AS Mesej
            FROM tadbir.log_sandaran
            """;
        return s with
        {
            PenuhTerakhir = await conn.QuerySingleOrDefaultAsync<RekodSandaran>(new CommandDefinition(
                pilih + " WHERE jenis = 'PENUH' AND berjaya ORDER BY tamat DESC LIMIT 1", cancellationToken: ct)),
            SandaranTerakhir = await conn.QuerySingleOrDefaultAsync<RekodSandaran>(new CommandDefinition(
                pilih + " WHERE jenis <> 'UJI_PULIH' ORDER BY tamat DESC LIMIT 1", cancellationToken: ct)),
            UjiPulihTerakhir = await conn.QuerySingleOrDefaultAsync<RekodSandaran>(new CommandDefinition(
                pilih + " WHERE jenis = 'UJI_PULIH' ORDER BY tamat DESC LIMIT 1", cancellationToken: ct)),
        };
    }
}
