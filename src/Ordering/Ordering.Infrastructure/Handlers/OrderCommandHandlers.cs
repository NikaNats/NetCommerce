using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NetCommerce.Ordering.Application.Orders.Commands;
using NetCommerce.Ordering.Application.Orders.Services;
using NetCommerce.Ordering.Domain.Orders;
using NetCommerce.Ordering.Infrastructure.Persistence;
using NetCommerce.Ordering.Infrastructure.Persistence.Configurations;
using NetCommerce.Domain.Shared;
using NetCommerce.Domain.Shared.Events;
using NetCommerce.Kernel.Core.Results;
using Npgsql;
using Wolverine;
using Wolverine.Attributes;

using NetCommerce.Ordering.Infrastructure.Notifications;

namespace NetCommerce.Ordering.Infrastructure.Handlers;

/// <summary>
///     Context data loaded during the LoadAsync phase of the compound handler.
///     Contains all pre-fetched data needed for order creation business logic.
/// </summary>
public sealed record CreateOrderContext(
    Dictionary<Guid, PriceSnapshot> PriceMap,
    Dictionary<Guid, PromotionResult> PromotionResults,
    Dictionary<Guid, TaxCalculationResult> TaxResults,
    Guid? ExistingOrderId,
    string? CouponError = null,
    bool CouponFirstOrderOnly = false,
    ShippingQuote? ShippingQuote = null,
    string? DestinationError = null);

/// <summary>
///     Wolverine Compound Handler for CreateOrderCommand implementing Triple-Pass Pricing Pattern.
///
///     This handler is split into two phases per Wolverine best practices:
///     1. LoadAsync - Infrastructure concerns: DB queries, external service calls
///     2. Handle - Pure business logic: Validation, domain object creation, event publishing
///
///     Benefits:
///     - LoadAsync is mockable for unit tests (just return test data)
///     - Handle is a pure function - deterministic, easy to test
///     - Clear separation of I/O from business logic (A-Frame Architecture)
/// </summary>
[WolverineHandler]
public static class CreateOrderHandler
{
    /// <summary>
    ///     PHASE 1: Load all required data from infrastructure.
    ///     This method handles all async I/O operations:
    ///     - Idempotency check
    ///     - Price lookup from Catalog
    ///     - Promotion calculations
    ///     - Tax calculations
    /// </summary>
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
        // Idempotency check, scoped to the requesting customer.
        // The DB unique index is composite (IdempotencyKey, CustomerId), so a
        // key-only lookup could return ANOTHER customer's order id (IDOR):
        // the caller would then receive a foreign OrderId. Always scope by CustomerId.
        var existingOrder = await db.Orders
            .AsNoTracking()
            .Select(o => new { o.Id, o.IdempotencyKey, o.CustomerId })
            .FirstOrDefaultAsync(o => o.IdempotencyKey == command.IdempotencyKey
                && o.CustomerId == command.CustomerId, cancellationToken);

        if (existingOrder is not null)
        {
            logger.LogWarning(
                "Duplicate order request detected for key {Key}. Will return existing OrderId {OrderId}.",
                command.IdempotencyKey,
                existingOrder.Id);

            return new CreateOrderContext([], [], [], existingOrder.Id);
        }

        // Consolidate duplicate product lines BEFORE pricing. Pricing and
        // totals are keyed by ProductId below, so unconsolidated duplicates
        // overwrote each other's promotion/tax results and then merged in
        // Order.AddItem at the first line's (wrong-line) unit price —
        // e.g. lines of qty 1 and qty 9 at 10% off charged 10 units at the
        // qty-9 line's discount spread over qty 1. Invalid item shapes
        // (empty list, non-positive quantity) short-circuit here; Handle
        // re-validates and returns the client-visible validation failure.
        var (mergedItems, consolidationError, _) = ConsolidateItems(command.Items);
        if (consolidationError is not null || command.ShippingAddress is null)
            return new CreateOrderContext([], [], [], null);

