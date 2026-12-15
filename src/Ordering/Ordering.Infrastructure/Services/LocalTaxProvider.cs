#region

using NetCommerce.Ordering.Domain.Orders;

#endregion

namespace NetCommerce.Ordering.Infrastructure.Services;

/// <summary>
///     Local fallback tax provider implementing simple jurisdiction-based rules.
///     Used when external tax services are unavailable or as a default implementation.
///     This ensures the checkout flow never breaks due to tax API downtime.
///     Rate tables come from <see cref="TaxTableOptions"/> (config-overridable);
///     Production-like environments must acknowledge them (see validator).
/// </summary>
public sealed class LocalTaxProvider : ITaxProvider
{
    private readonly Dictionary<string, decimal> _categoryAdjustments;
    private readonly Dictionary<string, decimal> _taxRates;

    public LocalTaxProvider()
        : this(new TaxTableOptions())
    {
    }

    public LocalTaxProvider(TaxTableOptions options)
    {
        // Rebuild with ordinal-ignore-case lookup: configuration binding replaces
        // the dictionaries and does not preserve the comparer.
        _taxRates = new Dictionary<string, decimal>(options.Rates, StringComparer.OrdinalIgnoreCase);
        _categoryAdjustments = new Dictionary<string, decimal>(options.CategoryAdjustments, StringComparer.OrdinalIgnoreCase);
    }

    public Task<TaxCalculationResult> GetTaxAsync(
        decimal amount,
        string countryCode,
        string? category,
        CancellationToken cancellationToken = default)
    {
        if (amount <= 0)
            return Task.FromResult(TaxCalculationResult.NoTax("LocalTaxProvider"));

        if (string.IsNullOrWhiteSpace(countryCode))
            countryCode = "GE"; // Default to Georgia

        countryCode = NormalizeCountryCode(countryCode);

        // Get base tax rate for country. Unknown countries fall back to the
        // GE rate (documented behavior) — but a missing GE key must degrade
        // to no-tax instead of throwing KeyNotFoundException mid-checkout.
        if (!_taxRates.TryGetValue(countryCode, out decimal baseRate))
            baseRate = _taxRates.GetValueOrDefault("GE", 0m);

        // Apply category adjustment if applicable
        decimal adjustedRate = baseRate;
        if (!string.IsNullOrWhiteSpace(category) &&
            _categoryAdjustments.TryGetValue(category, out decimal adjustment))
            adjustedRate *= adjustment;

        decimal taxAmount = Math.Round(amount * adjustedRate, 2);

        string taxType = DetermineTaxType(countryCode);
        var result = new TaxCalculationResult(
            taxAmount,
            adjustedRate,
            taxType,
            "LocalTaxProvider");

        return Task.FromResult(result);
    }

    /// <summary>
    ///     Checkout country is free text; normalize the common spellings to
    ///     ISO codes the rate table knows ("UK" → GB, "United Kingdom" → GB,
    ///     "USA" → US, …) instead of silently taxing them at the GE fallback.
    /// </summary>
    private static string NormalizeCountryCode(string countryCode)
    {
        var trimmed = countryCode.Trim();

        // Already a short code (let the rate table decide; unknown codes
        // keep the documented GE fallback rather than guessing).
        if (trimmed.Length <= 3)
            return trimmed.ToUpperInvariant();

        return trimmed.ToLowerInvariant() switch
        {
            "united kingdom" or "great britain" or "england" or "scotland" or "wales" => "GB",
            "united states" or "united states of america" or "america" => "US",
            "georgia" => "GE",
            "germany" or "deutschland" => "DE",
            "france" => "FR",
            "canada" => "CA",
            "australia" => "AU",
            "india" => "IN",
            _ => trimmed.ToUpperInvariant()
        };
    }

    private static string DetermineTaxType(string countryCode)
    {
        return countryCode.ToUpperInvariant() switch
        {
            "US" or "CA" => "SALES_TAX",
            "AU" or "IN" => "GST",
            _ => "VAT" // Most countries use VAT
        };
    }
}
