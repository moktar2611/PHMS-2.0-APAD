using Microsoft.Extensions.Http.Resilience;

namespace Pmhs.Api.Sistem;

/// <summary>
/// Timeouts, retries with back-off and a circuit breaker for calls PMHS makes to other systems (Keycloak Admin API,
/// telematics provider pulls, GTFS downloads). A slow or failing system then costs a bounded time and stops being
/// called for a while instead of holding threads and connections.
/// <para>
/// Retries apply to GET/HEAD/OPTIONS only (<c>DisableForUnsafeHttpMethods</c>), so a user creation or an OAuth token
/// request is never sent twice. The LLM client has no handler on purpose: answers stream for minutes and are not
/// retried (its timeout comes from llm.tamat_masa_saat).
/// </para>
/// </summary>
public static class Ketahanan
{
    public static IHttpClientBuilder DenganKetahanan(this IHttpClientBuilder b, TimeSpan cubaan, TimeSpan jumlah, int ulangMaks = 2)
    {
        // HttpClient.Timeout would cut across the pipeline; the handler's own timeouts decide instead.
        b.ConfigureHttpClient(c => c.Timeout = jumlah + TimeSpan.FromSeconds(5));
        b.AddStandardResilienceHandler(o =>
        {
            o.AttemptTimeout.Timeout = cubaan;
            o.TotalRequestTimeout.Timeout = jumlah;
            o.Retry.MaxRetryAttempts = ulangMaks;
            o.Retry.DisableForUnsafeHttpMethods();
            // Validation requires the sampling window to be at least twice the attempt timeout.
            o.CircuitBreaker.SamplingDuration = cubaan * 2 > TimeSpan.FromSeconds(30) ? cubaan * 2 : TimeSpan.FromSeconds(30);
            o.CircuitBreaker.BreakDuration = TimeSpan.FromSeconds(30);
        });
        return b;
    }
}