        // Coupon gate, before any pricing. An unknown code used to fall
        // through to NoDiscount: the customer was charged full price for an
        // order they placed believing the discount applied. First-order-only
        // codes (FIRSTORDER, 25%) were redeemable on every order.
        var (couponError, couponFirstOrderOnly) = await ValidateCouponAsync(command, db, promotionEngine, cancellationToken);
        if (couponError is not null)
            return new CreateOrderContext([], [], [], null, couponError);

        // Destination gate: tax rates, shipping rates and courier APIs all key
        // on the ISO country code. Free text used to reach them unchanged (and
        // was then taxed at the Georgian rate).
        if (!CountryCodes.TryNormalize(command.ShippingAddress?.Country, out var destinationCountry))
        {
            return new CreateOrderContext([], [], [], null,
                DestinationError: "Shipping country must be a valid ISO 3166 country code (for example GE).");
        }

        // PASS 1: Fetch RAW prices from Catalog (Source of Truth)
        var productIds = mergedItems.Select(x => x.ProductId).Distinct();
        var priceMap = await priceLookup.GetPricesAsync(productIds, cancellationToken);

        // PASS 2 & 3: Pre-calculate promotions and taxes for each item
        var promotionResults = new Dictionary<Guid, PromotionResult>();
        var taxResults = new Dictionary<Guid, TaxCalculationResult>();

        foreach (var item in mergedItems)
        {
            if (!priceMap.TryGetValue(item.ProductId, out var catalogMeta))
                continue; // Will be caught in Handle phase

            var basePrice = catalogMeta.Price.Amount;

            // PASS 2: Apply Promotions & Discounts
            var promotionResult = await promotionEngine.CalculateDiscountAsync(
                item.ProductId,
                basePrice,
                item.Quantity,
                command.CustomerId,
                command.CouponCode,
                cancellationToken);
            promotionResults[item.ProductId] = promotionResult;

            var subTotal = (basePrice * item.Quantity) - promotionResult.DiscountAmount;

            // PASS 3: Calculate Taxes based on Shipping Address
            var taxResult = await taxProvider.GetTaxAsync(
                subTotal,
                destinationCountry,
                catalogMeta.Category,
                cancellationToken);
            taxResults[item.ProductId] = taxResult;

            if (taxResult.IsUnsupported)
            {
                return new CreateOrderContext([], [], [], null,
                    DestinationError: $"We cannot deliver to country '{destinationCountry}' yet.");
            }
        }

        // PASS 4: Shipping fee, charged to the customer as part of the total.
        // Quoted on the post-discount merchandise total (free-shipping
        // thresholds) and the snapshotted item weights.
        ShippingQuote? shippingQuote = null;
        var priced = mergedItems.Where(i => priceMap.ContainsKey(i.ProductId)).ToList();
        if (priced.Count > 0)
        {
            var currency = priceMap[priced[0].ProductId].Price.Currency;
            var merchandise = priced.Sum(i =>
                (priceMap[i.ProductId].Price.Amount * i.Quantity) - promotionResults[i.ProductId].DiscountAmount);
            var weight = priced.Sum(i => priceMap[i.ProductId].WeightKg * i.Quantity);

            shippingQuote = await shippingQuotes.QuoteAsync(
                new ShippingQuoteRequest(
                    destinationCountry,
                    weight,
                    Money.Create(Math.Max(merchandise, 0m), currency)),
                cancellationToken);
        }

