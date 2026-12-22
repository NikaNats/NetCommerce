namespace NetCommerce.Ordering.Infrastructure.Notifications;

/// <summary>Which lifecycle email to send for an order.</summary>
public enum OrderEmailKind
{
    PaymentConfirmed = 1,
    Shipped = 2,
    Delivered = 3,
    Cancelled = 4,
    Refunded = 5,
    PartiallyRefunded = 6
}

/// <summary>
///     Asks for one customer email about an order. Published through the outbox
///     by the handler that made the state change, so the email goes out only if
///     that change committed. The email handler reads the order row for the
///     address and amounts.
/// </summary>
/// <param name="OrderId">Order the email is about.</param>
/// <param name="Kind">Which email.</param>
/// <param name="Detail">Tracking number (Shipped), reason (Cancelled/Refunded) or amount (PartiallyRefunded).</param>
public sealed record OrderEmailRequested(Guid OrderId, OrderEmailKind Kind, string? Detail = null);
