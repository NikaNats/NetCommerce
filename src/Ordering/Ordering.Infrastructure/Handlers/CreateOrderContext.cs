using NetCommerce.Domain.Shared;
using NetCommerce.Kernel.Core.Results;
using NetCommerce.Ordering.Application.Orders.Services;
using NetCommerce.Ordering.Domain.Orders;

namespace NetCommerce.Ordering.Infrastructure.Handlers;

/// <summary>
///     Everything <see cref="CreateOrderHandler"/> loads before it runs the business rules.
///     An error or an existing order id means loading stopped early.
/// </summary>
public sealed record CreateOrderContext(
    Dictionary<Guid, PriceSnapshot> PriceMap,
    Dictionary<Guid, PromotionResult> PromotionResults,
    Dictionary<Guid, TaxCalculationResult> TaxResults,
    Guid? ExistingOrderId,
    Error? CouponError = null,
    bool CouponFirstOrderOnly = false,
    ShippingQuote? ShippingQuote = null,
    decimal ShippingTax = 0m,
    Error? DestinationError = null)
{
    internal static CreateOrderContext Empty => new([], [], [], null);
}
