# Domain Model

The aggregates, what each one protects, and where to find it. Properties are not listed here: the classes are short and
the code is always right.

Every aggregate derives from `AggregateRoot<Guid>`. Setters are private, so state changes only through the methods below,
and PostgreSQL's `xmin` column stops two writers from overwriting each other.

## Catalog

**`Product`** (`src/Catalog/Domain/Products`): `Draft` → `Published` → `Archived`.

- Name, SKU and a price above zero are required. The SKU is unique.
- The address (`Slug`) is made from the name and the SKU. Georgian letters are romanized, so two products with the same
  name still get different addresses.
- `VendorId` is the owner. A product without one belongs to the shop.
- A product is archived, never deleted: old orders still point to it.

**`Category`**: a tree through `ParentCategoryId`. Its slug is unique, and a name without any letter or digit is refused.

## Basket

**`ShoppingBasket`** lives in Redis, one per customer. Name, price and photo always come from the catalog
(`BasketPricer`), never from the request.

## Ordering

**`Order`** (`src/Ordering/Ordering.Domain/Orders`):

`Submitted` → `AwaitingValidation` → `StockConfirmed` → `Paid` → `Shipped` → `Delivered`, with `Cancelled` and `OnHold`
beside them.

- Items keep the title, price, tax and weight of the moment of the order.
- `IdempotencyKey` is unique per customer, so pressing the button twice makes one order.
- `RequestPartialRefund` never returns more units or money than were bought.
- `ErasePersonalData` works only on closed orders.

The steps between `Submitted` and `Paid` are led by `OrderFulfillmentSaga`, see [Messaging Patterns](MESSAGING_PATTERNS.md).

## Inventory

**`Stock`** (`src/Inventory/Inventory.Domain/Stock`): one per product.

- Available = quantity − units held by active and pending-payment reservations. It never goes below zero.
- A reservation goes `Active` → `PendingPayment` → `Confirmed`, or ends as `Released` or `Expired`. Only a confirmation
  lowers the quantity. `Restocked` means that refunded units came back.

See [Inventory Patterns](INVENTORY_PATTERNS.md) for the locking.

## Payments

**`PaymentTransaction`** (`src/Payments/Payments.Domain/Transactions`): `Pending` → `Processing` → `Completed`, `Failed`
or `Refunded`.

- `OutcomeUnknown` means that the provider did not answer. Nobody is charged or refunded on a guess: the real outcome is
  looked up later.
- Refunds together never exceed the paid amount.

## Shipping

**`Shipment`** (`src/Shipping/Shipping.Domain`): `LabelCreated` → `InTransit` → `Delivered`, or `Failed` / `Cancelled`.
One per order.

## Finance

- **`FinancialAuditEntry`**: refunds, disputes and alerts. Entries are only added, never changed.
- **`ReconciliationSession`**: one daily comparison of the shop's payments with the provider's, with its discrepancies.
- **`ProcessedWebhookEvent`**: remembers which Stripe events were handled, so each one counts once.

## Shared types

| Type | Rule |
|---|---|
| `Money` | An amount and an ISO 4217 currency, `GEL` by default. Different currencies cannot be added |
| `MoneyRounding` | The only place that rounds money: two decimals, half away from zero |
| `PriceBreakdown` | List price, discounts and tax of one order line |
| `Result<T>`, `Error` | Expected failures are returned, not thrown. An `Error` carries its HTTP status |

## Domain events

An event exists only when something listens to it.

| Event | Listener |
|---|---|
| `ProductUpdatedDomainEvent`, `ProductPriceChangedDomainEvent`, `ProductImagesChangedDomainEvent`, `ProductPublishedDomainEvent`, `ProductArchivedDomainEvent` | Catalog clears the cached product |
| `PaymentCompletedDomainEvent` | Payments tells the saga that the order is paid |
| `PaymentFailedDomainEvent` | Payments tells the saga that the payment failed |

> [!NOTE]
> The kernel can map strongly typed ids (`IStronglyTypedId<T>`), and the [project constitution](../.specify/memory/constitution.md)
> asks for them, but the entities use plain `Guid` today.

## Related Documentation

- [Architecture](ARCHITECTURE.md)
- [Messaging Patterns](MESSAGING_PATTERNS.md)
- [Financial Integrity](FINANCIAL_INTEGRITY_MATRIX.md)
