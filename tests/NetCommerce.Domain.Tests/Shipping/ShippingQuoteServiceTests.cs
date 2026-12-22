using Microsoft.Extensions.Options;
using NetCommerce.Domain.Shared;
using NetCommerce.Shipping.Domain;
using NetCommerce.Shipping.Infrastructure.Services;

namespace NetCommerce.Domain.Tests.Shipping;

/// <summary>
///     Customer shipping fee (previously never charged) and label cancellation.
/// </summary>
public class ShippingQuoteServiceTests
{
    private static ShippingQuoteService Service(Action<ShippingRateOptions>? configure = null)
    {
        var options = new ShippingRateOptions();
        configure?.Invoke(options);
        return new ShippingQuoteService(Options.Create(options));
    }

    [Theory]
    [InlineData("GE", 2, 8.00)]        // 5 + 1.5 × 2
    [InlineData("Georgia", 2, 8.00)]
    [InlineData("DE", 2, 33.00)]       // + 25 international
    public async Task Quote_ShouldChargeBasePlusWeight(string country, decimal weightKg, decimal expected)
    {
        var quote = await Service(o => o.Countries = ["GE", "DE"]).QuoteAsync(new ShippingQuoteRequest(country, weightKg, Money.Create(50m, "GEL")));

        quote.IsAvailable.ShouldBeTrue();
        quote.Cost!.Amount.ShouldBe(expected);
        quote.Cost.Currency.ShouldBe("GEL");
    }

    [Fact]
    public async Task Quote_ShouldServeOnlyTheHomeCountry_UntilMoreAreListed()
    {
        var home = Service();
        home.DeliveryCountries.ShouldBe(["GE"]);
        (await home.QuoteAsync(new ShippingQuoteRequest("DE", 1m, Money.Create(500m, "GEL")))).CountryNotServed.ShouldBeTrue();

        var wider = Service(o => o.Countries = ["ge", " de "]);
        wider.DeliveryCountries.ShouldBe(["GE", "DE"]);
        (await wider.QuoteAsync(new ShippingQuoteRequest("DE", 1m, Money.Create(500m, "GEL")))).IsAvailable.ShouldBeTrue();
        (await wider.QuoteAsync(new ShippingQuoteRequest("FR", 1m, Money.Create(500m, "GEL")))).CountryNotServed.ShouldBeTrue();
    }

    [Theory]
    [InlineData("Georgia")]
    [InlineData("G1")]
    [InlineData("")]
    public void Validator_ShouldRejectWhatIsNotACountryCode(string country) =>
        new ShippingRateOptionsValidator().Validate(null, new ShippingRateOptions { Countries = [country] })
            .Failed.ShouldBeTrue();

    [Fact]
    public async Task Quote_AtFreeShippingThreshold_ShouldBeFree()
    {
        var quote = await Service().QuoteAsync(new ShippingQuoteRequest("GE", 10m, Money.Create(200m, "GEL")));

        quote.Cost!.Amount.ShouldBe(0m);
    }

    [Fact]
    public async Task Quote_InOtherCurrency_ShouldBeUnavailable()
    {
        var quote = await Service().QuoteAsync(new ShippingQuoteRequest("US", 1m, Money.Create(50m, "USD")));

        quote.IsAvailable.ShouldBeFalse();
        quote.UnavailableReason.ShouldNotBeNull();
    }

    [Fact]
    public void Validator_ShouldRejectNegativeRates()
    {
        var result = new ShippingRateOptionsValidator().Validate(null, new ShippingRateOptions { BaseRate = -1m });

        result.Failed.ShouldBeTrue();
    }

    [Fact]
    public void Shipment_Cancel_OnlyBeforePickup()
    {
        var shipment = Shipment.Create(
            Guid.NewGuid(), "TRK1", "DHL",
            new Address("A", "S", "C", "", "GE", "0100", "+995"),
            1m, new ShipmentDimensions(10, 10, 10), null);

        shipment.Cancel("order cancelled");
        shipment.Status.ShouldBe(ShipmentStatus.Cancelled);

        var picked = Shipment.Create(
            Guid.NewGuid(), "TRK2", "DHL",
            new Address("A", "S", "C", "", "GE", "0100", "+995"),
            1m, new ShipmentDimensions(10, 10, 10), null);
        picked.MarkPickedUp();
        Should.Throw<InvalidOperationException>(() => picked.Cancel("too late"));
    }
}
