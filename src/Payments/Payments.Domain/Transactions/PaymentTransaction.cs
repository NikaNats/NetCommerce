using System.Text.Json.Nodes;
using NetCommerce.Domain.Shared;
using NetCommerce.Kernel.Core.Domain;

namespace NetCommerce.Payments.Domain.Transactions;

/// <summary>
///     Payment transaction aggregate for internal ledger.
///     Never stores raw credit card data (PCI-DSS compliance).
/// </summary>
public sealed class PaymentTransaction : AggregateRoot<Guid>
{
    private readonly List<PaymentRefund> _refunds = [];

    private PaymentTransaction()
    {
    }

    public Guid OrderId { get; private set; }
    public Money Amount { get; private set; } = default!;
    public PaymentProvider Provider { get; private set; }
    public PaymentStatus Status { get; private set; }
    public string? ExternalTransactionId { get; private set; }
    public string? IdempotencyKey { get; private set; }
    public DateTime CreatedAt { get; private set; }
    public DateTime? CompletedAt { get; private set; }
    public string? FailureReason { get; private set; }
    public string? Metadata { get; private set; }

    /// <summary>The provider's own page the buyer has to visit, for providers that have one.</summary>
    public string? RedirectUrl { get; private set; }

    /// <summary>Money already returned to the buyer, by us or in the provider's dashboard.</summary>
    public decimal RefundedAmount { get; private set; }

    /// <summary>Partial refunds made from the shop. A full refund is recorded on the payment itself.</summary>
    public IReadOnlyList<PaymentRefund> Refunds => _refunds.AsReadOnly();

    /// <summary>
    ///     What can still be returned. A refund on its way counts as returned, so two refunds
    ///     together can never exceed the payment.
    /// </summary>
    public Money RefundableAmount => Money.Create(
        Status == PaymentStatus.Completed
            ? Math.Max(0m, Amount.Amount - Math.Max(RefundedAmount, ClaimedByRefunds))
            : 0m,
        Amount.Currency);

    /// <summary>The payment has started and nobody knows yet how it ended.</summary>
    public bool IsOpen => Status is PaymentStatus.Pending or PaymentStatus.Processing or PaymentStatus.OutcomeUnknown;

    private decimal ClaimedByRefunds => _refunds.Where(r => r.Status != PaymentRefundStatus.Failed).Sum(r => r.Amount);

    private decimal SettledRefunds => _refunds.Where(r => r.Status == PaymentRefundStatus.Succeeded).Sum(r => r.Amount);

    public static PaymentTransaction Create(
        Guid orderId,
        Money amount,
        PaymentProvider provider,
        string idempotencyKey)
    {
        return new PaymentTransaction
        {
            Id = Guid.NewGuid(),
            OrderId = orderId,
            Amount = amount,
            Provider = provider,
            Status = PaymentStatus.Pending,
            IdempotencyKey = idempotencyKey,
            CreatedAt = DateTime.UtcNow
        };
    }

    public void SetExternalTransactionId(string externalId)
    {
        // The external id is assigned once at initiation. Overwriting it would
        // re-point the ledger row at a different PSP charge.
        if (Status is PaymentStatus.Completed or PaymentStatus.Failed or PaymentStatus.Refunded)
            throw new InvalidOperationException(
                $"Cannot set external transaction id in status {Status}.");

        ExternalTransactionId = externalId;

        // Having the provider's id again means that the lost answer has been found.
        if (Status == PaymentStatus.OutcomeUnknown)
            Status = PaymentStatus.Pending;
    }

    /// <summary>The buyer has to continue on the provider's own page.</summary>
    public void AwaitBuyerAt(string redirectUrl) => RedirectUrl = redirectUrl;

    /// <summary>
    ///     The provider gave no usable answer, so the money may or may not have been taken. Only
    ///     the provider can settle this: the order must be neither fulfilled nor cancelled yet.
    /// </summary>
    public void MarkOutcomeUnknown(string reason)
    {
        if (!IsOpen)
            throw new InvalidOperationException($"The outcome of a payment in status {Status} is already known.");

        Status = PaymentStatus.OutcomeUnknown;
        FailureReason = FailureReasons.Fit(reason);
    }

    public void MarkAsCompleted(string externalTransactionId)
    {
        // Only an in-flight payment can complete. Completing a Refunded payment
        // (late webhook after compensation) would resurrect settled money.
        if (!IsOpen)
            throw new InvalidOperationException(
                $"Cannot complete payment in status {Status}.");

        Complete(externalTransactionId);
    }

    /// <summary>
    ///     Records money that the provider took although we had already given up on the payment
    ///     without ever learning its id. The ledger must show it, or nobody could refund it.
    /// </summary>
    public void RecordLateCapture(string externalTransactionId)
    {
        if (Status != PaymentStatus.Failed || ExternalTransactionId is not null)
            throw new InvalidOperationException(
                $"Only a failed payment without a provider id can be captured late. Status: {Status}.");

        Complete(externalTransactionId);
    }

