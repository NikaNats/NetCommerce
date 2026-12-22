using NetCommerce.Domain.Shared;
using NetCommerce.Finance.Infrastructure.Services;
using NetCommerce.Ordering.Domain.Orders;
using NetCommerce.Ordering.Infrastructure.Services;

namespace NetCommerce.Domain.Tests.AuditFixes;

public class RemainingAuditFixesTests
{
    [Theory]
    [InlineData("GE", "GE")]
    [InlineData(" ge ", "GE")]
    [InlineData("Georgia", "GE")]
    [InlineData("USA", "US")]
    [InlineData("UK", "GB")]
    [InlineData("jp", "JP")]
    public void CountryCodes_ShouldNormalizeToIso2(string input, string expected)
    {
        CountryCodes.TryNormalize(input, out var iso2).ShouldBeTrue();
        iso2.ShouldBe(expected);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Country")]
    [InlineData("XX")]
    [InlineData("N/A")]
    public void CountryCodes_ShouldRejectUnknownValues(string input)
    {
        CountryCodes.TryNormalize(input, out _).ShouldBeFalse();
    }

    [Fact]
    public void ShippingAddress_ShouldStoreIsoCodeForRecognisedCountry()
    {
        var address = ShippingAddress.Create("Nino", "Rustaveli 1", "Tbilisi", "", "georgia", "0108", "");
        address.Country.ShouldBe("GE");
    }

    [Fact]
    public async Task LocalTaxProvider_UnknownCountry_IsUnsupportedNotGeorgianVat()
    {
        var provider = new LocalTaxProvider(new TaxTableOptions { VatRegistered = true });

        var result = await provider.GetTaxAsync(100m, "JP", category: null);

        result.IsUnsupported.ShouldBeTrue();
        result.Amount.ShouldBe(0m);
    }

    [Theory]
    [InlineData("GE")]
    [InlineData("JP")]
    public async Task LocalTaxProvider_ShouldAddNoVat_UntilTheShopIsAVatPayer(string country)
    {
        var result = await new LocalTaxProvider(new TaxTableOptions()).GetTaxAsync(118m, country, category: null);

        result.IsUnsupported.ShouldBeFalse();
        result.Amount.ShouldBe(0m);
        result.Rate.ShouldBe(0m);
    }

    [Fact]
    public async Task LocalTaxProvider_KnownCountry_StillTaxes()
    {
        var result = await new LocalTaxProvider(new TaxTableOptions { VatRegistered = true }).GetTaxAsync(118m, "GE", category: null);

        result.IsUnsupported.ShouldBeFalse();
        result.Amount.ShouldBe(18m);
    }

    [Theory]
    [InlineData(10.50, "USD", 1050)]
    [InlineData(1000, "JPY", 1000)]
    [InlineData(5000, "KRW", 5000)]
    [InlineData(1.234, "KWD", 1230)]
    [InlineData(12.34, "GEL", 1234)]
    public void CurrencyMinorUnits_ShouldUseCurrencyExponent(decimal amount, string currency, long expected)
    {
        CurrencyMinorUnits.ToMinorUnits(amount, currency).ShouldBe(expected);
    }

    [Theory]
    [InlineData(1000, "JPY", 1000)]
    [InlineData(1050, "USD", 10.50)]
    public void CurrencyMinorUnits_FromMinorUnits_RoundTrips(long minor, string currency, decimal expected)
    {
        CurrencyMinorUnits.FromMinorUnits(minor, currency).ShouldBe(expected);
    }

    [Fact]
    public void CurrencyMinorUnits_ThreeDecimalCurrency_FromMinorUnits()
    {
        CurrencyMinorUnits.FromMinorUnits(1230, "KWD").ShouldBe(1.230m);
    }

    [Fact]
    public void DailyReconciliationScheduler_NextRun_IsTodayWhenHourNotReached()
    {
        var now = new DateTime(2026, 12, 20, 1, 30, 0, DateTimeKind.Utc);
        DailyReconciliationScheduler.NextRunUtc(now, 3).ShouldBe(new DateTime(2026, 12, 20, 3, 0, 0, DateTimeKind.Utc));
    }

    [Fact]
    public void DailyReconciliationScheduler_NextRun_IsTomorrowWhenHourPassed()
    {
        var now = new DateTime(2026, 12, 20, 3, 0, 0, DateTimeKind.Utc);
        DailyReconciliationScheduler.NextRunUtc(now, 3).ShouldBe(new DateTime(2026, 12, 21, 3, 0, 0, DateTimeKind.Utc));
    }
}
