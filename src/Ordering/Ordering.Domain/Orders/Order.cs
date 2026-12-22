using NetCommerce.Domain.Shared;
using NetCommerce.Kernel.Application;
using NetCommerce.Kernel.Core.Domain;
using CancelReason = global::NetCommerce.Ordering.Domain.Orders.CancellationReason;

namespace NetCommerce.Ordering.Domain.Orders;

/// <summary>
///     Order aggregate root with state machine workflow.
///     Implements Price Snapshotting pattern.
/// </summary>
public sealed class Order : AggregateRoot<Guid>, IMultiTenant
{
    public const int MaxEmailLength = 320;
    public const int MaxCustomerNameLength = 200;
    public const int MaxCarrierLength = 100;
    public const int MaxTrackingNumberLength = 100;
    private const int MaxNotesLength = 1000;
    private const int MaxCancellationReasonLength = 500;

    private readonly List<OrderItem> _items = [];
    private readonly List<OrderRefund> _refunds = [];

    private Order()
    {
    }

    public string OrderNumber { get; private set; } = string.Empty;
    public Guid CustomerId { get; private set; }
    public string TenantId { get; set; } = string.Empty; // IMultiTenant implementation - requires public setter
    public OrderStatus Status { get; private set; }
    public Money TotalAmount { get; private set; } = default!;
    public ShippingAddress ShippingAddress { get; private set; } = default!;
    public BillingAddress? BillingAddress { get; private set; }
    public DateTime CreatedAt { get; private set; }
    public DateTime? PaidAt { get; private set; }
    public string? PaymentTransactionId { get; private set; }
    public DateTime? ShippedAt { get; private set; }
    public DateTime? DeliveredAt { get; private set; }
    public DateTime? CancelledAt { get; private set; }

    /// <summary>When the money went back after the parcel had already left (a return).</summary>
    public DateTime? RefundedAt { get; private set; }

    /// <summary>Who carries the parcel, and the number the customer follows it with.</summary>
    public string? Carrier { get; private set; }
    public string? TrackingNumber { get; private set; }
    public string? CancellationReason { get; private set; }

    /// <summary>
    ///     True when a person wrote <see cref="CancellationReason"/> for the customer to read.
    ///     The saga and the payment events store technical reasons, which only the shop sees.
    /// </summary>
    public bool ShowCancellationReason { get; private set; }
    public string? Notes { get; private set; }

    /// <summary>
    ///     Address order emails go to, from the customer's verified identity token
    ///     at checkout. Null when the token carried none: emails are then skipped.
    /// </summary>
    public string? CustomerEmail { get; private set; }

    /// <summary>Name used to greet the customer in order emails.</summary>
    public string? CustomerName { get; private set; }

    /// <summary>Language of the order emails: the one the customer used at checkout.</summary>
    public string Language { get; private set; } = OrderLanguage.Default;

    /// <summary>
    ///     Shipping fee charged to the customer, quoted at checkout and
    ///     included in <see cref="TotalAmount"/>. Zero for free shipping.
    /// </summary>
    public Money ShippingCost { get; private set; } = default!;

    /// <summary>The VAT inside <see cref="ShippingCost"/>.</summary>
    public decimal ShippingTaxAmount { get; private set; }

    /// <summary>The VAT inside <see cref="TotalAmount"/>, not on top of it. Zero while the shop is not a VAT payer.</summary>
    public decimal TaxAmount => _items.Sum(i => i.TaxAmount) + ShippingTaxAmount;

    /// <summary>
    ///     PSP payment-method reference (Stripe <c>pm_…</c>) the customer
    ///     authorised at checkout. Not card data: an opaque single-use token
    ///     the fulfilment saga charges once the grace period ends.
    /// </summary>
    public string? PaymentMethodToken { get; private set; }

    /// <summary>Coupon code redeemed on this order, for audit and reuse rules.</summary>
    public string? CouponCode { get; private set; }

    /// <summary>
    ///     True when the order redeemed a first-order-only coupon. A partial
    ///     unique index (one live order per customer) makes concurrent
    ///     "first" orders impossible at the database level.
    /// </summary>
    public bool UsedFirstOrderCoupon { get; private set; }

    /// <summary>
    ///     Idempotency key for preventing duplicate order creation.
    /// </summary>
    public string IdempotencyKey { get; private set; } = string.Empty;

