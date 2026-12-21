using System.Net.Http.Json;

namespace Pmhs.Web;

public sealed record IsuData(string Rujukan, string? Nama, string? SyarikatId, string? Butiran);

public sealed record SenaraiIsu(string Kod, string Tajuk, string Penerangan, int Jumlah, IReadOnlyList<IsuData> Baris);

public sealed record LaporanKualiti(DateTimeOffset Dijana, string? SyarikatId, int JamSenyap, int HariDokumen, IReadOnlyList<SenaraiIsu> Senarai);

public sealed partial class PmhsApiClient
{
    public Task<LaporanKualiti?> KualitiDataAsync(string? syarikat, CancellationToken ct = default) =>
        http.GetFromJsonAsync<LaporanKualiti>("api/kualiti-data" + Q(("syarikat", syarikat)), Json, ct);

    public async Task<int?> HantarRingkasanAsync(CancellationToken ct = default)
    {
        using var res = await http.PostAsync("api/pentadbiran/ringkasan/hantar", null, ct);
        if (!res.IsSuccessStatusCode) return null;
        var j = await res.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>(Json, ct);
        return j.GetProperty("dicipta").GetInt32();
    }
}
