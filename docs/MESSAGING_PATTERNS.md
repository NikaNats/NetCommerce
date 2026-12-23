# Messaging Patterns

Complete reference for Wolverine messaging, the order fulfillment saga, integration events, and real-time notifications in NetCommerce.

## Wolverine Configuration

Wolverine serves as the in-process message bus with PostgreSQL-backed transactional outbox. Configuration is in `Program.cs`:

```csharp
builder.UseWolverineMessaging(opts =>
{
    opts.CodeGeneration.TypeLoadMode = TypeLoadMode.Static; // handler code is generated and committed
}, additionalConfig: opts =>
{
    opts.Discovery.IncludeAssembly(typeof(CreateProductCommand).Assembly);   // one line per module
    // ...
});
```

### Key Design Decisions

| Decision | Rationale |
|---|---|
| `TypeLoadMode.Static` | Pre-generated handler code for Native AOT — no runtime reflection |
| PostgreSQL outbox | Same database as domain state — true transactional guarantees |
| Cascading messages | Handler return values auto-publish as new messages |
| Eager transactions | Every handler runs in one transaction: its data, its outgoing messages and the "handled" mark of the incoming message commit together |
| Lightweight for provider calls | Handlers that call a payment or courier provider do not hold a database transaction during the call |
| Dead letter queue | Failed messages routed to DLQ after retry exhaustion |

## Integration Events

Modules never reference each other's code. What one module must tell another is a message in
`src/Domain.Shared/NetCommerce.Domain.Shared/Events/`. A message exists only when something handles it.

