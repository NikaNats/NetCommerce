#nullable enable
namespace NetCommerce.Domain.Shared;

/// <summary>
///     The one rounding rule for money: two decimals, half away from zero, so 0.125 is 0.13.
///     .NET rounds half to even by default (0.125 becomes 0.12), which is not what a customer,
///     an invoice or <see cref="CurrencyMinorUnits"/> expects. Two rules side by side give
///     totals that differ by a cent.
/// </summary>
public static class MoneyRounding
{
    public static decimal Round(decimal amount) => Math.Round(amount, 2, MidpointRounding.AwayFromZero);
}