        return new CreateOrderContext(
            priceMap, promotionResults, taxResults, null,
            CouponFirstOrderOnly: couponFirstOrderOnly,
            ShippingQuote: shippingQuote);
    }

    /// <summary>
    ///     PHASE 2: Pure business logic - no async, no I/O.
    ///     This method is deterministic and easily unit testable.
    ///     Returns a tuple of (Result, CascadingMessage) per Wolverine conventions.
    /// </summary>
    public static async Task<Result<Guid>> Handle(
        CreateOrderCommand command,
        CreateOrderContext context,
        OrderingDbContext db,
        IMessageBus messageBus,
        ILogger<CreateOrderCommand> logger,
        CancellationToken cancellationToken)
    {
        // Handle idempotency - return existing order if already created
        if (context.ExistingOrderId.HasValue)
            return Result.Success(context.ExistingOrderId.Value);

        if (context.CouponError is not null)
            return Result.Failure<Guid>(Error.Validation(context.CouponError));

        if (context.DestinationError is not null)
            return Result.Failure<Guid>(Error.Validation(context.DestinationError));

        // Validate idempotency key
        if (string.IsNullOrWhiteSpace(command.IdempotencyKey))
            return Result.Failure<Guid>(Error.Validation("IdempotencyKey is required."));

        // Structural validation: an empty order (zero total entering the
        // fulfilment saga) and non-positive quantities previously reached
        // PriceBreakdown/OrderItem constructors as unhandled exceptions
        // (HTTP 500) instead of a client-visible validation failure.
        if (command.ShippingAddress is null || command.BillingAddress is null)
            return Result.Failure<Guid>(Error.Validation("Shipping and billing addresses are required."));

        // The fulfilment saga charges this token after the grace period. A
        // missing/placeholder value ("card") previously reached Stripe as no
        // payment method at all, so every production order failed payment.
        if (!IsPaymentMethodToken(command.PaymentMethod))
            return Result.Failure<Guid>(Error.Validation(
                "A card payment method (Stripe pm_ token) is required to place the order."));

        var (mergedItems, validationError, conflictError) = ConsolidateItems(command.Items);
        if (conflictError is not null)
            return Result.Failure<Guid>(Error.Conflict(conflictError));

        if (validationError is not null)
            return Result.Failure<Guid>(Error.Validation(validationError));

        // Domain value objects validate customer input (address fields, one
        // currency per order) by throwing. Those exceptions previously escaped
        // as HTTP 500s at checkout; they are client errors, so report them as
        // validation failures and persist nothing.
        Order order;
        try
        {
            var shippingAddress = ShippingAddress.Create(
                command.ShippingAddress.RecipientName,
                command.ShippingAddress.Street,
                command.ShippingAddress.City,
                command.ShippingAddress.State,
                command.ShippingAddress.Country,
                command.ShippingAddress.PostalCode,
                command.ShippingAddress.PhoneNumber);

            order = Order.Create(
                command.CustomerId,
                shippingAddress,
                command.IdempotencyKey);

            var billingAddress = BillingAddress.Create(
                command.BillingAddress.RecipientName,
                command.BillingAddress.Street,
                command.BillingAddress.City,
                command.BillingAddress.State,
                command.BillingAddress.Country,
                command.BillingAddress.PostalCode);
            order.SetBillingAddress(billingAddress);

            foreach (var item in mergedItems)
            {
                if (!context.PriceMap.TryGetValue(item.ProductId, out var catalogMeta))
                    return Result.Failure<Guid>(Error.NotFound("Product", item.ProductId));

                var basePrice = catalogMeta.Price.Amount;

                // Server-side price guard: Detect price changes between cart and checkout
                if (item.ExpectedPrice.HasValue && basePrice != item.ExpectedPrice.Value)
                {
                    logger.LogWarning(
                        "Price guard triggered for product {ProductId}: expected {Expected}, actual {Actual}",
                        item.ProductId,
                        item.ExpectedPrice.Value,
                        basePrice);

                    return Result.Failure<Guid>(Error.Conflict(
                        $"Price for {catalogMeta.Name} has changed. Expected {item.ExpectedPrice.Value:C}, but current price is {basePrice:C}. Please review your cart."));
                }

                var promotionResult = context.PromotionResults[item.ProductId];
                var taxResult = context.TaxResults[item.ProductId];

                // 2025 Elite Refinement: Store LINE TOTALS to avoid penny variance from division
                var priceBreakdown = PriceBreakdown.CreateFromLineTotals(
                    basePrice,
                    item.Quantity,
                    lineDiscountTotal: promotionResult.DiscountAmount,
                    lineTaxTotal: taxResult.Amount,
                    taxResult.Rate,
                    taxResult.Type,
                    catalogMeta.Price.Currency);

                var finalUnitPrice = Money.Create(priceBreakdown.FinalPrice, catalogMeta.Price.Currency);

                logger.LogInformation(
                    "Pricing calculated for {Product}: Base={Base}, Discount={Discount}, Tax={Tax}, Final={Final}",
                    catalogMeta.Name,
                    priceBreakdown.BasePrice,
                    priceBreakdown.DiscountAmount,
                    priceBreakdown.TaxAmount,
                    priceBreakdown.FinalPrice);

                order.AddItem(
                    item.ProductId,
                    catalogMeta.Name,
                    finalUnitPrice,
                    item.Quantity,
                    catalogMeta.WeightKg,
                    priceBreakdown,
                    catalogMeta.Sku);
            }

            if (context.ShippingQuote is not { IsAvailable: true } quote)
                return Result.Failure<Guid>(Error.Validation(
                    context.ShippingQuote?.UnavailableReason ?? "Shipping could not be quoted for this order."));

            order.SetShippingCost(quote.Cost!);
            order.SetPaymentMethod(command.PaymentMethod);
            order.SetCustomerContact(command.CustomerEmail, command.CustomerName);

            if (!string.IsNullOrWhiteSpace(command.CouponCode))
                order.ApplyCoupon(command.CouponCode, context.CouponFirstOrderOnly);
        }
        catch (ArgumentException ex)
        {
            logger.LogInformation(ex, "Order rejected for customer {CustomerId}: {Reason}", command.CustomerId, ex.Message);
            return Result.Failure<Guid>(Error.Validation(ex.Message));
        }
        catch (InvalidOperationException ex)
        {
            logger.LogInformation(ex, "Order rejected for customer {CustomerId}: {Reason}", command.CustomerId, ex.Message);
            return Result.Failure<Guid>(Error.Validation(ex.Message));
        }

        try
        {
            db.Orders.Add(order);

            // Force the insert inside the handler (mirroring CreateShadowOrderHandler):
            // without it the insert happened in the pipeline's post-handler
            // SaveChanges, where a concurrent duplicate's UniqueViolation could
            // not be caught here — the catch below was dead code and the loser
            // of the race got a 500/DLQ instead of the existing order id.
            await db.SaveChangesAsync(cancellationToken);

            // Start fulfilment NOW, in the same outbox transaction. The saga
            // reserves stock immediately and runs the single 5-minute
            // cancellation window itself (GracePeriodTimeout). Previously the
            // saga only started after a separate 5-minute wait on the order
            // row, so stock was unreserved for the first 5-6 minutes and the
            // customer then waited another 5 inside the saga.
            await messageBus.PublishAsync(OrderFulfillmentStart.ForOrder(order));

            // Publish OrderPlacedIntegrationEvent via Wolverine Outbox
            await messageBus.PublishAsync(new OrderPlacedIntegrationEvent(
                order.Id,
                order.OrderNumber,
                command.CustomerEmail,
                command.CustomerName,
                order.TotalAmount));

            logger.LogInformation(
                "Order {OrderId} created for customer {CustomerId} with total {Total}. Idempotency key: {Key}",
                order.Id, command.CustomerId, order.TotalAmount, command.IdempotencyKey);

            return order.Id;
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            // Detach the failed insert: leaving it tracked makes the pipeline's
            // post-handler SaveChanges retry it and poison the message even
            // though this path recovers by returning the existing order.
            db.Entry(order).State = EntityState.Detached;

            // A concurrent checkout already redeemed this customer's
            // first-order coupon (the application check raced).
            if (ex.InnerException is PostgresException { ConstraintName: OrderConfiguration.FirstOrderCouponIndexName })
            {
                return Result.Failure<Guid>(Error.Validation(
                    $"Coupon code '{command.CouponCode}' is only valid on your first order."));
            }

            // The composite unique index (IdempotencyKey, CustomerId) guarantees
            // the conflicting row belongs to THIS customer — still scope the
            // lookup defensively and handle the race where it is not yet visible.
            var duplicate = await db.Orders.AsNoTracking()
                .FirstOrDefaultAsync(o => o.IdempotencyKey == command.IdempotencyKey
                    && o.CustomerId == command.CustomerId, cancellationToken);

            if (duplicate is null)
            {
                logger.LogError(
                    "Unique constraint hit for idempotency key {Key} but no matching order is visible.",
                    command.IdempotencyKey);

                return Result.Failure<Guid>(Error.Conflict(
                    "Duplicate order request is being processed. Please retry."));
            }

            logger.LogWarning(
                "Unique constraint hit for idempotency key {Key}. Returning existing OrderId {OrderId}.",
                command.IdempotencyKey,
                duplicate.Id);

            return Result.Success(duplicate.Id);
        }
    }

    /// <summary>
    ///     Returns a client-facing error when the coupon is unknown, or is
    ///     first-order-only and the customer already has an order that was not
    ///     cancelled (cancelled orders never received the discount's benefit).
    ///     Null when there is no coupon or it may be used.
    /// </summary>
    private static async Task<(string? Error, bool FirstOrderOnly)> ValidateCouponAsync(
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
            return ($"Coupon code '{code}' is not valid.", false);

        if (!coupon.FirstOrderOnly)
            return (null, false);

        var hasEarlierOrder = await db.Orders
            .AsNoTracking()
            .AnyAsync(o => o.CustomerId == command.CustomerId
                && o.Status != OrderStatus.Cancelled
                && !o.IsShadowOrder, cancellationToken);

        return hasEarlierOrder
            ? ($"Coupon code '{code}' is only valid on your first order.", true)
            : (null, true);
    }

    private static bool IsPaymentMethodToken(string? paymentMethod) =>
        !string.IsNullOrWhiteSpace(paymentMethod)
        && paymentMethod.Trim().StartsWith("pm_", StringComparison.Ordinal)
        && paymentMethod.Trim().Length <= 255;

    /// <summary>
    ///     Merges duplicate product lines (summing quantities, preserving
    ///     first-seen order) so promotion/tax pricing and Order.AddItem see
    ///     exactly one line per product. Returns a validation error for
    ///     structurally invalid input (empty list, missing product,
    ///     non-positive or overflowing quantity) and a conflict error when
    ///     duplicate lines disagree on ExpectedPrice.
    /// </summary>
    private static (List<OrderItemRequest> Merged, string? ValidationError, string? ConflictError)
        ConsolidateItems(List<OrderItemRequest>? items)
    {
        if (items is null || items.Count == 0)
            return ([], "Order must contain at least one item.", null);

        var merged = new List<OrderItemRequest>();
        var indexByProduct = new Dictionary<Guid, int>();

        foreach (var item in items)
        {
            if (item is null)
                return ([], "Order items cannot be null.", null);

            if (item.ProductId == Guid.Empty)
                return ([], "Every order item must reference a product.", null);

            if (item.Quantity <= 0)
                return ([], "Quantity must be positive for every order item.", null);

            if (!indexByProduct.TryGetValue(item.ProductId, out var index))
            {
                indexByProduct[item.ProductId] = merged.Count;
                merged.Add(item);
                continue;
            }

            var existing = merged[index];

            if (existing.ExpectedPrice.HasValue && item.ExpectedPrice.HasValue
                && existing.ExpectedPrice.Value != item.ExpectedPrice.Value)
            {
                return ([], null,
                    $"Conflicting expected prices for product {item.ProductId}. Please review your cart.");
            }

            var combined = (long)existing.Quantity + item.Quantity;
            if (combined > int.MaxValue)
                return ([], "Quantity is too large.", null);

            merged[index] = existing with
            {
                Quantity = (int)combined,
                ExpectedPrice = existing.ExpectedPrice ?? item.ExpectedPrice
            };
        }

        return (merged, null, null);
    }
}

