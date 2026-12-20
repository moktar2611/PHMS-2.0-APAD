using Npgsql;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace Pmhs.Api.Sistem;

/// <summary>
/// OpenTelemetry metrics, traces and logs, sent over OTLP to the collector in deploy/pemantauan (Prometheus for metrics,
/// Tempo for traces, Loki for logs, Grafana on top; all open source). Switched on by the standard
/// OTEL_EXPORTER_OTLP_ENDPOINT variable, so development and tests run without it.
/// </summary>
public static class Telemetri
{
    public static WebApplicationBuilder AddTelemetriPmhs(this WebApplicationBuilder builder, string namaPerkhidmatan, string peranan)
    {
        var titikAkhir = builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"];
        if (string.IsNullOrWhiteSpace(titikAkhir)) return builder;

        var sumber = ResourceBuilder.CreateDefault()
            .AddService(namaPerkhidmatan, serviceVersion: typeof(Telemetri).Assembly.GetName().Version?.ToString(),
                serviceInstanceId: PencatatKerja.Contoh)
            .AddAttributes([new("pmhs.peranan", peranan), new("deployment.environment", builder.Environment.EnvironmentName)]);

        builder.Services.AddOpenTelemetry()
            .WithMetrics(m => m
                .SetResourceBuilder(sumber)
                .AddAspNetCoreInstrumentation()
                .AddHttpClientInstrumentation()
                .AddRuntimeInstrumentation()
                .AddMeter(MetrikPmhs.NamaMeter, "Npgsql")
                .AddOtlpExporter())
            .WithTracing(t => t
                .SetResourceBuilder(sumber)
                // Health probes and the live-map stream would drown real requests.
                .AddAspNetCoreInstrumentation(o => o.Filter = c =>
                    !c.Request.Path.StartsWithSegments("/health") && !c.Request.Path.StartsWithSegments("/api/peta-langsung/strim"))
                .AddHttpClientInstrumentation()
                .AddNpgsql()
                .AddOtlpExporter());

        builder.Logging.AddOpenTelemetry(l =>
        {
            l.SetResourceBuilder(sumber);
            l.IncludeFormattedMessage = true;
            l.IncludeScopes = true;
            l.AddOtlpExporter();
        });
        return builder;
    }
}
