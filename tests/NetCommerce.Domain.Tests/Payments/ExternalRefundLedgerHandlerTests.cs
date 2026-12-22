using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NetCommerce.Domain.Shared;
using NetCommerce.Domain.Shared.Events;
using NetCommerce.Kernel.Application;
using NetCommerce.Payments.Domain.Transactions;
using NetCommerce.Payments.Infrastructure.Handlers;
using NetCommerce.Payments.Infrastructure.Persistence;

namespace NetCommerce.Domain.Tests.Payments;

/// <summary>
///     Refunds issued outside the order flow (Stripe dashboard, support) must
///     reach the internal ledger, or refunded money keeps being reported as
///     captured. Only a full refund flips the status; partial refunds and
///     repeats must leave the ledger untouched.
/// </summary>
public class ExternalRefundLedgerHandlerTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly TestPaymentsDbContext _db;
    private readonly ILogger<PartialRefundProcessed> _logger = Substitute.For<ILogger<PartialRefundProcessed>>();

    /// <summary>Demotes the PostgreSQL xmin row version, which SQLite cannot generate.</summary>
    private sealed class TestPaymentsDbContext(DbContextOptions<PaymentsDbContext> options, ITenantContext tenantContext)
        : PaymentsDbContext(options, tenantContext)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);
            modelBuilder.Entity<PaymentTransaction>()
                .Property(t => t.Version)
                .IsConcurrencyToken(false)
                .ValueGeneratedNever()
                .HasDefaultValue(0u);
        }
    }

    public ExternalRefundLedgerHandlerTests()
    {
        _connection = new SqliteConnection("Filename=:memory:");
        _connection.Open();

        var tenantContext = Substitute.For<ITenantContext>();
        tenantContext.HasTenant.Returns(false);

        var options = new DbContextOptionsBuilder<PaymentsDbContext>().UseSqlite(_connection).Options;
        _db = new TestPaymentsDbContext(options, tenantContext);
        _db.Database.EnsureCreated();
    }

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
    }

    private async Task<PaymentTransaction> SeedAsync(Guid orderId, PaymentStatus status, decimal amount = 100m)
    {
        var payment = PaymentTransaction.Create(
            orderId, Money.Create(amount, "GEL"), PaymentProvider.Stripe, "idem_" + Guid.NewGuid());

        switch (status)
        {
            case PaymentStatus.Completed:
                payment.MarkAsCompleted("pi_" + Guid.NewGuid().ToString("N")[..10]);
                break;
            case PaymentStatus.Refunded:
                payment.MarkAsCompleted("pi_" + Guid.NewGuid().ToString("N")[..10]);
                payment.MarkAsRefunded("re_saga");
                break;
            case PaymentStatus.Failed:
                payment.MarkAsFailed("Card declined");
                break;
        }

        _db.Transactions.Add(payment);
        await _db.SaveChangesAsync();
        return payment;
    }

    private static PartialRefundProcessed Refund(Guid orderId, decimal refunded, decimal totalSoFar, decimal original) =>
        new(orderId, "re_ext_1", refunded, totalSoFar, original);

    [Fact]
    public async Task FullExternalRefund_ShouldMarkCompletedPaymentRefunded()
    {
        var orderId = Guid.NewGuid();
        var payment = await SeedAsync(orderId, PaymentStatus.Completed);

        await ExternalRefundLedgerHandler.Handle(Refund(orderId, 100m, 100m, 100m), _db, _logger, CancellationToken.None);

        payment.Status.ShouldBe(PaymentStatus.Refunded);
        payment.Metadata.ShouldBe("{\"refundId\":\"re_ext_1\"}");
    }

    [Fact]
    public async Task FullRefund_ReachedThroughSeveralPartials_ShouldMarkRefunded()
    {
        var orderId = Guid.NewGuid();
        var payment = await SeedAsync(orderId, PaymentStatus.Completed);

        await ExternalRefundLedgerHandler.Handle(Refund(orderId, 40m, 100m, 100m), _db, _logger, CancellationToken.None);

        payment.Status.ShouldBe(PaymentStatus.Refunded);
    }

    [Fact]
    public async Task FullRefund_WithinRoundingTolerance_ShouldMarkRefunded()
    {
        var orderId = Guid.NewGuid();
        var payment = await SeedAsync(orderId, PaymentStatus.Completed, 99.99m);

        await ExternalRefundLedgerHandler.Handle(Refund(orderId, 99.991m, 99.991m, 99.99m), _db, _logger, CancellationToken.None);

        payment.Status.ShouldBe(PaymentStatus.Refunded);
    }

    [Fact]
    public async Task PartialRefund_ShouldLeaveLedgerUnchanged()
    {
        var orderId = Guid.NewGuid();
        var payment = await SeedAsync(orderId, PaymentStatus.Completed);

        await ExternalRefundLedgerHandler.Handle(Refund(orderId, 30m, 30m, 100m), _db, _logger, CancellationToken.None);

        payment.Status.ShouldBe(PaymentStatus.Completed);
    }

    [Fact]
    public async Task RefundShortByOneCent_ShouldNotCountAsFull()
    {
        var orderId = Guid.NewGuid();
        var payment = await SeedAsync(orderId, PaymentStatus.Completed);

        await ExternalRefundLedgerHandler.Handle(Refund(orderId, 99.99m, 99.99m, 100m), _db, _logger, CancellationToken.None);

        payment.Status.ShouldBe(PaymentStatus.Completed);
    }

    [Fact]
    public async Task ZeroOriginalAmount_ShouldNeverCountAsFullRefund()
    {
        var orderId = Guid.NewGuid();
        var payment = await SeedAsync(orderId, PaymentStatus.Completed);

        await ExternalRefundLedgerHandler.Handle(Refund(orderId, 0m, 0m, 0m), _db, _logger, CancellationToken.None);

        payment.Status.ShouldBe(PaymentStatus.Completed);
    }

    [Fact]
    public async Task AlreadyRefundedBySaga_ShouldBeNoOp()
    {
        // The webhook that follows our own saga refund must not throw or
        // re-refund (MarkAsRefunded on a Refunded payment would throw).
        var orderId = Guid.NewGuid();
        var payment = await SeedAsync(orderId, PaymentStatus.Refunded);

        await Should.NotThrowAsync(() =>
            ExternalRefundLedgerHandler.Handle(Refund(orderId, 100m, 100m, 100m), _db, _logger, CancellationToken.None));

        payment.Status.ShouldBe(PaymentStatus.Refunded);
        payment.Metadata.ShouldBe("{\"refundId\":\"re_saga\"}");
    }

    [Fact]
    public async Task NoCompletedPayment_ShouldNotThrow()
    {
        var orderId = Guid.NewGuid();
        var failed = await SeedAsync(orderId, PaymentStatus.Failed);

        await Should.NotThrowAsync(() =>
            ExternalRefundLedgerHandler.Handle(Refund(orderId, 100m, 100m, 100m), _db, _logger, CancellationToken.None));

        failed.Status.ShouldBe(PaymentStatus.Failed);
    }

    [Fact]
    public async Task UnknownOrder_ShouldNotThrow()
    {
        await Should.NotThrowAsync(() =>
            ExternalRefundLedgerHandler.Handle(Refund(Guid.NewGuid(), 100m, 100m, 100m), _db, _logger, CancellationToken.None));
    }

    [Fact]
    public async Task FullRefund_ShouldOnlyTouchThatOrdersPayment()
    {
        var orderId = Guid.NewGuid();
        var target = await SeedAsync(orderId, PaymentStatus.Completed);
        var other = await SeedAsync(Guid.NewGuid(), PaymentStatus.Completed);

        await ExternalRefundLedgerHandler.Handle(Refund(orderId, 100m, 100m, 100m), _db, _logger, CancellationToken.None);

        target.Status.ShouldBe(PaymentStatus.Refunded);
        other.Status.ShouldBe(PaymentStatus.Completed);
    }

    [Fact]
    public async Task FullRefund_ShouldNotLeaveDomainEventsForRedispatch()
    {
        var orderId = Guid.NewGuid();
        var payment = await SeedAsync(orderId, PaymentStatus.Completed);
        ((NetCommerce.Kernel.Core.Domain.IHasDomainEvents)payment).ClearDomainEvents();

        await ExternalRefundLedgerHandler.Handle(Refund(orderId, 100m, 100m, 100m), _db, _logger, CancellationToken.None);

        ((NetCommerce.Kernel.Core.Domain.IHasDomainEvents)payment).DomainEvents.ShouldBeEmpty();
    }
}