    /// <summary>
    ///     Indicates this order was created as a shadow order during reconciliation.
    ///     Shadow orders are created to account for "ghost charges" - payments that exist
    ///     in the PSP but have no corresponding internal order record.
    /// </summary>
    public bool IsShadowOrder { get; private set; }

    /// <summary>
    ///     The external transaction ID from the payment provider that triggered
    ///     the shadow order creation during reconciliation.
    /// </summary>
    public string? SourceDiscrepancyTxnId { get; private set; }

    public IReadOnlyList<OrderItem> Items => _items.AsReadOnly();

    /// <summary>Partial refunds, the failed ones included.</summary>
    public IReadOnlyList<OrderRefund> Refunds => _refunds.AsReadOnly();

    /// <summary>Money already returned through partial refunds.</summary>
    public decimal PartlyRefundedAmount =>
        _refunds.Where(r => r.Status == OrderRefundStatus.Completed).Sum(r => r.Amount);

    /// <summary>
    ///     Checks if the order is still within the grace period.
    /// </summary>
    public bool IsInGracePeriod => Status == OrderStatus.Submitted;

    public static Order Create(
        Guid customerId,
        ShippingAddress shippingAddress,
        string idempotencyKey,
        string? notes = null)
    {
        if (customerId == Guid.Empty)
            throw new ArgumentException("Customer is required.", nameof(customerId));
        ArgumentNullException.ThrowIfNull(shippingAddress);
        if (string.IsNullOrWhiteSpace(idempotencyKey))
            throw new ArgumentException("Idempotency key is required.", nameof(idempotencyKey));

        var order = new Order
        {
            Id = Guid.NewGuid(),
            OrderNumber = GenerateOrderNumber(),
            CustomerId = customerId,
            Status = OrderStatus.Submitted,
            ShippingAddress = shippingAddress,
            CreatedAt = DateTime.UtcNow,
            IdempotencyKey = idempotencyKey,
            Notes = notes,
            TotalAmount = Money.Zero(),
            ShippingCost = Money.Zero()
        };

        // Triggers "Soft Reservation" in Inventory module via integration event
        order.RaiseDomainEvent(new OrderSubmittedDomainEvent(order.Id, order.OrderNumber, customerId));

        return order;
    }

    /// <summary>
    ///     Creates a "Shadow Order" during financial reconciliation.
    ///     This is used when a "ghost charge" is detected in the PSP (payment exists,
    ///     but no corresponding order record exists in the system).
    ///     Shadow orders are created directly in Paid status with the external transaction ID.
    /// </summary>
    /// <param name="externalTxnId">The PSP transaction ID from the discrepancy.</param>
    /// <param name="amount">The charged amount from the PSP (currency carried by Money).</param>
    /// <param name="shippingAddress">Minimal shipping address (may be partial for reconciliation).</param>
    /// <param name="resolvedBy">The admin who resolved the discrepancy.</param>
    /// <param name="notes">Audit notes explaining why this shadow order was created.</param>
    public static Order CreateShadowOrder(
        string externalTxnId,
        Money amount,
        ShippingAddress shippingAddress,
        string resolvedBy,
        string notes)
    {
        // Owned by Finance reconciliation (ghost-charge compensation).
        // Invoked via CreateShadowOrderCommand; do not call from normal checkout.
        if (string.IsNullOrWhiteSpace(externalTxnId))
            throw new ArgumentException("External transaction id is required.", nameof(externalTxnId));
        ArgumentNullException.ThrowIfNull(amount);
        ArgumentNullException.ThrowIfNull(shippingAddress);
        if (string.IsNullOrWhiteSpace(resolvedBy))
            throw new ArgumentException("Resolver is required for audit.", nameof(resolvedBy));
        if (string.IsNullOrWhiteSpace(notes))
            throw new ArgumentException("Audit notes are required.", nameof(notes));

        var order = new Order
        {
            Id = Guid.NewGuid(),
            OrderNumber = GenerateOrderNumber("SHADOW"),
            CustomerId = Guid.Empty, // No customer - this is a reconciliation record
            Status = OrderStatus.Paid, // Already paid in PSP
            ShippingAddress = shippingAddress,
            CreatedAt = DateTime.UtcNow,
            IdempotencyKey = IdempotencyKeys.ForShadowOrder(externalTxnId),
            Notes = $"[SHADOW ORDER] Created during reconciliation by {resolvedBy}. {notes}",
            TotalAmount = amount,
            ShippingCost = Money.Zero(amount.Currency),
            IsShadowOrder = true,
            SourceDiscrepancyTxnId = externalTxnId,
            PaymentTransactionId = externalTxnId,
            PaidAt = DateTime.UtcNow
        };

        // Raise domain event for audit trail - no inventory or payment processing needed
        order.RaiseDomainEvent(new ShadowOrderCreatedDomainEvent(
            order.Id,
            order.OrderNumber,
            externalTxnId,
            amount,
            resolvedBy));

        return order;
    }

