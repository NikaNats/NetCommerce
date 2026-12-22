using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;
using OpenTelemetry;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace Microsoft.Extensions.Hosting;

public static class Extensions
{
    private const string HealthPath = "/health/ready";
    private const string AlivePath = "/health/alive";
    private const string LiveTag = "live";
    private const string HealthStatusTag = "aspire.health.status";

    public static TBuilder AddServiceDefaults<TBuilder>(this TBuilder builder) where TBuilder : IHostApplicationBuilder
    {
        var serviceName = builder.Environment.ApplicationName;

        // 1. Register a singleton to hold ActivitySource and Meter.
        // Documentation recommends a custom type to avoid type collisions and frequent recreation.
        // CA2000 is a false positive here: ownership transfers to the DI container, which disposes singletons.
#pragma warning disable CA2000 // Dispose objects before losing scope: owned by DI container
        builder.Services.AddSingleton(new ServiceInstrumentation(serviceName));
#pragma warning restore CA2000

        // 2. Configure Unified OpenTelemetry SDK
        // Export only when a collector is configured (OTEL_EXPORTER_OTLP_ENDPOINT,
        // set by Aspire locally and by the deployment in production). Without
        // one, an unconditional OTLP exporter retries localhost:4317 forever,
        // filling logs with export errors and holding telemetry in memory.
        var exportOtlp = !string.IsNullOrWhiteSpace(builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]);

        // Head sampling ratio for traces that start here (0.0-1.0). Every trace
        // is kept by default, which is right for development and low traffic;
        // at production volume set OpenTelemetry__TraceSamplingRatio (e.g. 0.1)
        // to bound collector cost. Parent-based: a sampled upstream request is
        // always followed, so distributed traces never break in the middle.
        var samplingRatio = Math.Clamp(
            builder.Configuration.GetValue("OpenTelemetry:TraceSamplingRatio", 1.0), 0.0, 1.0);

        builder.Services.AddOpenTelemetry()
            .ConfigureResource(resource => resource
                .AddService(serviceName)
                .AddAttributes(new Dictionary<string, object>
                {
                    ["deployment.environment"] = builder.Environment.EnvironmentName,
                    ["host.name"] = Environment.MachineName
                }))
            .WithLogging(logging =>
            {
                if (exportOtlp) logging.AddOtlpExporter();
            })
            .WithMetrics(metrics =>
            {
                metrics.AddAspNetCoreInstrumentation()
                    .AddHttpClientInstrumentation()
                    .AddRuntimeInstrumentation()
                    .AddProcessInstrumentation() // Requires OpenTelemetry.Instrumentation.Process
                    .AddMeter(serviceName)
                    // Every module's meter (order fulfilment, dead letters, ...). A meter that is
                    // not listed here is never exported, and its alerts stay silent.
                    .AddMeter("NetCommerce.*")
                    .AddMeter("Wolverine*")
                    // Best Practice: Enable Exemplars for Metric-to-Trace correlation
                    .SetExemplarFilter(ExemplarFilterType.TraceBased)
                    .AddView("http.server.request.duration",
                        new ExplicitBucketHistogramConfiguration
                        {
                            Boundaries = [0, 0.005, 0.01, 0.025, 0.05, 0.075, 0.1, 0.25, 0.5, 0.75, 1, 2.5, 5, 10]
                        });
                if (exportOtlp) metrics.AddOtlpExporter();
            })
            .WithTracing(tracing =>
            {
                tracing.SetSampler(new ParentBasedSampler(samplingRatio >= 1.0
                        ? new AlwaysOnSampler()
                        : new TraceIdRatioBasedSampler(samplingRatio)))
                    .AddSource(serviceName)
                    .AddSource("Wolverine")
                    .AddAspNetCoreInstrumentation(options =>
                    {
                        options.Filter = (httpContext) =>
                            !httpContext.Request.Path.StartsWithSegments("/health") &&
                            !httpContext.Request.Path.StartsWithSegments("/swagger");

                        options.RecordException = true;
                        options.EnrichWithHttpRequest = (activity, request) =>
                        {
                            // Best Practice: Check IsAllDataRequested before performing expensive tag operations
                            if (activity.IsAllDataRequested)
                            {
                                var userAgent = request.Headers.UserAgent.ToString();
                                if (!string.IsNullOrEmpty(userAgent))
                                {
                                    activity.SetTag("http.user_agent", userAgent);
                                }
                            }
                        };
                    })
                    .AddHttpClientInstrumentation()
                    .AddEntityFrameworkCoreInstrumentation();
                if (exportOtlp) tracing.AddOtlpExporter();
            });

