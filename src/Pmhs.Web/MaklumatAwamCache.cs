using Microsoft.Extensions.Caching.Memory;

namespace Pmhs.Web;

/// <summary>
/// Public APAD information (offices, helplines, FAQ) for the footer and public pages, cached briefly so the layout does
/// not call the API on every request. Returns empty lists if the API is unreachable: decoration must never break a page.
/// </summary>
public sealed class MaklumatAwamCache(PmhsApiClient api, IMemoryCache cache, ILogger<MaklumatAwamCache> log)
{
    private const string Kunci = "pmhs.maklumat-awam";

    public async Task<MaklumatAwam> BacaAsync(CancellationToken ct = default)
    {
        if (cache.TryGetValue(Kunci, out MaklumatAwam? ada) && ada is not null) return ada;
        try
        {
            var m = await api.MaklumatAwamAsync(ct);
            cache.Set(Kunci, m, TimeSpan.FromMinutes(2));
            return m;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            log.LogWarning(e, "Maklumat awam tidak dapat dimuatkan");
            return MaklumatAwam.Kosong;
        }
    }
}
