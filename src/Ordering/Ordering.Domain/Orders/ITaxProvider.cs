namespace NetCommerce.Ordering.Domain.Orders;

/// <summary>
///     Tax calculation strategy with circuit breaker support.
///     In production, this might call Avalara, TaxJar, or a similar external service.
///     A local fallback provider ensures checkout remains operational during API outages.
/// </summary>
public interface ITaxProvider
{
    /// <summary>
    ///     Calculates how much of a tax-inclusive amount is tax, by jurisdiction and product
    ///     category. Catalog prices are final consumer prices, so tax is never added on top.
    /// </summary>
    /// <param name="amount">What the customer pays, tax included (after discounts).</param>
    /// <param name="countryCode">ISO country code (e.g., "GE" for Georgia, "US" for United States).</param>
    /// <param name="category">Product category for category-specific tax rules (e.g., "ELECTRONICS", "FOOD").</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Tax calculation result with amount, rate, type, and provider name.</returns>
    Task<TaxCalculationResult> GetTaxAsync(
        decimal amount,
        string countryCode,
        string? category,
        CancellationToken cancellationToken = default);
}

/// <summary>
///     Result of a tax calculation including audit metadata.
/// </summary>
public sealed record TaxCalculationResult(
    decimal Amount,
    decimal Rate,
    string Type,
    string ProviderName)
{
    /// <summary>
    ///     Creates a no-tax result for tax-exempt scenarios.
    /// </summary>
    /// <summary>Type marker for a destination the tax table has no rate for.</summary>
    public const string UnsupportedType = "UNSUPPORTED";

    /// <summary>True when the provider cannot tax this destination; checkout must refuse it.</summary>
    public bool IsUnsupported => string.Equals(Type, UnsupportedType, StringComparison.Ordinal);

    /// <summary>
    ///     The destination has no configured rate. Checkout refuses the order rather
    ///     than charging some other country's tax (the old behaviour taxed every
    ///     unknown country at Georgian 18% VAT).
    /// </summary>
    public static TaxCalculationResult Unsupported(string providerName)
    {
        return new TaxCalculationResult(0, 0, UnsupportedType, providerName);
    }

    public static TaxCalculationResult NoTax(string providerName = "NoTaxProvider")
    {
        return new TaxCalculationResult(0, 0, "NONE", providerName);
    }

    /// <summary>
    ///     Creates a VAT tax result.
    /// </summary>
    public static TaxCalculationResult Vat(decimal amount, decimal rate, string providerName)
    {
        return new TaxCalculationResult(amount, rate, "VAT", providerName);
    }

    /// <summary>
    ///     Creates a sales tax result.
    /// </summary>
    public static TaxCalculationResult SalesTax(decimal amount, decimal rate, string providerName)
    {
        return new TaxCalculationResult(amount, rate, "SALES_TAX", providerName);
    }
}