        // 3. Discovery and Resilience
        builder.AddDefaultHealthChecks();
        builder.Services.AddServiceDiscovery();
        builder.Services.ConfigureHttpClientDefaults(http =>
        {
            // Retry only GET and the other safe methods. A POST that timed out may have worked:
            // sending it again could print a second courier label, send a second email or
            // replay a single-use refresh token.
            http.AddStandardResilienceHandler(options => options.Retry.DisableForUnsafeHttpMethods());
            http.AddServiceDiscovery();
        });

        return builder;
    }

    public static TBuilder AddDefaultHealthChecks<TBuilder>(this TBuilder builder) where TBuilder : IHostApplicationBuilder
    {
        builder.Services.AddHealthChecks()
            .AddCheck("self", () => HealthCheckResult.Healthy(), [LiveTag]);
        return builder;
    }

    public static WebApplication MapDefaultEndpoints(this WebApplication app)
    {
        app.MapHealthChecks(HealthPath, new HealthCheckOptions
        {
            Predicate = _ => true,
            ResponseWriter = WriteHealthResponse
        });

        app.MapHealthChecks(AlivePath, new HealthCheckOptions
        {
            Predicate = r => r.Tags.Contains(LiveTag),
            ResponseWriter = WriteHealthResponse
        });
        // Compat alias: guide and scripts use /health/live, code uses /health/alive
        app.MapHealthChecks("/health/live", new HealthCheckOptions
        {
            Predicate = r => r.Tags.Contains(LiveTag),
            ResponseWriter = WriteHealthResponse
        });

        return app;
    }

    private static async Task WriteHealthResponse(HttpContext context, HealthReport result)
    {
        context.Response.ContentType = "application/json; charset=utf-8";

        // Access the current activity from the Tracing API
        if (Activity.Current is { } activity)
        {
            activity.SetTag(HealthStatusTag, result.Status.ToString());
            if (result.Status != HealthStatus.Healthy)
            {
                activity.SetStatus(ActivityStatusCode.Error, "Health check failed");
            }
        }

        // SECURITY: descriptions, exception messages and tags disclose internal
        // topology (connection targets, dependency names). Detail used to be
        // shown to any authenticated caller, which includes every shopper with
        // a storefront token. Outside Development callers get only per-check
        // status (all probes need); failing checks are logged in full by the
        // health check service, so operators read the cause from logs/traces.
        var includeDetails = context.RequestServices
            .GetRequiredService<IHostEnvironment>().IsDevelopment();

        var response = new HealthResponse(
            result.Status.ToString(),
            result.TotalDuration.TotalMilliseconds,
            result.Entries.Select(e => new HealthEntry(
                e.Key,
                e.Value.Status.ToString(),
                e.Value.Duration.TotalMilliseconds,
                includeDetails ? e.Value.Description : null,
                includeDetails ? e.Value.Exception?.Message : null,
                includeDetails ? e.Value.Tags : []
            )).ToArray()
        );

        await context.Response.WriteAsJsonAsync(response, HealthCheckJsonContext.Default.HealthResponse);
    }
}

/// <summary>
/// Custom type to hold references for ActivitySource and Meter.
/// Prevents frequent allocations and ensures consistent naming.
/// </summary>
public sealed class ServiceInstrumentation : IDisposable
{
    public ActivitySource ActivitySource { get; }
    public Meter Meter { get; }

    public ServiceInstrumentation(string name, string version = "1.0.0")
    {
        ActivitySource = new ActivitySource(name, version);
        Meter = new Meter(name, version);
    }

    public void Dispose()
    {
        ActivitySource.Dispose();
        Meter.Dispose();
    }
}

public record HealthResponse(string Status, double TotalDuration, HealthEntry[] Entries);
public record HealthEntry(string Name, string Status, double Duration, string? Description, string? Exception, IEnumerable<string> Tags);

[JsonSerializable(typeof(HealthResponse))]
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = false)]
public partial class HealthCheckJsonContext : JsonSerializerContext { }
