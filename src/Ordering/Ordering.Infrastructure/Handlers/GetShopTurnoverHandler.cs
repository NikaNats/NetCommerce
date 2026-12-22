using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using NetCommerce.Kernel.Core.Results;
using NetCommerce.Ordering.Application.Orders.Queries;
using NetCommerce.Ordering.Domain.Orders;
using NetCommerce.Ordering.Infrastructure.Persistence;
using NetCommerce.Ordering.Infrastructure.Services;
using Wolverine.Attributes;

namespace NetCommerce.Ordering.Infrastructure.Handlers;

/// <summary>Sales of the last twelve months, measured against the VAT registration limit.</summary>
[WolverineHandler]
[NonTransactional]
public static class GetShopTurnoverHandler
{
    private const string Currency = "GEL";
    private const decimal WarningAmount = 80_000m;
    private const decimal RegistrationAmount = 100_000m;

    public static async Task<Result<ShopTurnoverDto>> HandleAsync(
        GetShopTurnoverQuery _,
        OrderingDbContext db,
        IOptions<TaxTableOptions> tax,
        CancellationToken cancellationToken)
    {
        var from = DateTime.UtcNow.AddMonths(-12);
        var sold = db.Orders
            .AsNoTracking()
            .Where(o => o.PaidAt >= from
                && o.RefundedAt == null
                && o.Status != OrderStatus.Cancelled
                && o.TotalAmount.Currency == Currency);

        var paid = await sold.SumAsync(o => o.TotalAmount.Amount, cancellationToken);
        var refunded = await sold
            .SelectMany(o => o.Refunds)
            .Where(r => r.Status == OrderRefundStatus.Completed)
            .SumAsync(r => r.Amount, cancellationToken);

        return new ShopTurnoverDto(
            paid - refunded, Currency, from, tax.Value.VatRegistered, WarningAmount, RegistrationAmount);
    }
}
