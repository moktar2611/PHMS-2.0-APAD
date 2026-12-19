using System.Collections.Concurrent;
using System.Threading.Channels;
using Dapper;
using Npgsql;
using Pmhs.Api.PapanPemuka;
using Pmhs.Api.Pentadbiran;

namespace Pmhs.Api.PetaLangsung;

/// <summary>A new fix for the live map. Short property names keep the pushed JSON small.</summary>
public sealed record KedudukanLangsung(
    string No, string Syarikat, DateTimeOffset Masa, double Lat, double Lon, float? Laju, float? Arah, string? Negeri);

/// <summary>One Server-Sent Event: its name and the object sent as JSON data.</summary>
public sealed record PeristiwaLangsung(string Jenis, object Data);

/// <summary>One open live-map stream. <see cref="Skop"/> is the company it may see (null = all).</summary>
public sealed class Langganan : IDisposable
{
    private readonly Action<Guid> _tutup;

    internal Langganan(string? skop, Action<Guid> tutup)
    {
        Skop = skop;
        _tutup = tutup;
    }

    public Guid Id { get; } = Guid.NewGuid();
    public string? Skop { get; }

    /// <summary>Bounded: a slow browser loses the oldest batches, never blocks the push loop. The next fix catches it up.</summary>
    public Channel<PeristiwaLangsung> Saluran { get; } = Channel.CreateBounded<PeristiwaLangsung>(
        new BoundedChannelOptions(64) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });

    public void Dispose() => _tutup(Id);
}

/// <summary>
/// Push loop of the live tracking map. While at least one browser is connected it looks every
/// <c>peta_langsung.selang_tolak_saat</c> for fixes received since its last look and for new alerts, and hands each
/// stream only its own company's data. It reads the database rather than hooking into ingestion, so fixes from every
/// channel (REST push, provider pull, MQTT, e-hailing) and from every API instance reach every instance's streams.
/// </summary>
public sealed class PenyiarLangsung(NpgsqlDataSource db, ILogger<PenyiarLangsung> log) : BackgroundService
{
    /// <summary>Received fixes are re-read over this overlap, so a slow transaction that commits late is not missed.
    /// Duplicates are dropped by remembering the newest fix sent for each vehicle.</summary>
    private static readonly TimeSpan Pertindihan = TimeSpan.FromSeconds(30);

    private readonly ConcurrentDictionary<Guid, Langganan> _pelanggan = new();

    public int BilanganPelanggan => _pelanggan.Count;

