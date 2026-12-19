using System.Net.Http.Headers;
using Microsoft.AspNetCore.Authentication;

namespace Pmhs.Web;

public sealed record ProfilSaya(string? Nama, IReadOnlyList<string> Peranan, string? SyarikatId);

public sealed record KedudukanTerkini(
    string NoPendaftaran, string SyarikatId, DateTimeOffset Masa, double Latitud, double Longitud, float? KelajuanKmj);

/// <summary>Typed client for Pmhs.Api. Requests carry the signed-in user's Keycloak access token.</summary>
public sealed class PmhsApiClient(HttpClient http)
{
    public Task<ProfilSaya?> SayaAsync(CancellationToken ct = default) =>
        http.GetFromJsonAsync<ProfilSaya>("api/saya", ct);

    public async Task<IReadOnlyList<KedudukanTerkini>> KedudukanTerkiniAsync(CancellationToken ct = default) =>
        await http.GetFromJsonAsync<List<KedudukanTerkini>>("api/telematik/kedudukan-terkini", ct) ?? [];
}

/// <summary>
/// Adds the access token saved by the OIDC handler. Works for static server rendering, where
/// HttpContext is available. Token refresh is not handled yet: the cookie lifetime is kept at or
/// below the Keycloak session, and an expired token returns 401 so the page asks the user to sign in again.
/// </summary>
public sealed class AccessTokenHandler(IHttpContextAccessor accessor) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var context = accessor.HttpContext;
        if (context is not null)
        {
            var token = await context.GetTokenAsync("access_token");
            if (!string.IsNullOrEmpty(token))
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            }
        }
        return await base.SendAsync(request, cancellationToken);
    }
}
