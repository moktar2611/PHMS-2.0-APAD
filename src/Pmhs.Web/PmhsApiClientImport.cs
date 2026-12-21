using System.Net;
using System.Net.Http.Json;
using System.Text;

namespace Pmhs.Web;

public sealed record RalatImport(int Baris, string Medan, string Mesej);

public sealed record HasilImport(string Jenis, bool Dijalankan, int Jumlah, int Baharu, int DiKemasKini, int Dilangkau,
    int BilanganRalat, IReadOnlyList<RalatImport> Ralat);

/// <summary>A checked file kept in the portal's memory between "Semak" and "Import" (15 minutes, same user only).</summary>
public sealed record ImportTertunda(string Pengguna, string Jenis, string Sedia, string NamaFail, string Teks, HasilImport Hasil);

public sealed partial class PmhsApiClient
{
    public static readonly string[] JenisImport = ["syarikat", "kenderaan", "pemandu"];

    /// <summary>Checks (semak) or imports one CSV file. A file with errors comes back with its error list either way.</summary>
    public async Task<Hasil<HasilImport>> ImportPukalAsync(string jenis, string teks, bool semak, string sedia, CancellationToken ct = default)
    {
        using var kandungan = new StringContent(teks, Encoding.UTF8, "text/csv");
        using var res = await http.PostAsync(
            $"api/pentadbiran/import/{Uri.EscapeDataString(jenis)}" + Q(("semak", semak ? "true" : "false"), ("sedia", sedia)), kandungan, ct);
        if (res.IsSuccessStatusCode || res.StatusCode == HttpStatusCode.UnprocessableEntity)
            return new Hasil<HasilImport>(await res.Content.ReadFromJsonAsync<HasilImport>(Json, ct), []);
        if (res.StatusCode == HttpStatusCode.Unauthorized) throw new HttpRequestException("Unauthorized", null, res.StatusCode);
        return new Hasil<HasilImport>(null, await RalatAsync(res, ct));
    }
}
