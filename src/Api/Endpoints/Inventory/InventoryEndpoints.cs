using Asp.Versioning.Builder; // Required for ApiVersionSet
using Microsoft.AspNetCore.Mvc;
using NetCommerce.Api.Endpoints.Catalog;
using NetCommerce.Api.Endpoints.Common;
using NetCommerce.Kernel.AspNetCore;
using NetCommerce.Inventory.Application.Stock.Commands;
using NetCommerce.Inventory.Application.Stock.Queries;
using NetCommerce.Kernel.Core.Results;
using Wolverine;

namespace NetCommerce.Api.Endpoints.Inventory;

public class InventoryEndpoints : IEndpointGroup
{
    private const int MaxProductsPerRequest = 100;

    public void MapEndpoints(IEndpointRouteBuilder app, ApiVersionSet versionSet)
    {
        var group = app.MapGroup("/api/v{version:apiVersion}/inventory")
            .WithApiVersionSet(versionSet) // <--- THIS IS CRITICAL
            .HasApiVersion(1.0)            // Specify which versions this group supports
            .WithTags("Inventory");

        group.MapGet("/product/{productId:guid}", GetByProductId)
            .WithName("GetStockByProductId")
            .WithSummary("Get stock by product ID")
            .AllowAnonymous();

        group.MapGet("/products", GetByProductIds)
            .WithName("GetStockByProductIds")
            .WithSummary("Get the availability of up to 100 products")
            .WithDescription("Repeat `id` for each product. Products without a stock record are left out.")
            .Produces<IReadOnlyList<ProductAvailabilityDto>>()
            .Produces<ProblemDetails>(StatusCodes.Status400BadRequest)
            .AllowAnonymous();

        group.MapGet("/low-stock", GetLowStockItems)
            .WithName("GetLowStockItems")
            .WithSummary("Get low stock items")
            // The list covers the whole shop, not one vendor.
            .RequireAuthorization("AdminOnly");

        group.MapPost("/", CreateStock)
            .WithName("CreateStock")
            .WithSummary("Create stock record for a product")
            .RequireAuthorization("VendorOnly");

        group.MapPatch("/{stockId:guid}/quantity", UpdateQuantity)
            .WithName("UpdateStockQuantity")
            .WithSummary("Update stock quantity")
            .RequireAuthorization("VendorOnly");

        // Reserve, confirm and release change stock directly (confirm deducts it for good).
        // Checkout never calls them over HTTP: the saga runs the same handlers in-process.
        // They exist for operations and load tests, so only an admin may call them.
        group.MapPost("/reserve", ReserveStock)
            .WithName("ReserveStock")
            .WithSummary("Reserve stock for an order (15-minute hold)")
            .RequireAuthorization("AdminOnly");

        group.MapPost("/products/{productId:guid}/reservations/{reservationId:guid}/confirm", ConfirmReservation)
            .WithName("ConfirmStockReservation")
            .WithSummary("Confirm a stock reservation")
            .RequireAuthorization("AdminOnly");

        group.MapPost("/products/{productId:guid}/reservations/{reservationId:guid}/release", ReleaseReservation)
            .WithName("ReleaseStockReservation")
            .WithSummary("Release a stock reservation")
            .RequireAuthorization("AdminOnly");
    }

    private static async Task<IResult> GetByProductId(
        Guid productId,
        IMessageBus bus,
        CancellationToken cancellationToken)
    {
        var query = new GetStockByProductIdQuery(productId);
        var result = await bus.InvokeAsync<Result<StockDto>>(query, cancellationToken);
        return result.ToApiResult();
    }

    private static async Task<IResult> GetByProductIds(
        [FromQuery] Guid[] id,
        IMessageBus bus,
        CancellationToken cancellationToken)
    {
        if (id.Length > MaxProductsPerRequest)
            return ApiResults.BadRequest($"At most {MaxProductsPerRequest} products can be requested at once.");

        var query = new GetStockByProductIdsQuery(id);
        var result = await bus.InvokeAsync<Result<IReadOnlyList<StockDto>>>(query, cancellationToken);
        if (!result.IsSuccess) return result.ToApiResult();

        return Results.Ok(result.Value
            .Select(s => new ProductAvailabilityDto(s.ProductId, s.AvailableQuantity, s.IsLowStock))
            .ToList());
    }

    private static async Task<IResult> GetLowStockItems(
        IMessageBus bus,
        CancellationToken cancellationToken)
    {
        var query = new GetLowStockItemsQuery();
        var result = await bus.InvokeAsync<Result<IReadOnlyList<StockDto>>>(query, cancellationToken);
        return result.ToApiResult();
    }

    private static async Task<IResult> CreateStock(
        CreateStockCommand command,
        HttpContext httpContext,
        IMessageBus bus,
        CancellationToken cancellationToken)
    {
        if (await ProductOwnership.DenyUnlessManagerAsync(command.ProductId, httpContext, bus, cancellationToken) is { } denied)
            return denied;

        var result = await bus.InvokeAsync<Result<Guid>>(command, cancellationToken);
        return result.IsSuccess
            ? Results.Created(
                ApiResults.LocationOf(httpContext, $"inventory/product/{command.ProductId}"),
                new CreatedResponse(result.Value))
            : result.ToApiResult();
    }

    private static async Task<IResult> UpdateQuantity(
        Guid stockId,
        UpdateStockQuantityRequest request,
        HttpContext httpContext,
        IMessageBus bus,
        CancellationToken cancellationToken)
    {
        var product = await bus.InvokeAsync<Result<StockProduct>>(new GetStockProductQuery(stockId), cancellationToken);
        if (!product.IsSuccess)
            return product.ToApiResult();

        if (await ProductOwnership.DenyUnlessManagerAsync(product.Value!.ProductId, httpContext, bus, cancellationToken) is { } denied)
            return denied;

        var command = new UpdateStockQuantityCommand(stockId, request.QuantityDelta, request.Reason);
        var result = await bus.InvokeAsync<Result>(command, cancellationToken);
        return result.ToApiResult();
    }

    private static async Task<IResult> ReserveStock(
        ReserveStockCommand command,
        IMessageBus bus,
        CancellationToken cancellationToken)
    {
        var result = await bus.InvokeAsync<Result<Guid>>(command, cancellationToken);
        return result.ToApiResult();
    }

    private static async Task<IResult> ConfirmReservation(
        Guid productId,
        Guid reservationId,
        IMessageBus bus,
        CancellationToken cancellationToken)
    {
        var command = new ConfirmReservationCommand(productId, reservationId);
        var result = await bus.InvokeAsync<Result>(command, cancellationToken);
        return result.ToApiResult();
    }

    private static async Task<IResult> ReleaseReservation(
        Guid productId,
        Guid reservationId,
        IMessageBus bus,
        CancellationToken cancellationToken)
    {
        var command = new ReleaseReservationCommand(productId, reservationId);
        var result = await bus.InvokeAsync<Result>(command, cancellationToken);
        return result.ToApiResult();
    }
}

public record UpdateStockQuantityRequest(int QuantityDelta, string Reason);
