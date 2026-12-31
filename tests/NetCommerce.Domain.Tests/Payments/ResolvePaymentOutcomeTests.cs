using Microsoft.Extensions.Logging.Abstractions;
using NetCommerce.Domain.Shared;
using NetCommerce.Domain.Shared.Events;
using NetCommerce.Kernel.Core.Results;
using NetCommerce.Payments.Application.EventHandlers;
using NetCommerce.Payments.Application.Gateways;
using NetCommerce.Payments.Domain.Transactions;

namespace NetCommerce.Domain.Tests.Payments;

/// <summary>
///     Settling a payment by asking the provider: the last chance to notice that money was taken
///     before the order is cancelled, or that it was not before the order is sent.
/// </summary>
public class ResolvePaymentOutcomeTests
{
    private static readonly Money Price = Money.Create(85m, "GEL");
    private readonly Guid _orderId = Guid.NewGuid();
    private readonly IPaymentGateway _provider = Substitute.For<IPaymentGateway>();
    private readonly IPaymentGateways _gateways = Substitute.For<IPaymentGateways>();
    private readonly IPaymentTransactionRepository _ledger = Substitute.For<IPaymentTransactionRepository>();

    public ResolvePaymentOutcomeTests()
    {
        _provider.Provider.Returns(PaymentProvider.Stripe);
        _gateways.Active.Returns(_provider);
        _gateways.For(PaymentProvider.Stripe).Returns(_provider);
    }

    [Fact]
    public async Task SettledPayment_ReportsItsResultAgain_WithoutAskingTheProvider()
    {
        InLedger(p => p.MarkAsCompleted("pi_1"));
        ShouldBePaid(await ResolveAsync(), "pi_1");

        InLedger(p => p.MarkAsFailed("Declined"));
        var failed = (await ResolveAsync()).ShouldBeOfType<PaymentFailed>();
        (failed.OrderId, failed.ErrorCode).ShouldBe((_orderId, PaymentFailureCodes.NotTaken));

        _provider.ReceivedCalls().ShouldAllBe(c => c.GetMethodInfo().Name == "get_Provider");
    }

    [Fact]
    public async Task ChargeThatOnlyTheProviderKnows_IsRecordedAndPaysTheOrder()
    {
        // The shop stopped between the charge and the save: no row in the ledger, money taken.
        PaymentTransaction? recorded = null;
        await _ledger.AddAsync(Arg.Do<PaymentTransaction>(p => recorded = p), Arg.Any<CancellationToken>());
        ProviderFinds(new PaymentResult("pi_lost", PaymentResultStatus.Succeeded, Amount: Price));

        ShouldBePaid(await ResolveAsync(giveUp: true), "pi_lost");

        recorded.ShouldNotBeNull();
        recorded.Status.ShouldBe(PaymentStatus.Completed);
        recorded.ExternalTransactionId.ShouldBe("pi_lost");
    }

    [Fact]
    public async Task OrderWithoutAnyPayment_FailsOnlyWhenItIsGivenUp()
    {
        ProviderFinds(null);

        (await ResolveAsync(giveUp: false)).ShouldBeNull();
        await _ledger.DidNotReceive().AddAsync(Arg.Any<PaymentTransaction>(), Arg.Any<CancellationToken>());

        (await ResolveAsync(giveUp: true)).ShouldBeOfType<PaymentFailed>().ErrorCode.ShouldBe(PaymentFailureCodes.NotTaken);
    }

    [Theory]
    [InlineData(84.99, "GEL")]
    [InlineData(850, "GEL")]
    [InlineData(85, "USD")]
    public async Task DifferentAmountTaken_NeitherPaysNorCancelsTheOrder(decimal amount, string currency)
    {
        var payment = InLedger(p => p.SetExternalTransactionId("pi_1"));
        ProviderSays(new PaymentResult("pi_1", PaymentResultStatus.Succeeded, Amount: Money.Create(amount, currency)));

        (await ResolveAsync(giveUp: true)).ShouldBeNull();

        payment.IsOpen.ShouldBeTrue();
    }

