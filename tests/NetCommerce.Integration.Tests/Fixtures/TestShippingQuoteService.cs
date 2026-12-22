#nullable enable
using Microsoft.Extensions.Options;
using NetCommerce.Domain.Shared;
using NetCommerce.Shipping.Infrastructure.Services;

namespace NetCommerce.Integration.Tests.Fixtures;

/// <summary>
///     Uses the real <see cref="ShippingQuoteService"/> tariff for orders in the
///     tariff currency (GEL by default), and quotes free shipping for any other
///     currency. Many integration scenarios seed USD-priced products to exercise
///     sagas, outbox and idempotency, not shipping; production rejects those
///     orders ("Shipping is not available for orders in USD"), which is covered
///     by ShippingQuoteServiceTests.
/// </summary>
internal sealed class TestShippingQuoteService : IShippingQuoteService
{
    private readonly ShippingQuoteService _tariff;
    private readonly string _tariffCurrency;

    public TestShippingQuoteService(IOptions<ShippingRateOptions> options)
    {
        _tariff = new ShippingQuoteService(options);
        _tariffCurrency = options.Value.Currency.Trim();
    }

    public IReadOnlyList<string> DeliveryCountries => _tariff.DeliveryCountries;

    public Task<ShippingQuote> QuoteAsync(ShippingQuoteRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (string.Equals(request.MerchandiseTotal.Currency, _tariffCurrency, StringComparison.OrdinalIgnoreCase))
        {
            return _tariff.QuoteAsync(request, cancellationToken);
        }

        return Task.FromResult(ShippingQuote.Of(new Money(0m, request.MerchandiseTotal.Currency)));
    }
}