using Microsoft.Extensions.Caching.Memory;

namespace Pmhs.Web;

/// <summary>
/// Reference data for the public journey planner page (modes, first/last-mile options, feed status, general notices).
/// Every visitor's page load used to fetch all four from the API, which spent the visitor's per-IP API budget and,
/// when the API was busy or refused, failed the whole page. They change rarely, so they are cached briefly and shared by
/// all visitors; if the API cannot be reached the page opens without them.
/// </summary>
public sealed class RujukanJpCache(PmhsApiClient api, IMemoryCache cache, ILogger<RujukanJpCache> log)
{
    private static readonly TimeSpan Lama = TimeSpan.FromMinutes(2), Singkat = TimeSpan.FromSeconds(30);

    public Task<IReadOnlyList<ModJp>> ModAsync(CancellationToken ct = default) =>
        BacaAsync("pmhs.jp.mod", Lama, api.ModJpAsync, [], ct);

    public Task<IReadOnlyList<PilihanSambungan>> SambunganAsync(CancellationToken ct = default) =>
        BacaAsync("pmhs.jp.sambungan", Lama, api.SambunganJpAsync, [], ct);

    public Task<StatusSuapan?> StatusAsync(CancellationToken ct = default) =>
        BacaAsync("pmhs.jp.status", Singkat, api.StatusSuapanAsync, null, ct);

    public Task<IReadOnlyList<NotisAwam>> NotisAsync(CancellationToken ct = default) =>
        BacaAsync("pmhs.jp.notis", Singkat, api.NotisJpAsync, [], ct);

    private async Task<T> BacaAsync<T>(string kunci, TimeSpan tempoh, Func<CancellationToken, Task<T>> ambil, T ganti, CancellationToken ct)
    {
        if (cache.TryGetValue(kunci, out T? ada) && ada is not null) return ada;
        try
        {
            var nilai = await ambil(ct);
            if (nilai is not null) cache.Set(kunci, nilai, tempoh);
            return nilai ?? ganti;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            log.LogWarning(e, "Data rujukan perancang {Kunci} tidak dapat dimuatkan", kunci);
            return ganti;
        }
    }
}
