using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NetCommerce.Domain.Shared;
using NetCommerce.Domain.Shared.Events;
using NetCommerce.Payments.Application.EventHandlers;
using NetCommerce.Payments.Application.Gateways;
using NetCommerce.Payments.Domain.Transactions;
using NetCommerce.Payments.Infrastructure.Gateways;
using NSubstitute;
using Polly;
using Shouldly;
using Wolverine;

namespace NetCommerce.Domain.Tests.Payments;

public sealed class StripeContractTests : PaymentProviderContractTests
{
    private readonly FakeStripe _stripe = new();

    public StripeContractTests() => Gateway = new StripePaymentGateway(
        _stripe.CreateClient(), NullLogger<StripePaymentGateway>.Instance, ResiliencePipeline.Empty);

    protected override IPaymentGateway Gateway { get; }
    protected override decimal Taken => _stripe.Taken;
    protected override decimal Refunded => _stripe.Refunded;
    protected override void SetDown(bool down) => _stripe.IsDown = down;
    protected override void LoseNextAnswer() => _stripe.LosesNextAnswer = true;
    protected override void CardWillBeDeclined() => _stripe.DeclinesCards = true;

    /// <summary>Stripe charges the saved card at once; the buyer has nothing left to do.</summary>
    protected override void BuyerFinishes()
    {
    }
}

public sealed class RedirectBankContractTests : PaymentProviderContractTests
{
    private readonly FakeRedirectBank _bank = new();
    private bool _declined;

    protected override IPaymentGateway Gateway => _bank;
    protected override decimal Taken => _bank.Taken;
    protected override decimal Refunded => _bank.Refunded;
    protected override void SetDown(bool down) => _bank.IsDown = down;
    protected override void LoseNextAnswer() => _bank.LosesNextAnswer = true;
    protected override void CardWillBeDeclined() => _declined = true;
    protected override void BuyerFinishes() => _bank.BuyerPays(_declined);

    [Fact]
    public async Task StartedPayment_KeepsThePageTheBuyerHasToVisit()
    {
        await StartAsync();

        Ledger.ShouldNotBeNull().RedirectUrl.ShouldBe("https://bank.example/pay/bank-1");
    }

    [Fact]
    public async Task BuyerWhoNeverPaid_CannotPayAfterTheOrderWasGivenUp()
    {
        await StartAsync();

        (await ResolveAsync(giveUp: true)).ShouldBeOfType<PaymentFailed>();
        BuyerFinishes();

        Taken.ShouldBe(0m);
        Ledger.ShouldNotBeNull().Status.ShouldBe(PaymentStatus.Failed);
    }
}

/// <summary>
///     What the shop expects from every payment provider. Each provider runs the same tests, so a
///     new bank is ready for the shop when it passes them.
/// </summary>
public abstract class PaymentProviderContractTests
{
    private static readonly Money Price = Money.Create(100m, "GEL");

    private readonly Guid _orderId = Guid.NewGuid();
    private readonly IPaymentTransactionRepository _repository = Substitute.For<IPaymentTransactionRepository>();

    protected PaymentProviderContractTests()
    {
        _repository.AddAsync(Arg.Do<PaymentTransaction>(t => Ledger = t), Arg.Any<CancellationToken>());
        _repository.GetByOrderIdAsync(_orderId, Arg.Any<CancellationToken>()).Returns(_ => Ledger);
    }

    protected abstract IPaymentGateway Gateway { get; }

    /// <summary>Money the provider has really taken, whatever it told us.</summary>
    protected abstract decimal Taken { get; }

    protected abstract decimal Refunded { get; }
    protected abstract void SetDown(bool down);

    /// <summary>The provider does the work, but its answer never arrives.</summary>
    protected abstract void LoseNextAnswer();

    protected abstract void CardWillBeDeclined();
    protected abstract void BuyerFinishes();

    protected PaymentTransaction? Ledger { get; private set; }

    private IPaymentGateways Gateways => new PaymentGateways(
        [Gateway], Options.Create(new PaymentOptions { Provider = Gateway.Provider }));

    // ── The provider on its own ─────────────────────────────────────────────

    [Fact]
    public async Task StartingAPayment_NeverReportsFinalSuccess()
    {
        var started = (await PayAsync()).Value;

        started.TransactionId.ShouldNotBeNullOrEmpty();
        started.Status.ShouldBeOneOf(PaymentResultStatus.Pending, PaymentResultStatus.RequiresAction);

        BuyerFinishes();
        var status = (await Gateway.GetPaymentStatusAsync(started.TransactionId)).Value;
        status.Status.ShouldBe(PaymentResultStatus.Succeeded);
        status.Amount.ShouldBe(Price);
    }

