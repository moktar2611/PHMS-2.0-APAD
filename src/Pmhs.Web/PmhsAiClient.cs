using System.Globalization;
using System.Net;

namespace Pmhs.Web;

// ---- Pembantu AI, mirrors Pmhs.Api/PembantuAi ----
public sealed record StatusPembantuAi(bool Aktif, bool PelayanDikonfigurasi, IReadOnlyList<string> Kegunaan, int PanjangMesejMaks)
{
    public static readonly StatusPembantuAi Tiada = new(false, false, [], 4000);

    public bool Boleh(string kod) => Kegunaan.Contains(kod);
}

public sealed record PerbualanRingkas(Guid Id, string Tajuk, DateTimeOffset DiciptaPada, DateTimeOffset DikemasKiniPada, long BilanganMesej);

public sealed record MesejPerbualan(long Id, string Peranan, string Kandungan, string? Rujukan, string? Model, int? TempohMs, DateTimeOffset DiciptaPada);

public sealed record ButiranPerbualan(Guid Id, string Tajuk, DateTimeOffset DiciptaPada, IReadOnlyList<MesejPerbualan> Mesej);

public sealed record RingkasanAmaran(long Id, DateTimeOffset Masa, string NoPendaftaran, string SyarikatId, string Jenis, string Tahap, string Mesej,
    long? RakamanId);

public sealed record InsidenAi(RingkasanAmaran Amaran, HasilAnalisis? Analisis);

public sealed record HasilAnalisis(long Id, string Jenis, long RujukanId, string Kandungan, string? Model, string DiciptaOleh, DateTimeOffset DiciptaPada);

public sealed record CadanganTriaj(bool Sah, string? Kategori, string? Keutamaan, string? Ringkasan, string? CadanganTindakan, string? Sebab, string Mentah,
    string? Model, DateTimeOffset DiciptaPada);

public sealed record KegunaanAi(string Kod, string Nama, string Keterangan, bool Aktif, string[] Peranan, string[] PerananDibenarkan, string? Model,
    string ArahanSistem, decimal? Suhu, int? TokenMaks, DateTimeOffset DikemasKiniPada, string DikemasKiniOleh);

public sealed record KegunaanAiMasuk(bool Aktif, string[] Peranan, string? Model, string ArahanSistem, decimal? Suhu, int? TokenMaks);

public sealed record MaklumatModel(string? UrlAsas, string ModelLalai, bool Dikonfigurasi, bool Sedia, IReadOnlyList<string> Model, string? Ralat);

public sealed record DokumenAi(long Id, string Tajuk, string? Sumber, bool Aktif, long BilanganPetikan, int Panjang, string DiciptaOleh,
    DateTimeOffset DiciptaPada, string DikemasKiniOleh, DateTimeOffset DikemasKiniPada);

public sealed record ButiranDokumenAi(long Id, string Tajuk, string? Sumber, string Kandungan, bool Aktif);

public sealed record DokumenAiMasuk(string Tajuk, string? Sumber, string Kandungan, bool Aktif);

public sealed record PenggunaanHarian(DateOnly Tarikh, long Panggilan, long Ralat, long TokenMasuk, long TokenKeluar, int PurataMs);

public sealed record PenggunaanKegunaan(string Kegunaan, long Panggilan, long Ralat, long TokenMasuk, long TokenKeluar, int PurataMs);

public sealed record PenggunaanPengguna(string Pengguna, long Panggilan, DateTimeOffset Terakhir);

public sealed record RalatTerkini(DateTimeOffset Masa, string Kegunaan, string Pengguna, string Status, string? Ralat);

public sealed record LaporanPenggunaanAi(int Hari, IReadOnlyList<PenggunaanHarian> Harian, IReadOnlyList<PenggunaanKegunaan> Kegunaan,
    IReadOnlyList<PenggunaanPengguna> Pengguna, IReadOnlyList<RalatTerkini> Ralat);

public sealed record UjianAiMasuk(string Kod, string Mesej);

public sealed record HasilUjianAi(string Jawapan, string Model, int? TokenMasuk, int? TokenKeluar, long TempohMs, string ArahanDihantar);

/// <summary>
/// Client for the Pembantu AI endpoints. Separate from <see cref="PmhsApiClient"/> because model calls can take longer than the
/// portal's usual 100 s timeout on CPU-only servers; the API's own llm.tamat_masa_saat is the limit instead.
/// </summary>
public sealed class PmhsAiClient(HttpClient http)
{
    public const string KodSembang = "SEMBANG";
    public const string KodInsiden = "ANALISIS_INSIDEN";
    public const string KodTriaj = "TRIAJ_ADUAN";

    /// <summary>The user's features; empty (never throws) when the API is unreachable, so pages still load.</summary>
    public async Task<StatusPembantuAi> StatusAsync(CancellationToken ct = default)
    {
        try
        {
            return await http.GetFromJsonAsync<StatusPembantuAi>("api/ai/status", ct) ?? StatusPembantuAi.Tiada;
        }
        catch (HttpRequestException e) when (e.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound)
        {
            return StatusPembantuAi.Tiada;
        }
    }

    public async Task<IReadOnlyList<PerbualanRingkas>> PerbualanAsync(CancellationToken ct = default) =>
        await http.GetFromJsonAsync<List<PerbualanRingkas>>("api/ai/perbualan", ct) ?? [];

