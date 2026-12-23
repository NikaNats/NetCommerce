#nullable enable
using NetCommerce.Kernel.Application;
using Wolverine;
using Wolverine.Persistence.Sagas;

namespace NetCommerce.Domain.Shared.Events;

#region Saga Commands - Messages sent TO modules

/// <summary>
///     Command sent by the OrderSaga to request payment processing.
/// </summary>
public sealed record RequestPaymentCommand(
    Guid OrderId,
    Guid CustomerId,
    Money Amount,
    string OrderNumber,
    string PaymentMethodId = "") : ICommand;

/// <summary>
///     Command sent by webhook endpoint to process external payment confirmation.
/// </summary>
public sealed record ProcessExternalPaymentConfirmation(
    string ExternalTransactionId,
    string Status,
    string WebhookEventId,
    // PSP-reported captured amount/currency (minor units). Optional for
    // publishers that do not know it (reconciliation poll); when present the
    // handler must refuse to complete a payment whose captured amount or
    // currency differs from the ledger amount.
    long? AmountSubunits = null,
    string? Currency = null,
    // The order the provider was charging for. Finds the payment when the answer that carried
    // its external id was lost.
    Guid? OrderId = null) : ICommand;

/// <summary>
///     Asks the payment provider how the payment of an order ended, and reports a final answer as
///     <see cref="PaymentSucceeded"/> or <see cref="PaymentFailed"/>. Without a final answer nothing
///     is reported. This is also what a bank's notification turns into: some of them say only that
///     something changed, so the provider is always asked.
/// </summary>
/// <param name="OrderId">The order that was being paid.</param>
/// <param name="Amount">What the order should have been charged.</param>
/// <param name="GiveUp">Close the payment at the provider if the buyer has still not completed it.</param>
public sealed record ResolvePaymentOutcomeCommand(
    Guid OrderId,
    Money Amount,
    bool GiveUp = false) : ICommand;

/// <summary>Returns part of an order's money to the buyer.</summary>
/// <param name="OrderId">The order.</param>
/// <param name="RefundId">Identifies this refund. Repeating the command with the same id returns the money once.</param>
/// <param name="PaymentTransactionId">The provider's id of the payment.</param>
/// <param name="Amount">How much to return.</param>
/// <param name="Reason">Why, for the shop's records.</param>
public sealed record RefundOrderPartCommand(
    Guid OrderId,
    Guid RefundId,
    string PaymentTransactionId,
    Money Amount,
    string Reason) : ICommand;

/// <summary>Asks the provider what became of a partial refund that has no final result yet.</summary>
public sealed record ResolveRefundOutcomeCommand(Guid RefundId) : ICommand;

/// <summary>
///     Command sent by the OrderSaga to reserve inventory.
/// </summary>
public sealed record ReserveInventoryCommand(
    Guid OrderId,
    IReadOnlyList<OrderItemReservation> Items) : ICommand;

/// <summary>
///     Command sent by the OrderSaga to lock existing reservations for payment.
/// </summary>
public sealed record LockInventoryForPaymentCommand(
    Guid OrderId,
    IReadOnlyList<ReservedItem> ReservedItems) : ICommand;

/// <summary>
///     Item details for inventory reservation.
/// </summary>
public sealed record OrderItemReservation(
    Guid ProductId,
    int Quantity,
    string? Sku);

/// <summary>
///     Command sent by the OrderSaga to confirm inventory after payment.
/// </summary>
public sealed record ConfirmInventoryCommand(
    Guid OrderId,
    string PaymentTransactionId) : ICommand;

/// <summary>
///     Command sent by the OrderSaga to release inventory reservation.
/// </summary>
public sealed record ReleaseInventoryReservationCommand(
    Guid OrderId,
    string Reason) : ICommand;

/// <summary>
///     Command sent by the OrderSaga to request a refund.
/// </summary>
public sealed record RefundPaymentCommand(
    Guid OrderId,
    string PaymentTransactionId,
    Money Amount,
    string Reason) : ICommand;

/// <summary>
///     Command sent by the OrderSaga to finalize the order.
/// </summary>
public sealed record FinalizeOrderCommand(
    Guid OrderId,
    string PaymentTransactionId) : ICommand;

