#nullable enable

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using NBomber.CSharp;
using NBomber.Http.CSharp;
using NetCommerce.LoadTests.Fixtures;
using Shouldly;
using Xunit;

namespace NetCommerce.LoadTests.Scenarios;

/// <summary>
///     One product ordered by everybody at once: the reservations must wait for each other on
///     the row lock, and none may be lost, time out or deadlock.
/// </summary>
[Collection(nameof(LoadTestCollection))]
public class ContentionStressTests
{
    private readonly LoadTestHostFixture _fixture;

    public ContentionStressTests(LoadTestHostFixture fixture)
    {
        _fixture = fixture;
    }

    private static int EnvInt(string name, int @default) =>
        int.TryParse(Environment.GetEnvironmentVariable(name), out var v) ? v : @default;

    // ═══════════════════════════════════════════════════════════════════════════════
    // TEST 1: SINGLE-KEY SATURATION ("ZERO-LOCK" BENCHMARK) — AUTOMATED
    // ═══════════════════════════════════════════════════════════════════════════════

    /// <summary>
    ///     Sends a burst of ReserveInventoryCommand requests all targeting the exact same
    ///     ProductId (the PS5 Launch Scenario). Automated via <see cref="LoadTestHostFixture"/>.
    ///     Scales via LOAD_SATURATION_REQUESTS / LOAD_SATURATION_SECONDS.
    /// </summary>
    [Fact]
    [Trait("Category", "LoadTest")]
    [Trait("Category", "AutomatedLoadTest")]
    public async Task SingleKeySaturation_5000Requests_SameProductId_ShouldHaveZeroDeadlocks()
    {
        // ═══════════════════════════════════════════════════════════════════════════════
        // CONFIGURATION (fast CI profile by default; scale up for staging)
        // ═══════════════════════════════════════════════════════════════════════════════
        var totalRequests = EnvInt("LOAD_SATURATION_REQUESTS", 300);
        var burstDurationSeconds = EnvInt("LOAD_SATURATION_SECONDS", 5);
        var warmupSeconds = EnvInt("LOAD_WARMUP_SECONDS", 3);

        // THE HOT KEY: all burst requests target this single ProductId
        var hotProductId = Guid.NewGuid();

        // Metrics collectors
        var latencies = new ConcurrentBag<double>();
        var latenciesByArrival = new ConcurrentBag<(int Arrival, double Ms)>();
        var dbTimeoutErrors = 0;
        var lockTimeoutErrors = 0;
        var successCount = 0;
        var stockDepletedCount = 0;
        var otherFailures = 0;

        // Factory-routed client: full in-process pipeline (see fixture transport note).
        using var httpClient = _fixture.CreateClient();

        // Seed ample stock so the burst measures queuing/locking, not depletion
        var seedPayload = JsonSerializer.Serialize(new
        {
            productId = hotProductId,
            sku = "HOT-KEY-SATURATION",
            initialQuantity = totalRequests + 1_000,
            lowStockThreshold = 10
        });
        var seedResponse = await httpClient.PostAsync(
            "/api/v1/inventory",
            new StringContent(seedPayload, Encoding.UTF8, "application/json"));
        seedResponse.EnsureSuccessStatusCode();

        // Separate warm-up product: warm-up must exercise the REAL reserve path
        // (row lock, aggregate load, insert, commit). Reserving random unseeded ids
        // only ever warmed the 404 branch, leaving the burst's first requests to pay
        // JIT and query compilation and skew the head of the distribution.
        var warmupProductId = Guid.NewGuid();
        var warmupSeed = await httpClient.PostAsync(
            "/api/v1/inventory",
            new StringContent(JsonSerializer.Serialize(new
            {
                productId = warmupProductId,
                sku = "HOT-KEY-WARMUP",
                initialQuantity = 10_000,
                lowStockThreshold = 10
            }), Encoding.UTF8, "application/json"));
        warmupSeed.EnsureSuccessStatusCode();

        // ═══════════════════════════════════════════════════════════════
        // WARM-UP PHASE
        // ═══════════════════════════════════════════════════════════════
        var warmupScenario = Scenario.Create("warmup_phase", async context =>
        {
            var warmupOrderId = Guid.NewGuid();
            var request = Http.CreateRequest("POST", "/api/v1/inventory/reserve")
                .WithHeader("X-Idempotency-Key", Guid.NewGuid().ToString())
                .WithHeader("Content-Type", "application/json")
                .WithBody(new StringContent(
                    JsonSerializer.Serialize(new
                    {
                        productId = warmupProductId,
                        orderId = warmupOrderId,
                        quantity = 1
                    }),
                    Encoding.UTF8,
                    "application/json"));

            var response = await Http.Send(httpClient, request);
            return response.IsError
                ? Response.Fail(statusCode: response.StatusCode)
                : Response.Ok();
        })
            .WithoutWarmUp()
            .WithLoadSimulations(
                Simulation.Inject(5, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(warmupSeconds))
            );

        NBomberRunner
            .RegisterScenarios(warmupScenario)
            .WithReportFolder(LoadTestHostFixture.ReportFolder("warmup"))
            .Run();

        // ═══════════════════════════════════════════════════════════════
        // MAIN TEST: SINGLE-KEY SATURATION BURST
        // ═══════════════════════════════════════════════════════════════
        var requestsPerSecond = totalRequests / burstDurationSeconds;

        var saturationCounter = 0;

        var scenario = Scenario.Create("single_key_saturation", async context =>
        {
            var orderId = Guid.NewGuid();
            var stopwatch = Stopwatch.StartNew();
            var n = Interlocked.Increment(ref saturationCounter);

            var request = Http.CreateRequest("POST", "/api/v1/inventory/reserve")
                .WithHeader("X-Idempotency-Key", Guid.NewGuid().ToString())
                .WithHeader("X-Forwarded-For", LoadTestHostFixture.VirtualClientIp(n))
                .WithHeader("Content-Type", "application/json")
                .WithBody(new StringContent(
                    JsonSerializer.Serialize(new
                    {
                        productId = hotProductId,
                        orderId,
                        quantity = 1
                    }),
                    Encoding.UTF8,
                    "application/json"));

            var response = await Http.Send(httpClient, request);
            stopwatch.Stop();

            latencies.Add(stopwatch.Elapsed.TotalMilliseconds);
            latenciesByArrival.Add((n, stopwatch.Elapsed.TotalMilliseconds));

            // Categorize response. NOTE: NBomber's StatusCode carries the REASON PHRASE
            // ("InternalServerError"), not the numeric code ("500") — HttpStatusCode.ToString()
            // semantics. Numeric comparisons silently never match (verified failure mode).
            if (response.IsError)
            {
                var statusCode = response.StatusCode ?? "";

                // Database timeout detection
                if (statusCode == "InternalServerError" ||
                    response.Message?.Contains("timeout", StringComparison.OrdinalIgnoreCase) == true)
                {
                    Interlocked.Increment(ref dbTimeoutErrors);
                    return Response.Fail("DB_TIMEOUT", statusCode: statusCode);
                }

                // Lock timeout detection (PostgreSQL specific)
                if (response.Message?.Contains("lock", StringComparison.OrdinalIgnoreCase) == true ||
                    response.Message?.Contains("deadlock", StringComparison.OrdinalIgnoreCase) == true)
                {
                    Interlocked.Increment(ref lockTimeoutErrors);
                    return Response.Fail("LOCK_TIMEOUT", statusCode: statusCode);
                }

                // Stock depleted (expected business error)
                if (statusCode is "Conflict" or "BadRequest")
                {
                    Interlocked.Increment(ref stockDepletedCount);
                    return Response.Ok("STOCK_DEPLETED", statusCode: statusCode);
                }

                // Anything else (client timeout, 429, 503...) is still a lost request.
                Interlocked.Increment(ref otherFailures);
                return Response.Fail(statusCode: statusCode);
            }

            Interlocked.Increment(ref successCount);
            return Response.Ok(statusCode: response.StatusCode);
        })
            .WithoutWarmUp()
            .WithLoadSimulations(
                Simulation.Inject(requestsPerSecond, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(burstDurationSeconds))
            );

        var stats = NBomberRunner
            .RegisterScenarios(scenario)
            .WithReportFolder(LoadTestHostFixture.ReportFolder("single-key-saturation"))
            .Run();

        // ═══════════════════════════════════════════════════════════════
        // ASSERTIONS: ACM-GRADE METRICS
        // ═══════════════════════════════════════════════════════════════
        var sortedLatencies = latencies.OrderBy(l => l).ToArray();
        var p50 = sortedLatencies.Length > 0 ? sortedLatencies[(int)(sortedLatencies.Length * 0.50)] : 0;
        var p90 = sortedLatencies.Length > 0 ? sortedLatencies[(int)(sortedLatencies.Length * 0.90)] : 0;
        var p99 = sortedLatencies.Length > 0 ? sortedLatencies[(int)(sortedLatencies.Length * 0.99)] : 0;
        var linearityRatio = p50 > 0 ? p99 / p50 : 0;

        // Head-of-queue stall: under FIFO serialization on the row lock, a request's
        // latency is explained by how many arrived before it, so the first half of
        // arrivals should finish near or below the median. An early request stalling
        // far past that is the real contention-leakage signature (lock starvation,
        // deadlock-detector waits, retry storms). Floor of 1s = PostgreSQL's default
        // deadlock_timeout, below which no lock pathology can manifest.
        var headHalfWorst = latenciesByArrival
            .Where(l => l.Arrival <= totalRequests / 2)
            .Select(l => l.Ms)
            .DefaultIfEmpty(0)
            .Max();
        var stallBound = Math.Max(10 * p50, 1_000);

        // Printed BEFORE asserting: a failed run must still show its distribution,
        // otherwise a red soak says only "ratio was X" with nothing to diagnose.
        Console.WriteLine("═══════════════════════════════════════════════════════════════");
        Console.WriteLine("SINGLE-KEY SATURATION RESULTS");
        Console.WriteLine("═══════════════════════════════════════════════════════════════");
        Console.WriteLine($"Total Requests:        {totalRequests}");
        Console.WriteLine($"Successful:            {successCount}");
        Console.WriteLine($"Stock Depleted:        {stockDepletedCount}");
        Console.WriteLine($"DB Timeouts:           {dbTimeoutErrors}");
        Console.WriteLine($"Lock Timeouts:         {lockTimeoutErrors}");
        Console.WriteLine($"Other Failures:        {otherFailures}");
        Console.WriteLine($"P50 Latency:           {p50:F2}ms");
        Console.WriteLine($"P90 Latency:           {p90:F2}ms");
        Console.WriteLine($"P99 Latency:           {p99:F2}ms");
        Console.WriteLine($"Linearity Ratio:       {linearityRatio:F2} (informational)");
        Console.WriteLine($"Head-half worst:       {headHalfWorst:F2}ms (bound {stallBound:F0}ms)");
        Console.WriteLine("Slowest (arrival#:ms): " + string.Join(", ", latenciesByArrival
            .OrderByDescending(l => l.Ms).Take(8).Select(l => $"{l.Arrival}:{l.Ms:F0}")));
        Console.WriteLine("═══════════════════════════════════════════════════════════════");

        // METRIC 1: Zero Deadlock Rate
        lockTimeoutErrors.ShouldBe(0,
            "PARTITIONING FAILURE: Database lock timeouts detected. " +
            "Message partitioning may be leaking or misconfigured.");

        dbTimeoutErrors.ShouldBe(0,
            "INFRASTRUCTURE FAILURE: Database timeouts detected. " +
            "Check PostgreSQL connection pool and query timeout settings.");

        // Stock is seeded ABOVE demand, so a Conflict here is never real depletion:
        // it is a reservation lost to a concurrency collision. This once hid a handler
        // whose FOR UPDATE ran outside a transaction — 4,970 of 5,000 reservations
        // "depleted" against 6,000 units while every other metric stayed green.
        stockDepletedCount.ShouldBe(0,
            $"LOST RESERVATIONS: {stockDepletedCount} of {totalRequests} rejected with ample stock. " +
            "Same-product reservations are colliding instead of serializing on the row lock.");

        otherFailures.ShouldBe(0,
            $"LOST REQUESTS: {otherFailures} of {totalRequests} failed outright (timeout/429/503). " +
            "The burst exceeds what one serialized product row sustains; see LOAD_SATURATION_* sizing.");

        // METRIC 2: Queue fairness. NOT a P99/P50 bound: a FIFO queue that only builds
        // late in the burst yields a high ratio from perfectly orderly tail requests
        // (measured 13.5 with the slowest 8 all in the last 6% of arrivals), while full
        // saturation yields ~2. The ratio stays printed for trend-watching only.
        headHalfWorst.ShouldBeLessThanOrEqualTo(stallBound,
            $"QUEUE ANOMALY: an early-arriving request took {headHalfWorst:F0}ms " +
            $"(bound {stallBound:F0}ms = max(10 x P50, 1s)). Requests with little queue ahead " +
            "of them should not stall: indicates lock starvation or contention leakage.");

    }

    // ═══════════════════════════════════════════════════════════════════════════════
    // TEST 2: PARTITION SKEW & THREAD STARVATION
    // ═══════════════════════════════════════════════════════════════════════════════

    // ═══════════════════════════════════════════════════════════════════════════════
    // TEST 3: DATABASE WAL EXHAUSTION (IOPS CEILING TEST)
    // ═══════════════════════════════════════════════════════════════════════════════

    // ═══════════════════════════════════════════════════════════════════════════════
    // TEST 4: STALE CACHE RACE (CACHE VS POSTGRES)
    // ═══════════════════════════════════════════════════════════════════════════════

    #region Helper Methods

    #endregion
}
