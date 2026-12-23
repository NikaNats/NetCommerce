using Asp.Versioning.Builder;
using Microsoft.AspNetCore.Mvc;
using NetCommerce.Api.Endpoints.Common;
using NetCommerce.Api.Extensions;
using NetCommerce.Kernel.Application;
using NetCommerce.Kernel.AspNetCore;
using NetCommerce.Kernel.Core.Results;
using NetCommerce.Ordering.Application.Orders.Commands;
using NetCommerce.Ordering.Application.Orders.Queries;
using NetCommerce.Ordering.Domain.Orders;
using Wolverine;

namespace NetCommerce.Api.Endpoints.Ordering;

/// <summary>
///     Read side of the order API.
/// </summary>
/// <remarks>
/// <para>
///     Split into its own file rather than added to <c>OrderEndpoints</c>. That class
///     is the write side (create, cancel, ops), and this is a genuinely different
///     concern: it exists so the storefront can render an order page, which needs
///     the authoritative persisted state alongside the realtime stream.
/// </para>
/// <para>
///     Without it the storefront's REST reconciliation had no endpoint to call at
///     all, so a page could only ever show what the socket delivered — and the
///     socket is an accelerator, not the source of truth.
/// </para>
/// </remarks>
public static class OrderReadEndpoints
{
    public static void MapEndpoints(IEndpointRouteBuilder app, ApiVersionSet versionSet)
    {
        var group = app.MapGroup("/api/v{version:apiVersion}/orders")
            .WithApiVersionSet(versionSet)
            .HasApiVersion(1.0)
            .WithTags("Orders")
            .RequireRateLimiting("PerUser");

        // Deliberately separate from OrderEndpoints so the two maps of the same
        // group cannot silently disagree about version or rate-limit policy.
        group.MapGet("/{orderId:guid}", GetOrder)
            .WithName("GetOrder")
            .WithSummary("Get a single order")
            .WithDescription(
                "Returns the authoritative persisted state of an order. Used by the "
                + "storefront to reconcile against the realtime stream on load and reconnect.")
            .Produces<OrderResponse>(StatusCodes.Status200OK)
            .Produces<ProblemDetails>(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status403Forbidden)
            .RequireAuthorization("CustomerOnly");

        group.MapGet("/", GetMyOrders)
            .WithName("GetMyOrders")
            .WithSummary("List the caller's orders")
            .WithDescription("Returns the signed-in customer's own orders, newest first.")
            .Produces<PaginatedResponse<OrderSummaryDto>>()
            .Produces(StatusCodes.Status403Forbidden)
            .RequireAuthorization("CustomerOnly");

        // POST because the basket lines travel in the body; nothing is stored.
        group.MapPost("/quote", GetQuote)
            .WithName("GetOrderQuote")
            .WithSummary("Get the full price of an order before placing it")
            .Produces<OrderQuoteDto>()
            .Produces<ProblemDetails>(StatusCodes.Status400BadRequest)
            .Produces<ProblemDetails>(StatusCodes.Status409Conflict)
            .RequireAuthorization("CustomerOnly");
    }

    private static async Task<IResult> GetQuote(
        OrderQuoteRequest request,
        IMessageBus bus,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        if (!httpContext.User.TryGetCustomerId(out var customerId))
            return Results.Forbid();

        var result = await bus.InvokeAsync<Result<OrderQuoteDto>>(
            new GetOrderQuoteQuery(customerId, request.Items, request.Country, request.CouponCode),
            cancellationToken);
        return result.ToApiResult();
    }

    /// <summary>The customer comes from the token only, so nobody can list another customer's orders.</summary>
    private static async Task<IResult> GetMyOrders(
        IMessageBus bus,
        HttpContext httpContext,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken cancellationToken = default)
    {
        if (!httpContext.User.TryGetCustomerId(out var customerId))
            return Results.Forbid();

        var result = await bus.InvokeAsync<Result<PagedResult<OrderSummaryDto>>>(
            new GetCustomerOrdersQuery(customerId, page, pageSize),
            cancellationToken);

        return result.IsSuccess
            ? Results.Ok(PaginatedResponse<OrderSummaryDto>.From(result.Value))
            : result.ToApiResult();
    }