    public Langganan Langgan(string? skop)
    {
        var l = new Langganan(skop, id => _pelanggan.TryRemove(id, out _));
        _pelanggan[l.Id] = l;
        return l;
    }

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        DateTime? sejak = null;
        long amaranTerakhir = 0;
        var dihantar = new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);
        var amaranDihantar = new HashSet<long>();

        while (!stop.IsCancellationRequested)
        {
            var selang = TimeSpan.FromSeconds(2);
            try
            {
                if (_pelanggan.IsEmpty)
                {
                    // Nobody watching: do no database work, and start afresh when someone connects (they get a snapshot first).
                    sejak = null;
                    await Task.Delay(500, stop);
                    continue;
                }

                await using var conn = await db.OpenConnectionAsync(stop);
                var p = await ParameterSistem.BacaAsync(conn, stop);
                selang = TimeSpan.FromSeconds(Math.Clamp(p.GetValueOrDefault(KunciPetaLangsung.SelangTolakSaat, 2), 1, 60));

                if (sejak is null)
                {
                    (sejak, amaranTerakhir) = await conn.QuerySingleAsync<(DateTime, long)>(new CommandDefinition(
                        "SELECT now() - INTERVAL '10 seconds', COALESCE((SELECT max(id) FROM telematik.amaran), 0)", cancellationToken: stop));
                    dihantar.Clear();
                    // The ids just below the newest are re-read every tick; mark them sent so a new stream does not get them
                    // again (its snapshot already holds the unacknowledged ones).
                    amaranDihantar = (await conn.QueryAsync<long>(new CommandDefinition(
                        "SELECT id FROM telematik.amaran WHERE id > @Id - 100", new { Id = amaranTerakhir }, cancellationToken: stop))).ToHashSet();
                }

                var baris = (await conn.QueryAsync<BarisKedudukan>(new CommandDefinition("""
                    SELECT DISTINCT ON (k.no_pendaftaran)
                           k.no_pendaftaran AS No, k.syarikat_id AS Syarikat, k.masa AS Masa,
                           ST_Y(k.lokasi::geometry) AS Lat, ST_X(k.lokasi::geometry) AS Lon,
                           k.kelajuan_kmj AS Laju, k.arah_darjah AS Arah, k.diterima_pada AS Diterima,
                           (SELECT w.kod FROM teras.kawasan w WHERE w.jenis = 'NEGERI' AND ST_Covers(w.sempadan, k.lokasi::geometry)
                            ORDER BY ST_Area(w.sempadan) LIMIT 1) AS Negeri
                    FROM telematik.kedudukan k
                    WHERE k.diterima_pada > @Dari AND k.masa > now() - INTERVAL '1 day'
                    ORDER BY k.no_pendaftaran, k.masa DESC
                    """, new { Dari = sejak.Value - Pertindihan }, cancellationToken: stop))).ToList();

                var baharu = new List<KedudukanLangsung>();
                foreach (var b in baris)
                {
                    if (b.Diterima > sejak) sejak = b.Diterima;
                    if (dihantar.TryGetValue(b.No, out var m) && b.Masa <= m) continue;
                    dihantar[b.No] = b.Masa;
                    baharu.Add(new KedudukanLangsung(b.No, b.Syarikat, b.Masa, b.Lat, b.Lon, b.Laju, b.Arah, b.Negeri));
                }
                if (dihantar.Count > 50_000) PangkasLama(dihantar);

                // Alerts: identity values can commit out of order, so re-read the last 100 ids and drop the ones already sent.
                var amaran = (await conn.QueryAsync<Amaran>(new CommandDefinition(PapanPemukaEndpoints.PilihAmaran + """
                    WHERE id > @Id - 100 AND masa > now() - INTERVAL '1 day'
                    ORDER BY id
                    LIMIT 1000
                    """, new { Id = amaranTerakhir }, cancellationToken: stop)))
                    .Where(a => amaranDihantar.Add(a.Id)).ToList();
                if (amaran.Count > 0)
                {
                    amaranTerakhir = Math.Max(amaranTerakhir, amaran.Max(a => a.Id));
                    amaranDihantar.RemoveWhere(id => id <= amaranTerakhir - 100);
                }

                if (baharu.Count > 0 || amaran.Count > 0) Siar(baharu, amaran);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                return;
            }
            catch (Exception e) when (e is NpgsqlException or InvalidOperationException or TimeoutException)
            {
                // Database restart or failover: keep the streams open and try again; browsers keep their last positions.
                log.LogWarning(e, "Peta langsung: gagal membaca kedudukan baharu, cuba lagi.");
                sejak = null;
            }

            try
            {
                await Task.Delay(selang, stop);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private void Siar(List<KedudukanLangsung> kedudukan, List<Amaran> amaran)
    {
        foreach (var l in _pelanggan.Values)
        {
            var k = l.Skop is null ? kedudukan : kedudukan.Where(x => x.Syarikat == l.Skop).ToList();
            if (k.Count > 0) l.Saluran.Writer.TryWrite(new PeristiwaLangsung("kedudukan", k));
            var a = l.Skop is null ? amaran : amaran.Where(x => x.SyarikatId == l.Skop).ToList();
            if (a.Count > 0) l.Saluran.Writer.TryWrite(new PeristiwaLangsung("amaran", a));
        }
    }

    private static void PangkasLama(Dictionary<string, DateTimeOffset> dihantar)
    {
        var had = DateTimeOffset.UtcNow.AddDays(-1);
        foreach (var no in dihantar.Where(x => x.Value < had).Select(x => x.Key).ToList()) dihantar.Remove(no);
    }

    private sealed record BarisKedudukan
    {
        public required string No { get; init; }
        public required string Syarikat { get; init; }
        public DateTimeOffset Masa { get; init; }
        public double Lat { get; init; }
        public double Lon { get; init; }
        public float? Laju { get; init; }
        public float? Arah { get; init; }
        public DateTime Diterima { get; init; }
        public string? Negeri { get; init; }
    }
}