/// <summary>
///     Command sent by the OrderSaga to fail the order.
/// </summary>
public sealed record FailOrderCommand(
    Guid OrderId,
    string FailureReason) : ICommand;

/// <summary>
///     Command sent to stop a running fulfillment saga (customer cancel during
///     the grace period, or admin force-cancel). Correlated to the live saga
///     instance via <see cref="OrderId"/>. Without this, a cancelled order's
///     saga would still fire its grace-period timeout and charge the customer.
/// </summary>
public sealed record CancelOrderFulfillmentCommand(
    [property: SagaIdentity] Guid OrderId,
    string Reason) : ICommand;

#endregion

#region Saga Events - Messages received FROM modules

/// <summary>
///     Event published when payment is initiated.
/// </summary>
public sealed record PaymentInitiated(
    [property: SagaIdentity] Guid OrderId,
    Guid PaymentTransactionId,
    string ExternalTransactionId,
    Money Amount) : IntegrationEvent;

/// <summary>
///     Event published when payment succeeds.
/// </summary>
public sealed record PaymentSucceeded(
    [property: SagaIdentity] Guid OrderId,
    string ExternalTransactionId,
    Money Amount) : IntegrationEvent;

/// <summary>
///     Event published when payment fails.
/// </summary>
public sealed record PaymentFailed(
    [property: SagaIdentity] Guid OrderId,
    string Reason,
    string? ErrorCode) : IntegrationEvent;

/// <summary>
///     Event published when inventory reservation succeeds.
/// </summary>
public sealed record InventoryReserved(
    [property: SagaIdentity] Guid OrderId,
    IReadOnlyList<ReservedItem> ReservedItems) : IntegrationEvent;

/// <summary>
///     Event published after reservations are promoted to payment locks.
/// </summary>
public sealed record InventoryLocked(
    [property: SagaIdentity] Guid OrderId,
    IReadOnlyList<ReservedItem> ReservedItems) : IntegrationEvent;

/// <summary>
///     Reserved item details.
/// </summary>
public sealed record ReservedItem(
    Guid ProductId,
    Guid ReservationId,
    int Quantity);

/// <summary>
///     Event published when inventory reservation fails.
/// </summary>
public sealed record InventoryReservationFailed(
    [property: SagaIdentity] Guid OrderId,
    string Reason,
    IReadOnlyList<Guid>? UnavailableProductIds) : IntegrationEvent;

/// <summary>
///     Event published when inventory is confirmed.
/// </summary>
public sealed record InventoryConfirmed(
    [property: SagaIdentity] Guid OrderId) : IntegrationEvent;

/// <summary>
///     Event published when inventory confirmation fails.
/// </summary>
public sealed record InventoryConfirmationFailed(
    [property: SagaIdentity] Guid OrderId,
    string Reason) : IntegrationEvent;

/// <summary>
///     Event published when refund completes.
/// </summary>
public sealed record RefundCompleted(
    [property: SagaIdentity] Guid OrderId,
    Guid RefundTransactionId,
    Money Amount) : IntegrationEvent;

/// <summary>
///     Event published when refund fails.
/// </summary>
public sealed record RefundFailed(
    [property: SagaIdentity] Guid OrderId,
    string Reason) : IntegrationEvent;

/// <summary>The provider confirmed a partial refund.</summary>
public sealed record OrderPartRefunded(
    Guid OrderId,
    Guid RefundId) : IntegrationEvent;

/// <summary>A partial refund did not reach the buyer.</summary>
public sealed record OrderPartRefundFailed(
    Guid OrderId,
    Guid RefundId,
    string Reason) : IntegrationEvent;

#endregion

#region Timeout Messages

public sealed record PaymentTimeoutMessage : TimeoutMessage
{
    public PaymentTimeoutMessage() : base(TimeSpan.FromMinutes(30)) { }
    public Guid Id { get; init; }
}

public sealed record InventoryReservationTimeoutMessage : TimeoutMessage
{
    public InventoryReservationTimeoutMessage() : base(TimeSpan.FromMinutes(5)) { }
    public Guid Id { get; init; }
}