    [Fact]
    public async Task BlockedMoney_IsTakenOnce_AndOnlyThenPaysTheOrder()
    {
        var payment = InLedger(p => p.SetExternalTransactionId("pi_1"));
        ProviderSays(new PaymentResult("pi_1", PaymentResultStatus.Authorized, Amount: Price));
        _provider.CapturePaymentAsync("pi_1", Price, IdempotencyKeys.ForCapture(payment.Id), Arg.Any<CancellationToken>())
            .Returns(
                Result.Failure<PaymentResult>(Error.Failure("Payment.NoAnswer", "timeout")),
                Result.Success(new PaymentResult("pi_1", PaymentResultStatus.Succeeded, Amount: Price)));

        (await ResolveAsync()).ShouldBeNull();
        payment.Status.ShouldBe(PaymentStatus.OutcomeUnknown);

        (await ResolveAsync()).ShouldBeOfType<PaymentSucceeded>();
        payment.Status.ShouldBe(PaymentStatus.Completed);
    }

    [Fact]
    public async Task UnfinishedPayment_IsClosedAtTheProviderBeforeTheOrderIsCancelled()
    {
        InLedger(p => p.SetExternalTransactionId("pi_1"));
        ProviderSays(new PaymentResult("pi_1", PaymentResultStatus.RequiresAction));
        _provider.VoidPaymentAsync("pi_1", Arg.Any<CancellationToken>())
            .Returns(Result.Success(new PaymentResult("pi_1", PaymentResultStatus.Failed, "Cancelled")));

        (await ResolveAsync(giveUp: false)).ShouldBeNull();
        await _provider.DidNotReceive().VoidPaymentAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());

        (await ResolveAsync(giveUp: true)).ShouldBeOfType<PaymentFailed>();
    }

    [Fact]
    public async Task BuyerWhoPaysWhileTheOrderIsGivenUp_StillGetsTheOrder()
    {
        InLedger(p => p.SetExternalTransactionId("pi_1"));
        ProviderSays(new PaymentResult("pi_1", PaymentResultStatus.RequiresAction));
        _provider.VoidPaymentAsync("pi_1", Arg.Any<CancellationToken>())
            .Returns(Result.Success(new PaymentResult("pi_1", PaymentResultStatus.Succeeded, Amount: Price)));

        ShouldBePaid(await ResolveAsync(giveUp: true), "pi_1");
    }

    private void ShouldBePaid(object? answer, string charge)
    {
        var paid = answer.ShouldBeOfType<PaymentSucceeded>();
        (paid.OrderId, paid.ExternalTransactionId, paid.Amount).ShouldBe((_orderId, charge, Price));
    }

    private PaymentTransaction InLedger(Action<PaymentTransaction> history)
    {
        var payment = PaymentTransaction.Create(_orderId, Price, PaymentProvider.Stripe, "key");
        history(payment);
        _ledger.GetByOrderIdAsync(_orderId, Arg.Any<CancellationToken>()).Returns(payment);
        return payment;
    }

    private void ProviderSays(PaymentResult answer) =>
        _provider.GetPaymentStatusAsync(answer.TransactionId, Arg.Any<CancellationToken>()).Returns(Result.Success(answer));

    private void ProviderFinds(PaymentResult? answer) =>
        _provider.FindPaymentAsync(_orderId, Arg.Any<DateTime>(), Arg.Any<CancellationToken>()).Returns(Result.Success(answer));

    private Task<object?> ResolveAsync(bool giveUp = false) => ResolvePaymentOutcomeHandler.Handle(
        new ResolvePaymentOutcomeCommand(_orderId, Price, giveUp),
        _gateways,
        _ledger,
        NullLogger<ResolvePaymentOutcomeCommand>.Instance,
        TestContext.Current.CancellationToken);
}
