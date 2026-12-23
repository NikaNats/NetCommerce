#region

using NetCommerce.Domain.Shared;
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
    private readonly bool _vatRegistered;

    public LocalTaxProvider(TaxTableOptions options)
    {
        _vatRegistered = options.VatRegistered;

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
        if (string.IsNullOrWhiteSpace(countryCode))
            return Task.FromResult(TaxCalculationResult.Unsupported("LocalTaxProvider"));

        // A company that is not a VAT payer must not charge or show VAT anywhere.
        if (!_vatRegistered)
            return Task.FromResult(TaxCalculationResult.NoTax("LocalTaxProvider"));

        countryCode = NormalizeCountryCode(countryCode);

        if (amount <= 0)
            return Task.FromResult(_taxRates.ContainsKey(countryCode)
                ? TaxCalculationResult.NoTax("LocalTaxProvider")
                : TaxCalculationResult.Unsupported("LocalTaxProvider"));

        // A country without a configured rate is not taxable by this table.
        // It used to fall back to the GE rate, so an order to, say, Japan was
        // charged Georgian VAT. Report it as unsupported; checkout refuses it.
        if (!_taxRates.TryGetValue(countryCode, out decimal baseRate))
            return Task.FromResult(TaxCalculationResult.Unsupported("LocalTaxProvider"));

        // Apply category adjustment if applicable
        decimal adjustedRate = baseRate;
        if (!string.IsNullOrWhiteSpace(category) &&
            _categoryAdjustments.TryGetValue(category, out decimal adjustment))
            adjustedRate *= adjustment;

        // The amount already contains the tax: 118 at 18% is 100 + 18.
        decimal taxAmount = MoneyRounding.Round(amount * adjustedRate / (1 + adjustedRate));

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

        // Already a short code: the rate table decides (unknown codes are
        // reported unsupported rather than guessed).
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