    [Fact]
    public async Task SameKeySentTwice_TakesTheMoneyOnce()
    {
        var first = await PayAsync();
        var second = await PayAsync();
        BuyerFinishes();

        second.Value.TransactionId.ShouldBe(first.Value.TransactionId);
        Taken.ShouldBe(100m);
    }

    [Fact]
    public async Task LostAnswer_IsNotADecline_AndThePaymentCanBeFound()
    {
        LoseNextAnswer();

        (await PayAsync()).IsFailure.ShouldBeTrue();
        BuyerFinishes();

        var found = await FindAsync();
        found.Value.ShouldNotBeNull().Status.ShouldBe(PaymentResultStatus.Succeeded);
    }

    [Fact]
    public async Task ProviderThatIsDown_GivesNoAnswer_AndLaterKnowsNoPayment()
    {
        SetDown(true);
        (await PayAsync()).IsFailure.ShouldBeTrue();
        (await FindAsync()).IsFailure.ShouldBeTrue();

        SetDown(false);
        var found = await FindAsync();
        found.IsSuccess.ShouldBeTrue();
        found.Value.ShouldBeNull();
    }

    [Fact]
    public async Task BlockedMoney_IsTakenOnlyByCapture()
    {
        var id = (await PayAsync(authorizeOnly: true)).Value.TransactionId;
        BuyerFinishes();
        Taken.ShouldBe(0m);
        (await Gateway.GetPaymentStatusAsync(id)).Value.Status.ShouldBe(PaymentResultStatus.Authorized);

        (await Gateway.CapturePaymentAsync(id, Price, "capture")).Value.Status.ShouldBe(PaymentResultStatus.Succeeded);
        (await Gateway.CapturePaymentAsync(id, Price, "capture-again")).Value.Status.ShouldBe(PaymentResultStatus.Succeeded);

        Taken.ShouldBe(100m);
    }

    [Fact]
    public async Task BlockedMoney_IsFreedByVoid()
    {
        var id = (await PayAsync(authorizeOnly: true)).Value.TransactionId;
        BuyerFinishes();

        (await Gateway.VoidPaymentAsync(id)).Value.Status.ShouldBe(PaymentResultStatus.Failed);

        (await Gateway.CapturePaymentAsync(id, Price, "too-late")).Value.Status.ShouldBe(PaymentResultStatus.Failed);
        Taken.ShouldBe(0m);
    }

    [Fact]
    public async Task VoidAfterTheMoneyWasTaken_SaysSo()
    {
        var id = await TakePaymentAsync();

        (await Gateway.VoidPaymentAsync(id)).Value.Status.ShouldBe(PaymentResultStatus.Succeeded);
        Taken.ShouldBe(100m);
    }

    [Fact]
    public async Task Refunds_CanBePartial_AreMadeOncePerKey_AndNeverExceedThePayment()
    {
        var id = await TakePaymentAsync();

        (await RefundAsync(id, 30m, "first")).Value.Success.ShouldBeTrue();
        (await RefundAsync(id, 30m, "first")).Value.Success.ShouldBeTrue();
        (await RefundAsync(id, 50m, "second")).Value.Success.ShouldBeTrue();
        Refunded.ShouldBe(80m);

        var tooMuch = await RefundAsync(id, 21m, "third");
        tooMuch.IsSuccess.ShouldBeTrue();
        tooMuch.Value.Success.ShouldBeFalse();
        Refunded.ShouldBe(80m);
    }

    [Fact]
    public async Task LostRefundAnswer_CanBeLookedUpByItsKey()
    {
        var id = await TakePaymentAsync();
        LoseNextAnswer();

        (await RefundAsync(id, 30m, "lost")).IsFailure.ShouldBeTrue();

        (await Gateway.FindRefundAsync(id, "lost")).Value.ShouldNotBeNull().Success.ShouldBeTrue();
        (await Gateway.FindRefundAsync(id, "never-sent")).Value.ShouldBeNull();
    }

    // ── The payment module on top of it ─────────────────────────────────────

    [Fact]
    public async Task ConfirmedPayment_CompletesOnce_HoweverOftenTheProviderReportsIt()
    {
        (await StartAsync()).ShouldBeOfType<PaymentInitiated>();
        BuyerFinishes();

        (await ResolveAsync()).ShouldBeOfType<PaymentSucceeded>().Amount.ShouldBe(Price);
        (await ResolveAsync()).ShouldBeOfType<PaymentSucceeded>();

        Taken.ShouldBe(100m);
        Ledger.ShouldNotBeNull().Status.ShouldBe(PaymentStatus.Completed);
    }