    private void Complete(string externalTransactionId)
    {
        ExternalTransactionId = externalTransactionId;
        Status = PaymentStatus.Completed;
        FailureReason = null;
        CompletedAt = DateTime.UtcNow;

        RaiseDomainEvent(new PaymentCompletedDomainEvent(externalTransactionId, OrderId, Amount));
    }

    public void MarkAsFailed(string reason)
    {
        // Terminal states are final: a Failed webhook arriving after completion
        // or refund is stale news, not a state change.
        if (!IsOpen)
            throw new InvalidOperationException(
                $"Cannot fail payment in status {Status}.");

        Status = PaymentStatus.Failed;
        FailureReason = FailureReasons.Fit(reason);
        CompletedAt = DateTime.UtcNow;

        RaiseDomainEvent(new PaymentFailedDomainEvent(Id, OrderId, reason));
    }

    public void MarkAsRefunded(string externalRefundId)
    {
        // Refunds settle captured funds: only a Completed payment can be refunded.
        if (Status != PaymentStatus.Completed)
            throw new InvalidOperationException(
                $"Cannot refund payment in status {Status}.");

        Status = PaymentStatus.Refunded;
        RefundedAmount = Amount.Amount;
        // The column is jsonb: plain text here would fail the save after the money has gone back.
        Metadata = new JsonObject { ["refundId"] = externalRefundId }.ToJsonString();

        RaiseDomainEvent(new PaymentRefundedDomainEvent(Id, OrderId, Amount));
    }

    /// <summary>
    ///     Records the intention to return part of the money. It must be saved before the provider
    ///     is asked: if the answer is then lost, this row still says which refund to look for.
    /// </summary>
    /// <exception cref="InvalidOperationException">The payment cannot return this much.</exception>
    public PaymentRefund StartRefund(Guid refundId, Money amount, string reason)
    {
        ArgumentNullException.ThrowIfNull(amount);
        if (Status != PaymentStatus.Completed)
            throw new InvalidOperationException($"Cannot refund payment in status {Status}.");
        if (!string.Equals(amount.Currency, Amount.Currency, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"The payment is in {Amount.Currency}, not {amount.Currency}.");
        if (amount.Amount <= 0 || amount.Amount > RefundableAmount.Amount)
            throw new InvalidOperationException($"Cannot refund {amount}: {RefundableAmount} is left on the payment.");

        var refund = new PaymentRefund(refundId, Id, amount.Amount, reason);
        _refunds.Add(refund);
        return refund;
    }

    /// <summary>The money of a partial refund is on its way back for good.</summary>
    public void CompleteRefund(PaymentRefund refund)
    {
        ArgumentNullException.ThrowIfNull(refund);
        refund.Succeed();
        RecordRefundedTotal(SettledRefunds);
    }

    /// <summary>The provider did not make the refund, or the card network sent the money back to us.</summary>
    public void FailRefund(PaymentRefund refund, string reason)
    {
        ArgumentNullException.ThrowIfNull(refund);
        var hadSucceeded = refund.Status == PaymentRefundStatus.Succeeded;
        refund.Fail(reason);

        // A payment refunded in full already counted this part, even before it was settled.
        if (!hadSucceeded && Status != PaymentStatus.Refunded)
            return;

        RefundedAmount = Math.Max(0m, RefundedAmount - refund.Amount);
        if (Status == PaymentStatus.Refunded)
            Status = PaymentStatus.Completed;
    }

    /// <summary>
    ///     Takes over the refunded total. Never lowers it, because reports about the same refund
    ///     arrive more than once and out of order.
    /// </summary>
    public void RecordRefundedTotal(decimal total)
    {
        if (Status != PaymentStatus.Completed || total <= RefundedAmount)
            return;

        RefundedAmount = Math.Min(total, Amount.Amount);
        if (RefundedAmount == Amount.Amount)
            Status = PaymentStatus.Refunded;
    }
}

/// <summary>Provider messages have no length limit, but the columns that keep them do.</summary>
internal static class FailureReasons
{
    private const int MaxLength = 1000;

    public static string Fit(string reason) => reason.Length <= MaxLength ? reason : reason[..MaxLength];
}

public enum PaymentProvider
{
    Stripe = 0,
    BankOfGeorgia = 1,
    TBC = 2
}

public enum PaymentStatus
{
    Pending = 0,
    Processing = 1,
    Completed = 2,
    Failed = 3,
    Refunded = 4,

    /// <summary>
    ///     The provider's answer was lost. Not a failure: the order waits until the provider says
    ///     whether it took the money.
    /// </summary>
    OutcomeUnknown = 5
}
