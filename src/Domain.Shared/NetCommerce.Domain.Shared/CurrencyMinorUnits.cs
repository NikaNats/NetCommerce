#nullable enable
namespace NetCommerce.Domain.Shared;

/// <summary>
///     Converts between decimal amounts and the integer minor units that
///     payment providers use (Stripe "amount"). Not every currency has 100
///     minor units: JPY/KRW have none (¥500 is sent as 500) and KWD/BHD/OMR
///     have 1000 fils. Multiplying everything by 100 charged a Japanese
///     customer 100x and a Kuwaiti customer a tenth of the price.
///     The lists follow Stripe's documented zero- and three-decimal currencies.
/// </summary>
public static class CurrencyMinorUnits
{
    private static readonly HashSet<string> ZeroDecimal = new(StringComparer.OrdinalIgnoreCase)
    {
        "BIF", "CLP", "DJF", "GNF", "JPY", "KMF", "KRW", "MGA", "PYG",
        "RWF", "UGX", "VND", "VUV", "XAF", "XOF", "XPF"
    };

    private static readonly HashSet<string> ThreeDecimal = new(StringComparer.OrdinalIgnoreCase)
    {
        "BHD", "JOD", "KWD", "OMR", "TND"
    };

    /// <summary>Number of decimal places the currency's minor unit represents.</summary>
    public static int Exponent(string currency)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(currency);
        var code = currency.Trim();
        if (ZeroDecimal.Contains(code)) return 0;
        if (ThreeDecimal.Contains(code)) return 3;
        return 2;
    }

    /// <summary>Decimal amount to integer minor units, rounding half away from zero.</summary>
    public static long ToMinorUnits(decimal amount, string currency)
    {
        var exponent = Exponent(currency);
        var factor = Pow10(exponent);
        var minor = Math.Round(amount * factor, 0, MidpointRounding.AwayFromZero);

        // Stripe requires three-decimal amounts to be a multiple of 10
        // (the last digit is always zero).
        if (exponent == 3)
            minor = Math.Round(minor / 10m, 0, MidpointRounding.AwayFromZero) * 10m;

        return Convert.ToInt64(minor);
    }

    /// <summary>Integer minor units to a decimal amount.</summary>
    public static decimal FromMinorUnits(long minorUnits, string currency) =>
        minorUnits / Pow10(Exponent(currency));

    private static decimal Pow10(int exponent) => exponent switch
    {
        0 => 1m,
        3 => 1000m,
        _ => 100m
    };
}
