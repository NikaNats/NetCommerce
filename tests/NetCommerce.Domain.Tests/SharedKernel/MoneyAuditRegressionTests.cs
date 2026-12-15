using NetCommerce.Domain.Shared;

namespace NetCommerce.Domain.Tests.SharedKernel;

/// <summary>
///     Regression tests for Money/PriceBreakdown invariants that the public
///     (deserialization) constructor and arithmetic previously bypassed.
/// </summary>
public class MoneyAuditRegressionTests
{
    [Fact]
    public void Money_JsonConstructor_NegativeAmount_ShouldThrow()
    {
        Should.Throw<ArgumentException>(() => new Money(-1m, "GEL"));
    }

    [Fact]
    public void Money_JsonConstructor_BlankCurrency_ShouldThrow()
    {
        Should.Throw<ArgumentException>(() => new Money(1m, "  "));
        Should.Throw<ArgumentException>(() => new Money(1m, null!));
    }

    [Fact]
    public void Money_JsonConstructor_LowercaseCurrency_ShouldNormalize()
    {
        new Money(1m, "gel").Currency.ShouldBe("GEL");
        Money.Zero("usd").Currency.ShouldBe("USD");
        Money.Zero("usd").ShouldBe(Money.Zero("USD"));
    }

    [Fact]
    public void Money_Multiply_NegativeMultiplier_ShouldThrow()
    {
        Should.Throw<ArgumentOutOfRangeException>(
            () => Money.Create(10m, "GEL").Multiply(-1m));
    }

    [Fact]
    public void Money_Subtract_BeyondBalance_ShouldThrow()
    {
        Should.Throw<InvalidOperationException>(
            () => Money.Create(5m, "GEL").Subtract(Money.Create(10m, "GEL")));
    }

    [Fact]
    public void PriceBreakdown_DiscountExceedsBasePrice_ShouldThrow()
    {
        // e.g. a misconfigured >100% coupon fraction reaching checkout.
        Should.Throw<ArgumentException>(() =>
            new PriceBreakdown(100m, 150m, 0m, 0m, "VAT", "GEL"));
    }

    [Fact]
    public void PriceBreakdown_LineDiscountExceedsLineBase_ShouldThrow()
    {
        Should.Throw<ArgumentException>(() =>
            PriceBreakdown.CreateFromLineTotals(
                basePrice: 10m, quantity: 2, lineDiscountTotal: 25m,
                lineTaxTotal: 0m, taxRate: 0m, taxType: "VAT", currency: "GEL"));
    }

    [Fact]
    public void PriceBreakdown_FullDiscountExactlyAtBase_ShouldBeAllowed()
    {
        var breakdown = PriceBreakdown.CreateFromLineTotals(
            basePrice: 10m, quantity: 2, lineDiscountTotal: 20m,
            lineTaxTotal: 0m, taxRate: 0m, taxType: "VAT", currency: "GEL");

        breakdown.LineTotal.ShouldBe(0m);
        breakdown.FinalPrice.ShouldBe(0m);
    }
}
