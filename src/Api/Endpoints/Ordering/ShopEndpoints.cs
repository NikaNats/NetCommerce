using Asp.Versioning.Builder;
using Microsoft.Extensions.Options;
using NetCommerce.Domain.Shared;
using NetCommerce.Ordering.Infrastructure.BackgroundJobs;
using NetCommerce.Ordering.Infrastructure.Notifications;
using NetCommerce.Ordering.Infrastructure.Services;

namespace NetCommerce.Api.Endpoints.Ordering;

/// <summary>Public facts about the shop, so that the site shows what the API actually applies.</summary>
public class ShopEndpoints : IEndpointGroup
{
    public void MapEndpoints(IEndpointRouteBuilder app, ApiVersionSet versionSet) =>
        app.MapGroup("/api/v{version:apiVersion}/shop")
            .WithApiVersionSet(versionSet)
            .HasApiVersion(1.0)
            .WithTags("Shop")
            .MapGet("/", GetShop)
            .WithName("GetShop")
            .WithSummary("Get the seller, the delivery countries and whether prices include VAT")
            .Produces<ShopResponse>()
            .AllowAnonymous();

    private static IResult GetShop(
        IShippingQuoteService shipping,
        IOptions<TaxTableOptions> tax,
        IOptions<SellerOptions> seller,
        IOptions<PersonalDataRetentionOptions> retention) =>
        Results.Ok(new ShopResponse(
            tax.Value.VatRegistered,
            shipping.DeliveryCountries,
            retention.Value.Years,
            new SellerResponse(
                seller.Value.LegalName,
                seller.Value.IdentificationNumber,
                seller.Value.Address,
                seller.Value.Email,
                seller.Value.Phone)));
}

/// <param name="VatRegistered">Prices include VAT. While false the shop must not mention VAT.</param>
/// <param name="DeliveryCountries">ISO codes of the countries orders can be sent to.</param>
/// <param name="RetentionYears">Calendar years that closed orders keep personal data.</param>
/// <param name="Seller">The company the customer buys from.</param>
public sealed record ShopResponse(
    bool VatRegistered,
    IReadOnlyList<string> DeliveryCountries,
    int RetentionYears,
    SellerResponse Seller);

public sealed record SellerResponse(
    string LegalName,
    string IdentificationNumber,
    string Address,
    string Email,
    string Phone);
