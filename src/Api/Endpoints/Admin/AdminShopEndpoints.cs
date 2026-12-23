using Asp.Versioning.Builder;
using Microsoft.AspNetCore.Mvc;
using NetCommerce.Api.Endpoints.Common;
using NetCommerce.Catalog.Application.Products.DTOs;
using NetCommerce.Catalog.Application.Products.Queries;
using NetCommerce.Kernel.Application;
using NetCommerce.Kernel.AspNetCore;
using NetCommerce.Kernel.Core.Results;
using NetCommerce.Ordering.Application.Orders.Commands;
using NetCommerce.Ordering.Application.Orders.Queries;
using NetCommerce.Ordering.Domain.Orders;
using Wolverine;

namespace NetCommerce.Api.Endpoints.Admin;

/// <summary>
///     Day-to-day shop work: see orders, ship them, refund returns, see unpublished products.
///     Repairing stuck orders lives in <see cref="AdminOrderRecoveryEndpoints"/>.
/// </summary>
public class AdminShopEndpoints : IEndpointGroup
{
    public void MapEndpoints(IEndpointRouteBuilder app, ApiVersionSet versionSet)
    {
        var group = app.MapGroup("/api/admin/shop")
            .WithApiVersionSet(versionSet)
            .HasApiVersion(1.0)
            .WithTags("Admin Shop")
            .RequireAuthorization("AdminOnly")
            .RequireRateLimiting("PerUser");

        group.MapGet("/orders", ListOrders)
            .WithName("AdminListOrders")
            .WithSummary("List all orders, newest first")
            .Produces<PaginatedResponse<OrderSummaryDto>>();

        group.MapGet("/orders/{orderId:guid}", GetOrder)
            .WithName("AdminGetOrder")
            .WithSummary("Get one order with its delivery address")
            .Produces<AdminOrderDetailsDto>()
            .Produces<ProblemDetails>(StatusCodes.Status404NotFound);

        group.MapPost("/orders/{orderId:guid}/ship", ShipOrder)
            .WithName("AdminShipOrder")
            .WithSummary("Mark a paid order as shipped with a tracking number")
            .Produces(StatusCodes.Status204NoContent)
            .Produces<ProblemDetails>(StatusCodes.Status409Conflict);

        group.MapPost("/orders/{orderId:guid}/deliver", DeliverOrder)
            .WithName("AdminDeliverOrder")
            .WithSummary("Mark a shipped order as delivered")
            .Produces(StatusCodes.Status204NoContent)
            .Produces<ProblemDetails>(StatusCodes.Status409Conflict);

        group.MapPost("/orders/{orderId:guid}/cancel", CancelOrder)
            .WithName("AdminCancelOrder")
            .WithSummary("Cancel an order that has not been shipped; a payment already taken is refunded")
            .Produces(StatusCodes.Status204NoContent)
            .Produces<ProblemDetails>(StatusCodes.Status409Conflict);

        group.MapPost("/orders/{orderId:guid}/refund", RefundOrder)
            .WithName("AdminRefundOrder")
            .WithSummary("Refund a shipped or delivered order in full")
            .Produces(StatusCodes.Status204NoContent)
            .Produces<ProblemDetails>(StatusCodes.Status409Conflict);

        group.MapPost("/orders/{orderId:guid}/partial-refund", RefundOrderItems)
            .WithName("AdminRefundOrderItems")
            .WithSummary("Refund some items of a paid order, its delivery fee, or both")
            .WithDescription("The refund is started here; the order shows its result once the payment provider confirms it.")
            .Produces(StatusCodes.Status204NoContent)
            .Produces<ProblemDetails>(StatusCodes.Status409Conflict);

        group.MapGet("/turnover", GetTurnover)
            .WithName("AdminGetTurnover")
            .WithSummary("Sales of the last twelve months against the VAT registration limit")
            .Produces<ShopTurnoverDto>();

        group.MapGet("/products", ListProducts)
            .WithName("AdminListProducts")
            .WithSummary("List products in every status")
            .Produces<PaginatedResponse<ProductListItemDto>>();

        group.MapGet("/products/{productId:guid}", GetProduct)
            .WithName("AdminGetProduct")
            .WithSummary("Get a product in any status")
            .Produces<ProductDto>()
            .Produces<ProblemDetails>(StatusCodes.Status404NotFound);
    }