public sealed record GracePeriodTimeout : TimeoutMessage
{
    public GracePeriodTimeout() : base(TimeSpan.FromMinutes(5)) { }
    public Guid Id { get; init; }
}

public sealed record InventoryConfirmationTimeoutMessage : TimeoutMessage
{
    public InventoryConfirmationTimeoutMessage() : base(TimeSpan.FromMinutes(5)) { }
    public Guid Id { get; init; }
}

/// <summary>
///     Fires 4 hours after the saga enters the <c>Compensating</c> state (see OrderFulfillmentState in Ordering.Application).
///     If still compensating by then (refund/release stalled in DLQ), the saga is escalated to
///     <c>ManualInterventionRequired</c> so the operations team is notified.
///
///     Design rationale: Wolverine's transactional outbox guarantees at-least-once delivery of the
///     ReleaseInventory / RefundPayment commands.  The pod-crash scenario is handled automatically
///     because Wolverine re-delivers un-acknowledged outbox messages on restart.
///     This timeout guards against the pathological case where the downstream service (Inventory or
///     Stripe) permanently rejects the compensation — exhausting Wolverine's retry budget and parking
///     the command in the dead-letter table — leaving the saga alive but stuck forever.
/// </summary>
public sealed record CompensationStalledTimeoutMessage : TimeoutMessage
{
    public CompensationStalledTimeoutMessage() : base(TimeSpan.FromHours(4)) { }
    public Guid Id { get; init; }
}

#endregion

#region Saga Initiation Command

public sealed record StartOrderFulfillmentCommand(
    Guid OrderId,
    Guid CustomerId,
    string OrderNumber,
    Money TotalAmount,
    IReadOnlyList<OrderItemReservation> Items,
    string PaymentMethodId = "") : ICommand;

#endregion

#region Shipping Integration Events

public sealed record OrderReadyForShipping(
    Guid OrderId,
    string OrderNumber,
    IReadOnlyList<ShippingItem> Items,
    ShippingAddressDto Address) : IntegrationEvent;

public sealed record ShippingItem(
    Guid ProductId,
    string ProductName,
    int Quantity,
    decimal WeightKg);

public sealed record ShippingAddressDto(
    string RecipientName,
    string Street,
    string City,
    string State,
    string Country,
    string PostalCode,
    string Phone);

public sealed record ShipmentCreatedIntegrationEvent(
    Guid OrderId,
    Guid ShipmentId,
    string TrackingNumber,
    string CourierProvider,
    DateTime? EstimatedDeliveryDate) : IntegrationEvent;

/// <summary>
///     Published when shipping label creation fails.
///     Allows Ordering module to handle the failure gracefully.
/// </summary>
/// <summary>
///     Sent by Ordering when an order is cancelled after it was handed to
///     Shipping (paid and refunded): the label must be voided so the parcel is
///     not dispatched for an order the customer no longer pays for.
/// </summary>
public sealed record CancelShipmentCommand(
    Guid OrderId,
    string Reason) : ICommand;

public sealed record ShipmentCreationFailedEvent(
    Guid OrderId,
    string ErrorCode,
    string ErrorMessage) : IntegrationEvent;

public sealed record ShipmentDeliveredIntegrationEvent(
    Guid OrderId,
    Guid ShipmentId,
    string TrackingNumber,
    DateTime DeliveredAt) : IntegrationEvent;

#endregion

#region Stripe Webhook Events - Partial Refunds and Disputes

/// <summary>
///     Command dispatched when Stripe sends a charge.refunded webhook.
///     Handles both full and partial refunds initiated from Stripe dashboard or API.
/// </summary>
public sealed record ProcessStripeRefundWebhook(
    string ChargeId,
    string RefundId,
    decimal AmountRefunded,
    decimal TotalRefundedSoFar,
    string Currency,
    string StripeEventId,
    string? PaymentIntentId,
    string? Reason) : ICommand;

/// <summary>
///     Command dispatched when Stripe sends a charge.dispute.created webhook.
///     Disputes (chargebacks) require immediate attention — customer's bank initiated reversal.
/// </summary>
public sealed record ProcessStripeDisputeCreated(
    string DisputeId,
    string ChargeId,
    decimal Amount,
    string Currency,
    string Reason,
    string Status,
    string StripeEventId,
    DateTime? EvidenceDueBy,
    string? PaymentIntentId = null) : ICommand;

