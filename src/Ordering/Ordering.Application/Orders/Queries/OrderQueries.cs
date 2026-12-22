#nullable enable
using NetCommerce.Kernel.Application;
using NetCommerce.Ordering.Application.Orders.Commands;
using NetCommerce.Ordering.Domain.Orders;

namespace NetCommerce.Ordering.Application.Orders.Queries;

/// <summary>
///     Read-side Service Layer for orders (PEAA Service Layer + Remote Facade).
/// </summary>
/// <remarks>
/// <para>
///     Presentation must not reach into persistence. These queries define the
///     application-oriented read API; the Infrastructure handlers own repository
///     access, ownership enforcement, and DTO translation. Endpoints stay thin:
///     extract the caller identity from transport, dispatch via the bus, map to
///     the wire contract.
/// </para>
/// </remarks>

/// <summary>
///     Authoritative persisted state of one order for storefront reconciliation.
///     Deliberately minimal: no addresses and no payment identifiers.
/// </summary>
public sealed record OrderDetailsDto(
    Guid Id,
    string OrderNumber,
    OrderStatus Status,
    DateTime CreatedAt,
    DateTime? PaidAt,
    DateTime? ShippedAt,
    DateTime? DeliveredAt,
    DateTime? CancelledAt,
    string? CancellationReason,
    // The amount actually charged (server-priced total incl. tax/discount),
    // decomposed like StuckSagaInfoDto. The storefront previously showed no
    // amount anywhere, so customers could never see what they were charged.
    decimal TotalAmount = 0m,
    string? Currency = null,
    // Shipping fee included in TotalAmount.
    decimal ShippingAmount = 0m,
    IReadOnlyList<OrderLineDto>? Items = null,
    string? Carrier = null,
    string? TrackingNumber = null,
    DateTime? RefundedAt = null,
    // Money already returned for some of the items or the delivery.
    decimal PartlyRefundedAmount = 0m,
    // The VAT inside TotalAmount. Zero for orders placed while the shop was not a VAT payer.
    decimal TaxAmount = 0m);

/// <summary>What the shop needs to pack and support an order. Admin only.</summary>
public sealed record AdminOrderDetailsDto(
    OrderDetailsDto Order,
    string? CustomerName,
    string? CustomerEmail,
    AddressDto ShippingAddress,
    string? Notes,
    string? PaymentTransactionId,
    IReadOnlyList<OrderRefundDto> Refunds,
    // Zero once the delivery fee was refunded.
    decimal RefundableShipping);

/// <summary>One partial refund, as the shop's staff sees it.</summary>
public sealed record OrderRefundDto(
    Guid Id,
    decimal Amount,
    OrderRefundStatus Status,
    string Reason,
    string? FailureReason,
    DateTime CreatedAt);

/// <summary>One ordered product, with the title and unit price captured at checkout.</summary>
public sealed record OrderLineDto(
    Guid ProductId,
    string Title,
    int Quantity,
    decimal UnitPrice,
    // Units refunded or on their way to be.
    int RefundedQuantity = 0);

/// <summary>One row of an order list.</summary>
public sealed record OrderSummaryDto(
    Guid Id,
    string OrderNumber,
    OrderStatus Status,
    DateTime CreatedAt,
    decimal TotalAmount,
    string Currency,
    int ItemCount,
    string? CustomerName,
    DateTime? RefundedAt);

/// <summary>
///     Get one order, enforcing that the requestor owns it.
///     Failures: NotFound when absent, Forbidden on owner mismatch (fail closed).
/// </summary>
public record GetOrderByIdQuery(
    Guid OrderId,
    Guid RequestorCustomerId) : IQuery<OrderDetailsDto>;

/// <summary>
///     A customer's own orders, newest first.
/// </summary>
public record GetCustomerOrdersQuery(
    Guid CustomerId,
    int PageNumber = 1,
    int PageSize = 20) : IQuery<PagedResult<OrderSummaryDto>>;

/// <summary>
///     All orders for the shop's own staff, newest first. <c>Search</c> matches the order
///     number, customer name or email.
/// </summary>
public record GetShopOrdersQuery(
    OrderStatus? Status = null,
    string? Search = null,
    int PageNumber = 1,
    int PageSize = 20) : IQuery<PagedResult<OrderSummaryDto>>;

/// <summary>One order for the shop's own staff.</summary>
public record GetShopOrderQuery(Guid OrderId) : IQuery<AdminOrderDetailsDto>;

/// <summary>
///     What an order would cost, without placing it. The law requires showing the full
///     price, including delivery, before the customer orders.
/// </summary>
public record GetOrderQuoteQuery(
    Guid CustomerId,
    List<OrderItemRequest> Items,
    string Country,
    string? CouponCode = null) : IQuery<OrderQuoteDto>;

/// <summary><c>TotalAmount</c> is the amount to charge; the other amounts explain it.</summary>
public sealed record OrderQuoteDto(
    decimal ShippingAmount,
    decimal TaxAmount,
    decimal DiscountAmount,
    decimal TotalAmount,
    string Currency);

/// <summary>
///     What the shop sold in the last twelve months. Georgian law requires VAT registration once
///     that exceeds 100,000 GEL (Tax Code, article 165).
/// </summary>
public record GetShopTurnoverQuery : IQuery<ShopTurnoverDto>;

/// <param name="Amount">Paid orders less refunds, delivery included.</param>
/// <param name="Currency">Always GEL: other currencies are not counted.</param>
/// <param name="From">Start of the twelve months.</param>
/// <param name="VatRegistered">The shop already charges VAT, so the limit no longer matters.</param>
/// <param name="WarningAmount">From here on the shop should prepare to register.</param>
/// <param name="RegistrationAmount">Above this the shop must apply within two working days.</param>
public sealed record ShopTurnoverDto(
    decimal Amount,
    string Currency,
    DateTime From,
    bool VatRegistered,
    decimal WarningAmount,
    decimal RegistrationAmount);

/// <summary>
///     Resolve the owning customer of an order (for pre-dispatch authorization).
/// </summary>
public record GetOrderOwnerQuery(
    Guid OrderId) : IQuery<Guid>;

/// <summary>
///     One saga parked in manual intervention, translated to application terms.
///     Amount is decomposed so Application does not force a Money dependency
///     on every consumer; Infrastructure maps from the saga store row.
/// </summary>
public sealed record StuckSagaInfoDto(
    Guid OrderId,
    string OrderNumber,
    string PaymentTransactionId,
    string RefundFailureReason,
    DateTime StuckSince,
    decimal Amount,
    string Currency);

/// <summary>
///     List sagas requiring manual intervention (admin observability read).
/// </summary>
public record GetStuckSagasQuery : IQuery<IReadOnlyList<StuckSagaInfoDto>>;