/// <summary>
///     Wolverine handler for CancelOrderCommand.
/// </summary>
[WolverineHandler]
public static class CancelOrderHandler
{
    public static async Task<Result> HandleAsync(
        CancelOrderCommand command,
        OrderingDbContext db,
        IMessageBus messageBus,
        ILogger<CancelOrderCommand> logger,
        CancellationToken cancellationToken)
    {
        var order = await db.Orders.FindAsync([command.OrderId], cancellationToken);

        if (order is null)
            return Result.Failure(Error.NotFound("Order", command.OrderId));

        try
        {
            // Grace Period Cancellation Logic:
            // - If order.IsInGracePeriod (Status == Submitted):
            //   * Cancellation is instant and free
            //   * Payment was never taken, so no refund needed
            // - If order is not in grace period:
            //   * May require refund processing
            //   * Compensating transactions may be triggered
            //
            var previousStatus = order.Status;
            var paymentTransactionId = order.PaymentTransactionId;

            // The saga MUST be stopped explicitly: cancelling the order row alone
            // does not halt the running OrderFulfillmentSaga, which would otherwise
            // fire its grace-period timeout and charge the customer anyway.
            order.Cancel(command.Reason);

            // Refund discrimination: while the saga is alive it owns the
            // refund (compensation); once it has completed and been purged
            // (the Paid state), CancelOrderFulfillmentCommand lands in the
            // saga's NotFound handler which does nothing — the customer was
            // previously left charged with a "cancelled" order. For a purged
            // saga + paid order, trigger the ledger refund path instead
            // (Payments converts this event to RefundPaymentTransactionCommand).
            var sagaAlive = true;
#pragma warning disable CA1031 // Observability probe: any failure reading saga state falls back to the pre-existing saga-command behavior
            try
            {
                var liveSagas = await WolverineSagaStateReader.QuerySagasAsync(db, cancellationToken: cancellationToken);
                sagaAlive = liveSagas.Any(s => s.OrderId == command.OrderId);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex,
                    "Could not determine saga liveness for Order {OrderId}; assuming alive (legacy path).",
                    command.OrderId);
            }
#pragma warning restore CA1031

            if (sagaAlive)
            {
                // Stop the running saga (releases inventory; refunds if already paid).
                // Enlisted in the same Wolverine outbox transaction as the cancel.
                await messageBus.PublishAsync(
                    new CancelOrderFulfillmentCommand(command.OrderId, command.Reason));
            }
            else if (previousStatus == OrderStatus.Paid && !string.IsNullOrWhiteSpace(paymentTransactionId))
            {
                logger.LogWarning(
                    "Order {OrderId} cancelled after payment with no live saga; issuing ledger refund for {Amount}.",
                    command.OrderId, order.TotalAmount);

                await messageBus.PublishAsync(
                    new OrderInventoryConfirmationFailedIntegrationEvent(
                        command.OrderId,
                        paymentTransactionId,
                        order.TotalAmount,
                        "Order cancelled after payment",
                        command.Reason));
            }
            else if (previousStatus == OrderStatus.Paid)
            {
                logger.LogCritical(
                    "Order {OrderId} cancelled after payment but carries no payment transaction id; refund requires manual intervention.",
                    command.OrderId);
            }

            // A paid order may already be with Shipping (label created or
            // OrderReadyForShipping queued). Void it so a refunded order is
            // not dispatched; a label created later is caught by ShipOrderHandler.
            if (previousStatus == OrderStatus.Paid)
            {
                await messageBus.PublishAsync(new CancelShipmentCommand(
                    command.OrderId,
                    $"Order cancelled: {command.Reason}"));

                // Paid means the stock confirmation already deducted the
                // units. Releasing cannot return confirmed reservations, so
                // cancelling a paid order used to lose that stock for good.
                await messageBus.PublishAsync(new RestockOrderInventoryCommand(
                    command.OrderId,
                    $"Order cancelled after payment: {command.Reason}"));
            }

            await messageBus.PublishAsync(new OrderEmailRequested(
                command.OrderId, OrderEmailKind.Cancelled, command.Reason));

            logger.LogInformation(
                "Order {OrderId} cancelled. Reason: {Reason}",
                command.OrderId, command.Reason);

            return Result.Success();
        }
        catch (ArgumentException ex)
        {
            return Result.Failure(Error.Validation(ex.Message));
        }
        catch (InvalidOperationException ex)
        {
            return Result.Failure(Error.Conflict(ex.Message));
        }
    }
}