Next to the [saga messages](#saga-messages), these cross a module boundary:

| Message | From | Handled by | Why |
|---|---|---|---|
| `OrderPlacedIntegrationEvent` | Ordering | Ordering (email) | The customer gets the order confirmation |
| `OrderReadyForShipping` | Ordering | Shipping | Book the courier for a paid order |
| `ShipmentCreatedIntegrationEvent` | Shipping | Ordering | The order becomes `Shipped` with its tracking number |
| `ShipmentCreationFailedEvent` | Shipping | Ordering | The order waits for a person |
| `ShipmentDeliveredIntegrationEvent` | Shipping | Ordering | The order becomes `Delivered` |
| `CancelShipmentCommand` | Ordering | Shipping | The order was cancelled after the label was made |
| `RefundOrderPartCommand` | Ordering | Payments | Return part of the money |
| `OrderPartRefunded`, `OrderPartRefundFailed` | Payments | Ordering | The result of that refund |
| `OrderRefundedExternally` | Payments | Ordering | The whole amount was refunded in Stripe's dashboard |
| `DisputeCreatedForOrder`, `DisputeResolved` | Finance | Ordering | Hold the order while the bank decides |
| `RestockOrderInventoryCommand`, `RestockRefundedItemsCommand` | Ordering | Inventory | Units go back on sale |

## Order Fulfillment Saga

The `OrderFulfillmentSaga` orchestrates the complete order lifecycle across Inventory, Payments, and Ordering contexts. It uses Wolverine's saga persistence (PostgreSQL-backed) with explicit state management.

### State Machine

| State | Value | Description |
|---|---|---|
| `NotStarted` | 0 | Initial state |
| `ReservingInventory` | 1 | Awaiting stock reservation |
| `InGracePeriod` | 2 | Customer cancellation window (5 min) |
| `LockingInventory` | 3 | Escalating reservation to payment lock |
| `ProcessingPayment` | 4 | Awaiting Stripe webhook |
| `ConfirmingInventory` | 5 | Awaiting stock deduction confirmation |
| `Compensating` | 6 | Executing rollback (refund + release) |
| `Completed` | 7 | Successfully fulfilled |
| `Failed` | 8 | Terminal failure state |
| `ManualInterventionRequired` | 9 | Requires admin action |

### Saga Messages

#### Commands (Saga → Modules)

| Command | Target Module | Purpose |
|---|---|---|
| `StartOrderFulfillmentCommand` | Saga | Initiates the saga |
| `ReserveInventoryCommand` | Inventory | Reserve stock for order items |
| `LockInventoryForPaymentCommand` | Inventory | Escalate to payment lock |
| `ConfirmInventoryCommand` | Inventory | Permanently deduct stock |
| `ReleaseInventoryReservationCommand` | Inventory | Release reserved stock |
| `RequestPaymentCommand` | Payments | Initiate Stripe payment |
| `RefundPaymentCommand` | Payments | Refund on compensation |
| `FinalizeOrderCommand` | Ordering | Mark order Paid, then publish `OrderReadyForShipping` |
| `FailOrderCommand` | Ordering | Mark order failed |

#### Events (Modules → Saga)

All events carry `[SagaIdentity]` on `OrderId` for correlation:

| Event | Source Module | Purpose |
|---|---|---|
| `InventoryReserved` | Inventory | Stock successfully reserved |
| `InventoryReservationFailed` | Inventory | Insufficient stock |
| `InventoryLocked` | Inventory | Lock for payment acquired |
| `PaymentInitiated` | Payments | Stripe PaymentIntent created |
| `PaymentSucceeded` | Payments | Stripe webhook confirmed payment |
| `PaymentFailed` | Payments | Payment rejected |
| `InventoryConfirmed` | Inventory | Stock permanently deducted |
| `InventoryConfirmationFailed` | Inventory | Confirmation error |
| `RefundCompleted` | Payments | Refund processed |
| `RefundFailed` | Payments | Refund failed — needs manual intervention |

#### Timeout Messages

| Timeout | Duration | Trigger |
|---|---|---|
| `InventoryReservationTimeoutMessage` | 5 min | Stuck in ReservingInventory |
| `GracePeriodTimeout` | 5 min | Grace period elapsed |
| `PaymentTimeoutMessage` | 30 min | No Stripe webhook received |
| `InventoryConfirmationTimeoutMessage` | 5 min | Stuck in ConfirmingInventory |
| `CompensationStalledTimeoutMessage` | 4 hours | Refund not completing |

### Happy Path Flow

```
1. StartOrderFulfillmentCommand
   → State: ReservingInventory
   → Sends: ReserveInventoryCommand + InventoryReservationTimeoutMessage (5min)

2. InventoryReserved
   → State: InGracePeriod
   → Sends: GracePeriodTimeout (5min), OrderStatusChanged("StockSecured")

3. GracePeriodTimeout
   → State: LockingInventory
   → Sends: LockInventoryForPaymentCommand, OrderStatusChanged("ProcessingPayment")

4. InventoryLocked
   → State: ProcessingPayment
   → Sends: RequestPaymentCommand + PaymentTimeoutMessage (30min)

5. PaymentInitiated
   → Stores ExternalTransactionId, awaits webhook

6. PaymentSucceeded (from Stripe webhook)
   → State: ConfirmingInventory
   → Sends: ConfirmInventoryCommand + InventoryConfirmationTimeoutMessage (5min)

7. InventoryConfirmed
   → State: Completed
   → Sends: FinalizeOrderCommand, OrderStatusChanged("Success")
   → MarkCompleted()
```

### Compensation Flows

#### Payment Failure

```
PaymentFailed
  → State: Failed
  → Sends: ReleaseInventoryReservationCommand, FailOrderCommand
  → MarkCompleted()
```

#### Inventory Confirmation Failure

```
InventoryConfirmationFailed
  → State: Compensating
  → Sends: RefundPaymentCommand, ReleaseInventoryReservationCommand,
           FailOrderCommand, CompensationStalledTimeoutMessage (4h)
  → Saga stays open (NOT completed — awaits refund result)

RefundCompleted
  → State: Failed
  → MarkCompleted()

RefundFailed
  → State: ManualInterventionRequired
  → Saga persists for admin intervention
```

#### Timeout Escalation

All timeout handlers are **idempotent** — they check current state before acting:

```
InventoryReservationTimeoutMessage
  → Only acts if still in ReservingInventory
  → Sends: FailOrderCommand, MarkCompleted()

PaymentTimeoutMessage
  → Only acts if still in ProcessingPayment
  → Sends: ReleaseInventoryReservationCommand, FailOrderCommand, MarkCompleted()

CompensationStalledTimeoutMessage
  → Only acts if still in Compensating (after 4h)
  → State: ManualInterventionRequired
```

### NotFound Handlers

The saga has a `NotFound` handler for every message that can arrive after the saga is completed or deleted. These prevent Wolverine from throwing exceptions on late-arriving messages:

```csharp
public static void NotFound(InventoryReserved message, ILogger logger)
    => logger.LogWarning("Late InventoryReserved for completed saga {OrderId}", message.OrderId);
```

A payment that arrives after its order was cancelled is not just logged: `NotFound(PaymentSucceeded)` sends the money back.

## Stripe Webhook Events

The payment webhook endpoint processes these Stripe event types:

| Stripe Event | Command Dispatched | Description |
|---|---|---|
| `payment_intent.succeeded` | `ProcessExternalPaymentConfirmation` | Payment confirmed |
| `payment_intent.payment_failed` | `ProcessExternalPaymentConfirmation` | Payment rejected |
| `payment_intent.canceled` | `ProcessExternalPaymentConfirmation` | Payment cancelled |
| `charge.refunded` | `ProcessStripeRefundWebhook` | Refund processed |
| `charge.dispute.created` | `ProcessStripeDisputeCreated` | Dispute opened |
| `charge.dispute.updated` | `ProcessStripeDisputeUpdated` | Dispute status change |
| `charge.dispute.closed` | `ProcessStripeDisputeUpdated` | Dispute resolved |

See [WEBHOOK_REFERENCE.md](WEBHOOK_REFERENCE.md) for the complete webhook integration specification.

## Real-Time Notifications

Order status updates are pushed to clients via SignalR:

```csharp
public record OrderStatusChanged(Guid OrderId, string Status, string Message) : IOrderNotification;
```

The SignalR hub is mapped at `/api/messages`. Status messages are published as cascading saga messages:

| Status | Trigger |
|---|---|
| `"StockSecured"` | Inventory reserved |
| `"ProcessingPayment"` | Grace period elapsed |
| `"Success"` | Order completed |
| `"Error"` | Order failed |

## Wolverine Handler Pattern

Handlers are static classes with the `[WolverineHandler]` attribute:

```csharp
[WolverineHandler]
public static class PaymentCompletedDomainEventHandler
{
    // The return value becomes the next message
    public static PaymentSucceeded Handle(PaymentCompletedDomainEvent domainEvent, ILogger logger)
        => new(domainEvent.OrderId, ...);
}
```

### Cascading Messages

Handler return values are automatically published via the transactional outbox:

| Return Type | Behavior |
|---|---|
| Single message | Published as one outgoing message |
| A tuple or `object[]` | Each item is published; `null` items are skipped |
| `void` / `Task` | No cascading message |

### Transactional Outbox

Messages are persisted in the same database transaction as domain state changes. This works because all modules and
Wolverine share one database; the messages of every module are in the `wolverine` schema:

```
BEGIN TRANSACTION
  1. Save domain entity changes (EF Core)
  2. Save outgoing messages (wolverine_incoming_envelopes for local queues,
     wolverine_outgoing_envelopes for external ones)
COMMIT

Wolverine delivers them after the commit. If the pod dies first, another pod
takes the messages over after about a minute.
```

This guarantees at-least-once delivery. Handlers must be **idempotent**.

### Retries

`MessageRetryPolicy` decides what happens when a handler throws. The failed attempt is rolled back, so nothing it
did is kept.

| Error | Retries |
|---|---|
| Database conflict or lost connection | After 50, 150 and 400 ms, then as below |
| Anything else | After 5 s, 30 s and 2 min, also across a restart |

After the last retry the message goes to the dead letter queue. All retries together end before the shortest saga
timeout (5 minutes). `InvokeAsync`, where a caller is waiting, uses only the short retries.

## Dead Letter Queue

Messages that fail after retry exhaustion are routed to the dead letter queue. Admin endpoints provide management:

| Endpoint | Method | Description |
|---|---|---|
| `GET /api/admin/dlq` | GET | List dead-lettered messages |
| `POST /api/admin/dlq/{id}/replay` | POST | Replay a single message |
| `DELETE /api/admin/dlq/{id}` | DELETE | Discard a message |
| `POST /api/admin/dlq/bulk-replay` | POST | Replay messages by type filter |

See [OPERATIONS.md](OPERATIONS.md) for DLQ monitoring procedures.

## Finding a handler

Search for `Handle(<MessageName>` in `src/`. After you add, rename or remove a handler, regenerate the committed handler
code, or the API will not start:

```shell
dotnet run --project src/Api -- codegen write
```

## Related Documentation

- [Architecture](ARCHITECTURE.md) — module boundaries and design principles
- [Architecture Diagrams](ARCHITECTURE_DIAGRAMS.md) — visual flow diagrams
- [Webhook Reference](WEBHOOK_REFERENCE.md) — Stripe webhook processing
- [Operations](OPERATIONS.md) — DLQ management and monitoring
- [Financial Integrity](FINANCIAL_INTEGRITY_MATRIX.md) — reconciliation engine
