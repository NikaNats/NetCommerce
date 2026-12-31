using NetCommerce.Kernel.Core.Results;

namespace NetCommerce.Ordering.Application.Orders;

/// <summary>
///     Checkout failures the shopper can act on. The storefront translates them by
///     <see cref="Error.Code"/>, so a code is a contract; the description is for logs and
///     API clients.
/// </summary>
public static class OrderErrors
{
    public static Error CouponUnknown(string code) =>
        new("Order.CouponUnknown", $"Coupon code '{code}' is not valid.", 422);

    public static Error CouponFirstOrderOnly(string? code) =>
        new("Order.CouponFirstOrderOnly", $"Coupon code '{code}' is only valid on your first order.", 422);

    public static Error DestinationInvalid() =>
        new("Order.DestinationInvalid", "Shipping country must be a valid ISO 3166 country code (for example GE).", 422);

    public static Error DestinationUnsupported(string country) =>
        new("Order.DestinationUnsupported", $"We cannot deliver to country '{country}' yet.", 422);

    public static Error ShippingUnavailable(string? reason) =>
        new("Order.ShippingUnavailable", reason ?? "Shipping could not be quoted for this order.", 422);

    public static Error QuantityTooLarge(int max) =>
        new("Order.QuantityTooLarge", $"An order can have at most {max} pieces of one product.", 422);

    public static Error TooManyUnpaid(int max) =>
        new("Order.TooManyUnpaid", $"You already have {max} orders waiting for payment.", 409);

    public static Error PriceChanged(string product, decimal expected, decimal actual, string currency) =>
        new("Order.PriceChanged",
            FormattableString.Invariant(
                $"Price for {product} has changed. Expected {expected:0.00}, but current price is {actual:0.00} {currency}. Please review your cart."),
            409);

    public static Error TotalChanged(decimal expected, decimal actual, string currency) =>
        new("Order.TotalChanged",
            FormattableString.Invariant(
                $"The order total has changed from {expected:0.00} to {actual:0.00} {currency}."),
            409);
}
