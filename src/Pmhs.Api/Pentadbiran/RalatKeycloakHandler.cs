using Microsoft.AspNetCore.Diagnostics;

namespace Pmhs.Api.Pentadbiran;

/// <summary>Turns identity-provider failures into clear problem responses instead of a bare 500.</summary>
public sealed class RalatKeycloakHandler(IProblemDetailsService problems) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext http, Exception exception, CancellationToken ct)
    {
        (int status, string title)? map = exception switch
        {
            PenggunaTidakDijumpaiException => (StatusCodes.Status404NotFound, "Pengguna tidak dijumpai."),
            HttpRequestException or TaskCanceledException when http.Request.Path.StartsWithSegments("/api/pentadbiran") =>
                (StatusCodes.Status502BadGateway, "Perkhidmatan identiti (Keycloak) tidak dapat dihubungi. Cuba sebentar lagi."),
            _ => null,
        };
        if (map is null) return false;

        http.Response.StatusCode = map.Value.status;
        return await problems.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = http,
            Exception = exception,
            ProblemDetails = { Status = map.Value.status, Title = map.Value.title },
        });
    }
}
