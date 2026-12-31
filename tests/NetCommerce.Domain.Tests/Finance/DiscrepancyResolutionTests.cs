using Microsoft.Extensions.Logging.Abstractions;
using NetCommerce.Domain.Shared.Events;
using NetCommerce.Finance.Application.Commands;
using NetCommerce.Finance.Domain.Reconciliation;
using NetCommerce.Finance.Infrastructure.Handlers;
using NetCommerce.Kernel.Core.Results;
using Wolverine;
using IPaymentGateway = NetCommerce.Finance.Domain.Gateways.IPaymentGateway;

namespace NetCommerce.Domain.Tests.Finance;

/// <summary>What an administrator may do about money that the shop and the provider disagree on.</summary>
public class DiscrepancyResolutionTests
{
    private const string Charge = "pi_ghost";
    private readonly ReconciliationSession _session = ReconciliationSession.Create(DateTime.UtcNow.Date.AddDays(-1));
    private readonly IReconciliationSessionRepository _sessions = Substitute.For<IReconciliationSessionRepository>();
    private readonly IPaymentGateway _provider = Substitute.For<IPaymentGateway>();
    private readonly IMessageBus _bus = Substitute.For<IMessageBus>();

    public DiscrepancyResolutionTests() =>
        _sessions.GetByIdAsync(_session.Id, Arg.Any<CancellationToken>()).Returns(_session);

    [Fact]
    public async Task GhostCharge_IsRefundedInFull_UnderOneKeyHoweverOftenItIsAsked()
    {
        Found(DiscrepancyType.MissingInternal, -85m);

        await ResolveAsync(DiscrepancyResolutionAction.RefundGhostCharge);
        await ResolveAsync(DiscrepancyResolutionAction.RefundGhostCharge);

        await _provider.Received(2).RefundTransactionAsync(
            Charge, 85m, Arg.Any<string>(), $"reconcile-refund_{Charge}", Arg.Any<CancellationToken>());
        _session.Notes.ShouldNotBeNull().ShouldContain("nino");
    }

    [Theory]
    [InlineData(DiscrepancyResolutionAction.RefundGhostCharge)]
    [InlineData(DiscrepancyResolutionAction.CreateShadowOrder)]
    public async Task PaymentThatHasAnOrder_IsNeitherRefundedNorGivenASecondOrder(DiscrepancyResolutionAction action)
    {
        foreach (var type in Enum.GetValues<DiscrepancyType>().Where(t => t != DiscrepancyType.MissingInternal))
        {
            _session.Discrepancies.Clear();
            Found(type, 85m);

            await Should.ThrowAsync<InvalidOperationException>(() => ResolveAsync(action));
        }

        NothingMoved();
    }

    [Fact]
    public async Task ShadowOrder_CarriesTheChargeAndItsAmount()
    {
        Found(DiscrepancyType.MissingInternal, -85m);
        ShadowOrderAnswers(Guid.NewGuid());

        await ResolveAsync(DiscrepancyResolutionAction.CreateShadowOrder);

        await _bus.Received(1).InvokeAsync<Result<Guid>>(
            Arg.Is<CreateShadowOrderCommand>(c =>
                c.ExternalTransactionId == Charge && c.Amount == 85m && c.ResolvedBy == "nino"),
            Arg.Any<CancellationToken>());
        _sessions.Received(1).Update(_session);
    }

    [Fact]
    public async Task FailedShadowOrder_IsNotNotedAsResolved()
    {
        Found(DiscrepancyType.MissingInternal, 85m);
        ShadowOrderAnswers(Result.Failure<Guid>(Error.Conflict("Busy")));

        await Should.ThrowAsync<InvalidOperationException>(
            () => ResolveAsync(DiscrepancyResolutionAction.CreateShadowOrder));

        NothingMoved();
    }

    [Fact]
    public async Task AcceptedDifference_IsNoted_AndMovesNoMoney()
    {
        Found(DiscrepancyType.MissingInternal, 85m);

        await ResolveAsync(DiscrepancyResolutionAction.AcceptDiscrepancy);

        _session.Notes.ShouldNotBeNull().ShouldContain(Charge);
        _provider.ReceivedCalls().ShouldBeEmpty();
        _bus.ReceivedCalls().ShouldBeEmpty();
    }

    [Fact]
    public async Task UnknownSessionOrCharge_IsRefused()
    {
        await Should.ThrowAsync<InvalidOperationException>(
            () => ResolveAsync(DiscrepancyResolutionAction.RefundGhostCharge));
        await Should.ThrowAsync<InvalidOperationException>(
            () => ResolveAsync(DiscrepancyResolutionAction.RefundGhostCharge, Guid.NewGuid()));

        NothingMoved();
    }

    private void Found(DiscrepancyType type, decimal difference) =>
        _session.AddDiscrepancy(new Discrepancy(Charge, type, difference, "test"));

    private void ShadowOrderAnswers(Result<Guid> answer) =>
        _bus.InvokeAsync<Result<Guid>>(Arg.Any<CreateShadowOrderCommand>(), Arg.Any<CancellationToken>()).Returns(answer);

    private void NothingMoved()
    {
        _provider.ReceivedCalls().ShouldBeEmpty();
        _sessions.DidNotReceive().Update(Arg.Any<ReconciliationSession>());
        _session.Notes.ShouldBeNullOrEmpty();
    }

    private Task ResolveAsync(DiscrepancyResolutionAction action, Guid? session = null) =>
        DiscrepancyResolutionHandler.Handle(
            new ResolveDiscrepancyCommand(session ?? _session.Id, Charge, action, "Checked by hand", "nino"),
            _sessions,
            _provider,
            _bus,
            NullLogger.Instance,
            TestContext.Current.CancellationToken);
}