    private static async Task<IResult> ListOrders(
        IMessageBus bus,
        [FromQuery] int? status = null,
        [FromQuery] string? search = null,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken cancellationToken = default)
    {
        var result = await bus.InvokeAsync<Result<PagedResult<OrderSummaryDto>>>(
            new GetShopOrdersQuery((OrderStatus?)status, search, page, pageSize), cancellationToken);
        return ToPage(result);
    }

    private static async Task<IResult> GetOrder(
        Guid orderId, IMessageBus bus, CancellationToken cancellationToken)
    {
        var result = await bus.InvokeAsync<Result<AdminOrderDetailsDto>>(
            new GetShopOrderQuery(orderId), cancellationToken);
        return result.ToApiResult();
    }

    private static async Task<IResult> ShipOrder(
        Guid orderId, ShipOrderRequest request, IMessageBus bus, CancellationToken cancellationToken)
    {
        var result = await bus.InvokeAsync<Result>(
            new ShipOrderManuallyCommand(orderId, request.TrackingNumber, request.Carrier), cancellationToken);
        return result.ToApiResult();
    }

    private static async Task<IResult> DeliverOrder(
        Guid orderId, IMessageBus bus, CancellationToken cancellationToken)
    {
        var result = await bus.InvokeAsync<Result>(new DeliverOrderCommand(orderId), cancellationToken);
        return result.ToApiResult();
    }

    private static async Task<IResult> CancelOrder(
        Guid orderId, CancelOrderRequest request, IMessageBus bus, CancellationToken cancellationToken)
    {
        var result = await bus.InvokeAsync<Result>(
            new CancelOrderCommand(orderId, request.Reason), cancellationToken);
        return result.ToApiResult();
    }

    private static async Task<IResult> RefundOrder(
        Guid orderId, RefundOrderRequest request, IMessageBus bus, CancellationToken cancellationToken)
    {
        var result = await bus.InvokeAsync<Result>(
            new RefundReturnedOrderCommand(orderId, request.Reason, request.Restock), cancellationToken);
        return result.ToApiResult();
    }

    private static async Task<IResult> RefundOrderItems(
        Guid orderId, RefundOrderItemsRequest request, IMessageBus bus, CancellationToken cancellationToken)
    {
        var result = await bus.InvokeAsync<Result>(
            new RefundOrderItemsCommand(
                orderId,
                request.RefundId,
                request.Items ?? [],
                request.IncludeShipping,
                request.Reason,
                request.Restock),
            cancellationToken);
        return result.ToApiResult();
    }

    private static async Task<IResult> GetTurnover(IMessageBus bus, CancellationToken cancellationToken)
    {
        var result = await bus.InvokeAsync<Result<ShopTurnoverDto>>(new GetShopTurnoverQuery(), cancellationToken);
        return result.ToApiResult();
    }

    private static async Task<IResult> ListProducts(
        IMessageBus bus,
        [FromQuery] string? search = null,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken cancellationToken = default)
    {
        var result = await bus.InvokeAsync<Result<PagedResult<ProductListItemDto>>>(
            new SearchProductsQuery(search, null, null, null, page, pageSize, IncludeUnpublished: true),
            cancellationToken);
        return ToPage(result);
    }

    private static async Task<IResult> GetProduct(
        Guid productId, IMessageBus bus, CancellationToken cancellationToken)
    {
        var result = await bus.InvokeAsync<Result<ProductDto>>(
            new GetProductByIdQuery(productId, IncludeUnpublished: true), cancellationToken);
        return result.ToApiResult();
    }

    private static IResult ToPage<T>(Result<PagedResult<T>> result) =>
        result.IsSuccess ? Results.Ok(PaginatedResponse<T>.From(result.Value)) : result.ToApiResult();
}

public sealed record ShipOrderRequest(string Carrier, string TrackingNumber);

public sealed record CancelOrderRequest(string Reason);

public sealed record RefundOrderRequest(string Reason, bool Restock = false);

/// <param name="RefundId">A new GUID per refund, so that a form sent twice refunds once.</param>
/// <param name="Reason">Why, for the shop's records.</param>
/// <param name="Items">Units to refund by product.</param>
/// <param name="IncludeShipping">Return the delivery fee as well.</param>
/// <param name="Restock">The items came back and can be sold again.</param>
public sealed record RefundOrderItemsRequest(
    Guid RefundId,
    string Reason,
    IReadOnlyList<RefundItemRequest>? Items = null,
    bool IncludeShipping = false,
    bool Restock = false);
