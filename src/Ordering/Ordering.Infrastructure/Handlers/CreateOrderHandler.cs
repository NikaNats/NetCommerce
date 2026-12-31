using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NetCommerce.Domain.Shared;
using NetCommerce.Domain.Shared.Events;
using NetCommerce.Kernel.Core.Results;
using NetCommerce.Ordering.Application.Orders;
using NetCommerce.Ordering.Application.Orders.Commands;
using NetCommerce.Ordering.Application.Orders.Services;
using NetCommerce.Ordering.Domain.Orders;
using NetCommerce.Ordering.Infrastructure.Persistence;
using NetCommerce.Ordering.Infrastructure.Persistence.Configurations;
using Npgsql;
using Wolverine;
using Wolverine.Attributes;

namespace NetCommerce.Ordering.Infrastructure.Handlers;

/// <summary>
///     Places an order. Wolverine runs it in two phases: <see cref="LoadAsync"/> gathers
///     prices, promotions, taxes and the shipping quote; <see cref="Handle"/> applies the
///     rules, saves the order and starts fulfilment.
/// </summary>
[WolverineHandler]
public static class CreateOrderHandler
{
    private const int MaxPaymentMethodLength = 255;

    /// <summary>
    ///     An unpaid order holds stock for free, so one customer can have only a few at a time.
    /// </summary>
    public const int MaxUnpaidOrders = 5;

    public static async Task<CreateOrderContext> LoadAsync(
        CreateOrderCommand command,
        OrderingDbContext db,
        IPriceLookupService priceLookup,
        IPromotionEngine promotionEngine,
        ITaxProvider taxProvider,
        IShippingQuoteService shippingQuotes,
        ILogger<CreateOrderCommand> logger,
        CancellationToken cancellationToken)
    {
        var existingOrderId = await FindExistingOrderIdAsync(command, db, cancellationToken);
        if (existingOrderId is not null)
        {
            logger.LogWarning(
                "Duplicate order request detected for key {Key}. Will return existing OrderId {OrderId}.",
                command.IdempotencyKey, existingOrderId);
            return CreateOrderContext.Empty with { ExistingOrderId = existingOrderId };
        }

        // Handle validates the same input again and reports the error to the client.
        var consolidation = OrderItemConsolidator.Consolidate(command.Items);
        if (consolidation.IsFailure || command.ShippingAddress is null)
            return CreateOrderContext.Empty;

        var (couponError, couponFirstOrderOnly) =
            await ValidateCouponAsync(command, db, promotionEngine, cancellationToken);
        if (couponError is not null)
            return CreateOrderContext.Empty with { CouponError = couponError };

        // Tax rates, shipping rates and courier APIs all key on the ISO country code.
        if (!CountryCodes.TryNormalize(command.ShippingAddress.Country, out var country))
        {
            return CreateOrderContext.Empty with { DestinationError = OrderErrors.DestinationInvalid() };
        }

        var items = consolidation.Value;
        var prices = await priceLookup.GetPricesAsync(items.Select(i => i.ProductId), cancellationToken);
        var promotions = new Dictionary<Guid, PromotionResult>();
        var taxes = new Dictionary<Guid, TaxCalculationResult>();
        var merchandiseTotal = 0m;

        // Handle reports products without a price as not found.
        var pricedItems = items.Where(i => prices.ContainsKey(i.ProductId)).ToList();

        foreach (var item in pricedItems)
        {
            var product = prices[item.ProductId];
            var unitPrice = product.Price.Amount;

            var promotion = await promotionEngine.CalculateDiscountAsync(
                item.ProductId, unitPrice, item.Quantity, command.CustomerId, command.CouponCode, cancellationToken);
            var lineTotal = (unitPrice * item.Quantity) - promotion.DiscountAmount;

            var tax = await taxProvider.GetTaxAsync(lineTotal, country, product.Category, cancellationToken);
            if (tax.IsUnsupported)
            {
                return CreateOrderContext.Empty with
                {
                    DestinationError = OrderErrors.DestinationUnsupported(country)
                };
            }

            promotions[item.ProductId] = promotion;
            taxes[item.ProductId] = tax;
            merchandiseTotal += lineTotal;
        }

        ShippingQuote? shippingQuote = null;
        var shippingTax = 0m;
        if (pricedItems.Count > 0)
        {
            var currency = prices[pricedItems[0].ProductId].Price.Currency;
            var weightKg = pricedItems.Sum(i => prices[i.ProductId].WeightKg * i.Quantity);

            shippingQuote = await shippingQuotes.QuoteAsync(
                new ShippingQuoteRequest(country, weightKg, Money.Create(Math.Max(merchandiseTotal, 0m), currency)),
                cancellationToken);

            if (shippingQuote.CountryNotServed)
            {
                return CreateOrderContext.Empty with
                {
                    DestinationError = OrderErrors.DestinationUnsupported(country)
                };
            }

            // The delivery fee is part of the taxable amount (Tax Code of Georgia, article 164.4).
            if (shippingQuote.Cost is { Amount: > 0 } fee)
                shippingTax = (await taxProvider.GetTaxAsync(fee.Amount, country, null, cancellationToken)).Amount;
        }

        return new CreateOrderContext(
            prices, promotions, taxes, null,
            CouponFirstOrderOnly: couponFirstOrderOnly,
            ShippingQuote: shippingQuote,
            ShippingTax: shippingTax);
    }

