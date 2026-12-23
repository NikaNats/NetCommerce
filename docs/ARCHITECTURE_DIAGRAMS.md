# Architecture Diagrams

The system at the first three levels of the [C4 model](https://c4model.com), the life of an order, and the database.
Larger interactive versions are in [`diagrams/`](diagrams/README.md).

## Level 1: who uses the shop

```mermaid
flowchart LR
    Customer([Customer]) --> Shop
    Staff([Vendor or admin]) --> Shop
    Shop["NetCommerce<br/>online shop"]
    Shop <-->|"payments, refunds, disputes"| Stripe
    Shop -->|"order emails"| Mail["Email provider"]
    Shop <-->|"labels, tracking"| Courier["Courier"]
```

## Level 2: what runs

```mermaid
flowchart LR
    Browser --> Web["Storefront<br/>Next.js, keeps the tokens"]
    Web --> API["API<br/>.NET 11 modular monolith"]
    Web --> KC["Keycloak<br/>accounts and sign-in"]
    API --> KC
    API --> PG[("PostgreSQL<br/>one schema per module<br/>+ messages and sagas")]
    API --> Redis[("Redis<br/>baskets, cache")]
    Web --> Redis
    API --> Files[("Product photos<br/>S3 or Azure Blob")]
    API <--> Stripe
    API -. "SignalR: order status" .-> Browser
```

## Level 3: inside the API

```mermaid
flowchart TB
    E["Endpoints: HTTP, rights, rate limits"] --> B{{"Wolverine<br/>commands, queries, messages"}}
    B --> Catalog & Ordering & Inventory & Payments & Shipping & Finance
    E --> Basket & Media
    Catalog & Ordering & Inventory & Payments & Shipping & Finance --> S["Domain.Shared<br/>messages, Money"]
    S --> K["Kernel<br/>Entity, AggregateRoot, ValueObject, Result"]
```

Inside a module, dependencies point inwards: Infrastructure → Application → Domain. `NetCommerce.Architecture.Tests`
fails the build when a module or a layer breaks this.

## The life of an order

```mermaid
stateDiagram-v2
    [*] --> ReservingInventory: order placed
    ReservingInventory --> InGracePeriod: stock reserved
    ReservingInventory --> Failed: no stock, or 5 min
    InGracePeriod --> LockingInventory: 5 min to cancel are over
    LockingInventory --> ProcessingPayment: stock locked
    LockingInventory --> Failed: lock failed
    ProcessingPayment --> ConfirmingInventory: paid
    ProcessingPayment --> Failed: declined, or 30 min
    ConfirmingInventory --> Completed: stock deducted
    ConfirmingInventory --> Compensating: could not deduct
    Compensating --> Failed: money returned
    Compensating --> ManualInterventionRequired: refund failed, or 4 h
    Completed --> [*]
    Failed --> [*]
```

A cancellation works in every state. It releases the stock and, when the customer has paid, goes through `Compensating`.
[Messaging Patterns](MESSAGING_PATTERNS.md) lists every message.

## One purchase

```mermaid
sequenceDiagram
    participant C as Customer
    participant A as API
    participant O as Ordering (saga)
    participant I as Inventory
    participant P as Payments
    participant S as Stripe
    C->>A: POST /orders with X-Idempotency-Key
    A->>O: CreateOrderCommand
    A-->>C: 202 Accepted
    O->>I: ReserveInventoryCommand
    I-->>O: InventoryReserved
    Note over O: grace period
    O->>I: LockInventoryForPaymentCommand
    I-->>O: InventoryLocked
    O->>P: RequestPaymentCommand
    P->>S: payment
    S-->>A: signed webhook
    A->>P: ProcessExternalPaymentConfirmation
    P-->>O: PaymentSucceeded
    O->>I: ConfirmInventoryCommand
    I-->>O: InventoryConfirmed
    O-->>C: live status over SignalR
```

## The database

One PostgreSQL database, `netcommerce`. No foreign key or join crosses a schema.

| Schema | Tables |
|---|---|
| `catalog` | `products`, `product_images`, `product_attributes`, `categories` |
| `ordering` | `orders`, `order_items`, `order_refunds`, `order_refund_lines` |
| `inventory` | `stocks`, `stock_reservations` |
| `payments` | `payment_transactions`, `payment_refunds` |
| `shipping` | `shipments` |
| `finance` | `financial_audit_log`, `ReconciliationSessions`, `ReconciliationDiscrepancies`, `processed_webhook_events` |
| `wolverine` | messages waiting to be handled, dead letters, saga state |

## Related Documentation

- [Architecture](ARCHITECTURE.md): design principles and module structure
- [Decisions](adr/README.md): why it is built this way
- [Deployment](DEPLOYMENT.md): how it runs in production
