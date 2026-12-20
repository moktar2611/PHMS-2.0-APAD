using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace Pmhs.Web;

/// <summary>
/// OpenTelemetry for the portal (same collector as the API, see deploy/pemantauan). On only when
/// OTEL_EXPORTER_OTLP_ENDPOINT is set. Traces continue into the API, so one request can be followed end to end in Tempo.
/// </summary>
public static class Telemetri
{
    public static WebApplicationBuilder AddTelemetriPmhs(this WebApplicationBuilder builder)
    {
        if (string.IsNullOrWhiteSpace(builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"])) return builder;

        var sumber = ResourceBuilder.CreateDefault()
            .AddService("pmhs-web", serviceInstanceId: $"{Environment.MachineName}:{Environment.ProcessId}")
            .AddAttributes([new("deployment.environment", builder.Environment.EnvironmentName)]);

        builder.Services.AddOpenTelemetry()
            .WithMetrics(m => m.SetResourceBuilder(sumber).AddAspNetCoreInstrumentation().AddHttpClientInstrumentation()
                .AddRuntimeInstrumentation().AddOtlpExporter())
            .WithTracing(t => t.SetResourceBuilder(sumber)
                .AddAspNetCoreInstrumentation(o => o.Filter = c =>
                    !c.Request.Path.StartsWithSegments("/_framework") && !c.Request.Path.StartsWithSegments("/peta-langsung/strim")
                    && !c.Request.Path.StartsWithSegments("/notifikasi/data"))
                .AddHttpClientInstrumentation()
                .AddOtlpExporter());
        builder.Logging.AddOpenTelemetry(l =>
        {
            l.SetResourceBuilder(sumber);
            l.IncludeFormattedMessage = true;
            l.AddOtlpExporter();
        });
        return builder;
    }
}
