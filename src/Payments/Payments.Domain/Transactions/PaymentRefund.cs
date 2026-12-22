using NetCommerce.Kernel.Core.Domain;

namespace NetCommerce.Payments.Domain.Transactions;

/// <summary>
///     Part of a payment being returned to the buyer. Changed only through
///     <see cref="PaymentTransaction"/>, which keeps the refunded total right.
/// </summary>
public sealed class PaymentRefund : Entity<Guid>
{
    private PaymentRefund()
    {
    }

    internal PaymentRefund(Guid id, Guid paymentId, decimal amount, string reason)
    {
        Id = id;
        PaymentId = paymentId;
        Amount = amount;
        Reason = reason;
        Status = PaymentRefundStatus.Requested;
        CreatedAt = DateTime.UtcNow;
    }

    public Guid PaymentId { get; private set; }

    /// <summary>In the currency of the payment.</summary>
    public decimal Amount { get; private set; }

    public string Reason { get; private set; } = string.Empty;
    public PaymentRefundStatus Status { get; private set; }

    /// <summary>The provider's id. Null until the provider has answered.</summary>
    public string? ExternalRefundId { get; private set; }

    public string? FailureReason { get; private set; }
    public DateTime CreatedAt { get; private set; }
    public DateTime? SettledAt { get; private set; }

    /// <summary>The provider accepted the refund but may still settle or reject it.</summary>
    public void Accept(string externalRefundId) => ExternalRefundId = externalRefundId;

    internal void Succeed()
    {
        if (Status == PaymentRefundStatus.Failed)
            throw new InvalidOperationException("A failed refund cannot succeed.");

        Status = PaymentRefundStatus.Succeeded;
        SettledAt ??= DateTime.UtcNow;
    }

    internal void Fail(string reason)
    {
        Status = PaymentRefundStatus.Failed;
        FailureReason = FailureReasons.Fit(reason);
        SettledAt = DateTime.UtcNow;
    }
}

public enum PaymentRefundStatus
{
    /// <summary>Asked for; the provider has not confirmed that the money is going back.</summary>
    Requested = 0,
    Succeeded = 1,
    Failed = 2
}
