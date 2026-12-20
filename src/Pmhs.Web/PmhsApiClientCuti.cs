using System.Net.Http.Json;

namespace Pmhs.Web;

public sealed record CutiUmum(int Id, DateOnly Tarikh, string Nama, string? Catatan, bool Aktif);

public sealed record CutiUmumMasuk(DateOnly Tarikh, string Nama, string? Catatan, bool Aktif);

public sealed partial class PmhsApiClient
{
    public async Task<IReadOnlyList<CutiUmum>> CutiUmumAsync(int? tahun, CancellationToken ct = default) =>
        await http.GetFromJsonAsync<List<CutiUmum>>("api/pentadbiran/cuti-umum" + (tahun is { } t ? $"?tahun={t}" : ""), Json, ct) ?? [];

    public Task<Hasil<bool>> SimpanCutiUmumAsync(int? id, CutiUmumMasuk c, CancellationToken ct = default) =>
        id is null ? HantarAsync<bool>(HttpMethod.Post, "api/pentadbiran/cuti-umum", c, ct) : HantarAsync<bool>(HttpMethod.Put, $"api/pentadbiran/cuti-umum/{id}", c, ct);

    public Task<Hasil<bool>> PadamCutiUmumAsync(int id, CancellationToken ct = default) =>
        HantarAsync<bool>(HttpMethod.Delete, $"api/pentadbiran/cuti-umum/{id}", null, ct);
}
