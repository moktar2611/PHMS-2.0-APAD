using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Pmhs.Api.Tests;

/// <summary>
/// Stand-in for an OpenAI-compatible model server (vLLM / Ollama): POST /v1/chat/completions (plain and streamed) and
/// GET /v1/models. Records every request body so tests can check what would reach the model.
/// </summary>
public sealed class LlmPalsu : HttpMessageHandler
{
    public ConcurrentQueue<JsonNode> Permintaan { get; } = new();

    /// <summary>Builds the reply from the request; default echoes a short Malay answer.</summary>
    public Func<JsonNode, string> Jawapan { get; set; } = _ => "Jawapan ujian daripada model palsu [1].";

    /// <summary>When set, the server answers with this status and an error body.</summary>
    public HttpStatusCode? Ralat { get; set; }

    public string[] Model { get; set; } = ["palsu", "palsu-kecil"];

    public JsonNode Terakhir => Permintaan.Last();

    public void SetSemula()
    {
        Permintaan.Clear();
        Jawapan = _ => "Jawapan ujian daripada model palsu [1].";
        Ralat = null;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var path = request.RequestUri!.AbsolutePath;
        if (Ralat is { } st) return new HttpResponseMessage(st) { Content = new StringContent("{\"error\":{\"message\":\"model rosak\"}}") };

        if (path.EndsWith("/v1/models", StringComparison.Ordinal))
        {
            return Json(new { @object = "list", data = Model.Select(m => new { id = m, @object = "model" }) });
        }

        if (path.EndsWith("/v1/chat/completions", StringComparison.Ordinal))
        {
            var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!;
            Permintaan.Enqueue(body);
            var teks = Jawapan(body);
            var model = body["model"]!.GetValue<string>();
            if (body["stream"]?.GetValue<bool>() == true)
            {
                var sb = new StringBuilder();
                foreach (var kata in teks.Split(' '))
                {
                    var d = new { choices = new[] { new { index = 0, delta = new { content = kata + " " } } }, model };
                    sb.Append("data: ").Append(JsonSerializer.Serialize(d)).Append("\n\n");
                }
                sb.Append("data: ").Append(JsonSerializer.Serialize(new { choices = Array.Empty<object>(), usage = new { prompt_tokens = 42, completion_tokens = 7 } }))
                    .Append("\n\ndata: [DONE]\n\n");
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(sb.ToString(), Encoding.UTF8, "text/event-stream") };
            }
            return Json(new
            {
                model,
                choices = new[] { new { index = 0, message = new { role = "assistant", content = teks }, finish_reason = "stop" } },
                usage = new { prompt_tokens = 40, completion_tokens = 10 },
            });
        }
        return new HttpResponseMessage(HttpStatusCode.NotFound);
    }

    private static HttpResponseMessage Json(object o) =>
        new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(o), Encoding.UTF8, "application/json") };
}
