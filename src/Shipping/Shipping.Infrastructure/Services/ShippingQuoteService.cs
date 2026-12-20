#nullable enable
using Microsoft.Extensions.Options;
using NetCommerce.Domain.Shared;

namespace NetCommerce.Shipping.Infrastructure.Services;

/// <summary>
///     Quotes the customer shipping fee from <see cref="ShippingRateOptions"/>.
///     Previously shipping was never charged: the courier cost was computed for
///     the label only and the order total excluded it.
/// </summary>
public sealed class ShippingQuoteService : IShippingQuoteService
{
    private readonly ShippingRateOptions _options;

    public ShippingQuoteService(IOptions<ShippingRateOptions> options)
    {
        _options = options.Value;
    }

    public Task<ShippingQuote> QuoteAsync(ShippingQuoteRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var currency = _options.Currency.Trim().ToUpperInvariant();

        if (!string.Equals(request.MerchandiseTotal.Currency, currency, StringComparison.OrdinalIgnoreCase))
        {
            return Task.FromResult(ShippingQuote.Unavailable(
                $"Shipping is not available for orders in {request.MerchandiseTotal.Currency}."));
        }

        if (request.TotalWeightKg < 0)
            return Task.FromResult(ShippingQuote.Unavailable("Order weight cannot be negative."));

        if (_options.FreeShippingThreshold is { } threshold && request.MerchandiseTotal.Amount >= threshold)
            return Task.FromResult(ShippingQuote.Of(Money.Zero(currency)));

        var fee = _options.BaseRate + (_options.PerKgRate * request.TotalWeightKg);
        if (!IsDomestic(request.Country))
            fee += _options.InternationalSurcharge;

        return Task.FromResult(ShippingQuote.Of(Money.Create(fee, currency)));
    }

    private bool IsDomestic(string? country)
    {
        if (string.IsNullOrWhiteSpace(country))
            return false;

        var value = country.Trim();
        if (string.Equals(value, _options.DomesticCountry.Trim(), StringComparison.OrdinalIgnoreCase))
            return true;

        // Checkout country is free text; accept the common spelling of the default domestic country.
        return string.Equals(_options.DomesticCountry.Trim(), "GE", StringComparison.OrdinalIgnoreCase)
            && (string.Equals(value, "Georgia", StringComparison.OrdinalIgnoreCase)
                || string.Equals(value, "Sakartvelo", StringComparison.OrdinalIgnoreCase));
    }
}
