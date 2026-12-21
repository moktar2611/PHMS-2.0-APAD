using Dapper;
using Npgsql;
using Pmhs.Api.Pentadbiran;
using Pmhs.Api.Sistem;

namespace Pmhs.Api.Pemandu;

/// <summary>
/// Drivers never checked with JPJ/PDRM/AADK (bulk import, PMHS 1.0 migration) are refreshed a few at a time, so a large
/// import does not flood the agency systems. A failed driver is tried again after import.segar_agensi_cuba_semula_jam.
/// </summary>
public sealed class PenyegarAgensiBaharu(NpgsqlDataSource db, RepositoriPemandu repo, ILogger<PenyegarAgensiBaharu> log)
{
    public async Task<int> JalankanAsync(CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var t = await ParameterSistem.BacaAsync(conn, ct);
        if (t.GetValueOrDefault("import.segar_agensi", 1) == 0) return 0;
        var calon = (await conn.QueryAsync<(Guid Id, string Kp)>(new CommandDefinition("""
            UPDATE pemandu.pemandu d SET agensi_dicuba_pada = now()
            WHERE d.id IN (
                SELECT id FROM pemandu.pemandu
                WHERE agensi_disemak_pada IS NULL
                  AND (agensi_dicuba_pada IS NULL OR agensi_dicuba_pada < now() - make_interval(hours => @jam))
                ORDER BY dicipta_pada
                LIMIT @had
                FOR UPDATE SKIP LOCKED)
            RETURNING d.id, pemandu.kp_buka(d.no_kp_sulit)
            """, new { jam = t.GetValueOrDefault("import.segar_agensi_cuba_semula_jam", 6), had = t.GetValueOrDefault("import.segar_agensi_sekali", 50) },
            cancellationToken: ct))).ToList();
        var berjaya = 0;
        foreach (var (id, kp) in calon)
        {
            var h = await repo.SegarkanAgensiAsync(id, kp, ct);
            if (h.AgensiGagal.Count == 0) berjaya++;
        }
        if (calon.Count > 0) log.LogInformation("Semakan agensi pemandu baharu: {Berjaya}/{Jumlah} lengkap", berjaya, calon.Count);
        return calon.Count;
    }
}

public sealed class PerkhidmatanSegarAgensi(IServiceScopeFactory skop, NpgsqlDataSource db, PencatatKerja kerja) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var saat = 300;
            await kerja.JalankanAsync("SEGAR_AGENSI_PEMANDU", async ct =>
            {
                using var s = skop.CreateScope();
                await s.ServiceProvider.GetRequiredService<PenyegarAgensiBaharu>().JalankanAsync(ct);
                await using var conn = await db.OpenConnectionAsync(ct);
                saat = (await ParameterSistem.BacaAsync(conn, ct)).GetValueOrDefault("import.segar_agensi_selang_saat", 300);
            }, stoppingToken);
            await Task.Delay(TimeSpan.FromSeconds(Math.Max(60, saat)), stoppingToken);
        }
    }
}