    /// <summary>
    ///     Adds an item with SNAPSHOTTED price, title, weight, and pricing breakdown.
    ///     This ensures historical order data is preserved, including physical weight for accurate shipping
    ///     and complete pricing breakdown for audit compliance.
    /// </summary>
    public void AddItem(
        Guid productId,
        string appliedTitle, // Snapshot: product name at order time
        Money appliedPrice, // Snapshot: final price at order time
        int quantity,
        decimal appliedWeightKg, // Snapshot: weight at order time
        PriceBreakdown priceBreakdown, // Snapshot: pricing breakdown at order time
        string? sku = null)
    {
        if (IsShadowOrder)
            throw new InvalidOperationException("Cannot add items to a reconciliation shadow order.");
        if (Status != OrderStatus.Submitted)
            throw new InvalidOperationException("Cannot add items to non-submitted order");
        if (productId == Guid.Empty)
            throw new ArgumentException("Product is required.", nameof(productId));
        if (string.IsNullOrWhiteSpace(appliedTitle))
            throw new ArgumentException("Snapshot title is required.", nameof(appliedTitle));
        ArgumentNullException.ThrowIfNull(appliedPrice);
        ArgumentNullException.ThrowIfNull(priceBreakdown);
        if (quantity <= 0)
            throw new ArgumentOutOfRangeException(nameof(quantity), "Quantity must be positive.");
        var weight = WeightKg.Create(appliedWeightKg).Value;
        if (_items.Count > 0 && _items[0].AppliedPrice.Currency != appliedPrice.Currency)
            throw new InvalidOperationException(
                $"All items must share one currency: {_items[0].AppliedPrice.Currency} and {appliedPrice.Currency}.");

        var existingItem = _items.FirstOrDefault(i => i.ProductId == productId);
        if (existingItem != null)
        {
            // Merging keeps the FIRST line's price snapshot. Merging at a
            // different snapshot would silently charge the second line's
            // quantity at the first line's price (checkout previously fed
            // duplicate product lines whose promotion/tax breakdowns were
            // computed per line, producing exactly that undercharge).
            // Same-price merges (the basket semantics) stay valid.
            if (existingItem.AppliedPrice != appliedPrice)
                throw new InvalidOperationException(
                    $"Cannot merge quantity for product {productId} at {appliedPrice}: " +
                    $"the existing line is priced at {existingItem.AppliedPrice}.");

            existingItem.UpdateQuantity(existingItem.Quantity + quantity);
        }
        else
        {
            var item = new OrderItem(
                Guid.NewGuid(),
                productId,
                appliedTitle,
                appliedPrice,
                quantity,
                weight,
                sku,
                priceBreakdown);

            _items.Add(item);
        }

        RecalculateTotal();
    }

    /// <summary>
    ///     Records who to email about this order. Lifecycle emails (paid, shipped,
    ///     delivered, cancelled) are sent long after checkout, when the request
    ///     that carried the customer's token is gone.
    /// </summary>
    public void SetCustomerContact(string? email, string? name)
    {
        CustomerEmail = string.IsNullOrWhiteSpace(email) ? null : Truncate(email.Trim(), MaxEmailLength);
        CustomerName = string.IsNullOrWhiteSpace(name) ? null : Truncate(name.Trim(), MaxCustomerNameLength);
    }

    /// <summary>
    ///     True once the order can no longer change: delivered or cancelled.
    ///     Personal data is erased only from closed orders, because an open one
    ///     still needs the address and contact to be fulfilled or refunded.
    /// </summary>
    public bool IsClosed => Status is OrderStatus.Delivered or OrderStatus.Cancelled;

