using System.Diagnostics;
using System.Diagnostics.Metrics;
using Azure.Monitor.OpenTelemetry.AspNetCore;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;

namespace TestApi;

/// <summary>
/// Traces, logs and metrics to Application Insights, when the app has a connection string for it. Without one,
/// as locally, nothing is exported and the app runs as usual.
/// </summary>
internal static class Telemetry
{
    private static readonly ActivitySource Source = new("E2E");
    private static readonly Meter Meter = new("E2E");
    private static readonly Counter<int> Sent = Meter.CreateCounter<int>("e2e.sent");

    public static bool Add(WebApplicationBuilder builder)
    {
        if (string.IsNullOrEmpty(builder.Configuration["APPLICATIONINSIGHTS_CONNECTION_STRING"]))
        {
            return false;
        }

        builder.Services.AddOpenTelemetry()
            .UseAzureMonitor()
            .WithTracing(tracing => tracing.AddSource(Source.Name))
            .WithMetrics(metrics => metrics.AddMeter(Meter.Name));
        return true;
    }

    /// <summary>A span, a log record and a count that carry <paramref name="marker"/>, exported before this returns.</summary>
    public static bool Send(IServiceProvider services, string marker)
    {
        using (var activity = Source.StartActivity("e2e-span"))
        {
            activity?.SetTag("e2e.marker", marker);
            services.GetRequiredService<ILoggerFactory>().CreateLogger("E2E").LogWarning("e2e-log {Marker}", marker);
            Sent.Add(1, new KeyValuePair<string, object?>("e2e.marker", marker));
        }

        // All three, even when one fails.
        var traces = services.GetRequiredService<TracerProvider>().ForceFlush(30_000);
        var metrics = services.GetRequiredService<MeterProvider>().ForceFlush(30_000);
        var logs = services.GetRequiredService<LoggerProvider>().ForceFlush(30_000);
        return traces && metrics && logs;
    }
}