    public static async Task<Result<Guid>> Handle(
        CreateOrderCommand command,
        CreateOrderContext context,
        OrderingDbContext db,
        IMessageBus messageBus,
        ILogger<CreateOrderCommand> logger,
        CancellationToken cancellationToken)
    {
        if (context.ExistingOrderId.HasValue)
            return context.ExistingOrderId.Value;

        var inputError = FindInputError(command, context);
        if (inputError is not null)
            return Result.Failure<Guid>(inputError);

        var orderResult = OrderItemConsolidator.Consolidate(command.Items)
            .Bind(items => BuildOrder(command, context, items, logger));
        if (orderResult.IsFailure)
            return Result.Failure<Guid>(orderResult.Error);

        var order = orderResult.Value;

        if (command.ExpectedTotal is { } expectedTotal && expectedTotal != order.TotalAmount.Amount)
        {
            return Result.Failure<Guid>(OrderErrors.TotalChanged(
                expectedTotal, order.TotalAmount.Amount, order.TotalAmount.Currency));
        }

        if (await HasTooManyUnpaidOrdersAsync(command.CustomerId, db, cancellationToken))
        {
            // The order that reached the limit may be this one, sent twice at the same moment.
            return await FindExistingOrderIdAsync(command, db, cancellationToken) is { } sameOrderId
                ? sameOrderId
                : Result.Failure<Guid>(OrderErrors.TooManyUnpaid(MaxUnpaidOrders));
        }

        try
        {
            // Save now, not in the pipeline's later SaveChanges, so that a
            // concurrent duplicate fails here, where it can be recovered.
            db.Orders.Add(order);
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (OrderHandlerHelpers.IsUniqueViolation(ex))
        {
            // Left tracked, the pipeline would retry this insert and fail again.
            db.Entry(order).State = EntityState.Detached;
            return await RecoverFromDuplicateAsync(command, db, ex, logger, cancellationToken);
        }

        // Commits together with the insert above (the pipeline owns the transaction), so an
        // order can never exist without its fulfilment. The saga reserves the stock
        // immediately and owns the cancellation window.
        await messageBus.PublishAsync(OrderFulfillmentStart.ForOrder(order));
        await messageBus.PublishAsync(new OrderPlacedIntegrationEvent(
            order.Id, order.OrderNumber, command.CustomerEmail, command.CustomerName, order.TotalAmount, order.Language));

        logger.LogInformation(
            "Order {OrderId} created for customer {CustomerId} with total {Total}. Idempotency key: {Key}",
            order.Id, command.CustomerId, order.TotalAmount, command.IdempotencyKey);

        return order.Id;
    }

    private static async Task<bool> HasTooManyUnpaidOrdersAsync(
        Guid customerId,
        OrderingDbContext db,
        CancellationToken cancellationToken)
    {
        // Held until the pipeline commits, so that orders sent at the same moment are counted
        // one after another.
        if (db.Database.IsNpgsql())
        {
            await db.Database.ExecuteSqlAsync(
                $"SELECT pg_advisory_xact_lock(hashtextextended({"unpaid-orders:" + customerId}, 0))", cancellationToken);
        }

        var unpaid = await db.Orders
            .AsNoTracking()
            .CountAsync(o => o.CustomerId == customerId
                && (o.Status == OrderStatus.Submitted
                    || o.Status == OrderStatus.AwaitingValidation
                    || o.Status == OrderStatus.StockConfirmed)
                && !o.IsShadowOrder, cancellationToken);

        return unpaid >= MaxUnpaidOrders;
    }

    /// <summary>
    ///     Always scoped by customer: a key-only lookup could return another customer's order.
    /// </summary>
    private static async Task<Guid?> FindExistingOrderIdAsync(
        CreateOrderCommand command,
        OrderingDbContext db,
        CancellationToken cancellationToken) =>
        await db.Orders
            .AsNoTracking()
            .Where(o => o.IdempotencyKey == command.IdempotencyKey && o.CustomerId == command.CustomerId)
            .Select(o => (Guid?)o.Id)
            .FirstOrDefaultAsync(cancellationToken);

    /// <summary>
    ///     Returns a client-facing error when the coupon is unknown, or is first-order-only and
    ///     the customer already has an order that was not cancelled.
    /// </summary>
    private static async Task<(Error? Error, bool FirstOrderOnly)> ValidateCouponAsync(
        CreateOrderCommand command,
        OrderingDbContext db,
        IPromotionEngine promotionEngine,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(command.CouponCode))
            return (null, false);

        var code = command.CouponCode.Trim();
        var coupon = promotionEngine.ValidateCoupon(code);

        if (!coupon.IsKnown)
            return (OrderErrors.CouponUnknown(code), false);

        if (!coupon.FirstOrderOnly)
            return (null, false);

        var hasEarlierOrder = await db.Orders
            .AsNoTracking()
            .AnyAsync(o => o.CustomerId == command.CustomerId
                && o.Status != OrderStatus.Cancelled
                && !o.IsShadowOrder, cancellationToken);

        return (hasEarlierOrder ? OrderErrors.CouponFirstOrderOnly(code) : null, true);
    }