    /// <summary>
    ///     Erases the customer's personal data from this order (right to erasure).
    ///     Name, e-mail, phone, street and free-text notes are removed. Country,
    ///     city and postal code stay, together with amounts and line items,
    ///     because tax and accounting records must keep where goods were sold.
    ///     Idempotent: erasing an already erased order changes nothing.
    /// </summary>
    /// <exception cref="InvalidOperationException">The order is still open.</exception>
    public void ErasePersonalData()
    {
        if (!IsClosed)
            throw new InvalidOperationException(
                $"Cannot erase personal data of order {OrderNumber} in status {Status}: it is still open.");

        CustomerEmail = null;
        CustomerName = null;
        Notes = null;
        ShippingAddress = ShippingAddress.Redacted(ShippingAddress);
        if (BillingAddress is not null)
            BillingAddress = BillingAddress.Redacted(BillingAddress);
    }

    /// <summary>
    ///     Records the payment method the customer authorised at checkout.
    /// </summary>
    public void SetPaymentMethod(string paymentMethodToken)
    {
        if (Status != OrderStatus.Submitted)
            throw new InvalidOperationException("Payment method can only be set on a submitted order.");
        if (string.IsNullOrWhiteSpace(paymentMethodToken))
            throw new ArgumentException("Payment method is required.", nameof(paymentMethodToken));

        PaymentMethodToken = paymentMethodToken.Trim();
    }

    /// <summary>
    ///     Records the coupon redeemed on this order.
    /// </summary>
    public void ApplyCoupon(string couponCode, bool firstOrderOnly)
    {
        if (Status != OrderStatus.Submitted)
            throw new InvalidOperationException("Coupons can only be applied to a submitted order.");
        if (string.IsNullOrWhiteSpace(couponCode))
            throw new ArgumentException("Coupon code is required.", nameof(couponCode));

        CouponCode = couponCode.Trim().ToUpperInvariant();
        UsedFirstOrderCoupon = firstOrderOnly;
    }

    /// <summary>
    ///     Sets the shipping fee (quoted at checkout) and folds it into the total.
    ///     Must share the items' currency.
    /// </summary>
    public void SetShippingCost(Money shippingCost, decimal includedTax = 0m)
    {
        ArgumentNullException.ThrowIfNull(shippingCost);
        if (includedTax < 0 || includedTax > shippingCost.Amount)
            throw new ArgumentOutOfRangeException(nameof(includedTax), "The tax is part of the shipping cost.");
        if (IsShadowOrder)
            throw new InvalidOperationException("Cannot charge shipping on a reconciliation shadow order.");
        if (Status != OrderStatus.Submitted)
            throw new InvalidOperationException("Shipping can only be set on a submitted order.");
        if (_items.Count > 0 && _items[0].AppliedPrice.Currency != shippingCost.Currency)
            throw new InvalidOperationException(
                $"Shipping must be charged in the order currency {_items[0].AppliedPrice.Currency}, not {shippingCost.Currency}.");

        ShippingCost = shippingCost;
        ShippingTaxAmount = includedTax;
        RecalculateTotal();
    }

    public void SetBillingAddress(BillingAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        BillingAddress = address;
    }

    /// <summary>
    ///     Called by background worker after grace period ends.
    ///     Transitions from Submitted to AwaitingValidation.
    ///     Idempotent: second calls are no-ops so retried workers/saga timeouts are safe.
    /// </summary>
    public void ConfirmGracePeriod() => TryConfirmGracePeriod();

    /// <summary>
    ///     Tries the Submitted → AwaitingValidation transition.
    ///     Returns true when the transition ran, false when already processed.
    /// </summary>
    public bool TryConfirmGracePeriod()
    {
        if (IsShadowOrder || Status != OrderStatus.Submitted)
            return false; // Idempotency check - already processed, cancelled, or N/A

        Status = OrderStatus.AwaitingValidation;

        // Triggers Payment Processing via integration event
        RaiseDomainEvent(new OrderGracePeriodConfirmedDomainEvent(Id, OrderNumber, CustomerId, TotalAmount));
        return true;
    }

    /// <summary>
    ///     Called when stock is confirmed for the order.
    ///     Transitions from AwaitingValidation to StockConfirmed.
    /// </summary>
    public void ConfirmStock()
    {
        if (Status != OrderStatus.AwaitingValidation)
            throw new InvalidOperationException($"Cannot confirm stock. Current status: {Status}");

        Status = OrderStatus.StockConfirmed;

        RaiseDomainEvent(new OrderStockConfirmedDomainEvent(Id));
    }

