using Asp.Versioning.Builder;
using Microsoft.AspNetCore.Mvc;
using NetCommerce.Api.Endpoints.Common;
using NetCommerce.Basket.Application;
using NetCommerce.Kernel.AspNetCore;
using NetCommerce.Kernel.Core.Results;
using NetCommerce.Ordering.Application.Orders.Commands;
using Wolverine;

namespace NetCommerce.Api.Endpoints.Admin;

/// <summary>
///     Personal data requests (right to erasure). Admin-only on purpose: the
///     operator verifies the requester's identity and checks that no legal hold
///     applies before erasing, and the request is audited with the operator's
///     name and the reason. The customer's identity-provider account is
///     deleted separately in Keycloak.
/// </summary>
public class AdminCustomerDataEndpoints : IEndpointGroup
{
    public void MapEndpoints(IEndpointRouteBuilder app, ApiVersionSet versionSet)
    {
        var group = app.MapGroup("/api/admin/customers")
            .WithApiVersionSet(versionSet)
            .HasApiVersion(1.0)
            .WithTags("Admin Customer Data")
            .RequireAuthorization("AdminElevated")
            .RequireRateLimiting("AdminStrict");

        group.MapPost("{customerId:guid}/erase-personal-data", ErasePersonalData)
            .WithName("ErasePersonalData")
            .WithSummary("Erase a customer's personal data from orders, shipments and basket")
            .Produces<ErasePersonalDataResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict);
    }

    private static async Task<IResult> ErasePersonalData(
        Guid customerId,
        ErasePersonalDataRequest request,
        [FromServices] IMessageBus bus,
        [FromServices] IBasketRepository basketRepository,
        HttpContext httpContext,
        ILogger<AdminCustomerDataEndpoints> logger,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Reason))
            return Results.Problem(
                statusCode: StatusCodes.Status400BadRequest,
                title: "Reason is required",
                detail: "Record why the data is erased, e.g. the ticket of the customer's request.");

        var operatorName = httpContext.User.Identity?.Name ?? "Unknown";

        var result = await bus.InvokeAsync<Result<PersonalDataErasureResult>>(
            new ErasePersonalDataCommand(customerId, operatorName, request.Reason.Trim()),
            cancellationToken);

        if (result.IsFailure)
            return result.Error.ToHttpResult();

        // The basket lives in Redis and expires on its own; delete it now so
        // nothing personal outlives the request. A failure here is logged, not
        // fatal: the orders (the system of record) are already erased.
        var basketDeleted = false;
#pragma warning disable CA1031 // Best effort: the erasure above already committed
        try
        {
            basketDeleted = await basketRepository.DeleteBasketAsync(customerId.ToString(), cancellationToken);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Basket of customer {CustomerId} could not be deleted during erasure.", customerId);
        }
#pragma warning restore CA1031

        return Results.Ok(new ErasePersonalDataResponse(
            customerId,
            result.Value!.OrdersErased,
            basketDeleted,
            "Order data erased; shipment data is erased asynchronously. Delete the Keycloak account separately."));
    }
}

public record ErasePersonalDataRequest(string Reason);

public record ErasePersonalDataResponse(
    Guid CustomerId,
    int OrdersErased,
    bool BasketDeleted,
    string Message);
