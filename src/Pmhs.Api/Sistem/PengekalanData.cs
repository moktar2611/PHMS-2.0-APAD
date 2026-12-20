using Dapper;
using Npgsql;
using Pmhs.Api.Pentadbiran;

namespace Pmhs.Api.Sistem;

public static class KunciPengekalan
{
    public const string KedudukanHari = "simpan.kedudukan_hari";
    public const string LogIntegrasiHari = "simpan.log_integrasi_hari";
}

public sealed record HasilPengekalan(int ChunkKedudukan, int LogIntegrasi, int StatusKerja);

/// <summary>
/// Applies the retention settings in Parameter sistem (group "simpan"). 0 means keep for ever, which is the default:
/// nothing is deleted until an administrator chooses a period.
/// <para>
/// GPS fixes are removed a whole day-chunk at a time with TimescaleDB's <c>drop_chunks</c> (part of the Apache-2.0
/// edition; the retention <i>policy</i> scheduler is not, so this job does the scheduling). Dropping a chunk is instant and
/// leaves no bloat, unlike a DELETE.
/// </para>
/// </summary>
public sealed class PengekalanData(NpgsqlDataSource db, ILogger<PengekalanData> log)
{
    public async Task<HasilPengekalan> JalankanAsync(CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var t = await ParameterSistem.BacaTetapanAsync(conn, ct);

        var chunk = 0;
        var hariKedudukan = t.Integer(KunciPengekalan.KedudukanHari, 0);
        if (hariKedudukan > 0)
        {
            chunk = (await conn.QueryAsync<string>(new CommandDefinition(
                "SELECT drop_chunks('telematik.kedudukan', older_than => date_trunc('day', now()) - make_interval(days => @h))",
                new { h = hariKedudukan }, commandTimeout: 600, cancellationToken: ct))).Count();
        }

        var log_ = 0;
        var hariLog = t.Integer(KunciPengekalan.LogIntegrasiHari, 0);
        if (hariLog > 0)
        {
            // In batches, so a first run on a large table does not hold one long transaction.
            int n;
            do
            {
                n = await conn.ExecuteAsync(new CommandDefinition("""
                    DELETE FROM integrasi.log_panggilan
                    WHERE id IN (SELECT id FROM integrasi.log_panggilan WHERE masa < now() - make_interval(days => @h) LIMIT 10000)
                    """, new { h = hariLog }, commandTimeout: 300, cancellationToken: ct));
                log_ += n;
            }
            while (n == 10000);
        }

        // Used anti-robot challenges only need keeping until they expire.
        await conn.ExecuteAsync(new CommandDefinition(
            "DELETE FROM tadbir.cabaran_digunakan WHERE tamat < now() - interval '1 hour'", cancellationToken: ct));

        // Rows of replicas that no longer exist.
        var kerja = await conn.ExecuteAsync(new CommandDefinition(
            "DELETE FROM tadbir.status_kerja WHERE dikemas_kini_pada < now() - interval '30 days'", cancellationToken: ct));

        if (chunk + log_ > 0)
        {
            log.LogInformation("Pengekalan data: {Chunk} chunk kedudukan GPS dan {Log} log integrasi dipadam", chunk, log_);
        }
        return new HasilPengekalan(chunk, log_, kerja);
    }
}

/// <summary>Runs <see cref="PengekalanData"/> every 6 hours (off with Pengekalan:Aktif = false).</summary>
public sealed class PerkhidmatanPengekalan(PengekalanData pengekalan, IConfiguration config, PencatatKerja kerja) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!config.GetValue("Pengekalan:Aktif", true)) return;
        await Task.Delay(TimeSpan.FromMinutes(2), stoppingToken);
        using var pemasa = new PeriodicTimer(TimeSpan.FromHours(6));
        do
        {
            await kerja.JalankanAsync("PENGEKALAN_DATA", pengekalan.JalankanAsync, stoppingToken);
        }
        while (await pemasa.WaitForNextTickAsync(stoppingToken));
    }
}
