using NetCommerce.Kernel.Core.Domain;

namespace NetCommerce.Ordering.Domain.Orders;

/// <summary>
///     Money returned for some of the items of an order, or for its delivery. A refund of the
///     whole order is recorded on the order itself (<see cref="Order.RefundedAt"/>).
/// </summary>
public sealed class OrderRefund : Entity<Guid>
{
    public const int MaxReasonLength = 500;
    public const int MaxFailureReasonLength = 1000;

    private readonly List<OrderRefundLine> _lines = [];

    private OrderRefund()
    {
    }

    internal OrderRefund(
        Guid id,
        IEnumerable<OrderRefundLine> lines,
        decimal shippingAmount,
        string reason,
        bool restock)
    {
        Id = id;
        _lines.AddRange(lines);
        ShippingAmount = shippingAmount;
        Amount = _lines.Sum(line => line.Amount) + shippingAmount;
        Reason = reason;
        Restock = restock;
        Status = OrderRefundStatus.Requested;
        CreatedAt = DateTime.UtcNow;
    }

    /// <summary>Everything this refund returns, in the currency of the order.</summary>
    public decimal Amount { get; private set; }

    /// <summary>The part of <see cref="Amount"/> that returns the delivery fee.</summary>
    public decimal ShippingAmount { get; private set; }

    public string Reason { get; private set; } = string.Empty;

    /// <summary>The items came back and can be sold again.</summary>
    public bool Restock { get; private set; }

    public OrderRefundStatus Status { get; private set; }
    public string? FailureReason { get; private set; }
    public DateTime CreatedAt { get; private set; }
    public DateTime? SettledAt { get; private set; }

    public IReadOnlyList<OrderRefundLine> Lines => _lines.AsReadOnly();

    internal void Complete()
    {
        Status = OrderRefundStatus.Completed;
        SettledAt = DateTime.UtcNow;
    }

    internal void Fail(string reason)
    {
        Status = OrderRefundStatus.Failed;
        FailureReason = reason.Length <= MaxFailureReasonLength ? reason : reason[..MaxFailureReasonLength];
        SettledAt = DateTime.UtcNow;
    }
}

/// <summary>Units of one product in a refund, and the money returned for them.</summary>
public sealed class OrderRefundLine
{
    private OrderRefundLine()
    {
    }

    internal OrderRefundLine(Guid productId, int quantity, decimal amount)
    {
        ProductId = productId;
        Quantity = quantity;
        Amount = amount;
    }

    public Guid ProductId { get; private set; }
    public int Quantity { get; private set; }
    public decimal Amount { get; private set; }
}

public enum OrderRefundStatus
{
    /// <summary>The payment provider has been asked and has not given a final answer.</summary>
    Requested = 0,
    Completed = 1,

    /// <summary>The money did not go back; the same items can be refunded again.</summary>
    Failed = 2
}
