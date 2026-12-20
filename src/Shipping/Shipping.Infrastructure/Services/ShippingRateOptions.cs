#nullable enable
using Microsoft.Extensions.Options;

namespace NetCommerce.Shipping.Infrastructure.Services;

/// <summary>
///     Customer-facing shipping tariff, bound from <c>Shipping:Rates</c>
///     (e.g. <c>Shipping__Rates__BaseRate=5</c>). Fee =
///     BaseRate + PerKgRate × weight (+ InternationalSurcharge outside the
///     domestic country), waived at or above FreeShippingThreshold.
/// </summary>
public sealed class ShippingRateOptions
{
    public const string SectionName = "Shipping:Rates";

    /// <summary>Currency the tariff is priced in; orders in other currencies cannot be shipped.</summary>
    public string Currency { get; set; } = "GEL";

    /// <summary>ISO country code treated as domestic (no international surcharge).</summary>
    public string DomesticCountry { get; set; } = "GE";

    public decimal BaseRate { get; set; } = 5.00m;

    public decimal PerKgRate { get; set; } = 1.50m;

    public decimal InternationalSurcharge { get; set; } = 25.00m;

    /// <summary>Merchandise total at which shipping becomes free. Null disables free shipping.</summary>
    public decimal? FreeShippingThreshold { get; set; } = 200.00m;
}

/// <summary>Fail-fast validation: a negative tariff would refund customers on every order.</summary>
public sealed class ShippingRateOptionsValidator : IValidateOptions<ShippingRateOptions>
{
    public ValidateOptionsResult Validate(string? name, ShippingRateOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.Currency) || options.Currency.Trim().Length != 3)
            return ValidateOptionsResult.Fail("Shipping:Rates:Currency must be a 3-letter ISO code.");

        if (string.IsNullOrWhiteSpace(options.DomesticCountry))
            return ValidateOptionsResult.Fail("Shipping:Rates:DomesticCountry is required.");

        if (options.BaseRate < 0 || options.PerKgRate < 0 || options.InternationalSurcharge < 0)
            return ValidateOptionsResult.Fail("Shipping:Rates values cannot be negative.");

        if (options.FreeShippingThreshold is < 0)
            return ValidateOptionsResult.Fail("Shipping:Rates:FreeShippingThreshold cannot be negative.");

        return ValidateOptionsResult.Success;
    }
}