/// <summary>
///     Wolverine handler for ConfirmOrderCommand (marks order as paid).
/// </summary>
[WolverineHandler]
public static class ConfirmOrderHandler
{
    public static async Task<Result> HandleAsync(
        ConfirmOrderCommand command,
        OrderingDbContext db,
        ILogger<ConfirmOrderCommand> logger,
        CancellationToken cancellationToken)
    {
        var order = await db.Orders.FindAsync([command.OrderId], cancellationToken);

        if (order is null)
            return Result.Failure(Error.NotFound("Order", command.OrderId));

        try
        {
            order.MarkAsPaid(command.PaymentTransactionId);

            logger.LogInformation(
                "Order {OrderId} confirmed with payment {PaymentTransactionId}",
                command.OrderId, command.PaymentTransactionId);

            return Result.Success();
        }
        catch (InvalidOperationException ex)
        {
            return Result.Failure(Error.Conflict(ex.Message));
        }
    }
}

/// <summary>
///     Wolverine handler for ShipOrderCommand.
/// </summary>
[WolverineHandler]
public static class ShipOrderHandler
{
    public static async Task<Result> HandleAsync(
        ShipOrderCommand command,
        OrderingDbContext db,
        IMessageBus messageBus,
        ILogger<ShipOrderCommand> logger,
        CancellationToken cancellationToken)
    {
        var order = await db.Orders.FindAsync([command.OrderId], cancellationToken);

        if (order is null)
            return Result.Failure(Error.NotFound("Order", command.OrderId));

        // The label was created after the customer cancelled (and was
        // refunded): void it instead of letting the parcel go out.
        // Same for an order put on hold by a payment dispute.
        if (order.Status is OrderStatus.Cancelled or OrderStatus.OnHold)
        {
            logger.LogWarning(
                "Shipment {TrackingNumber} created for {Status} Order {OrderId}; requesting cancellation.",
                command.TrackingNumber, order.Status, command.OrderId);

            await messageBus.PublishAsync(new CancelShipmentCommand(
                command.OrderId,
                $"Label created while the order was {order.Status}"));

            return Result.Failure(Error.Conflict($"Order is {order.Status}; it must not ship."));
        }

        try
        {
            order.MarkAsShipped(command.TrackingNumber);

            await messageBus.PublishAsync(new OrderEmailRequested(
                command.OrderId, OrderEmailKind.Shipped, command.TrackingNumber));

            logger.LogInformation(
                "Order {OrderId} shipped with tracking {TrackingNumber}",
                command.OrderId, command.TrackingNumber);

            return Result.Success();
        }
        catch (InvalidOperationException ex)
        {
            return Result.Failure(Error.Conflict(ex.Message));
        }
    }
}

