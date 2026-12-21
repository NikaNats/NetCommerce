using NetCommerce.Domain.Shared.Events;
using NetCommerce.Ordering.Domain.Orders;

namespace NetCommerce.Ordering.Infrastructure.Handlers;

/// <summary>
///     Builds the saga start command from a persisted order (real items and
///     the customer's stored Stripe payment method).
/// </summary>
internal static class OrderFulfillmentStart
{
    public static StartOrderFulfillmentCommand ForOrder(Order order) => new(
        order.Id,
        order.CustomerId,
        order.OrderNumber,
        order.TotalAmount,
        order.Items
            .Select(i => new OrderItemReservation(i.ProductId, i.Quantity, i.Sku))
            .ToList(),
        order.PaymentMethodToken ?? string.Empty);
}