    /// <summary>
    ///     Marks order as paid - transitions from StockConfirmed to Paid.
    /// </summary>
    public void MarkAsPaid(string paymentTransactionId)
    {
        if (Status != OrderStatus.StockConfirmed && Status != OrderStatus.AwaitingValidation)
            throw new InvalidOperationException($"Cannot mark order as paid. Current status: {Status}");

        Status = OrderStatus.Paid;
        PaidAt = DateTime.UtcNow;
        PaymentTransactionId = paymentTransactionId;

        RaiseDomainEvent(new OrderPaidDomainEvent(Id, paymentTransactionId, OrderNumber, TotalAmount));
    }

    /// <summary>
    ///     Marks a paid order as shipped.
    /// </summary>
    public void MarkAsShipped(string? trackingNumber = null, string? carrier = null)
    {
        if (Status != OrderStatus.Paid)
            throw new InvalidOperationException($"Cannot mark as shipped. Current status: {Status}");

        Status = OrderStatus.Shipped;
        ShippedAt = DateTime.UtcNow;
        TrackingNumber = trackingNumber;
        Carrier = carrier;

        RaiseDomainEvent(new OrderShippedDomainEvent(Id, trackingNumber));
    }

    /// <summary>
    ///     Marks order as delivered.
    /// </summary>
    public void MarkAsDelivered()
    {
        if (Status != OrderStatus.Shipped)
            throw new InvalidOperationException($"Cannot mark as delivered. Current status: {Status}");

        Status = OrderStatus.Delivered;
        DeliveredAt = DateTime.UtcNow;

        RaiseDomainEvent(new OrderDeliveredDomainEvent(Id));
    }

    /// <summary>
    ///     Records that a shipped or delivered order was refunded in full. The status stays:
    ///     the parcel did go out. Orders that have not shipped are cancelled instead.
    /// </summary>
    public void MarkAsRefunded()
    {
        if (Status is not (OrderStatus.Shipped or OrderStatus.Delivered))
            throw new InvalidOperationException($"Only shipped or delivered orders can be refunded. Current status: {Status}");

        RefundedAt ??= DateTime.UtcNow;
    }

    /// <summary>
    ///     Starts returning the money for some of the items, the delivery fee, or both. The refund
    ///     holds its items from now on, so they cannot be refunded twice while the payment provider
    ///     is still working on it.
    /// </summary>
    /// <param name="refundId">Identifies the refund. Asking again with the same id changes nothing.</param>
    /// <param name="quantities">Units to refund by product.</param>
    /// <param name="includeShipping">Return the delivery fee too.</param>
    /// <param name="reason">Why, for the shop's records.</param>
    /// <param name="restock">The items came back and can be sold again.</param>
    /// <exception cref="InvalidOperationException">The order does not allow this refund.</exception>
    public OrderRefund RequestPartialRefund(
        Guid refundId,
        IReadOnlyDictionary<Guid, int> quantities,
        bool includeShipping,
        string reason,
        bool restock)
    {
        ArgumentNullException.ThrowIfNull(quantities);
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);

        // The same form sent twice is one refund.
        if (_refunds.Find(r => r.Id == refundId) is { } existing)
            return existing;

        if (Status is not (OrderStatus.Paid or OrderStatus.Shipped or OrderStatus.Delivered))
            throw new InvalidOperationException($"An order that is {Status} cannot be refunded.");
        if (RefundedAt is not null)
            throw new InvalidOperationException("The order was already refunded in full.");
        if (string.IsNullOrWhiteSpace(PaymentTransactionId))
            throw new InvalidOperationException("The order has no payment to refund.");

        var lines = quantities.Select(q => CreateRefundLine(q.Key, q.Value)).ToList();
        var shipping = includeShipping ? RefundableShipping : 0m;
        if (includeShipping && shipping == 0)
            throw new InvalidOperationException("There is no delivery fee left to refund.");
        if (lines.Count == 0 && shipping == 0)
            throw new InvalidOperationException("Choose what to refund.");

        var refund = new OrderRefund(refundId, lines, shipping, Truncate(reason.Trim(), OrderRefund.MaxReasonLength), restock);
        if (refund.Amount <= 0)
            throw new InvalidOperationException("These items were free; there is no money to return.");

