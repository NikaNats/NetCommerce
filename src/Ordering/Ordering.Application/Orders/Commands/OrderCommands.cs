using NetCommerce.Kernel.Application;
using NetCommerce.Kernel.Compliance.Audit;

namespace NetCommerce.Ordering.Application.Orders.Commands;

/// <summary>
///     Marker for idempotent commands that carry a client-generated idempotency key.
/// </summary>
public interface IIdempotentCommand
{
    string IdempotencyKey { get; init; }
}

/// <summary>
///     Command to create a new order. <c>ExpectedTotal</c> is the total the customer saw
///     (see GetOrderQuoteQuery); the order is refused when the real total differs.
///     <c>Language</c> is the storefront language ("ka" or "en") the order emails are sent in.
/// </summary>
public record CreateOrderCommand(
    Guid CustomerId,
    string CustomerEmail,
    string CustomerName,
    List<OrderItemRequest> Items,
    AddressDto ShippingAddress,
    AddressDto BillingAddress,
    string PaymentMethod,
    string IdempotencyKey,
    string? CouponCode = null,
    decimal? ExpectedTotal = null,
    string? Language = null) : ICommand<Guid>, IIdempotentCommand;

/// <summary>
///     Command to add an item to an existing order.
/// </summary>
public record AddOrderItemCommand(
    Guid OrderId,
    Guid ProductId,
    string ProductName,
    int Quantity,
    decimal UnitPrice,
    string Currency) : ICommand;

/// <summary>
///     Command to cancel an order.
///     2025 Elite: Implements IAuditableCommand for immutable business event logging.
///     This ensures every cancellation is recorded with WHO, WHEN, WHY for legal compliance.
///     <c>ShowReasonToCustomer</c> is false when nobody wrote the reason for the customer to read.
/// </summary>
public record CancelOrderCommand(
    Guid OrderId,
    string Reason,
    bool ShowReasonToCustomer = true) : ICommand, IAuditableCommand
{
    public string GetResourceId() => OrderId.ToString();
    public string Module => "Ordering";
}

/// <summary>
///     Command to confirm an order (after payment).
/// </summary>
public record ConfirmOrderCommand(Guid OrderId, string PaymentTransactionId) : ICommand;

/// <summary>
///     Command to confirm grace-period expiry for an order. Published by
///     GracePeriodManagerService for each Submitted order past the grace window;
///     handled transactionally (status transition + integration event in one
///     Wolverine outbox transaction), which starts the fulfilment saga. Idempotent:
///     redelivery after a successful confirm is a no-op.
/// </summary>
public record ConfirmGracePeriodCommand(Guid OrderId) : ICommand;

/// <summary>
///     Command to ship an order.
/// </summary>
public record ShipOrderCommand(
    Guid OrderId,
    string TrackingNumber,
    string Carrier) : ICommand;

/// <summary>
///     The shop packed the parcel itself and types in the courier's tracking number.
///     Separate from <see cref="ShipOrderCommand"/>, which a courier integration sends.
/// </summary>
public record ShipOrderManuallyCommand(
    Guid OrderId,
    string TrackingNumber,
    string Carrier) : ICommand;

/// <summary>
///     Refund a shipped or delivered order in full (a return).
/// </summary>
public record RefundReturnedOrderCommand(
    Guid OrderId,
    string Reason,
    bool Restock) : ICommand;

/// <summary>
///     Return the money for some items of a paid order, for its delivery, or both. The result
///     arrives later: the payment provider may take time to confirm a refund.
/// </summary>
/// <param name="OrderId">The order.</param>
/// <param name="RefundId">Chosen by the caller, so that a request sent twice is one refund.</param>
/// <param name="Items">Units to refund; empty when only the delivery fee is returned.</param>
/// <param name="IncludeShipping">Return the delivery fee as well.</param>
/// <param name="Reason">Why, for the shop's records.</param>
/// <param name="Restock">The items came back and can be sold again.</param>
public record RefundOrderItemsCommand(
    Guid OrderId,
    Guid RefundId,
    IReadOnlyList<RefundItemRequest> Items,
    bool IncludeShipping,
    string Reason,
    bool Restock) : ICommand;

public sealed record RefundItemRequest(Guid ProductId, int Quantity);

/// <summary>
///     Command to mark order as delivered.
/// </summary>
public record DeliverOrderCommand(Guid OrderId) : ICommand;

/// <summary>
///     Order item intent (price is resolved server-side; <see cref="ExpectedPrice"/> is only for guard checks).
/// </summary>
public record OrderItemRequest(
    Guid ProductId,
    int Quantity,
    decimal? ExpectedPrice = null);

/// <summary>
///     DTO for address in commands.
/// </summary>
public record AddressDto(
    string Street,
    string City,
    string State,
    string PostalCode,
    string Country,
    string RecipientName,
    string PhoneNumber);

/// <summary>
///     Erases a customer's personal data (right to erasure) from all of their
///     orders and, through Shipping, from the matching shipments. Refused while
///     any order is still open, because fulfilment and refunds need the data.
///     Audited: WHO asked, for WHICH customer, and WHY.
/// </summary>
public record ErasePersonalDataCommand(
    Guid CustomerId,
    string RequestedBy,
    string Reason) : ICommand, IAuditableCommand
{
    public string GetResourceId() => CustomerId.ToString();
    public string Module => "Ordering";
}

/// <summary>Erases the personal data of closed orders whose retention period is over. Sent daily.</summary>
public record EraseExpiredPersonalDataCommand : ICommand;

/// <summary>Outcome of <see cref="ErasePersonalDataCommand"/>.</summary>
public sealed record PersonalDataErasureResult(Guid CustomerId, int OrdersErased);
