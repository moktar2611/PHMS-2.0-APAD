using Dapper;
using Npgsql;
using Pmhs.Api.Pentadbiran;

namespace Pmhs.Api.Perancang.Gtfs;

/// <summary>Downloads a feed's zip from its URL (https only, size-capped by jp.saiz_maks_gtfs_mb) and imports it.</summary>
public sealed class PemuatGtfs(HttpClient http, NpgsqlDataSource db, ILogger<PemuatGtfs> log)
{
    public async Task<HasilImport> MuatTurunDanImportAsync(int suapanId, string oleh, bool paksa, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var url = await conn.ExecuteScalarAsync<string?>(new CommandDefinition("SELECT url FROM jp.suapan_gtfs WHERE id = @suapanId",
            new { suapanId }, cancellationToken: ct));
        if (url is null) return new HasilImport(false, "Suapan ini tiada URL. Muat naik fail zip GTFS.");
        var p = await ParameterSistem.BacaTetapanAsync(conn, ct);
        var maks = p.Integer("jp.saiz_maks_gtfs_mb", 100) * 1024L * 1024L;
        byte[] zip;
        try
        {
            zip = await MuatTurunAsync(url, maks, ct);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or RalatGtfs or InvalidOperationException)
        {
            var mesej = "Muat turun gagal: " + e.Message;
            log.LogWarning("GTFS {Suapan}: {Mesej}", suapanId, mesej);
            await conn.ExecuteAsync(new CommandDefinition("""
                UPDATE jp.suapan_gtfs SET disemak_pada = now(), status_import = 'GAGAL', mesej_import = left(@mesej, 2000) WHERE id = @suapanId
                """, new { suapanId, mesej }, cancellationToken: ct));
            return new HasilImport(false, mesej);
        }
        return await PengimportGtfs.ImportAsync(db, suapanId, zip, oleh, ct, paksa);
    }

    private async Task<byte[]> MuatTurunAsync(string url, long maks, CancellationToken ct)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps) throw new RalatGtfs("URL mesti bermula dengan https://.");
        using var res = await http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct);
        if (res.RequestMessage?.RequestUri?.Scheme is { } s && s != Uri.UriSchemeHttps) throw new RalatGtfs("Pelayan melencong ke alamat bukan https.");
        res.EnsureSuccessStatusCode();
        if (res.Content.Headers.ContentLength is > 0 and var n && n > maks) throw new RalatGtfs($"Fail lebih besar daripada had {maks / 1024 / 1024} MB.");
        await using var aliran = await res.Content.ReadAsStreamAsync(ct);
        using var ms = new MemoryStream();
        var buf = new byte[81920];
        int baca;
        while ((baca = await aliran.ReadAsync(buf, ct)) > 0)
        {
            ms.Write(buf, 0, baca);
            if (ms.Length > maks) throw new RalatGtfs($"Fail lebih besar daripada had {maks / 1024 / 1024} MB.");
        }
        return ms.ToArray();
    }
}

/// <summary>Re-downloads feeds marked "Muat turun automatik" every jp.jam_muat_semula_gtfs hours. Off with Gtfs:Aktif=false.</summary>
public sealed class PerkhidmatanGtfs(IServiceScopeFactory skop, NpgsqlDataSource db, IConfiguration konfig, ILogger<PerkhidmatanGtfs> log)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        if (!konfig.GetValue("Gtfs:Aktif", true)) return;
        await Task.Delay(TimeSpan.FromSeconds(30), ct);
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await using var conn = await db.OpenConnectionAsync(ct);
                var p = await ParameterSistem.BacaTetapanAsync(conn, ct);
                var jam = p.Integer("jp.jam_muat_semula_gtfs", 24);
                var calon = await conn.QueryAsync<int>(new CommandDefinition("""
                    SELECT id FROM jp.suapan_gtfs
                    WHERE aktif AND muat_auto AND url IS NOT NULL
                      AND (disemak_pada IS NULL OR disemak_pada < now() - make_interval(hours => @jam))
                    ORDER BY disemak_pada NULLS FIRST
                    """, new { jam }, cancellationToken: ct));
                foreach (var id in calon)
                {
                    using var s = skop.CreateScope();
                    var hasil = await s.ServiceProvider.GetRequiredService<PemuatGtfs>().MuatTurunDanImportAsync(id, "sistem", paksa: false, ct);
                    log.LogInformation("GTFS {Suapan}: {Mesej}", id, hasil.Mesej);
                }
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                log.LogError(e, "Semakan suapan GTFS gagal");
            }
            await Task.Delay(TimeSpan.FromMinutes(30), ct);
        }
    }
}
