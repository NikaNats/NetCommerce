#region

using Microsoft.Extensions.Logging;
using NetCommerce.Ordering.Domain.Orders;
using NetCommerce.Domain.Shared.Events;

#endregion

namespace NetCommerce.Ordering.Application.Handlers;

/// <summary>
///     Handler that publishes OrderReadyForShipping event when order is fulfilled.
///     This triggers the Shipping module to create labels asynchronously.
/// </summary>
public sealed class PublishOrderReadyForShippingHandler
{
    private readonly ILogger<PublishOrderReadyForShippingHandler> _logger;
    private readonly IOrderRepository _orderRepository;

    public PublishOrderReadyForShippingHandler(
        IOrderRepository orderRepository,
        ILogger<PublishOrderReadyForShippingHandler> logger)
    {
        _orderRepository = orderRepository;
        _logger = logger;
    }

    /// <summary>
    ///     Handles FinalizeOrderCommand and publishes OrderReadyForShipping.
    ///     This is triggered after the saga completes successfully (payment + inventory confirmed).
    /// </summary>
    public async Task<OrderReadyForShipping?> Handle(
        FinalizeOrderCommand command,
        CancellationToken cancellationToken)
    {
        _logger.LogInformation(
            "Order {OrderId} finalized. Fetching order details for shipping.",
            command.OrderId);

        Order? order = await _orderRepository.GetByIdAsync(command.OrderId, cancellationToken);
        if (order is null)
        {
            _logger.LogWarning(
                "Order {OrderId} not found. Cannot publish OrderReadyForShipping.",
                command.OrderId);
            return null;
        }

        // Never create a shipping label for an order that is already in a
        // terminal/end state. (Cancelled is the reachable bad case: a
        // customer cancel racing saga finalization must not still ship.
        // Paid is intentionally NOT required: the sibling Finalize handler
        // owns the Paid transition and the two Finalize handlers may run in
        // any order, so an AwaitingValidation/StockConfirmed read here is
        // the in-flight finalize race, not an unpaid order — Finalize is
        // only emitted by the saga after payment.)
        if (order.Status is OrderStatus.Cancelled or OrderStatus.Delivered)
        {
            _logger.LogWarning(
                "Order {OrderId} is {Status}; not publishing OrderReadyForShipping.",
                command.OrderId, order.Status);
            return null;
        }

        var shippingItems = order.Items.Select(item => new ShippingItem(
            item.ProductId,
            item.AppliedTitle,
            item.Quantity,
            item.AppliedWeightKg)).ToList();

        var shippingAddress = new ShippingAddressDto(
            order.ShippingAddress.RecipientName,
            order.ShippingAddress.Street,
            order.ShippingAddress.City,
            order.ShippingAddress.State,
            order.ShippingAddress.Country,
            order.ShippingAddress.PostalCode,
            order.ShippingAddress.Phone);

        _logger.LogInformation(
            "Publishing OrderReadyForShipping for Order {OrderId} ({OrderNumber}) with {ItemCount} items, total weight {TotalWeight}kg",
            order.Id,
            order.OrderNumber,
            shippingItems.Count,
            shippingItems.Sum(i => i.WeightKg * i.Quantity));

        return new OrderReadyForShipping(
            order.Id,
            order.OrderNumber,
            shippingItems,
            shippingAddress);
    }
}
