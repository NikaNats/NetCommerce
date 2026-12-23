using System.Globalization;
using NetCommerce.Domain.Shared;

namespace NetCommerce.Domain.Tests.SharedKernel;

/// <summary>Half a tetri always rounds up, wherever an amount is made.</summary>
public class MoneyRoundingTests
{
    [Theory]
    [InlineData("0.125", "0.13")]
    [InlineData("0.135", "0.14")]
    [InlineData("2.345", "2.35")]
    [InlineData("2.344", "2.34")]
    public void EveryAmount_FollowsOneRule(string exact, string rounded)
    {
        var (amount, expected) = (decimal.Parse(exact, CultureInfo.InvariantCulture), decimal.Parse(rounded, CultureInfo.InvariantCulture));

        Money.Create(amount).Amount.ShouldBe(expected);
        Money.Create(1m).Multiply(amount).Amount.ShouldBe(expected);
        PriceBreakdown.CreateSimple(amount).BasePrice.ShouldBe(expected);
        CurrencyMinorUnits.ToMinorUnits(amount, "GEL").ShouldBe((long)(expected * 100));
    }
}
