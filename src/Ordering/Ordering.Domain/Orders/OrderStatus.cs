namespace NetCommerce.Ordering.Domain.Orders;

/// <summary>
///     Order status workflow with grace period support.
/// </summary>
public enum OrderStatus
{
    /// <summary>
    ///     Order placed. Stock is soft reserved. Payment NOT taken.
    ///     User can cancel freely during grace period.
    /// </summary>
    Submitted = 0,

    /// <summary>
    ///     Grace period is over. Ready for payment capture.
    /// </summary>
    AwaitingValidation = 1,

    /// <summary>
    ///     Stock confirmed for the order.
    /// </summary>
    StockConfirmed = 2,

    /// <summary>
    ///     Payment received.
    /// </summary>
    Paid = 3,

    /// <summary>
    ///     Order shipped.
    /// </summary>
    Shipped = 4,

    /// <summary>
    ///     Order delivered.
    /// </summary>
    Delivered = 5,

    /// <summary>
    ///     Order cancelled.
    /// </summary>
    Cancelled = 6,

    /// <summary>
    ///     Paid, but the customer's bank opened a dispute (chargeback). The
    ///     order must not ship while the money is contested. Leaves this state
    ///     when the dispute is won (back to Paid) or lost (Cancelled).
    /// </summary>
    OnHold = 7
}
