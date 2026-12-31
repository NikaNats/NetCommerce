using Asp.Versioning;
using Asp.Versioning.Builder; // Required for ApiVersionSet
using Microsoft.AspNetCore.Mvc;
using NetCommerce.Api.Endpoints.Common;
using NetCommerce.Api.Extensions;
using NetCommerce.Kernel.AspNetCore;
using NetCommerce.Ordering.Application.Orders.Commands;
using NetCommerce.Ordering.Application.Orders.Queries;
using NetCommerce.Domain.Shared;
using NetCommerce.Payments.Application.Gateways;
using NetCommerce.Kernel.Core.Results;
using Wolverine;

namespace NetCommerce.Api.Endpoints.Ordering;

public class OrderEndpoints : IEndpointGroup
{
    public void MapEndpoints(IEndpointRouteBuilder app, ApiVersionSet versionSet)
    {
        var group = app.MapGroup("/api/v{version:apiVersion}/orders")
            .WithApiVersionSet(versionSet) // <--- THIS IS CRITICAL
            .HasApiVersion(1.0)            // Specify which versions this group supports
            .WithTags("Orders")
            .WithDescription("Submit and manage orders")
            .RequireRateLimiting("PerUser");

        group.MapPost("/", CreateOrder)
            .WithName("CreateOrder")
            .WithSummary("Create a new order")
            .WithDescription("Creates a new order and returns the order identifier.")
            .Produces(StatusCodes.Status201Created)
            .Produces<ProblemDetails>(StatusCodes.Status400BadRequest)
            .Produces<ValidationProblemDetails>(StatusCodes.Status422UnprocessableEntity)
            .Produces<ProblemDetails>(StatusCodes.Status503ServiceUnavailable)
            .AddEndpointFilter<IdempotencyFilter>()
            .RequireAuthorization("CustomerOnly");

        group.MapGet("/manual-intervention", GetStuckSagas)
            .WithName("GetStuckSagas")
            .WithSummary("Get orders requiring manual intervention")
            .WithDescription("Returns all sagas in ManualInterventionRequired state (refund failed, requires ops team review).")
            .Produces<StuckSagasResponse>(StatusCodes.Status200OK)
            .RequireAuthorization("AdminOnly");

        group.MapDelete("/{orderId:guid}", CancelOrder)
            .WithName("CancelOrder")
            .WithSummary("Cancel an order")
            .WithDescription("Cancels the order and stops the running fulfillment saga (releases inventory, refunds if already paid). Only the owning customer may cancel.")
            .Produces(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound)
            .Produces<ProblemDetails>(StatusCodes.Status400BadRequest)
            .RequireAuthorization("CustomerOnly");
    }

    private static async Task<IResult> CreateOrder(
        CreateOrderCommand command,
        IMessageBus bus,
        IPaymentSetupService cards,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        // Identity attribution: the order's customer ALWAYS comes from the
        // authenticated JWT subject — never from the request body. Accepting a
        // client-supplied CustomerId would let any customer create (and, via
        // idempotency scoping, read) orders under another customer's identity.
        // Chain owned by ClaimsPrincipalExtensions.
        if (!httpContext.User.TryGetCustomerId(out var customerId))
        {
            return Results.Unauthorized();
        }

        // The confirmation and status emails go to the account's own address
        // and greet the account's own name. Both used to come from the request
        // body, so a caller could have the shop mail any address with any
        // text. Without an email claim no customer email is sent.
        command = command with
        {
            CustomerId = customerId,
            CustomerEmail = httpContext.User.TryGetEmail() ?? string.Empty,
            CustomerName = httpContext.User.TryGetDisplayName()
                ?? command.ShippingAddress?.RecipientName
                ?? string.Empty
        };

        // Before the order exists: an order holds stock, so it must come with a card that can pay.
        var card = await cards.VerifySavedCardAsync(customerId, command.PaymentMethod, cancellationToken);
        if (!card.IsSuccess) return card.ToApiResult();

        var result = await bus.InvokeAsync<Result<Guid>>(command, cancellationToken);

        if (!result.IsSuccess) return result.ToApiResult();

        return ApiResults.CreatedAt(httpContext, "orders", result.Value);
    }

    private static async Task<IResult> GetStuckSagas(
        IMessageBus bus,
        CancellationToken cancellationToken)
    {
        // PEAA Service Layer + Gateway: saga state lives in Wolverine's own
        // store table (an external resource). The read goes through the
        // application query and its gateway — never raw SQL in presentation.
        var result = await bus.InvokeAsync<Result<IReadOnlyList<StuckSagaInfoDto>>>(
            new GetStuckSagasQuery(),
            cancellationToken);

        if (!result.IsSuccess)
            return result.Error.ToHttpResult();

        var dtos = result.Value
            .Select(s => new StuckSagaDto(
                s.OrderId,
                s.OrderNumber,
                s.PaymentTransactionId,
                s.RefundFailureReason,
                s.StuckSince,
                Money.Create(s.Amount, s.Currency)))
            .ToList();

        return Results.Ok(new StuckSagasResponse(
            dtos.Count,
            dtos));
    }

    private static async Task<IResult> CancelOrder(
        Guid orderId,
        string? reason,
        IMessageBus bus,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        // Ownership check stays at the edge (transport identity), but the owner
        // lookup itself goes through the Service Layer — no DbContext in
        // presentation. Fail closed: non-Guid subject or mismatch is forbidden.
        // Chain owned by ClaimsPrincipalExtensions (sub -> user_id ->
        // NameIdentifier): previously user_id was missing here, so callers on
        // the deployment's own token shape could create but never cancel.
        if (!httpContext.User.TryGetCustomerId(out var callerCustomerId))
        {
            return Results.Forbid();
        }

        var ownerResult = await bus.InvokeAsync<Result<Guid>>(
            new GetOrderOwnerQuery(orderId),
            cancellationToken);

        if (!ownerResult.IsSuccess)
        {
            return OrderLookupResults.FromFailure(orderId, ownerResult.Error, httpContext);
        }

        if (ownerResult.Value != callerCustomerId)
        {
            return Results.Forbid();
        }

        var result = await bus.InvokeAsync<Result>(
            string.IsNullOrWhiteSpace(reason)
                ? new CancelOrderCommand(orderId, "Cancelled by customer.", ShowReasonToCustomer: false)
                : new CancelOrderCommand(orderId, reason),
            cancellationToken);

        if (!result.IsSuccess)
            return result.ToApiResult();

        return Results.Ok(new CancelOrderResponse(orderId, "Order cancelled."));
    }
}

public sealed record StuckSagasResponse(
    int Count,
    List<StuckSagaDto> Sagas);

public sealed record CancelOrderResponse(Guid Id, string Message);

public sealed record StuckSagaDto(
    Guid OrderId,
    string OrderNumber,
    string PaymentTransactionId,
    string RefundFailureReason,
    DateTime StuckSince,
    Money Amount);