    [Fact]
    public async Task DeclinedCard_FailsTheOrder()
    {
        CardWillBeDeclined();

        var outcome = await StartAsync();
        BuyerFinishes();
        if (outcome is not PaymentFailed)
            outcome = await ResolveAsync();

        outcome.ShouldBeOfType<PaymentFailed>();
        Ledger.ShouldNotBeNull().Status.ShouldBe(PaymentStatus.Failed);
        Taken.ShouldBe(0m);
    }

    [Fact]
    public async Task LostAnswer_KeepsTheOrderWaiting_ThenConfirmsTheSamePayment()
    {
        LoseNextAnswer();

        (await StartAsync()).ShouldBeNull();
        Ledger.ShouldNotBeNull().Status.ShouldBe(PaymentStatus.OutcomeUnknown);
        BuyerFinishes();

        (await ResolveAsync()).ShouldBeOfType<PaymentSucceeded>();
        Taken.ShouldBe(100m);
    }

    [Fact]
    public async Task RepeatedRequestAfterALostAnswer_DoesNotTakeTheMoneyTwice()
    {
        LoseNextAnswer();
        await StartAsync();

        (await StartAsync()).ShouldBeOfType<PaymentInitiated>();
        BuyerFinishes();

        (await ResolveAsync()).ShouldBeOfType<PaymentSucceeded>();
        Taken.ShouldBe(100m);
    }

    [Fact]
    public async Task OrderIsNotGivenUp_WhileTheProviderCannotBeAsked()
    {
        LoseNextAnswer();
        await StartAsync();
        BuyerFinishes();
        SetDown(true);

        (await ResolveAsync(giveUp: true)).ShouldBeNull();
        Ledger.ShouldNotBeNull().Status.ShouldBe(PaymentStatus.OutcomeUnknown);

        SetDown(false);
        (await ResolveAsync(giveUp: true)).ShouldBeOfType<PaymentSucceeded>();
    }

    [Fact]
    public async Task PaymentThatNeverReachedTheProvider_FailsOnlyWhenItIsOldEnough()
    {
        SetDown(true);
        await StartAsync();
        SetDown(false);

        (await ResolveAsync()).ShouldBeNull();

        Age(TimeSpan.FromMinutes(6));
        (await ResolveAsync()).ShouldBeOfType<PaymentFailed>().ErrorCode.ShouldBe(PaymentFailureCodes.NotTaken);
    }

    protected async Task<object?> StartAsync() => await SagaPaymentHandlers.Handle(
        new RequestPaymentCommand(_orderId, Guid.NewGuid(), Price, "ORD-1", "pm_card"),
        Gateways,
        _repository,
        new Envelope { Id = Guid.NewGuid() },
        NullLogger<RequestPaymentCommand>.Instance);

    protected async Task<object?> ResolveAsync(bool giveUp = false) => await ResolvePaymentOutcomeHandler.Handle(
        new ResolvePaymentOutcomeCommand(_orderId, Price, giveUp),
        Gateways,
        _repository,
        NullLogger<ResolvePaymentOutcomeCommand>.Instance,
        CancellationToken.None);

    private void Age(TimeSpan age) => typeof(PaymentTransaction)
        .GetProperty(nameof(PaymentTransaction.CreatedAt))!
        .SetValue(Ledger, DateTime.UtcNow - age);

    private Task<Kernel.Core.Results.Result<PaymentResult>> PayAsync(bool authorizeOnly = false) =>
        Gateway.ProcessPaymentAsync(new PaymentRequest(
            _orderId, Price, "pm_card", $"pay-{_orderId}", AuthorizeOnly: authorizeOnly));

    private Task<Kernel.Core.Results.Result<PaymentResult?>> FindAsync() =>
        Gateway.FindPaymentAsync(_orderId, DateTime.UtcNow.AddMinutes(-1));

    private async Task<string> TakePaymentAsync()
    {
        var id = (await PayAsync()).Value.TransactionId;
        BuyerFinishes();
        return id;
    }

    private Task<Kernel.Core.Results.Result<RefundResult>> RefundAsync(string paymentId, decimal amount, string key) =>
        Gateway.ProcessRefundAsync(new RefundRequest(paymentId, Money.Create(amount, "GEL"), "Damaged", key));
}