/// <summary>
///     Wolverine handler for CreateShadowOrderCommand.
///     Creates a shadow order during financial reconciliation to account for "ghost charges".
/// </summary>
[WolverineHandler]
public static class CreateShadowOrderHandler
{
    /// <summary>
    ///     Handle shadow order creation for ghost charge reconciliation.
    ///     Shadow orders are created directly in Paid status with the external transaction ID.
    /// </summary>
    [Transactional]
    public static async Task<Result<Guid>> HandleAsync(
        CreateShadowOrderCommand command,
        OrderingDbContext db,
        ILogger<CreateShadowOrderCommand> logger,
        CancellationToken cancellationToken)
    {
        // Idempotency check - ensure we don't create duplicate shadow orders.
        // DDIA: this check-then-insert races under concurrent resolution of
        // the same ghost charge, so the composite unique index
        // (IdempotencyKey, CustomerId) — shadow orders share CustomerId Empty —
        // is the arbiter, mirroring CreateOrderHandler's contract.
        var existingOrder = await db.Orders
            .AsNoTracking()
            .FirstOrDefaultAsync(
                o => o.IdempotencyKey == IdempotencyKeys.ForShadowOrder(command.ExternalTransactionId),
                cancellationToken);

        if (existingOrder is not null)
        {
            logger.LogWarning(
                "Shadow order already exists for transaction {TxnId}. Returning existing order {OrderId}",
                command.ExternalTransactionId,
                existingOrder.Id);

            return Result.Success(existingOrder.Id);
        }

        // Create minimal shipping address for reconciliation record
        var shippingAddress = ShippingAddress.Create(
            recipientName: "Reconciliation Record",
            street: "N/A - Ghost Charge Resolution",
            city: "N/A",
            state: "N/A",
            country: "N/A",
            postalCode: "00000",
            phone: "N/A");

        var amount = Money.Create(command.Amount, command.Currency);

        var order = Order.CreateShadowOrder(
            command.ExternalTransactionId,
            amount,
            shippingAddress,
            command.ResolvedBy,
            command.Reason);

        try
        {
            db.Orders.Add(order);

            // Force the insert inside the handler (rather than relying on the
            // outbox's post-handler SaveChanges) so a concurrent duplicate
            // surfaces HERE as UniqueViolation, where it is recoverable, instead
            // of failing the whole outbox commit after cascading messages queued.
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            // CRITICAL: detach the failed Added entity before returning. Leaving it
            // tracked makes the Wolverine pipeline's post-handler SaveChanges retry
            // the insert, throw again, and poison the message (redelivery loop) even
            // though this path intends to recover by returning the existing order.
            db.Entry(order).State = EntityState.Detached;

            var duplicate = await db.Orders.AsNoTracking()
                .FirstOrDefaultAsync(
                    o => o.IdempotencyKey == IdempotencyKeys.ForShadowOrder(command.ExternalTransactionId),
                    cancellationToken);

            if (duplicate is null)
            {
                logger.LogError(
                    "Unique constraint hit for shadow key {Key} but no matching order is visible.",
                    IdempotencyKeys.ForShadowOrder(command.ExternalTransactionId));

                return Result.Failure<Guid>(Error.Conflict(
                    "Duplicate shadow order request is being processed. Please retry."));
            }

            logger.LogWarning(
                "Concurrent shadow order creation for transaction {TxnId}. Returning existing order {OrderId}.",
                command.ExternalTransactionId,
                duplicate.Id);

            return Result.Success(duplicate.Id);
        }

        logger.LogCritical(
            "SHADOW ORDER CREATED: OrderId={OrderId}, OrderNumber={OrderNumber}, TxnId={TxnId}, Amount={Amount} {Currency}, ResolvedBy={ResolvedBy}",
            order.Id,
            order.OrderNumber,
            command.ExternalTransactionId,
            command.Amount,
            command.Currency,
            command.ResolvedBy);

        return Result.Success(order.Id);
    }
}

/// <summary>
///     Wolverine handler for DeliverOrderCommand.
/// </summary>
[WolverineHandler]
public static class DeliverOrderHandler
{
    public static async Task<Result> HandleAsync(
        DeliverOrderCommand command,
        OrderingDbContext db,
        IMessageBus messageBus,
        ILogger<DeliverOrderCommand> logger,
        CancellationToken cancellationToken)
    {
        var order = await db.Orders.FindAsync([command.OrderId], cancellationToken);

        if (order is null)
            return Result.Failure(Error.NotFound("Order", command.OrderId));

        try
        {
            order.MarkAsDelivered();

            await messageBus.PublishAsync(new OrderEmailRequested(command.OrderId, OrderEmailKind.Delivered));

            logger.LogInformation("Order {OrderId} delivered", command.OrderId);

            return Result.Success();
        }
        catch (InvalidOperationException ex)
        {
            return Result.Failure(Error.Conflict(ex.Message));
        }
    }
}
