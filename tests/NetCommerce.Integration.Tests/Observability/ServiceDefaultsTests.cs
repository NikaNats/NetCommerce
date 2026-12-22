#nullable enable
using System.Diagnostics.Metrics;
using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NetCommerce.Kernel.Wolverine.DeadLetters;
using NetCommerce.Ordering.Infrastructure.Metrics;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using Shouldly;

namespace NetCommerce.Integration.Tests.Observability;

/// <summary>What every service gets from AddServiceDefaults: exported metrics and safe retries.</summary>
public sealed class ServiceDefaultsTests
{
    [Fact]
    public async Task MetersOfOurModules_AreExported()
    {
        var exporter = new NameCollector();
        var builder = Host.CreateApplicationBuilder();
        builder.AddServiceDefaults();
#pragma warning disable CA2000 // The meter provider owns the reader
        builder.Services.ConfigureOpenTelemetryMeterProvider(p => p.AddReader(new BaseExportingMetricReader(exporter)));
#pragma warning restore CA2000
        using var host = builder.Build();
        await host.StartAsync(TestContext.Current.CancellationToken);

        using var ordering = new Meter(OrderingMetrics.MeterName);
        using var deadLetters = new Meter(DeadLetterQueueMonitor.MeterName);
        ordering.CreateCounter<long>("test_ordering").Add(1);
        deadLetters.CreateCounter<long>("test_dead_letters").Add(1);
        host.Services.GetRequiredService<MeterProvider>().ForceFlush();

        exporter.Names.ShouldContain("test_ordering");
        exporter.Names.ShouldContain("test_dead_letters");
    }

    [Theory]
    [InlineData("POST", 1)]
    [InlineData("PUT", 1)]
    [InlineData("GET", 2)]
    public async Task OnlySafeRequests_AreRetried(string method, int expectedCalls)
    {
        var server = new FailingOnce();
        var builder = Host.CreateApplicationBuilder();
        builder.AddServiceDefaults();
        builder.Services.AddHttpClient("courier").ConfigurePrimaryHttpMessageHandler(() => server);
        using var host = builder.Build();
        using var client = host.Services.GetRequiredService<IHttpClientFactory>().CreateClient("courier");

        using var request = new HttpRequestMessage(new HttpMethod(method), "http://courier.test/shipments");
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        server.Calls.ShouldBe(expectedCalls);
    }

    private sealed class FailingOnce : HttpMessageHandler
    {
        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(
                ++Calls == 1 ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK));
    }

    private sealed class NameCollector : BaseExporter<Metric>
    {
        public HashSet<string> Names { get; } = [];

        public override ExportResult Export(in Batch<Metric> batch)
        {
            foreach (var metric in batch) Names.Add(metric.Name);
            return ExportResult.Success;
        }
    }
}
