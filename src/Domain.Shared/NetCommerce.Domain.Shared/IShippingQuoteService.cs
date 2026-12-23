#nullable enable

namespace NetCommerce.Domain.Shared;

/// <summary>
///     Cross-module contract: quotes the shipping fee charged to the customer at
///     checkout. Consumed by Ordering, implemented by Shipping (same pattern as
///     <see cref="IPriceLookupService"/>).
/// </summary>
public interface IShippingQuoteService
{
    /// <summary>ISO codes of the countries the shop delivers to.</summary>
    IReadOnlyList<string> DeliveryCountries { get; }

    Task<ShippingQuote> QuoteAsync(ShippingQuoteRequest request, CancellationToken cancellationToken = default);
}

/// <param name="Country">Destination country as entered at checkout (ISO code or name).</param>
/// <param name="TotalWeightKg">Sum of item weight × quantity.</param>
/// <param name="MerchandiseTotal">Items total after discounts, used for free-shipping thresholds.</param>
public sealed record ShippingQuoteRequest(
    string Country,
    decimal TotalWeightKg,
    Money MerchandiseTotal);

/// <summary>
///     Shipping fee for an order, or the reason shipping is unavailable.
/// </summary>
/// <param name="Cost">The fee, or null when the order cannot be shipped.</param>
/// <param name="UnavailableReason">Why there is no fee.</param>
/// <param name="CountryNotServed">The shop does not deliver to that country.</param>
public sealed record ShippingQuote(Money? Cost, string? UnavailableReason, bool CountryNotServed = false)
{
    public bool IsAvailable => Cost is not null;

    public static ShippingQuote Of(Money cost) => new(cost, null);

    public static ShippingQuote Unavailable(string reason) => new(null, reason);

    public static ShippingQuote NotServed(string country) =>
        new(null, $"We do not deliver to '{country}'.", CountryNotServed: true);
}
