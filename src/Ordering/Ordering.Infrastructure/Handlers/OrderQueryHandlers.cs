#nullable enable
using Microsoft.EntityFrameworkCore;
using NetCommerce.Kernel.Application;
using NetCommerce.Kernel.Core.Results;
using NetCommerce.Ordering.Application.Orders.Commands;
using NetCommerce.Ordering.Application.Orders.Queries;
using NetCommerce.Ordering.Application.Orders.Services;
using NetCommerce.Ordering.Domain.Orders;
using NetCommerce.Ordering.Infrastructure.Persistence;
using Wolverine.Attributes;

namespace NetCommerce.Ordering.Infrastructure.Handlers;

/// <summary>
///     Service Layer read handlers: repository access + ownership + DTO translation.
///     Presentation dispatches these via the bus and never touches persistence.
/// </summary>
[WolverineHandler]
[NonTransactional]
public static class GetOrderByIdHandler
{
    public static async Task<Result<OrderDetailsDto>> HandleAsync(
        GetOrderByIdQuery query,
        IOrderRepository orders,
        CancellationToken cancellationToken)
    {
        var order = await orders.GetByIdAsync(query.OrderId, cancellationToken);

        if (order is null)
            return Result.Failure<OrderDetailsDto>(
                Error.NotFound("Order", query.OrderId));

        // Fail closed: owner mismatch is forbidden, never "not found".
        if (order.CustomerId != query.RequestorCustomerId)
            return Result.Failure<OrderDetailsDto>(
                Error.Forbidden("Only the owning customer may read this order."));

        return order.ToDetailsDto() with
        {
            // Reasons from the saga and the payment provider are technical; only the shop sees them.
            CancellationReason = order.ShowCancellationReason ? order.CancellationReason : null
        };
    }
}

/// <summary>The signed-in customer's own orders.</summary>
[WolverineHandler]
[NonTransactional]
public static class GetCustomerOrdersHandler
{
    public static async Task<Result<PagedResult<OrderSummaryDto>>> HandleAsync(
        GetCustomerOrdersQuery query,
        OrderingDbContext db,
        CancellationToken cancellationToken) =>
        await db.Orders
            .Where(o => o.CustomerId == query.CustomerId)
            .ToSummaryPageAsync(query.PageNumber, query.PageSize, cancellationToken);
}

/// <summary>Every order, for the shop's own staff.</summary>
[WolverineHandler]
[NonTransactional]
public static class GetShopOrdersHandler
{
    public static async Task<Result<PagedResult<OrderSummaryDto>>> HandleAsync(
        GetShopOrdersQuery query,
        OrderingDbContext db,
        CancellationToken cancellationToken)
    {
        IQueryable<Order> orders = db.Orders;

        if (query.Status is { } status)
            orders = orders.Where(o => o.Status == status);

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
#pragma warning disable CA1304, CA1311, CA1862 // Translated to SQL lower(); culture does not apply
            var term = query.Search.Trim().ToLower();
            orders = orders.Where(o =>
                o.OrderNumber.ToLower().Contains(term)
                || o.CustomerName!.ToLower().Contains(term)
                || o.CustomerEmail!.ToLower().Contains(term));
#pragma warning restore CA1304, CA1311, CA1862
        }

        return await orders.ToSummaryPageAsync(query.PageNumber, query.PageSize, cancellationToken);
    }
}

/// <summary>One order with its delivery address, for the shop's own staff.</summary>
[WolverineHandler]
[NonTransactional]
public static class GetShopOrderHandler
{
    public static async Task<Result<AdminOrderDetailsDto>> HandleAsync(
        GetShopOrderQuery query,
        IOrderRepository orders,
        CancellationToken cancellationToken)
    {
        var order = await orders.GetByIdAsync(query.OrderId, cancellationToken);
        if (order is null)
            return Result.Failure<AdminOrderDetailsDto>(Error.NotFound("Order", query.OrderId));

        var address = order.ShippingAddress;
        return new AdminOrderDetailsDto(
            order.ToDetailsDto(),
            order.CustomerName,
            order.CustomerEmail,
            new AddressDto(
                address.Street,
                address.City,
                address.State,
                address.PostalCode,
                address.Country,
                address.RecipientName,
                address.Phone),
            order.Notes,
            order.PaymentTransactionId,
            order.Refunds
                .OrderBy(r => r.CreatedAt)
                .Select(r => new OrderRefundDto(r.Id, r.Amount, r.Status, r.Reason, r.FailureReason, r.CreatedAt))
                .ToList(),
            order.RefundableShipping);
    }
}

internal static class OrderProjections
{
    private const int MaxPageSize = 100;

    public static OrderDetailsDto ToDetailsDto(this Order order) => new(
        order.Id,
        order.OrderNumber,
        order.Status,
        order.CreatedAt,
        order.PaidAt,
        order.ShippedAt,
        order.DeliveredAt,
        order.CancelledAt,
        order.CancellationReason,
        order.TotalAmount?.Amount ?? 0m,
        order.TotalAmount?.Currency,
        order.ShippingCost?.Amount ?? 0m,
        order.Items
            .Select(i => new OrderLineDto(i.ProductId, i.AppliedTitle, i.Quantity, i.AppliedPrice.Amount, order.RefundedQuantity(i.ProductId)))
            .ToList(),
        order.Carrier,
        order.TrackingNumber,
        order.RefundedAt,
        order.PartlyRefundedAmount,
        order.TaxAmount);

    /// <summary>One page of <paramref name="orders"/>, newest first.</summary>
    public static async Task<PagedResult<OrderSummaryDto>> ToSummaryPageAsync(
        this IQueryable<Order> orders,
        int pageNumber,
        int pageSize,
        CancellationToken cancellationToken)
    {
        var page = new PagedRequest(Math.Max(1, pageNumber), Math.Clamp(pageSize, 1, MaxPageSize));

        var totalCount = await orders.CountAsync(cancellationToken);

        var items = await orders
            .AsNoTracking()
            .OrderByDescending(o => o.CreatedAt)
            .ThenBy(o => o.Id)
            .Skip(page.Skip)
            .Take(page.PageSize)
            .Select(o => new OrderSummaryDto(
                o.Id,
                o.OrderNumber,
                o.Status,
                o.CreatedAt,
                o.TotalAmount.Amount,
                o.TotalAmount.Currency,
                o.Items.Sum(i => i.Quantity),
                o.CustomerName,
                o.RefundedAt))
            .ToListAsync(cancellationToken);

        return PagedResult<OrderSummaryDto>.Create(items, totalCount, page.PageNumber, page.PageSize);
    }
}

[WolverineHandler]
[NonTransactional]
public static class GetOrderOwnerHandler
{
    public static async Task<Result<Guid>> HandleAsync(
        GetOrderOwnerQuery query,
        OrderingDbContext db,
        CancellationToken cancellationToken)
    {
        var customerId = await db.Orders
            .Where(o => o.Id == query.OrderId)
            .Select(o => (Guid?)o.CustomerId)
            .FirstOrDefaultAsync(cancellationToken);

        return customerId is { } owner
            ? owner
            : Result.Failure<Guid>(Error.NotFound("Order", query.OrderId));
    }
}

[WolverineHandler]
[NonTransactional]
public static class GetStuckSagasHandler
{
    public static async Task<Result<IReadOnlyList<StuckSagaInfoDto>>> HandleAsync(
        GetStuckSagasQuery _,
        ISagaStateGateway sagas,
        CancellationToken cancellationToken)
    {
        var rows = await sagas.GetStuckSagasAsync(cancellationToken);
        return Result.Success(rows);
    }
}
