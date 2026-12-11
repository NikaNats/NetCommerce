using Asp.Versioning.Builder; // Required for ApiVersionSet
using NetCommerce.Kernel.AspNetCore;
using NetCommerce.Inventory.Application.Stock.Commands;
using NetCommerce.Inventory.Application.Stock.Queries;
using NetCommerce.Kernel.Core.Results;
using Wolverine;

namespace NetCommerce.Api.Endpoints.Inventory;

public class InventoryEndpoints : IEndpointGroup
{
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

        group.MapGet("/low-stock", GetLowStockItems)
            .WithName("GetLowStockItems")
            .WithSummary("Get low stock items")
            .RequireAuthorization("VendorOnly");

        group.MapPost("/", CreateStock)
            .WithName("CreateStock")
            .WithSummary("Create stock record for a product")
            .RequireAuthorization("VendorOnly");

        group.MapPatch("/{stockId:guid}/quantity", UpdateQuantity)
            .WithName("UpdateStockQuantity")
            .WithSummary("Update stock quantity")
            .RequireAuthorization("VendorOnly");

        // SECURITY: reserve/confirm/release mutate stock (confirm permanently deducts).
        // The customer checkout flow never calls these over HTTP (the saga invokes the
        // inventory handlers in-process); they exist for ops/load tooling. Bare
        // RequireAuthorization() let ANY authenticated principal (incl. a minted
        // client_credentials token) drain stock or release others' reservations.
        // VendorOnly matches CreateStock/UpdateQuantity above; load suites authenticate
        // via their all-roles test handler, so they are unaffected.
        group.MapPost("/reserve", ReserveStock)
            .WithName("ReserveStock")
            .WithSummary("Reserve stock for an order (15-minute hold)")
            .RequireAuthorization("VendorOnly");

        group.MapPost("/products/{productId:guid}/reservations/{reservationId:guid}/confirm", ConfirmReservation)
            .WithName("ConfirmStockReservation")
            .WithSummary("Confirm a stock reservation")
            .RequireAuthorization("VendorOnly");

        group.MapPost("/products/{productId:guid}/reservations/{reservationId:guid}/release", ReleaseReservation)
            .WithName("ReleaseStockReservation")
            .WithSummary("Release a stock reservation")
            .RequireAuthorization("VendorOnly");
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
        IMessageBus bus,
        CancellationToken cancellationToken)
    {
        var result = await bus.InvokeAsync<Result<Guid>>(command, cancellationToken);
        return result.ToCreatedResult();
    }

    private static async Task<IResult> UpdateQuantity(
        Guid stockId,
        UpdateStockQuantityRequest request,
        IMessageBus bus,
        CancellationToken cancellationToken)
    {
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
