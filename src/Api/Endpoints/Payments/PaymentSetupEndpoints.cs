using Asp.Versioning;
using Asp.Versioning.Builder;
using Microsoft.AspNetCore.Mvc;
using NetCommerce.Api.Extensions;
using NetCommerce.Kernel.AspNetCore;
using NetCommerce.Payments.Application.Gateways;

namespace NetCommerce.Api.Endpoints.Payments;

/// <summary>
///     Card setup for checkout. The storefront asks for a SetupIntent, the
///     browser confirms it with Stripe.js (which runs 3-D Secure while the
///     customer is present) and posts only the resulting <c>pm_</c> id with
///     the order. The saga later charges that card off-session.
/// </summary>
public class PaymentSetupEndpoints : IEndpointGroup
{
    public void MapEndpoints(IEndpointRouteBuilder app, ApiVersionSet versionSet)
    {
        var group = app.MapGroup("/api/v{version:apiVersion}/payments")
            .WithApiVersionSet(versionSet)
            .HasApiVersion(1.0)
            .WithTags("Payments")
            .RequireRateLimiting("PerUser");

        group.MapPost("/setup-intents", CreateSetupIntent)
            .WithName("CreatePaymentSetupIntent")
            .WithSummary("Start a card setup for checkout")
            .WithDescription("Creates a Stripe SetupIntent for the signed-in customer. The client secret is confirmed in the browser with Stripe.js (confirmCardSetup), which handles 3-D Secure.")
            .Produces<PaymentSetupResponse>(StatusCodes.Status200OK)
            .Produces<ProblemDetails>(StatusCodes.Status503ServiceUnavailable)
            .RequireAuthorization("CustomerOnly");
    }

    private static async Task<IResult> CreateSetupIntent(
        IPaymentSetupService setupService,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        if (!httpContext.User.TryGetCustomerId(out var customerId))
            return Results.Unauthorized();

        var result = await setupService.CreateSetupAsync(
            customerId,
            httpContext.User.TryGetEmail(),
            cancellationToken);

        if (!result.IsSuccess)
            return result.ToHttpResult(httpContext);

        return Results.Ok(new PaymentSetupResponse(result.Value.SetupIntentId, result.Value.ClientSecret));
    }
}

/// <summary>Named response for the AOT source-generated serializer.</summary>
public sealed record PaymentSetupResponse(string SetupIntentId, string ClientSecret);