/// <summary>
///     Command dispatched when Stripe sends charge.dispute.updated webhook.
///     Tracks dispute lifecycle: needs_response → under_review → won/lost.
/// </summary>
public sealed record ProcessStripeDisputeUpdated(
    string DisputeId,
    string ChargeId,
    string Status,
    string StripeEventId,
    string? PaymentIntentId = null) : ICommand;

/// <summary>
///     Event published when a partial refund is successfully processed.
///     Saga may need to update order state or notify customer.
/// </summary>
public sealed record PartialRefundProcessed(
    [property: SagaIdentity] Guid OrderId,
    string RefundId,
    decimal AmountRefunded,
    decimal TotalRefundedSoFar,
    decimal OriginalAmount) : IntegrationEvent;

/// <summary>
///     Event published when a dispute is created against an order.
///     Finance team must respond with evidence before deadline.
/// </summary>
public sealed record DisputeCreatedForOrder(
    [property: SagaIdentity] Guid OrderId,
    string DisputeId,
    decimal Amount,
    string Reason,
    DateTime? EvidenceDueBy) : IntegrationEvent;

/// <summary>
///     Event published when dispute outcome is determined.
/// </summary>
public sealed record DisputeResolved(
    [property: SagaIdentity] Guid OrderId,
    string DisputeId,
    DisputeOutcome Outcome) : IntegrationEvent;

/// <summary>
///     A full refund was made outside the order flow (Stripe dashboard,
///     support tooling) and the ledger now shows the payment refunded. The
///     order must follow: an unshipped order is cancelled (no second refund)
///     and its stock returned.
/// </summary>
public sealed record OrderRefundedExternally(
    Guid OrderId,
    string RefundId,
    decimal Amount) : IntegrationEvent;

/// <summary>
///     Stripe reported that a refund we (or the dashboard) issued failed after
///     it was accepted (<c>charge.refund.updated</c> with status failed). The
///     customer has NOT got the money back; finance must act.
/// </summary>
public sealed record ProcessStripeRefundFailed(
    string RefundId,
    string? PaymentIntentId,
    decimal Amount,
    string Currency,
    string? FailureReason,
    string StripeEventId) : ICommand;

/// <summary>
///     The provider reported the final result of a refund it had accepted earlier.
/// </summary>
public sealed record ExternalRefundSettled(
    string ExternalRefundId,
    bool Succeeded,
    string? FailureReason) : IntegrationEvent;

/// <summary>
///     Sent by Ordering to return stock for an order whose reservations were
///     already confirmed (deducted): a paid order cancelled before shipping,
///     a lost dispute, an external refund. Inventory adds the confirmed
///     quantities back once per reservation.
/// </summary>
public sealed record RestockOrderInventoryCommand(
    Guid OrderId,
    string Reason) : ICommand;

/// <summary>
///     Puts refunded units back on the shelf. The quantities are totals for the order, not
///     additions, so the message can arrive twice or out of order.
/// </summary>
public sealed record RestockRefundedItemsCommand(
    Guid OrderId,
    Guid RefundId,
    IReadOnlyList<RefundedItem> Items) : ICommand;

/// <summary>Units of one product that came back.</summary>
public sealed record RefundedItem(Guid ProductId, int Quantity);

/// <summary>
///     Admin "retry" of a stuck saga step. The saga re-sends the command of
///     the step it is waiting on (idempotent downstream) with a fresh timeout,
///     instead of firing the step's timeout, which cancelled the order.
/// </summary>
public sealed record RetryOrderFulfillmentStep(
    [property: SagaIdentity] Guid OrderId,
    string ExpectedState,
    string RequestedBy) : ICommand;

/// <summary>
///     Tells the Shipping module to poll the courier for one shipment.
/// </summary>
public sealed record RefreshShipmentTrackingCommand(Guid ShipmentId) : ICommand;

public enum DisputeOutcome
{
    Won = 0,
    Lost = 1,
    ChargeRefunded = 2,
    WarningClosed = 3
}

#endregion
