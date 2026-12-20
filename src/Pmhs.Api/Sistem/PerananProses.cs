namespace Pmhs.Api.Sistem;

/// <summary>
/// Which parts of PMHS this process runs, so one image can be deployed as separately scaled roles (proposal BF-AS-06):
/// <list type="bullet">
/// <item><c>web</c>: HTTP API and the live-map push (scale on CPU/requests behind the ingress).</item>
/// <item><c>pengambilan</c>: telematics ingestion, i.e. MQTT subscription and scheduled provider pulls (scale on message rate;
/// MQTT replicas share the load through a <c>$share/...</c> topic).</item>
/// <item><c>kerja</c>: scheduled jobs (bus/goods rounds, reminders, carbon, GTFS refresh, retention, e-mail). Safe on several
/// replicas (advisory locks, unique keys) but one is enough.</item>
/// </list>
/// Set with <c>Proses:Peranan</c> (comma separated, e.g. <c>web</c> or <c>pengambilan,kerja</c>). Default <c>semua</c>: everything
/// in one process, as in development. Every role still serves /health and the API routes, so probes work everywhere; the
/// ingress sends user traffic to <c>web</c> pods only.
/// </summary>
public sealed class PerananProses
{
    public const string Web = "web";
    public const string Pengambilan = "pengambilan";
    public const string Kerja = "kerja";
    private static readonly string[] Semua = [Web, Pengambilan, Kerja];

    public IReadOnlySet<string> Peranan { get; }

    public PerananProses(string? tetapan)
    {
        var bahagian = (tetapan ?? "semua").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(s => s.ToLowerInvariant()).ToList();
        if (bahagian.Count == 0 || bahagian.Contains("semua")) bahagian = [.. Semua];
        var tidakSah = bahagian.Except(Semua).ToList();
        if (tidakSah.Count > 0)
        {
            throw new InvalidOperationException(
                $"Proses:Peranan tidak sah: {string.Join(", ", tidakSah)}. Gunakan semua, {string.Join(", ", Semua)}.");
        }
        Peranan = bahagian.ToHashSet(StringComparer.Ordinal);
    }

    public bool Ada(string peranan) => Peranan.Contains(peranan);

    public override string ToString() => string.Join(",", Peranan.Order(StringComparer.Ordinal));
}

public static class PerananProsesExtensions
{
    /// <summary>Registers a background job only when this process runs <paramref name="kumpulan"/>.</summary>
    public static IServiceCollection AddKerjaLatar<T>(this IServiceCollection s, PerananProses peranan, string kumpulan)
        where T : class, IHostedService
    {
        if (peranan.Ada(kumpulan)) s.AddHostedService<T>();
        return s;
    }

    /// <summary>Same, for a job that is also a singleton other code reads (e.g. the MQTT client's connection state).</summary>
    public static IServiceCollection AddKerjaLatarTunggal<T>(this IServiceCollection s, PerananProses peranan, string kumpulan)
        where T : class, IHostedService
    {
        if (peranan.Ada(kumpulan)) s.AddHostedService(sp => sp.GetRequiredService<T>());
        return s;
    }
}
