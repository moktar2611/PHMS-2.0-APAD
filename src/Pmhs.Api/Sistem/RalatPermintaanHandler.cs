using Microsoft.AspNetCore.Diagnostics;

namespace Pmhs.Api.Sistem;

/// <summary>
/// Malformed requests (missing or unreadable JSON body, a query value that is not a date or number, a missing required
/// query parameter) reach the exception handler as <see cref="BadHttpRequestException"/>. Without this they came back as
/// 500 and were logged as server errors, which hid real faults in the logs and the 5xx alert. They are the caller's
/// fault, so they get the exception's own status (400, or 413 for an oversized body) and a short reason.
/// </summary>
public sealed class RalatPermintaanHandler(IProblemDetailsService problems, ILogger<RalatPermintaanHandler> log) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext http, Exception exception, CancellationToken ct)
    {
        if (exception is not BadHttpRequestException bad) return false;

        // No request values in the log line (log forging); the framework message names only the parameter.
        log.LogDebug(bad, "Permintaan tidak sah");
        http.Response.StatusCode = bad.StatusCode;
        return await problems.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = http,
            Exception = exception,
            ProblemDetails =
            {
                Status = bad.StatusCode,
                Title = bad.StatusCode == StatusCodes.Status413PayloadTooLarge ? "Permintaan terlalu besar." : "Permintaan tidak sah.",
                // The framework's message names the parameter and what was wrong with it; it carries no server detail.
                Detail = bad.Message,
            },
        });
    }
}