        // Nothing would be left to send. Cancelling also stops the parcel and tells the customer.
        if (Status == OrderStatus.Paid && ActiveRefunds.Sum(r => r.Amount) + refund.Amount >= TotalAmount.Amount)
            throw new InvalidOperationException("This refunds the whole order before it was sent. Cancel the order instead.");

        _refunds.Add(refund);
        return refund;
    }

    /// <summary>The payment provider confirmed the refund. Returns false when that is already recorded.</summary>
    public bool CompletePartialRefund(Guid refundId)
    {
        var refund = _refunds.Find(r => r.Id == refundId);
        if (refund is null || refund.Status != OrderRefundStatus.Requested)
            return false;

        refund.Complete();

        if (PartlyRefundedAmount >= TotalAmount.Amount && Status is OrderStatus.Shipped or OrderStatus.Delivered)
            RefundedAt ??= DateTime.UtcNow;

        return true;
    }

    /// <summary>
    ///     The money did not reach the customer, possibly after the provider had first confirmed it.
    ///     The items can then be refunded again.
    /// </summary>
    public bool FailPartialRefund(Guid refundId, string reason)
    {
        var refund = _refunds.Find(r => r.Id == refundId);
        if (refund is null || refund.Status == OrderRefundStatus.Failed)
            return false;

        if (PartlyRefundedAmount >= TotalAmount.Amount)
            RefundedAt = null;

        refund.Fail(reason);
        return true;
    }

    /// <summary>Units of a product that are refunded or on their way to be.</summary>
    public int RefundedQuantity(Guid productId) =>
        ActiveRefunds.SelectMany(r => r.Lines).Where(l => l.ProductId == productId).Sum(l => l.Quantity);

    /// <summary>
    ///     Units that partial refunds put back on sale, in total. Totals can be applied twice
    ///     without counting units twice.
    /// </summary>
    /// <param name="withTheRest">Add the units that were not refunded: everything else came back too.</param>
    public IReadOnlyDictionary<Guid, int> UnitsBackOnSale(bool withTheRest = false)
    {
        var units = _refunds
            .Where(r => r is { Status: OrderRefundStatus.Completed, Restock: true })
            .SelectMany(r => r.Lines)
            .GroupBy(l => l.ProductId)
            .ToDictionary(g => g.Key, g => g.Sum(l => l.Quantity));

        if (withTheRest)
        {
            foreach (var item in _items)
                units[item.ProductId] =
                    units.GetValueOrDefault(item.ProductId) + item.Quantity - RefundedQuantity(item.ProductId);
        }

        return units;
    }

    /// <summary>The delivery fee, unless it was already refunded.</summary>
    public decimal RefundableShipping =>
        ActiveRefunds.Any(r => r.ShippingAmount > 0) ? 0m : ShippingCost.Amount;

    private IEnumerable<OrderRefund> ActiveRefunds => _refunds.Where(r => r.Status != OrderRefundStatus.Failed);

    /// <summary>
    ///     Up to the share of all units refunded so far, so refunding them one at a time returns
    ///     exactly what refunding them together does, to the last cent.
    /// </summary>
    private OrderRefundLine CreateRefundLine(Guid productId, int quantity)
    {
        var item = _items.Find(i => i.ProductId == productId)
                   ?? throw new InvalidOperationException($"Product {productId} is not in this order.");
        if (quantity <= 0)
            throw new InvalidOperationException("The quantity to refund must be positive.");

        var before = RefundedQuantity(productId);
        if (before + quantity > item.Quantity)
            throw new InvalidOperationException(
                $"Only {item.Quantity - before} of {item.AppliedTitle} can still be refunded.");

        var share = Math.Round(
            LineCharge(item).Amount * (before + quantity) / item.Quantity, 2, MidpointRounding.AwayFromZero);
        var refunded = ActiveRefunds.SelectMany(r => r.Lines).Where(l => l.ProductId == productId).Sum(l => l.Amount);
        return new OrderRefundLine(productId, quantity, share - refunded);
    }

    /// <summary>
    ///     Stops a paid order from shipping while a payment dispute is open.
    ///     Returns false when the order is not in a holdable state (already
    ///     shipped or delivered: the parcel cannot be stopped from here).
    /// </summary>
    public bool PlaceOnHold(string reason)
    {
        if (Status != OrderStatus.Paid)
            return false;

        Status = OrderStatus.OnHold;
        var note = string.IsNullOrWhiteSpace(Notes) ? $"On hold: {reason}" : $"{Notes}\nOn hold: {reason}";
        Notes = Truncate(note, MaxNotesLength);
        return true;
    }

    /// <summary>
    ///     Dispute closed in the shop's favour: the order may ship again.
    /// </summary>
    public bool ReleaseHold()
    {
        if (Status != OrderStatus.OnHold)
            return false;

        Status = OrderStatus.Paid;
        return true;
    }

    /// <summary>
    ///     Closes an order whose money is already gone without a refund from
    ///     us: a lost dispute (the bank took it back) or a full refund made
    ///     outside the order flow. Unlike <see cref="Cancel(string, bool)"/>, no
    ///     refund may follow. Returns false when the order already shipped.
    /// </summary>
    public bool CloseAfterMoneyReturned(string reason)
    {
        if (Status is not (OrderStatus.Paid or OrderStatus.OnHold))
            return false;

        MarkAsCancelled(Truncate(reason, MaxCancellationReasonLength));
        return true;
    }

    /// <summary>
    ///     Cancels the order.
    ///     During grace period (Submitted status), cancellation is instant and free.
    ///     After grace period, may require refunds and compensating transactions.
    /// </summary>
    public void Cancel(string reason, bool showReasonToCustomer = false) =>
        Cancel(CancelReason.Create(reason), showReasonToCustomer);

    public void Cancel(CancelReason reason, bool showReasonToCustomer = false)
    {
        ArgumentNullException.ThrowIfNull(reason);
        if (!OrderCancellationPolicy.CanCancel(Status))
            throw new InvalidOperationException($"Cannot cancel order. Current status: {Status}");

        MarkAsCancelled(reason.Value);
        ShowCancellationReason = showReasonToCustomer;
    }

    /// <summary>
    ///     The event carries the previous status, because subscribers need it to decide
    ///     whether money was taken and must be refunded.
    /// </summary>
    private void MarkAsCancelled(string reason)
    {
        var previousStatus = Status;

        Status = OrderStatus.Cancelled;
        CancelledAt = DateTime.UtcNow;
        CancellationReason = reason;

        RaiseDomainEvent(new OrderCancelledDomainEvent(Id, reason, previousStatus));
    }

    /// <summary>Anything but a supported language falls back to the default.</summary>
    public void SetLanguage(string? language) => Language = OrderLanguage.Normalize(language);

    private void RecalculateTotal()
    {
        if (_items.Count == 0)
        {
            TotalAmount = Money.Zero();
            return;
        }

        // AddItem guarantees one currency for all items.
        var currency = _items[0].AppliedPrice.Currency;
        var total = _items.Aggregate(Money.Zero(currency), (sum, item) => sum.Add(LineCharge(item)));

        if (ShippingCost is { Amount: > 0 })
        {
            if (ShippingCost.Currency != currency)
                throw new InvalidOperationException(
                    $"Shipping currency {ShippingCost.Currency} does not match order currency {currency}.");
            total = total.Add(ShippingCost);
        }

        TotalAmount = total;
    }

    /// <summary>
    ///     The amount charged for one line. When the stored PriceBreakdown was
    ///     captured for exactly this quantity (the checkout path stores LINE
    ///     totals to avoid penny variance), the audited line total is the
    ///     charge — rounding the unit price first and multiplying back could
    ///     drift the charged total cents away from the tax/discount audit
    ///     lines reconciliation compares against. Breakdowns captured for a
    ///     different quantity (template-style callers) fall back to
    ///     unit price × quantity.
    /// </summary>
    public static Money LineCharge(OrderItem item)
    {
        if (item.PriceBreakdown.Quantity == item.Quantity
            && string.Equals(item.PriceBreakdown.Currency, item.AppliedPrice.Currency, StringComparison.OrdinalIgnoreCase)
            && item.PriceBreakdown.LineTotal >= 0)
        {
            return Money.Create(item.PriceBreakdown.LineTotal, item.AppliedPrice.Currency);
        }

        return item.AppliedPrice.Multiply(item.Quantity);
    }

    private static string GenerateOrderNumber(string prefix = "ORD") =>
        $"{prefix}-{DateTime.UtcNow:yyyyMMdd}-{Guid.NewGuid().ToString()[..8].ToUpperInvariant()}";

    private static string Truncate(string value, int max) => value.Length <= max ? value : value[..max];
}
