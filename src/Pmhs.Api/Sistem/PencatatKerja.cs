using System.Diagnostics;
using Dapper;
using Npgsql;

namespace Pmhs.Api.Sistem;

/// <summary>Health of one background job on one instance, for Status sistem.</summary>
public sealed record StatusKerja
{
    public string Kod { get; init; } = "";
    public string Contoh { get; init; } = "";
    public DateTimeOffset? MulaTerakhir { get; init; }
    public DateTimeOffset? BerjayaTerakhir { get; init; }
    public DateTimeOffset? GagalTerakhir { get; init; }
    public string? RalatTerakhir { get; init; }
    public long BilBerjaya { get; init; }
    public long BilGagal { get; init; }
    public int? TempohMs { get; init; }
    public DateTimeOffset DikemasKiniPada { get; init; }
}

/// <summary>
/// Runs one round of a background job so that no error can stop the job or the API, and records the outcome in
/// tadbir.status_kerja (shown on Status sistem) and in the PMHS metrics.
/// <para>
/// .NET stops the whole host when a <see cref="Microsoft.Extensions.Hosting.BackgroundService"/> throws. Jobs used to
/// catch only database errors, so any other failure (a bad row, a null, an agency timeout) took the API down. Every
/// job now runs its rounds through <see cref="JalankanAsync"/>, and Program.cs also sets the host to ignore a job that
/// still fails, as a second line.
/// </para>
/// </summary>
public sealed class PencatatKerja(NpgsqlDataSource db, ILogger<PencatatKerja> log)
{
    /// <summary>Identifies this process in tadbir.status_kerja when several replicas run the same job.</summary>
    public static readonly string Contoh = $"{Environment.MachineName}:{Environment.ProcessId}";

    /// <summary>Runs <paramref name="kerja"/> once. Returns true when it finished without an error.</summary>
    public async Task<bool> JalankanAsync(string kod, Func<CancellationToken, Task> kerja, CancellationToken ct)
    {
        var mula = DateTimeOffset.UtcNow;
        var jam = Stopwatch.StartNew();
        Exception? ralat = null;
        try
        {
            await kerja(ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception e)
        {
            ralat = e;
            log.LogError(e, "Kerja latar {Kod} gagal", kod);
        }
        jam.Stop();

        MetrikPmhs.KerjaSelesai(kod, ralat is null, jam.Elapsed.TotalSeconds);
        await CatatAsync(kod, mula, (int)Math.Min(int.MaxValue, jam.ElapsedMilliseconds), ralat, ct);
        return ralat is null;
    }

    private async Task CatatAsync(string kod, DateTimeOffset mula, int tempohMs, Exception? ralat, CancellationToken ct)
    {
        try
        {
            await using var conn = await db.OpenConnectionAsync(ct);
            await conn.ExecuteAsync(new CommandDefinition("""
                INSERT INTO tadbir.status_kerja AS s (kod, contoh, mula_terakhir, berjaya_terakhir, gagal_terakhir, ralat_terakhir,
                                                       bil_berjaya, bil_gagal, tempoh_ms, dikemas_kini_pada)
                VALUES (@kod, @contoh, @mula, CASE WHEN @berjaya THEN now() END, CASE WHEN NOT @berjaya THEN now() END, @ralat,
                        CASE WHEN @berjaya THEN 1 ELSE 0 END, CASE WHEN @berjaya THEN 0 ELSE 1 END, @tempohMs, now())
                ON CONFLICT (kod, contoh) DO UPDATE SET
                    mula_terakhir     = EXCLUDED.mula_terakhir,
                    berjaya_terakhir  = COALESCE(EXCLUDED.berjaya_terakhir, s.berjaya_terakhir),
                    gagal_terakhir    = COALESCE(EXCLUDED.gagal_terakhir, s.gagal_terakhir),
                    ralat_terakhir    = CASE WHEN @berjaya THEN s.ralat_terakhir ELSE EXCLUDED.ralat_terakhir END,
                    bil_berjaya       = s.bil_berjaya + EXCLUDED.bil_berjaya,
                    bil_gagal         = s.bil_gagal + EXCLUDED.bil_gagal,
                    tempoh_ms         = EXCLUDED.tempoh_ms,
                    dikemas_kini_pada = now()
                """, new
            {
                kod,
                contoh = Contoh,
                mula = mula.UtcDateTime,
                berjaya = ralat is null,
                ralat = ralat is null ? null : Ringkas(ralat),
                tempohMs,
            }, cancellationToken: ct));
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // The database may be the thing that is down; the job itself already logged its own outcome.
            log.LogWarning(e, "Status kerja latar {Kod} tidak dapat dicatat", kod);
        }
    }

    // Type and message only: stack traces stay in the logs, not on an admin screen.
    private static string Ringkas(Exception e)
    {
        var teks = $"{e.GetType().Name}: {e.Message}";
        return teks.Length <= 500 ? teks : teks[..500];
    }

    public static async Task<IReadOnlyList<StatusKerja>> SenaraiAsync(NpgsqlConnection conn, CancellationToken ct) =>
        (await conn.QueryAsync<StatusKerja>(new CommandDefinition("""
            SELECT kod AS Kod, contoh AS Contoh, mula_terakhir AS MulaTerakhir, berjaya_terakhir AS BerjayaTerakhir,
                   gagal_terakhir AS GagalTerakhir, ralat_terakhir AS RalatTerakhir, bil_berjaya AS BilBerjaya,
                   bil_gagal AS BilGagal, tempoh_ms AS TempohMs, dikemas_kini_pada AS DikemasKiniPada
            FROM tadbir.status_kerja
            WHERE dikemas_kini_pada > now() - interval '26 hours'   -- replicas that stopped drop off after a day
            ORDER BY kod, contoh
            """, cancellationToken: ct))).ToList();
}
