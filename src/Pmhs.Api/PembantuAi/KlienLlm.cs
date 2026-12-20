using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Pmhs.Api.PembantuAi;

/// <summary>
/// Where the on-premise model server is. Deployment configuration (section "Llm"), deliberately not an admin setting:
/// an editable URL would let the admin screen make the API call any host on the internal network.
/// </summary>
public sealed class TetapanLlm
{
    /// <summary>Base URL of an OpenAI-compatible server (vLLM, Ollama, llama.cpp server, LocalAI), without /v1.</summary>
    public string UrlAsas { get; set; } = "";

    /// <summary>Optional bearer key (vLLM --api-key). From OpenBao in production.</summary>
    public string? KunciApi { get; set; }

    /// <summary>Model used when a feature does not name one. GUESS: production Qwen-SEA-LION-v4.5-27B-IT on vLLM.</summary>
    public string ModelLalai { get; set; } = "";

    public bool Dikonfigurasi => !string.IsNullOrWhiteSpace(UrlAsas) && !string.IsNullOrWhiteSpace(ModelLalai);
}

public sealed record MesejLlm(string Role, string Content);

public sealed record PermintaanLlm(string Model, IReadOnlyList<MesejLlm> Mesej, decimal Suhu, int TokenMaks, bool Json = false);

public sealed record JawapanLlm(string Teks, string Model, int? TokenMasuk, int? TokenKeluar);

/// <summary>One piece of a streamed answer: a text delta, or (last) the token counts.</summary>
public sealed record CebisanLlm(string? Teks, int? TokenMasuk = null, int? TokenKeluar = null);

public sealed class RalatLlmException(string mesej, Exception? dalam = null) : Exception(mesej, dalam);

/// <summary>The model server, behind an interface so tests use a fake.</summary>
public interface IKlienLlm
{
    Task<JawapanLlm> LengkapAsync(PermintaanLlm p, CancellationToken ct);

    IAsyncEnumerable<CebisanLlm> StrimAsync(PermintaanLlm p, CancellationToken ct);

    Task<IReadOnlyList<string>> SenaraiModelAsync(CancellationToken ct);
}

/// <summary>
/// Client for the OpenAI-compatible chat API that vLLM, Ollama, llama.cpp server and LocalAI all serve
/// (POST /v1/chat/completions, GET /v1/models). Only open-source servers and open-weight models are in scope.
/// </summary>
public sealed class KlienLlm(HttpClient http, TetapanLlm tetapan) : IKlienLlm
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public async Task<JawapanLlm> LengkapAsync(PermintaanLlm p, CancellationToken ct)
    {
        using var req = Permintaan(p, strim: false);
        using var res = await HantarAsync(req, HttpCompletionOption.ResponseContentRead, ct);
        var json = JsonNode.Parse(await res.Content.ReadAsStringAsync(ct))
            ?? throw new RalatLlmException("Jawapan kosong daripada pelayan model.");
        var teks = Pertama(json["choices"])?["message"]?["content"]?.GetValue<string>() ?? "";
        var (masuk, keluar) = Penggunaan(json["usage"]);
        return new JawapanLlm(teks, json["model"]?.GetValue<string>() ?? p.Model, masuk, keluar);
    }

    public async IAsyncEnumerable<CebisanLlm> StrimAsync(PermintaanLlm p, [EnumeratorCancellation] CancellationToken ct)
    {
        using var req = Permintaan(p, strim: true);
        using var res = await HantarAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        await using var aliran = await res.Content.ReadAsStreamAsync(ct);
        using var pembaca = new StreamReader(aliran, Encoding.UTF8);
        while (await pembaca.ReadLineAsync(ct) is { } baris)
        {
            if (!baris.StartsWith("data:", StringComparison.Ordinal)) continue;
            var data = baris[5..].Trim();
            if (data == "[DONE]") yield break;
            JsonNode? json;
            try
            {
                json = JsonNode.Parse(data);
            }
            catch (JsonException)
            {
                continue;
            }
            if (json?["error"] is { } ralat) throw new RalatLlmException("Pelayan model: " + (ralat["message"]?.ToString() ?? ralat.ToString()));
            var delta = Pertama(json?["choices"])?["delta"]?["content"]?.GetValue<string>();
            if (!string.IsNullOrEmpty(delta)) yield return new CebisanLlm(delta);
            if (json?["usage"] is JsonObject u)
            {
                var (masuk, keluar) = Penggunaan(u);
                yield return new CebisanLlm(null, masuk, keluar);
            }
        }
    }

    public async Task<IReadOnlyList<string>> SenaraiModelAsync(CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, Url("v1/models"));
        Kunci(req);
        using var res = await HantarAsync(req, HttpCompletionOption.ResponseContentRead, ct);
        var json = JsonNode.Parse(await res.Content.ReadAsStringAsync(ct));
        return json?["data"]?.AsArray().Select(m => m?["id"]?.GetValue<string>()).OfType<string>().Order(StringComparer.Ordinal).ToList() ?? [];
    }

    private HttpRequestMessage Permintaan(PermintaanLlm p, bool strim)
    {
        var badan = new BadanPermintaan(
            p.Model,
            p.Mesej.Select(m => new { role = m.Role, content = m.Content }).ToArray(),
            p.Suhu,
            p.TokenMaks,
            strim,
            strim ? new { include_usage = true } : null,
            p.Json ? new { type = "json_object" } : null);
        var req = new HttpRequestMessage(HttpMethod.Post, Url("v1/chat/completions"))
        {
            Content = new StringContent(JsonSerializer.Serialize(badan, Json), Encoding.UTF8, "application/json"),
        };
        Kunci(req);
        return req;
    }

    private sealed record BadanPermintaan(
        string Model, object[] Messages, decimal Temperature,
        [property: JsonPropertyName("max_tokens")] int MaxTokens,
        bool Stream,
        [property: JsonPropertyName("stream_options")] object? StreamOptions,
        [property: JsonPropertyName("response_format")] object? ResponseFormat);

    private async Task<HttpResponseMessage> HantarAsync(HttpRequestMessage req, HttpCompletionOption pilihan, CancellationToken ct)
    {
        if (!tetapan.Dikonfigurasi) throw new RalatLlmException("Pelayan model belum dikonfigurasi (Llm:UrlAsas dan Llm:ModelLalai).");
        HttpResponseMessage res;
        try
        {
            res = await http.SendAsync(req, pilihan, ct);
        }
        catch (HttpRequestException e)
        {
            throw new RalatLlmException("Pelayan model tidak dapat dihubungi.", e);
        }
        if (res.IsSuccessStatusCode) return res;
        var badan = await res.Content.ReadAsStringAsync(ct);
        res.Dispose();
        throw new RalatLlmException($"Pelayan model memulangkan {(int)res.StatusCode}: {Potong(badan, 300)}");
    }

    private void Kunci(HttpRequestMessage req)
    {
        if (!string.IsNullOrEmpty(tetapan.KunciApi)) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tetapan.KunciApi);
    }

    private Uri Url(string laluan) => new(new Uri(tetapan.UrlAsas.TrimEnd('/') + "/"), laluan);

    /// <summary>First element of "choices"; servers send an empty array in the final usage chunk.</summary>
    private static JsonNode? Pertama(JsonNode? choices) => choices is JsonArray { Count: > 0 } a ? a[0] : null;

    private static (int?, int?) Penggunaan(JsonNode? u) =>
        (u?["prompt_tokens"]?.GetValue<int>(), u?["completion_tokens"]?.GetValue<int>());

    internal static string Potong(string s, int had) => s.Length <= had ? s : s[..had] + "…";
}