    /// <summary>
    ///     Returns one order, provided the caller owns it.
    /// </summary>
    /// <remarks>
    /// PEAA Service Layer: presentation extracts the caller identity from
    /// transport and dispatches to the application read API. Repository access,
    /// ownership enforcement, and DTO translation live in the handler —
    /// this endpoint never touches persistence.
    /// </remarks>
    private static async Task<IResult> GetOrder(
        Guid orderId,
        IMessageBus bus,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        // Fail CLOSED. A non-Guid subject is forbidden, never treated as
        // "no owner" — otherwise a malformed or absent claim could return
        // another customer's order. Sound because CreateOrder stamps
        // CustomerId from this same claim. Chain owned by
        // ClaimsPrincipalExtensions (sub -> user_id -> NameIdentifier).
        if (!httpContext.User.TryGetCustomerId(out var callerCustomerId))
        {
            return Results.Forbid();
        }

        var result = await bus.InvokeAsync<Result<OrderDetailsDto>>(
            new GetOrderByIdQuery(orderId, callerCustomerId),
            cancellationToken);

        if (!result.IsSuccess)
        {
            return OrderLookupResults.FromFailure(orderId, result.Error, httpContext);
        }

        var order = result.Value;
        return Results.Ok(new OrderResponse(
            order.Id,
            order.OrderNumber,
            order.Status,
            order.CreatedAt,
            order.PaidAt,
            order.ShippedAt,
            order.DeliveredAt,
            order.CancelledAt,
            order.CancellationReason,
            order.TotalAmount,
            order.Currency,
            order.ShippingAmount,
            order.Items,
            order.Carrier,
            order.TrackingNumber,
            order.RefundedAt,
            order.PartlyRefundedAmount,
            order.TaxAmount));
    }
}

/// <summary>
///     An order as the storefront sees it.
/// </summary>
/// <param name="Id">Order identity.</param>
/// <param name="OrderNumber">Human-facing reference.</param>
/// <param name="Status">
///     The PERSISTED <c>OrderStatus</c> enum, serialized as its numeric value.
/// </param>
/// <param name="CreatedAt">When the order was submitted.</param>
/// <param name="PaidAt">When payment settled, or null.</param>
/// <param name="ShippedAt">When it shipped, or null.</param>
/// <param name="DeliveredAt">When it was delivered, or null.</param>
/// <param name="CancelledAt">When it was cancelled, or null.</param>
/// <param name="CancellationReason">Why it was cancelled, or null.</param>
/// <param name="TotalAmount">The server-priced total actually charged.</param>
/// <param name="Currency">ISO currency of <paramref name="TotalAmount" />.</param>
/// <param name="ShippingAmount">Shipping fee included in <paramref name="TotalAmount" />.</param>
/// <param name="Items">What was ordered, as captured at checkout.</param>
/// <param name="Carrier">Who carries the parcel, or null before it ships.</param>
/// <param name="TrackingNumber">The courier's tracking number, or null before it ships.</param>
/// <param name="RefundedAt">When a shipped order was refunded in full, or null.</param>
/// <param name="PartlyRefundedAmount">Money already returned for some items or the delivery.</param>
/// <param name="TaxAmount">The VAT inside TotalAmount; zero while the shop was not a VAT payer.</param>
/// <remarks>
/// <para>
///     Deliberately minimal: no addresses and no payment identifiers. Every extra
///     field is one more piece of customer data exposed to a storefront render. TotalAmount/Currency are
///     the owner's own charged total (owner-checked above) — without them the
///     customer could never see the amount checkout actually charged.
/// </para>
/// <para>
///     <c>Status</c> is the persisted enum, NOT the saga's free-form push strings.
///     Those are a different vocabulary — the storefront maps this one with
///     mapOrderStatus and the realtime stream with mapRealtimeStatus, and conflating
///     them is a bug this type is shaped to prevent.
/// </para>
/// </remarks>
public record OrderResponse(
    Guid Id,
    string OrderNumber,
    OrderStatus Status,
    DateTime CreatedAt,
    DateTime? PaidAt,
    DateTime? ShippedAt,
    DateTime? DeliveredAt,
    DateTime? CancelledAt,
    string? CancellationReason,
    decimal TotalAmount = 0m,
    string? Currency = null,
    decimal ShippingAmount = 0m,
    IReadOnlyList<OrderLineDto>? Items = null,
    string? Carrier = null,
    string? TrackingNumber = null,
    DateTime? RefundedAt = null,
    decimal PartlyRefundedAmount = 0m,
    decimal TaxAmount = 0m);

public sealed record OrderQuoteRequest(List<OrderItemRequest> Items, string Country, string? CouponCode = null);