    private static Error? FindInputError(CreateOrderCommand command, CreateOrderContext context)
    {
        if (context.CouponError is not null)
            return context.CouponError;

        if (context.DestinationError is not null)
            return context.DestinationError;

        if (string.IsNullOrWhiteSpace(command.IdempotencyKey))
            return Error.Validation("IdempotencyKey is required.");

        if (command.ShippingAddress is null || command.BillingAddress is null)
            return Error.Validation("Shipping and billing addresses are required.");

        // The saga charges this token after the grace period, so a placeholder
        // such as "card" would only fail once the order is already placed.
        return IsPaymentMethodToken(command.PaymentMethod)
            ? null
            : Error.Validation("A card payment method (Stripe pm_ token) is required to place the order.");
    }

    private static bool IsPaymentMethodToken(string? paymentMethod)
    {
        var token = paymentMethod?.Trim() ?? string.Empty;
        return token.StartsWith("pm_", StringComparison.Ordinal) && token.Length <= MaxPaymentMethodLength;
    }

    /// <summary>Also prices the quote (<see cref="GetOrderQuoteHandler"/>), so both always agree.</summary>
    internal static Result<Order> BuildOrder(
        CreateOrderCommand command,
        CreateOrderContext context,
        List<OrderItemRequest> items,
        ILogger logger)
    {
        try
        {
            var order = Order.Create(
                command.CustomerId, ToShippingAddress(command.ShippingAddress), command.IdempotencyKey);
            order.SetBillingAddress(ToBillingAddress(command.BillingAddress));

            foreach (var item in items)
            {
                var added = AddItem(order, item, context, logger);
                if (added.IsFailure)
                    return Result.Failure<Order>(added.Error);
            }

            if (context.ShippingQuote is not { IsAvailable: true } quote)
            {
                return Result.Failure<Order>(OrderErrors.ShippingUnavailable(context.ShippingQuote?.UnavailableReason));
            }

            order.SetShippingCost(quote.Cost!, context.ShippingTax);
            order.SetPaymentMethod(command.PaymentMethod);
            order.SetCustomerContact(command.CustomerEmail, command.CustomerName);
            order.SetLanguage(command.Language);

            if (!string.IsNullOrWhiteSpace(command.CouponCode))
                order.ApplyCoupon(command.CouponCode, context.CouponFirstOrderOnly);

            return order;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            // Domain guards on customer input (addresses, one currency per order).
            logger.LogInformation(ex, "Order rejected for customer {CustomerId}: {Reason}", command.CustomerId, ex.Message);
            return Result.Failure<Order>(Error.Validation(ex.Message));
        }
    }

