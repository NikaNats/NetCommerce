namespace NetCommerce.Ordering.Domain.Orders;

/// <summary>
///     Named cancellation rules for <see cref="Order"/>.
///     Extracted from repeated status branches so the ubiquitous language
///     ("grace-period cancel is free, post-payment cancel needs refund")
///     lives in one place instead of handlers.
/// </summary>
public static class OrderCancellationPolicy
{
    /// <summary>Whether <see cref="Order.Cancel(string, bool)"/> may run from this status.</summary>
    /// <remarks>
    ///     Shipped is deliberately excluded: by then the fulfilment saga is
    ///     purged, so cancelling only flipped the row to Cancelled while the
    ///     parcel stayed in transit, the payment was kept, and no refund or
    ///     label recall ever fired. A shipped parcel goes through the returns
    ///     process, not a cancel. Paid stays cancellable because both refund
    ///     paths are wired: the live saga compensates, and the cancel handler
    ///     triggers the ledger refund when the saga is already gone.
    /// </remarks>
    /// <para>
    ///     OnHold (open payment dispute) is excluded too: refunding a disputed
    ///     charge pays the customer twice, once by us and once by the bank.
    ///     The dispute outcome closes the order instead.
    /// </para>
    public static bool CanCancel(OrderStatus status) =>
        status is not OrderStatus.Shipped and not OrderStatus.Delivered and not OrderStatus.Cancelled
            and not OrderStatus.OnHold;

    /// <summary>
    ///     Whether cancelling from <paramref name="previousStatus"/> requires
    ///     refund/compensation (payment was or may have been taken).
    /// </summary>
    public static bool RequiresRefund(OrderStatus previousStatus) =>
        previousStatus is not OrderStatus.Submitted;

    /// <summary>Whether the cancel happened inside the free grace-period window.</summary>
    public static bool IsGracePeriodCancel(OrderStatus previousStatus) =>
        previousStatus == OrderStatus.Submitted;
}