    public async Task<ButiranPerbualan?> PerbualanAsync(Guid id, CancellationToken ct = default)
    {
        using var res = await http.GetAsync($"api/ai/perbualan/{id}", ct);
        return res.StatusCode == HttpStatusCode.NotFound ? null : await res.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<ButiranPerbualan>(ct);
    }

    public Task<Hasil<bool>> PadamPerbualanAsync(Guid id, CancellationToken ct = default) => HantarAsync<bool>(HttpMethod.Delete, $"api/ai/perbualan/{id}", null, ct);

    /// <summary>Starts a streamed chat answer; the caller copies the event stream to the browser.</summary>
    public Task<HttpResponseMessage> SembangStrimAsync(Stream badanJson, CancellationToken ct)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, "api/ai/sembang") { Content = new StreamContent(badanJson) };
        req.Content.Headers.ContentType = new("application/json");
        return http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
    }

    public Task<InsidenAi?> InsidenAsync(long amaranId, CancellationToken ct = default) => DapatkanAtauKosongAsync<InsidenAi>($"api/ai/insiden/{amaranId}", ct);

    public Task<Hasil<HasilAnalisis>> JanaAnalisisInsidenAsync(long amaranId, CancellationToken ct = default) =>
        HantarAsync<HasilAnalisis>(HttpMethod.Post, $"api/ai/insiden/{amaranId}", null, ct);

    public Task<CadanganTriaj?> TriajAsync(long aduanId, CancellationToken ct = default) => DapatkanAtauKosongAsync<CadanganTriaj>($"api/ai/aduan/{aduanId}/triaj", ct);

    public Task<Hasil<CadanganTriaj>> JanaTriajAsync(long aduanId, CancellationToken ct = default) =>
        HantarAsync<CadanganTriaj>(HttpMethod.Post, $"api/ai/aduan/{aduanId}/triaj", null, ct);

    // ---- Administration ----
    public async Task<IReadOnlyList<KegunaanAi>> KegunaanAsync(CancellationToken ct = default) =>
        await http.GetFromJsonAsync<List<KegunaanAi>>("api/pentadbiran/ai/kegunaan", ct) ?? [];

    public Task<Hasil<bool>> SimpanKegunaanAsync(string kod, KegunaanAiMasuk m, CancellationToken ct = default) =>
        HantarAsync<bool>(HttpMethod.Put, $"api/pentadbiran/ai/kegunaan/{Uri.EscapeDataString(kod)}", m, ct);

    public Task<MaklumatModel?> ModelAsync(CancellationToken ct = default) => http.GetFromJsonAsync<MaklumatModel>("api/pentadbiran/ai/model", ct);

    public Task<LaporanPenggunaanAi?> PenggunaanAsync(int hari, CancellationToken ct = default) =>
        http.GetFromJsonAsync<LaporanPenggunaanAi>($"api/pentadbiran/ai/penggunaan?hari={hari.ToString(CultureInfo.InvariantCulture)}", ct);

    public Task<Hasil<HasilUjianAi>> UjiAsync(UjianAiMasuk m, CancellationToken ct = default) => HantarAsync<HasilUjianAi>(HttpMethod.Post, "api/pentadbiran/ai/uji", m, ct);

    public async Task<IReadOnlyList<DokumenAi>> DokumenAsync(CancellationToken ct = default) =>
        await http.GetFromJsonAsync<List<DokumenAi>>("api/pentadbiran/ai/dokumen", ct) ?? [];

    public Task<ButiranDokumenAi?> DokumenAsync(long id, CancellationToken ct = default) => http.GetFromJsonAsync<ButiranDokumenAi>($"api/pentadbiran/ai/dokumen/{id}", ct);

    public Task<Hasil<bool>> SimpanDokumenAsync(long? id, DokumenAiMasuk m, CancellationToken ct = default) => id is { } i
        ? HantarAsync<bool>(HttpMethod.Put, $"api/pentadbiran/ai/dokumen/{i}", m, ct)
        : HantarAsync<bool>(HttpMethod.Post, "api/pentadbiran/ai/dokumen", m, ct);

    public Task<Hasil<bool>> PadamDokumenAsync(long id, CancellationToken ct = default) => HantarAsync<bool>(HttpMethod.Delete, $"api/pentadbiran/ai/dokumen/{id}", null, ct);

    private async Task<T?> DapatkanAtauKosongAsync<T>(string path, CancellationToken ct) where T : class
    {
        using var res = await http.GetAsync(path, ct);
        if (res.StatusCode is HttpStatusCode.NoContent or HttpStatusCode.NotFound or HttpStatusCode.Forbidden) return null;
        return await res.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<T>(ct);
    }

    private async Task<Hasil<T>> HantarAsync<T>(HttpMethod method, string path, object? body, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(method, path);
        if (body is not null) req.Content = JsonContent.Create(body);
        using var res = await http.SendAsync(req, ct);
        if (res.IsSuccessStatusCode)
        {
            if (typeof(T) == typeof(bool)) return new Hasil<T>((T)(object)true, []);
            return new Hasil<T>(await res.Content.ReadFromJsonAsync<T>(ct), []);
        }
        if (res.StatusCode == HttpStatusCode.Unauthorized) throw new HttpRequestException("Unauthorized", null, res.StatusCode);
        return new Hasil<T>(default, await PmhsApiClient.RalatAsync(res, ct));
    }
}
