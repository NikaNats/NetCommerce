#nullable enable
using System.Globalization;
using NetCommerce.Kernel.Core.Domain;

namespace NetCommerce.Domain.Shared;

/// <summary>
///     Immutable price breakdown capturing the "Triple-Pass Pricing Pattern" for audit compliance.
///     NetCommerce-specific: Uses GEL as default currency and Georgian VAT structure.
/// </summary>
public sealed class PriceBreakdown : ValueObject
{
    private PriceBreakdown()
    {
        TaxType = string.Empty;
        Currency = string.Empty;
    }

    public PriceBreakdown(
        decimal basePrice,
        decimal discountAmount,
        decimal taxAmount,
        decimal taxRate,
        string taxType,
        string currency,
        int quantity = 1,
        decimal? lineDiscountTotal = null,
        decimal? lineTaxTotal = null,
        bool taxIncluded = false)
    {
        if (basePrice < 0)
            throw new ArgumentException("Base price cannot be negative", nameof(basePrice));
        if (discountAmount < 0)
            throw new ArgumentException("Discount amount cannot be negative", nameof(discountAmount));
        if (taxAmount < 0)
            throw new ArgumentException("Tax amount cannot be negative", nameof(taxAmount));
        if (taxRate < 0 || taxRate > 1)
            throw new ArgumentException("Tax rate must be between 0 and 1", nameof(taxRate));
        if (string.IsNullOrWhiteSpace(taxType))
            throw new ArgumentException("Tax type is required", nameof(taxType));
        if (string.IsNullOrWhiteSpace(currency))
            throw new ArgumentException("Currency is required", nameof(currency));
        if (quantity <= 0)
            throw new ArgumentException("Quantity must be positive", nameof(quantity));

        BasePrice = MoneyRounding.Round(basePrice);
        DiscountAmount = MoneyRounding.Round(discountAmount);
        TaxAmount = MoneyRounding.Round(taxAmount);

        // A discount larger than the price it discounts makes FinalPrice /
        // LineTotal negative (Money.Create then throws a misleading "amount
        // cannot be negative" deep in checkout). Reject it at the boundary:
        // e.g. a misconfigured >100% coupon fraction must fail validation,
        // not become a negative or nonsensical charge.
        if (DiscountAmount > BasePrice)
            throw new ArgumentException(
                "Discount amount cannot exceed base price.", nameof(discountAmount));

        var resolvedLineDiscount = MoneyRounding.Round(lineDiscountTotal ?? discountAmount * quantity);
        if (resolvedLineDiscount > MoneyRounding.Round(BasePrice * quantity))
            throw new ArgumentException(
                "Line discount total cannot exceed the line base total.", nameof(lineDiscountTotal));
        TaxRate = Math.Round(taxRate, 4);
        TaxType = taxType.ToUpperInvariant();
        Currency = currency.ToUpperInvariant();
        Quantity = quantity;
        TaxIncluded = taxIncluded;

        LineDiscountTotal = resolvedLineDiscount;
        LineTaxTotal = MoneyRounding.Round(lineTaxTotal ?? taxAmount * quantity);
    }

    public decimal BasePrice { get; }
    public decimal DiscountAmount { get; }
    public decimal TaxAmount { get; }
    public decimal TaxRate { get; }
    public string TaxType { get; }
    public string Currency { get; }
    public int Quantity { get; }
    public decimal LineDiscountTotal { get; }
    public decimal LineTaxTotal { get; }

    /// <summary>
    ///     True when the prices already contain the tax, so the tax amounts are a part of the
    ///     total. False only for orders placed before prices became tax-inclusive: their tax
    ///     was added on top, and their totals must keep reading the same.
    /// </summary>
    public bool TaxIncluded { get; }

    public decimal LineSubTotal => MoneyRounding.Round(BasePrice * Quantity - LineDiscountTotal);
    public decimal LineTotal => MoneyRounding.Round(LineSubTotal + (TaxIncluded ? 0 : LineTaxTotal));
    public decimal FinalPrice => MoneyRounding.Round(BasePrice - DiscountAmount + (TaxIncluded ? 0 : TaxAmount));
    public decimal SubTotal => MoneyRounding.Round(BasePrice - DiscountAmount);

    public static PriceBreakdown Create(
        decimal basePrice,
        decimal discountAmount,
        decimal taxAmount,
        decimal taxRate,
        string taxType,
        string currency = "GEL")
    {
        return new PriceBreakdown(basePrice, discountAmount, taxAmount, taxRate, taxType, currency, 1);
    }

    public static PriceBreakdown CreateFromLineTotals(
        decimal basePrice,
        int quantity,
        decimal lineDiscountTotal,
        decimal lineTaxTotal,
        decimal taxRate,
        string taxType,
        string currency = "GEL",
        bool taxIncluded = false)
    {
        decimal unitDiscount = quantity > 0 ? lineDiscountTotal / quantity : 0;
        decimal unitTax = quantity > 0 ? lineTaxTotal / quantity : 0;

        return new PriceBreakdown(
            basePrice,
            unitDiscount,
            unitTax,
            taxRate,
            taxType,
            currency,
            quantity,
            lineDiscountTotal,
            lineTaxTotal,
            taxIncluded);
    }

    public static PriceBreakdown CreateSimple(decimal basePrice, string currency = "GEL")
    {
        return new PriceBreakdown(basePrice, 0, 0, 0, "NONE", currency);
    }

    public Money ToMoney()
    {
        return Money.Create(FinalPrice, Currency);
    }

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return BasePrice;
        yield return DiscountAmount;
        yield return TaxAmount;
        yield return TaxRate;
        yield return TaxType;
        yield return Currency;
        yield return Quantity;
        yield return LineDiscountTotal;
        yield return LineTaxTotal;
        yield return TaxIncluded;
    }

    public override string ToString()
    {
        if (DiscountAmount == 0 && TaxAmount == 0)
            return $"{FinalPrice.ToString("N2", CultureInfo.InvariantCulture)} {Currency}";

        return $"{FinalPrice.ToString("N2", CultureInfo.InvariantCulture)} {Currency} " +
               $"(Base: {BasePrice.ToString("N2", CultureInfo.InvariantCulture)}, " +
               $"Discount: -{DiscountAmount.ToString("N2", CultureInfo.InvariantCulture)}, " +
               $"Tax: {(TaxIncluded ? "included " : "+")}{TaxAmount.ToString("N2", CultureInfo.InvariantCulture)})";
    }
}
