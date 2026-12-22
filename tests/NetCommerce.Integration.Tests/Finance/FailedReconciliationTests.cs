#nullable enable
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NetCommerce.Domain.Shared;
using NetCommerce.Finance.Application.Commands;
using NetCommerce.Finance.Application.Services;
using NetCommerce.Finance.Domain.Gateways;
using NetCommerce.Finance.Domain.Reconciliation;
using NetCommerce.Finance.Infrastructure.Handlers;
using NetCommerce.Finance.Infrastructure.Persistence;
using NetCommerce.Integration.Tests.Fixtures;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Shouldly;
using Wolverine;

namespace NetCommerce.Integration.Tests.Finance;

/// <summary>A day that could not be reconciled is reported as failed, and runs again until it is.</summary>
[Collection(nameof(IntegrationTestCollection))]
public sealed class FailedReconciliationTests(IntegrationTestFixture fixture) : IntegrationTestBase(fixture)
{
    [Fact]
    public async Task ProviderOutage_IsLoggedAsAnError_AndTheDateRunsAgainOnce()
    {
        var date = new DateTime(2026, 3, 14, 0, 0, 0, DateTimeKind.Utc);
        var gateway = Substitute.For<IPaymentGateway>();
        gateway.GetExternalLedgerAsync(default, default).ReturnsForAnyArgs(
            _ => throw new HttpRequestException("provider is down"),
            _ => (IReadOnlyList<ExternalTransaction>)[]);

        var failed = await RunAsync(date, gateway);
        failed.ShouldContain(l => l.Level == LogLevel.Error && l.Text.Contains("FAILED", StringComparison.Ordinal));
        failed.ShouldNotContain(l => l.Text.Contains("finished", StringComparison.Ordinal));

        var repeated = await RunAsync(date, gateway);
        repeated.ShouldContain(l => l.Text.Contains("finished with status Matched", StringComparison.Ordinal));

        // The completed session wins over the failed one, so a third run changes nothing.
        await RunAsync(date, gateway);
        await using var db = Fixture.CreateFinanceDbContext();
        var statuses = await db.ReconciliationSessions.Where(s => s.CalculatedForDate == date)
            .Select(s => s.Status).ToListAsync(TestContext.Current.CancellationToken);
        statuses.ShouldBe([ReconciliationStatus.Failed, ReconciliationStatus.Matched], ignoreOrder: true);
    }

    private async Task<List<(LogLevel Level, string Text)>> RunAsync(DateTime date, IPaymentGateway gateway)
    {
        using var scope = Fixture.Host.Services.CreateScope();
        var services = scope.ServiceProvider;
        var engine = new ReconciliationEngine(
            services.GetRequiredService<IPaymentTransactionReadService>(),
            gateway,
            services.GetRequiredService<IReconciliationSessionRepository>(),
            services.GetRequiredKeyedService<NetCommerce.Kernel.Application.IUnitOfWork>("FinanceDbContext"),
            Substitute.For<IMessageBus>(),
            Options.Create(new AlertingOptions()),
            services.GetRequiredService<ILogger<ReconciliationEngine>>());

        var logger = new ListLogger();
        await ReconciliationSchedulerHandler.Handle(
            new CheckDailyReconciliation(date), engine, services.GetRequiredService<FinanceDbContext>(),
            logger, TestContext.Current.CancellationToken);
        return logger.Lines;
    }

    private sealed class ListLogger : ILogger
    {
        public List<(LogLevel Level, string Text)> Lines { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Lines.Add((logLevel, formatter(state, exception)));
    }
}
