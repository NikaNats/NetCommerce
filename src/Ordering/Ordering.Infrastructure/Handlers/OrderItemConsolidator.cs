using NetCommerce.Kernel.Core.Results;
using NetCommerce.Ordering.Application.Orders;
using NetCommerce.Ordering.Application.Orders.Commands;

namespace NetCommerce.Ordering.Infrastructure.Handlers;

internal static class OrderItemConsolidator
{
    /// <summary>The most pieces of one product in an order.</summary>
    public const int MaxQuantity = 99;

    /// <summary>
    ///     Merges duplicate product lines, keeping first-seen order. Prices, promotions and
    ///     taxes are keyed by product, so two lines for one product would be priced wrongly.
    ///     Fails when a line is invalid or duplicate lines expect different prices.
    /// </summary>
    public static Result<List<OrderItemRequest>> Consolidate(List<OrderItemRequest>? items)
    {
        if (items is null || items.Count == 0)
            return Invalid("Order must contain at least one item.");

        var merged = new List<OrderItemRequest>();

        foreach (var item in items)
        {
            if (item is null)
                return Invalid("Order items cannot be null.");

            if (item.ProductId == Guid.Empty)
                return Invalid("Every order item must reference a product.");

            if (item.Quantity <= 0)
                return Invalid("Quantity must be positive for every order item.");

            if (item.Quantity > MaxQuantity)
                return TooMany();

            var index = merged.FindIndex(m => m.ProductId == item.ProductId);
            if (index < 0)
            {
                merged.Add(item);
                continue;
            }

            var existing = merged[index];

            if (existing.ExpectedPrice.HasValue && item.ExpectedPrice.HasValue
                && existing.ExpectedPrice != item.ExpectedPrice)
            {
                return Result.Failure<List<OrderItemRequest>>(Error.Conflict(
                    $"Conflicting expected prices for product {item.ProductId}. Please review your cart."));
            }

            var quantity = existing.Quantity + item.Quantity;
            if (quantity > MaxQuantity)
                return TooMany();

            merged[index] = existing with
            {
                Quantity = quantity,
                ExpectedPrice = existing.ExpectedPrice ?? item.ExpectedPrice
            };
        }

        return merged;
    }

    private static Result<List<OrderItemRequest>> TooMany() =>
        Result.Failure<List<OrderItemRequest>>(OrderErrors.QuantityTooLarge(MaxQuantity));

    private static Result<List<OrderItemRequest>> Invalid(string message) =>
        Result.Failure<List<OrderItemRequest>>(Error.Validation(message));
}
