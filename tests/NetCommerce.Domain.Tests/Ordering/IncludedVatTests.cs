using NetCommerce.Ordering.Infrastructure.Services;

namespace NetCommerce.Domain.Tests.Ordering;

/// <summary>Prices contain the VAT. Asking for it must never change what the customer pays.</summary>
public class IncludedVatTests
{
    private static readonly LocalTaxProvider VatPayer = new(new TaxTableOptions
    {
        VatRegistered = true,
        Rates = new Dictionary<string, decimal> { ["GE"] = 0.18m, ["DE"] = 0.19m },
        CategoryAdjustments = new Dictionary<string, decimal> { ["Books"] = 0m, ["Food"] = 0.5m }
    });

    [Theory]
    [InlineData(118, null, 18)]
    [InlineData(118, "Lamps", 18)]
    [InlineData(0.01, null, 0)]
    [InlineData(85, null, 12.97)]
    [InlineData(109, "food", 9)]
    [InlineData(100, "Books", 0)]
    public async Task Vat_IsThePartInsideThePrice(decimal price, string? category, double expected) =>
        (await VatPayer.GetTaxAsync(price, "ge", category, TestContext.Current.CancellationToken)).Amount
        .ShouldBe(Math.Round((decimal)expected, 2));

    [Theory]
    [InlineData("Germany", 19)]
    [InlineData(" de ", 19)]
    public async Task CountryDecidesTheRate(string country, decimal expected) =>
        (await VatPayer.GetTaxAsync(119m, country, null, TestContext.Current.CancellationToken)).Amount.ShouldBe(expected);

    [Theory]
    [InlineData(118)]
    [InlineData(0)]
    public async Task CountryWithoutARate_IsRefusedInsteadOfGuessed(decimal price)
    {
        (await VatPayer.GetTaxAsync(price, "JP", null, TestContext.Current.CancellationToken)).IsUnsupported.ShouldBeTrue();
        (await VatPayer.GetTaxAsync(price, " ", null, TestContext.Current.CancellationToken)).IsUnsupported.ShouldBeTrue();
    }

    [Fact]
    public async Task FreeItem_HasNoVat()
    {
        var tax = await VatPayer.GetTaxAsync(0m, "GE", null, TestContext.Current.CancellationToken);

        tax.IsUnsupported.ShouldBeFalse();
        tax.Amount.ShouldBe(0m);
    }
}
