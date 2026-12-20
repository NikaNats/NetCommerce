#nullable enable
using System.Text.Json.Serialization;
using NetCommerce.Kernel.Core.Domain;

namespace NetCommerce.Domain.Shared;

/// <summary>
///     NetCommerce-specific monetary value with GEL as default currency.
///     Note: This is project-specific due to the hardcoded default currency.
///     For universal use, either inject default currency via configuration or require explicit currency.
/// </summary>
public sealed class Money : ValueObject
{
    /// <summary>
    ///     JSON constructor for deserialization (e.g., saga state persistence).
    /// </summary>
    [JsonConstructor]
    public Money(decimal amount, string currency)
    {
        // Deserialization (saga state, EF materialization) must not bypass the
        // invariants Create enforces: a negative amount or a null/blank/mixed-case
        // currency would otherwise flow into totals, PSP amounts, and equality
        // checks as if legitimate.
        if (amount < 0)
            throw new ArgumentException("Amount cannot be negative", nameof(amount));

        if (string.IsNullOrWhiteSpace(currency))
            throw new ArgumentException("Currency is required", nameof(currency));

        Amount = amount;
        Currency = currency.Trim().ToUpperInvariant();
    }

    public decimal Amount { get; }
    public string Currency { get; }

    /// <summary>
    ///     Creates money with the NetCommerce default currency (GEL).
    ///     For universal applications, use the overload that requires explicit currency.
    /// </summary>
    public static Money Create(decimal amount, string currency = "GEL")
    {
        if (amount < 0)
            throw new ArgumentException("Amount cannot be negative", nameof(amount));

        if (string.IsNullOrWhiteSpace(currency))
            throw new ArgumentException("Currency is required", nameof(currency));

        return new Money(Math.Round(amount, 2), currency.ToUpperInvariant());
    }

    /// <summary>
    ///     Creates zero money with the NetCommerce default currency.
    /// </summary>
    public static Money Zero(string currency = "GEL")
    {
        // Routes through the constructor so Zero("gel") == Zero("GEL"): previously
        // the raw string was stored verbatim and EnsureSameCurrency threw on
        // what is the same currency in different casing.
        return new Money(0, currency);
    }

    public Money Add(Money other)
    {
        EnsureSameCurrency(other);
        return new Money(Amount + other.Amount, Currency);
    }

    public Money Subtract(Money other)
    {
        EnsureSameCurrency(other);
        if (other.Amount > Amount)
            throw new InvalidOperationException(
                $"Subtracting {other} from {this} would produce a negative amount.");

        return new Money(Amount - other.Amount, Currency);
    }

    public Money Multiply(decimal multiplier)
    {
        if (multiplier < 0)
            throw new ArgumentOutOfRangeException(nameof(multiplier), "Multiplier cannot be negative.");

        return new Money(Math.Round(Amount * multiplier, 2), Currency);
    }

    /// <summary>
    ///     Converts the amount to the currency's minor units (cents for USD/GEL,
    ///     whole yen for JPY, fils ×1000 for KWD), rounding half away from zero.
    /// </summary>
    public long ToSubunits() => CurrencyMinorUnits.ToMinorUnits(Amount, Currency);

    /// <summary>
    ///     Creates money from provider minor units in the given currency.
    /// </summary>
    public static Money FromSubunits(long subunits, string currency) =>
        new(CurrencyMinorUnits.FromMinorUnits(subunits, currency), currency);

    private void EnsureSameCurrency(Money other)
    {
        if (Currency != other.Currency)
            throw new InvalidOperationException(
                $"Cannot perform operation on different currencies: {Currency} and {other.Currency}");
    }

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return Amount;
        yield return Currency;
    }

    public override string ToString()
    {
        return $"{Amount:N2} {Currency}";
    }
}
