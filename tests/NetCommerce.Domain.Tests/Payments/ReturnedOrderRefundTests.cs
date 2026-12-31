using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using NetCommerce.Domain.Shared;
using NetCommerce.Kernel.Application;
using NetCommerce.Kernel.Core.Results;
using NetCommerce.Payments.Application.Gateways;
using NetCommerce.Payments.Application.Transactions.Commands;
using NetCommerce.Payments.Domain.Transactions;
using NetCommerce.Payments.Infrastructure.Handlers;
using NetCommerce.Payments.Infrastructure.Persistence;

namespace NetCommerce.Domain.Tests.Payments;

/// <summary>The money side of a returned parcel: how much may still go back, and what is written down.</summary>
public sealed class ReturnedOrderRefundTests : IDisposable
{
    private const string Charge = "pi_1";
    private readonly SqliteConnection _connection = new("Filename=:memory:");
    private readonly TestPaymentsDbContext _db;
    private readonly IPaymentGateway _provider = Substitute.For<IPaymentGateway>();
    private readonly IPaymentGateways _gateways = Substitute.For<IPaymentGateways>();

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

    public ReturnedOrderRefundTests()
    {
        _connection.Open();
        _db = new TestPaymentsDbContext(
            new DbContextOptionsBuilder<PaymentsDbContext>().UseSqlite(_connection).Options,
            Substitute.For<ITenantContext>());
        _db.Database.EnsureCreated();
        _gateways.For(PaymentProvider.Stripe).Returns(_provider);
        ProviderAnswers(Result.Success(new RefundResult("re_1", true)));
    }

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
    }

    [Fact]
    public async Task WholePayment_IsReturnedOnce()
    {
        var payment = await PaidAsync();

        (await RefundAsync(100m)).IsSuccess.ShouldBeTrue();
        (await RefundAsync(100m)).IsSuccess.ShouldBeTrue();

        Asked().ShouldHaveSingleItem().ShouldBe(
            new RefundRequest(Charge, Money.Create(100m, "GEL"), "Return", IdempotencyKeys.ForOrderRefund(payment.OrderId)));
        payment.Status.ShouldBe(PaymentStatus.Refunded);
    }

    [Fact]
    public async Task AfterAPartialRefund_OnlyTheRestIsReturned()
    {
        var payment = await PaidAsync();
        payment.CompleteRefund(payment.StartRefund(Guid.NewGuid(), Money.Create(30m, "GEL"), "Damaged"));

        (await RefundAsync(100m)).IsSuccess.ShouldBeTrue();

        Asked().ShouldHaveSingleItem().Amount.ShouldBe(Money.Create(70m, "GEL"));
        payment.Status.ShouldBe(PaymentStatus.Refunded);
        payment.RefundedAmount.ShouldBe(100m);
    }

    [Fact]
    public async Task WhileAPartialRefundOfEverythingIsOpen_NothingIsPromised()
    {
        var payment = await PaidAsync();
        payment.StartRefund(Guid.NewGuid(), Money.Create(100m, "GEL"), "Damaged");

        (await RefundAsync(100m)).IsFailure.ShouldBeTrue();

        Asked().ShouldBeEmpty();
        payment.Status.ShouldBe(PaymentStatus.Completed);
    }

    [Theory]
    [InlineData(100.01, "GEL")]
    [InlineData(100, "USD")]
    [InlineData(0, "GEL")]
    public async Task WrongAmountOrCurrency_NeverReachesTheProvider(decimal amount, string currency)
    {
        var payment = await PaidAsync();

        (await RefundAsync(amount, currency)).IsFailure.ShouldBeTrue();

        Asked().ShouldBeEmpty();
        payment.Status.ShouldBe(PaymentStatus.Completed);
    }

    [Fact]
    public async Task PaymentThatWasNotTaken_IsNotReturned()
    {
        var payment = PaymentTransaction.Create(Guid.NewGuid(), Money.Create(100m, "GEL"), PaymentProvider.Stripe, "key");
        payment.SetExternalTransactionId(Charge);
        await SaveAsync(payment);

        (await RefundAsync(100m)).IsFailure.ShouldBeTrue();
        (await RefundAsync(100m, charge: "pi_unknown")).IsFailure.ShouldBeTrue();

        Asked().ShouldBeEmpty();
    }

    [Fact]
    public async Task RefusedOrUnansweredRefund_LeavesTheMoneyInTheLedger()
    {
        var payment = await PaidAsync();

        ProviderAnswers(Result.Success(new RefundResult(string.Empty, false, "Insufficient funds")));
        (await RefundAsync(100m)).Error.Description.ShouldBe("Insufficient funds");
        ProviderAnswers(Result.Failure<RefundResult>(Error.Failure("Refund.NoAnswer", "timeout")));
        (await RefundAsync(100m)).IsFailure.ShouldBeTrue();

        payment.Status.ShouldBe(PaymentStatus.Completed);
        payment.RefundedAmount.ShouldBe(0m);
    }

    private async Task<PaymentTransaction> PaidAsync()
    {
        var payment = PaymentTransaction.Create(Guid.NewGuid(), Money.Create(100m, "GEL"), PaymentProvider.Stripe, "key");
        payment.MarkAsCompleted(Charge);
        return await SaveAsync(payment);
    }

    private async Task<PaymentTransaction> SaveAsync(PaymentTransaction payment)
    {
        _db.Transactions.Add(payment);
        await _db.SaveChangesAsync(TestContext.Current.CancellationToken);
        return payment;
    }

    private void ProviderAnswers(Result<RefundResult> answer) =>
        _provider.ProcessRefundAsync(Arg.Any<RefundRequest>(), Arg.Any<CancellationToken>()).Returns(answer);

    private List<RefundRequest> Asked() =>
        [.. _provider.ReceivedCalls().Select(c => c.GetArguments()[0]).OfType<RefundRequest>()];

    private Task<Result> RefundAsync(decimal amount, string currency = "GEL", string charge = Charge) =>
        RefundPaymentTransactionHandler.HandleAsync(
            new RefundPaymentTransactionCommand(charge, new Money(amount, currency), "Return"),
            _db,
            _gateways,
            NullLogger<RefundPaymentTransactionCommand>.Instance,
            TestContext.Current.CancellationToken);
}
