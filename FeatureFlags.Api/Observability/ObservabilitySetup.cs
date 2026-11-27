using System.Diagnostics;
using Npgsql;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace FeatureFlags.Api.Observability;

public static partial class ObservabilitySetup
{
    public static void AddAppObservability(this WebApplicationBuilder builder)
    {
        // One JSON object per line outside development, so logs can be queried by field.
        if (!builder.Environment.IsDevelopment())
        {
            builder.Logging.ClearProviders();
            builder.Logging.AddJsonConsole(o =>
            {
                o.IncludeScopes = true; // carries TraceId, SpanId and RequestId
                o.UseUtcTimestamp = true;
                o.TimestampFormat = "yyyy-MM-ddTHH:mm:ss.fffZ";
            });
        }

        builder.Services.AddSingleton<Telemetry>();

        var otel = builder.Services.AddOpenTelemetry()
            .ConfigureResource(r => r.AddService("feature-flags-api"))
            .WithTracing(t => t
                .AddAspNetCoreInstrumentation(o => o.Filter = http => !IsHealthCheck(http))
                .AddNpgsql())
            .WithMetrics(m => m
                .AddAspNetCoreInstrumentation()
                .AddMeter(Telemetry.MeterName, "Npgsql"))
            .WithLogging();

        // Export only when a collector is configured, using the standard OpenTelemetry variable.
        if (!string.IsNullOrWhiteSpace(builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]))
            otel.UseOtlpExporter();
    }

    /// <summary>
    /// One line per request. It logs the route template rather than the URL, because query strings
    /// carry user ids and targeting attributes.
    /// </summary>
    public static void UseRequestLogging(this WebApplication app)
    {
        var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("FeatureFlags.Requests");
        app.Use(async (http, next) =>
        {
            if (IsHealthCheck(http))
            {
                await next(http);
                return;
            }
            var route = (http.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText ?? "unmatched";
            var started = Stopwatch.GetTimestamp();
            await next(http);
            RequestCompleted(logger, http.Request.Method, route, http.Response.StatusCode,
                Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        });
    }

    private static bool IsHealthCheck(HttpContext http) => http.Request.Path.StartsWithSegments("/health");

    [LoggerMessage(Level = LogLevel.Information, Message = "{Method} {Route} responded {StatusCode} in {ElapsedMs:0.0} ms")]
    private static partial void RequestCompleted(ILogger logger, string method, string route, int statusCode, double elapsedMs);
}
