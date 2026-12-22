using Microsoft.Extensions.Logging;
using NetCommerce.Domain.Shared;
using NetCommerce.Kernel.Core.Results;
using NetCommerce.Ordering.Application.Orders.Commands;
using NetCommerce.Ordering.Application.Orders.Queries;
using NetCommerce.Ordering.Application.Orders.Services;
using NetCommerce.Ordering.Domain.Orders;
using NetCommerce.Ordering.Infrastructure.Persistence;
using Wolverine.Attributes;

namespace NetCommerce.Ordering.Infrastructure.Handlers;

/// <summary>
///     Builds the order exactly as <see cref="CreateOrderHandler"/> would, but does not save
///     it, so the quoted total is the total that gets charged.
/// </summary>
[WolverineHandler]
[NonTransactional]
public static class GetOrderQuoteHandler
{
    public static async Task<Result<OrderQuoteDto>> HandleAsync(
        GetOrderQuoteQuery query,
        OrderingDbContext db,
        IPriceLookupService priceLookup,
        IPromotionEngine promotionEngine,
        ITaxProvider taxProvider,
        IShippingQuoteService shippingQuotes,
        ILogger<CreateOrderCommand> logger,
        CancellationToken cancellationToken)
    {
        // Only the country affects the price; the rest of the address is not known yet.
        var address = new AddressDto("-", "-", "-", "-", query.Country, "-", "-");
        var draft = new CreateOrderCommand(
            query.CustomerId, string.Empty, string.Empty, query.Items, address, address,
            PaymentMethod: "quote", IdempotencyKey: $"quote-{Guid.NewGuid():N}", query.CouponCode);

        var context = await CreateOrderHandler.LoadAsync(
            draft, db, priceLookup, promotionEngine, taxProvider, shippingQuotes, logger, cancellationToken);

        if ((context.CouponError ?? context.DestinationError) is { } error)
            return Result.Failure<OrderQuoteDto>(Error.Validation(error));

        return OrderItemConsolidator.Consolidate(draft.Items)
            .Bind(items => CreateOrderHandler.BuildOrder(draft, context, items, logger))
            .Bind(order => Result.Success(ToQuote(order)));
    }

    private static OrderQuoteDto ToQuote(Order order) => new(
        order.ShippingCost.Amount,
        order.Items.Sum(i => i.TaxAmount),
        order.Items.Sum(i => i.DiscountAmount),
        order.TotalAmount.Amount,
        order.TotalAmount.Currency);
}
