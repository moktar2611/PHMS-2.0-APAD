using Microsoft.Extensions.Caching.Memory;

namespace Pmhs.Web;

/// <summary>
/// Labels from the admin-editable code lists (tadbir.senarai_kod), cached for a minute so a page with
/// many rows costs one API call. Falls back to the built-in label when a code has no row yet. A
/// label still worded as installed is shown in English when the person chose English; one an administrator reworded is not.
/// </summary>
public sealed class LabelKod(PmhsApiClient api, IMemoryCache cache)
{
    private const string KunciCache = "pmhs.senarai-kod";

    // A table asks for the label of every row at the same moment. Without this, an expired cache sent one API call per row
    // (about 100 at once), which used up PostgreSQL's connections.
    private static readonly SemaphoreSlim Satu = new(1, 1);

    public async Task<string> NamaAsync(string kategori, string kod, string? lalai = null)
    {
        var semua = await SemuaAsync();
        return semua.TryGetValue((kategori, kod), out var nama) ? Bahasa.KiniKod(kategori, nama) : lalai ?? kod;
    }

    public async Task<IReadOnlyList<ItemKod>> SenaraiAsync(string kategori, bool aktifSahaja = true) =>
        (await api.SemuaKodAsync()).Where(k => k.Kategori == kategori && (k.Aktif || !aktifSahaja)).ToList();

    /// <summary>Call after an administrator changes a code so the new label shows at once on this server.</summary>
    public void Lupakan() => cache.Remove(KunciCache);

    private async Task<IReadOnlyDictionary<(string, string), string>> SemuaAsync()
    {
        if (cache.TryGetValue(KunciCache, out IReadOnlyDictionary<(string, string), string>? ada) && ada is not null) return ada;
        await Satu.WaitAsync();
        try
        {
            if (cache.TryGetValue(KunciCache, out ada) && ada is not null) return ada;
            var tempoh = TimeSpan.FromMinutes(1);
            try
            {
                ada = (await api.SemuaKodAsync()).ToDictionary(k => (k.Kategori, k.Kod), k => k.Nama);
            }
            catch (HttpRequestException)
            {
                tempoh = TimeSpan.FromSeconds(5);
                ada = new Dictionary<(string, string), string>();
            }
            return cache.Set(KunciCache, ada, tempoh);
        }
        finally
        {
            Satu.Release();
        }
    }
}