    private static Result AddItem(Order order, OrderItemRequest item, CreateOrderContext context, ILogger logger)
    {
        if (!context.PriceMap.TryGetValue(item.ProductId, out var product))
            return Result.Failure(Error.NotFound("Product", item.ProductId));

        var unitPrice = product.Price.Amount;

        // The customer must not pay a price that changed after they filled the cart.
        if (item.ExpectedPrice is { } expectedPrice && unitPrice != expectedPrice)
        {
            logger.LogWarning(
                "Price guard triggered for product {ProductId}: expected {Expected}, actual {Actual}",
                item.ProductId, expectedPrice, unitPrice);

            return Result.Failure(OrderErrors.PriceChanged(
                product.Name, expectedPrice, unitPrice, product.Price.Currency));
        }

        var tax = context.TaxResults[item.ProductId];

        // Line totals, not unit values: dividing first would lose pennies.
        var priceBreakdown = PriceBreakdown.CreateFromLineTotals(
            unitPrice,
            item.Quantity,
            lineDiscountTotal: context.PromotionResults[item.ProductId].DiscountAmount,
            lineTaxTotal: tax.Amount,
            tax.Rate,
            tax.Type,
            product.Price.Currency,
            taxIncluded: true);

        logger.LogInformation(
            "Pricing calculated for {Product}: Base={Base}, Discount={Discount}, Tax={Tax}, Final={Final}",
            product.Name,
            priceBreakdown.BasePrice,
            priceBreakdown.DiscountAmount,
            priceBreakdown.TaxAmount,
            priceBreakdown.FinalPrice);

        order.AddItem(
            item.ProductId,
            product.Name,
            Money.Create(priceBreakdown.FinalPrice, product.Price.Currency),
            item.Quantity,
            product.WeightKg,
            priceBreakdown,
            product.Sku);

        return Result.Success();
    }

    /// <summary>
    ///     A concurrent request won the race. Either it used this customer's first-order
    ///     coupon, or it placed this same order, whose id is then returned.
    /// </summary>
    private static async Task<Result<Guid>> RecoverFromDuplicateAsync(
        CreateOrderCommand command,
        OrderingDbContext db,
        DbUpdateException exception,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        if (exception.InnerException is PostgresException { ConstraintName: OrderConfiguration.FirstOrderCouponIndexName })
            return Result.Failure<Guid>(OrderErrors.CouponFirstOrderOnly(command.CouponCode));

        var existingOrderId = await FindExistingOrderIdAsync(command, db, cancellationToken);
        if (existingOrderId is null)
        {
            logger.LogError(
                "Unique constraint hit for idempotency key {Key} but no matching order is visible.",
                command.IdempotencyKey);
            return Result.Failure<Guid>(Error.Conflict("Duplicate order request is being processed. Please retry."));
        }

        logger.LogWarning(
            "Unique constraint hit for idempotency key {Key}. Returning existing OrderId {OrderId}.",
            command.IdempotencyKey, existingOrderId);
        return existingOrderId.Value;
    }

    private static ShippingAddress ToShippingAddress(AddressDto address) => ShippingAddress.Create(
        address.RecipientName,
        address.Street,
        address.City,
        address.State,
        address.Country,
        address.PostalCode,
        address.PhoneNumber);

    private static BillingAddress ToBillingAddress(AddressDto address) => BillingAddress.Create(
        address.RecipientName,
        address.Street,
        address.City,
        address.State,
        address.Country,
        address.PostalCode);
}
