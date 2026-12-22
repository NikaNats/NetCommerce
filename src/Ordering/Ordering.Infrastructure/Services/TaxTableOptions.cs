#nullable enable
namespace NetCommerce.Ordering.Infrastructure.Services;

/// <summary>
///     Configurable tax tables backing <see cref="LocalTaxProvider"/>.
///     Bind from the <c>Ordering:Tax</c> section (e.g. <c>Ordering__Tax__Rates__GE=0.18</c>).
///     Rates wrong here become wrong charges everywhere, so Production-like
///     environments must explicitly acknowledge the table (see validator).
/// </summary>
public sealed class TaxTableOptions
{
    public const string SectionName = "Ordering:Tax";

    /// <summary>
    ///     The company is registered as a VAT payer. While false, orders carry no VAT and the shop
    ///     mentions none. Orders keep the VAT they were placed with, so switching this on affects
    ///     only new ones.
    /// </summary>
    public bool VatRegistered { get; set; }

    /// <summary>
    ///     Base tax rate per ISO country code (0.18 = 18%). A country the shop delivers to needs a
    ///     rate here once <see cref="VatRegistered"/> is true; 0 is a valid rate.
    /// </summary>
    public Dictionary<string, decimal> Rates { get; set; } = new(StringComparer.OrdinalIgnoreCase)
    {
        ["GE"] = 0.18m // Tax Code of Georgia, article 166
    };

    /// <summary>
    ///     Category multiplier applied to the base rate (0.5 = half rate, 0 = exempt). Empty by
    ///     default: Georgia has one rate, and an accountant decides which goods are exempt.
    /// </summary>
    public Dictionary<string, decimal> CategoryAdjustments { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    ///     Explicit acknowledgment that the configured (or default) rate tables
    ///     have been reviewed by finance/tax for Production use. Required once
    ///     <see cref="VatRegistered"/> is true.
    /// </summary>
    public bool AcknowledgedInProduction { get; set; }
}
