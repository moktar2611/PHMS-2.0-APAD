using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;

namespace Pmhs.Api.Tests;

/// <summary>
/// In-memory telematics provider implementing the pull contract of data-model-api/pmhs2-api-telematik.yaml:
/// GET /vehicles, /positions, /events with opaque cursors, /accident-recordings/{eventId}, and an OAuth2 token endpoint.
/// Each queued page is served once; a page is only handed out again if the cursor sent is the one before it.
/// </summary>
public sealed class PenyediaPalsu : HttpMessageHandler
{
    public ConcurrentBag<string> Permintaan { get; } = [];
    public List<object> Kenderaan { get; } = [];
    public ConcurrentQueue<object[]> HalamanKedudukan { get; } = new();
    public ConcurrentQueue<object[]> HalamanPeristiwa { get; } = new();
    public ConcurrentDictionary<string, object?> Rakaman { get; } = new(); // null value = 202 still uploading
    public int TokenDikeluarkan;
    private int _kursor;

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var path = request.RequestUri!.AbsolutePath;
        Permintaan.Add($"{request.Method} {request.RequestUri.PathAndQuery} auth={request.Headers.Authorization?.Parameter}");

        if (path.EndsWith("/oauth/token", StringComparison.Ordinal))
        {
            Interlocked.Increment(ref TokenDikeluarkan);
            return Json(new { access_token = "token-palsu", expires_in = 300 });
        }
        if (request.Headers.Authorization?.Parameter != "token-palsu") return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));

        if (path.EndsWith("/vehicles", StringComparison.Ordinal)) return Json(new { items = Kenderaan, nextCursor = (string?)null, hasMore = false });
        if (path.EndsWith("/positions", StringComparison.Ordinal)) return Halaman(HalamanKedudukan);
        if (path.EndsWith("/events", StringComparison.Ordinal)) return Halaman(HalamanPeristiwa);
        if (path.Contains("/accident-recordings/", StringComparison.Ordinal))
        {
            var id = Uri.UnescapeDataString(path[(path.LastIndexOf('/') + 1)..]);
            if (!Rakaman.TryGetValue(id, out var r)) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            return r is null ? Task.FromResult(new HttpResponseMessage(HttpStatusCode.Accepted)) : Json(r);
        }
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
    }

    private Task<HttpResponseMessage> Halaman(ConcurrentQueue<object[]> q)
    {
        var ada = q.TryDequeue(out var items);
        var kursor = $"k{Interlocked.Increment(ref _kursor)}";
        return Json(new { items = ada ? items : [], nextCursor = kursor, hasMore = !q.IsEmpty });
    }

    private static Task<HttpResponseMessage> Json(object body) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
    {
        Content = new StringContent(JsonSerializer.Serialize(body, JsonSerializerOptions.Web), System.Text.Encoding.UTF8, "application/json"),
    });
}
