#nullable enable
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace NetCommerce.Ordering.Infrastructure.Services;

/// <summary>
///     Fail-fast validation for <see cref="TaxTableOptions"/>.
///     Every order total depends on these rates; running Production-like
///     environments on unreviewed tables is silent systematic mis-taxation.
/// </summary>
public sealed class TaxTableOptionsValidator : IValidateOptions<TaxTableOptions>
{
    private readonly IHostEnvironment _environment;
    private readonly ILogger<TaxTableOptionsValidator> _logger;

    public TaxTableOptionsValidator(
        IHostEnvironment environment,
        ILogger<TaxTableOptionsValidator> logger)
    {
        _environment = environment;
        _logger = logger;
    }

    public ValidateOptionsResult Validate(string? name, TaxTableOptions options)
    {
        // Structural checks in EVERY environment: rates outside [0,1] (or a
        // category multiplier that pushes the effective rate above 1, which
        // PriceBreakdown rejects at checkout) are misconfiguration, and the
        // provider's unknown-country fallback requires the GE key to exist.
        if (options.Rates.Count == 0)
            return ValidateOptionsResult.Fail("Ordering:Tax:Rates must not be empty.");

        if (!options.Rates.ContainsKey("GE"))
            return ValidateOptionsResult.Fail(
                "Ordering:Tax:Rates must contain the 'GE' (home market) rate.");

        foreach (var (country, rate) in options.Rates)
        {
            if (rate is < 0 or > 1)
                return ValidateOptionsResult.Fail(
                    $"Ordering:Tax:Rates:{country} must be a fraction in [0, 1].");
        }

        foreach (var (category, multiplier) in options.CategoryAdjustments)
        {
            if (multiplier is < 0 or > 1)
                return ValidateOptionsResult.Fail(
                    $"Ordering:Tax:CategoryAdjustments:{category} must be a multiplier in [0, 1].");
        }

        // The rates are not used until the company is a VAT payer.
        if (!options.VatRegistered || (!_environment.IsProduction() && !_environment.IsStaging()))
            return ValidateOptionsResult.Success;

        if (!options.AcknowledgedInProduction)
        {
            _logger.LogCritical(
                "FATAL: Ordering:Tax rate tables have not been reviewed for {Environment}. " +
                "Have finance/tax verify 'Ordering:Tax:Rates' (and CategoryAdjustments), then set " +
                "'Ordering:Tax:AcknowledgedInProduction=true'.",
                _environment.EnvironmentName);

            return ValidateOptionsResult.Fail(
                "Ordering:Tax:AcknowledgedInProduction must be set after finance review in Production/Staging.");
        }

        return ValidateOptionsResult.Success;
    }
}
