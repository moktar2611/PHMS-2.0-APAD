using System.Text;
using Microsoft.AspNetCore.Http.Features;

namespace Pmhs.Web;

/// <summary>
/// Relays the API's live-map Server-Sent Events stream to the browser, adding the signed-in user's token (the browser never
/// sees it). The API closes the stream when that token expires; the browser's EventSource then reconnects through here,
/// where the cookie handler (<see cref="PembaharuiSesi"/>) renews the token or ends an idle or revoked session.
/// </summary>
public static class PetaLangsungProksi
{
    public const string NamaKlien = "peta-langsung-strim";
    public const string LaluanStrim = "/peta-langsung/strim";

    public static async Task StrimAsync(HttpContext ctx, IHttpClientFactory kilang, CancellationToken ct)
    {
        var http = kilang.CreateClient(NamaKlien);
        using var req = new HttpRequestMessage(HttpMethod.Get, "api/peta-langsung/strim");
        req.Headers.Accept.ParseAdd("text/event-stream");
        HttpResponseMessage res;
        try
        {
            res = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        }
        catch (HttpRequestException)
        {
            ctx.Response.StatusCode = StatusCodes.Status502BadGateway;
            return;
        }

        using (res)
        {
            if (!res.IsSuccessStatusCode)
            {
                // EventSource treats any non-200 answer as final; the page then falls back to polling.
                ctx.Response.StatusCode = (int)res.StatusCode;
                return;
            }

            ctx.Response.ContentType = "text/event-stream; charset=utf-8";
            ctx.Response.Headers.CacheControl = "no-cache, no-transform";
            ctx.Response.Headers["X-Accel-Buffering"] = "no";
            ctx.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();

            var penimbal = new byte[16 * 1024];
            try
            {
                await using var aliran = await res.Content.ReadAsStreamAsync(ct);
                if (Bahasa.KiniInggeris)
                {
                    await StrimInggerisAsync(aliran, ctx.Response, ct);
                    return;
                }
                int n;
                while ((n = await aliran.ReadAsync(penimbal, ct)) > 0)
                {
                    await ctx.Response.Body.WriteAsync(penimbal.AsMemory(0, n), ct);
                    await ctx.Response.Body.FlushAsync(ct);
                }
            }
            catch (Exception e) when (e is OperationCanceledException or IOException or HttpRequestException)
            {
                // Browser closed the tab, or the API ended the stream: nothing to do, EventSource reconnects if still open.
            }
        }
    }

    // Alert messages and mode names inside the events are translated line by line; an event ends with a blank line.
    private static async Task StrimInggerisAsync(Stream aliran, HttpResponse res, CancellationToken ct)
    {
        using var baca = new StreamReader(aliran, Encoding.UTF8);
        while (await baca.ReadLineAsync(ct) is { } baris)
        {
            await res.Body.WriteAsync(Encoding.UTF8.GetBytes(TerjemahanJson.BarisStrim(baris) + "\n"), ct);
            if (baris.Length == 0 || baris[0] == ':') await res.Body.FlushAsync(ct);
        }
    }
}
