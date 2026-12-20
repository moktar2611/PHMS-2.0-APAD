using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;

namespace Pmhs.Web;

/// <summary>
/// Keeps the portal's API token fresh and enforces the idle timeout. Keycloak access tokens live 5 minutes, so before this
/// a page left open longer (and the notification bell, which polls) started getting 401. On every authenticated request:
/// <list type="bullet">
/// <item>a request made by a person (not a background poll, which sends <c>X-Pmhs-Tinjau</c>) records the time of activity;</item>
/// <item>a background poll after <c>Sesi:MinitTerbiar</c> (default 30, same as Keycloak's idle timeout) without activity signs
/// the user out, so an open tab cannot keep a session alive forever;</item>
/// <item>when the access token expires within a minute it is renewed with the refresh token; if Keycloak refuses (session
/// ended or revoked) the user is signed out.</item>
/// </list>
/// </summary>
public static class PembaharuiSesi
{
    public const string PengepalaTinjau = "X-Pmhs-Tinjau";
    private const string KunciAktif = "pmhs.aktif";

    public static async Task SemakAsync(CookieValidatePrincipalContext ctx)
    {
        var props = ctx.Properties;
        var kini = DateTimeOffset.UtcNow;
        var config = ctx.HttpContext.RequestServices.GetRequiredService<IConfiguration>();
        var terbiar = TimeSpan.FromMinutes(config.GetValue("Sesi:MinitTerbiar", 30));
        // Live page refresh (js/langsung.js) is a background poll too.
        // The live map's EventSource cannot send headers, so its stream path counts as a background poll too.
        var tinjau = ctx.Request.Headers.ContainsKey(PengepalaTinjau) || ctx.Request.Headers.ContainsKey("X-Langsung")
            || ctx.Request.Path.StartsWithSegments(PetaLangsungProksi.LaluanStrim, StringComparison.OrdinalIgnoreCase);

        var aktif = props.Items.TryGetValue(KunciAktif, out var a) && DateTimeOffset.TryParse(a, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var t)
            ? t
            : (DateTimeOffset?)null;
        if (tinjau)
        {
            if (aktif is not null && kini - aktif > terbiar)
            {
                await TolakAsync(ctx);
                return;
            }
        }
        else if (aktif is null || kini - aktif > TimeSpan.FromMinutes(1))
        {
            props.Items[KunciAktif] = kini.ToString("O", CultureInfo.InvariantCulture);
            ctx.ShouldRenew = true;
        }

        var tamat = props.GetTokenValue("expires_at");
        if (tamat is null || !DateTimeOffset.TryParse(tamat, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var tamatPada)
            || tamatPada - kini > TimeSpan.FromMinutes(1))
        {
            return;
        }

        var refresh = props.GetTokenValue("refresh_token");
        if (string.IsNullOrEmpty(refresh))
        {
            await TolakAsync(ctx);
            return;
        }

        var kc = config.GetSection("Keycloak");
        var http = ctx.HttpContext.RequestServices.GetRequiredService<IHttpClientFactory>().CreateClient(nameof(PembaharuiSesi));
        try
        {
            using var res = await http.PostAsync(kc["Authority"]!.TrimEnd('/') + "/protocol/openid-connect/token", new FormUrlEncodedContent(
                new Dictionary<string, string>
                {
                    ["grant_type"] = "refresh_token",
                    ["client_id"] = kc["ClientId"]!,
                    ["client_secret"] = kc["ClientSecret"] ?? "",
                    ["refresh_token"] = refresh,
                }), ctx.HttpContext.RequestAborted);
            if (!res.IsSuccessStatusCode)
            {
                await TolakAsync(ctx);
                return;
            }
            using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ctx.HttpContext.RequestAborted));
            var r = doc.RootElement;
            props.UpdateTokenValue("access_token", r.GetProperty("access_token").GetString()!);
            if (r.TryGetProperty("refresh_token", out var rt)) props.UpdateTokenValue("refresh_token", rt.GetString()!);
            if (r.TryGetProperty("id_token", out var it)) props.UpdateTokenValue("id_token", it.GetString()!);
            props.UpdateTokenValue("expires_at", kini.AddSeconds(r.GetProperty("expires_in").GetInt32()).ToString("o", CultureInfo.InvariantCulture));
            ctx.ShouldRenew = true;
        }
        catch (HttpRequestException)
        {
            // Keycloak unreachable: keep the current token; the API answers 401 once it expires and the page says so.
        }
    }

    private static async Task TolakAsync(CookieValidatePrincipalContext ctx)
    {
        ctx.RejectPrincipal();
        await ctx.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
    }
}
