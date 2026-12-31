# Changelog

All notable changes to NetCommerce, organized by development phase.

## Tests for the Critical Paths

**Status:** Complete

### Fixed
- **"Payment failed" pressed on a paid order cancelled it and kept the customer's money.** The recovery endpoint now refuses; cancel the order instead, which also returns the money.
- **A force-cancelled paid order did not stop the courier**, so the parcel could go out after the refund. `notifyCustomer` was also ignored; the customer now gets the usual cancellation email.

## Security Audit Fixes

**Status:** Complete

### Changed (needs action when upgrading)
- **The database must prove who it is.** Save the CA certificate of the database service as `infra/server/database-ca.crt` before the update; without it the new version does not start and the old one keeps running. `DB_SSL_MODE` is gone. See [SERVER.md](SERVER.md).
- **Only an administrator can change or delete a category.** A vendor can still add one.
- `GET /api/v1/media/upload-url` is refused with Azure storage. Use `POST /api/v1/media/upload`.

### Fixed
- **Anyone with an account could hold the whole stock without a card.** The card is now checked with Stripe before the order exists, an order has at most 99 pieces of one product, and a customer has at most 5 unpaid orders.
- **An order could name a card that another customer had saved.** It must now belong to the buyer.

## New Storefront

**Status:** Complete

### Changed (needs action when upgrading)
- **Run `--migrate-only`:** Catalog has a new migration for the search. It creates the PostgreSQL extension `pg_trgm`, so the database user needs the right to do that, or an administrator creates the extension first.
- The storefront has a new look in light and dark. Tokens, components and budgets are in [DESIGN_SYSTEM.md](DESIGN_SYSTEM.md).

### Added
- **A visitor can fill the basket without an account.** It moves into the account at sign-in. An order still needs an account.
- Search from every page (Ctrl+K), with suggestions. It understands Latin letters for Georgian words, plural forms and small typing errors.
- Categories with their own addresses, price filters, sorting, a list view, wishlist, comparison, recently viewed products, and "save for later" and "undo" in the basket.
- Checkout checks each field in place, reads Georgian phone numbers however they are typed, and keeps the form after a reload.
- API: `sort` and subcategories in `GET /api/v1/products`, and `GET /api/v1/inventory/products` for the stock of many products.
- Structured data for products, categories and the shop.
- `npm run demo`: the whole storefront without a backend. Browser tests run against it.

## Release Hardening — The Shop in a Real Browser

**Status:** Complete

Found by buying, selling and refunding in Chrome against the production compose stack and a real Keycloak.

### Fixed
- **Nobody could cancel an order (critical).** Keycloak gives every account three roles of its own, the audit entry was then longer than its column, and the cancellation failed with it, for customers and administrators. Test tokens did not have those roles; now they do.
- **Signing out did not sign out (critical).** The API ended the Keycloak session as the wrong client, Keycloak refused, and the next click signed the same person in without a password.
- **A photo could not be added to a saved product**, and with an S3-compatible store other than Amazon's the saved file was damaged or refused.
- A new category or a changed price took minutes to show, because the API kept old answers in a cache. That cache is gone.
- The checkout filled in the email as the name, and let the customer edit a name and email that were then ignored. Both now come from the account.
- A cancelled order read "Could not be completed" until the page was reloaded, and an open order page stopped updating once the order was confirmed.
- Audit entries said "anonymous" instead of who acted.

## Release Hardening — Audit Against the Production Checklist

**Status:** Complete

### Changed (needs action when upgrading)
- **Run `--migrate-only`:** Finance has a new migration. It drops the empty table `finance.pii_vault_entries`.
- **A vendor can change only the stock of their own products.** Manual reservations, the low-stock list and deleting photos need the `admin` role.
- **`X-Tenant-ID` is ignored.** The tenant comes only from the token.
- Clearing the basket and other commands without a result answer `204`. Every error is problem details, `429` included, with `Retry-After`.

### Fixed
- **Two products with the same name, or with a Georgian name, could end up with the same or an empty address.** Georgian letters are now romanized, and the SKU is part of the address. Existing products keep their address until they are edited.
- **Prices were rounded in different ways in different places.** Half a tetri now always rounds up, everywhere.
- **Who changed the stock and why was not recorded anywhere.** It is now logged.
- A broken server could look healthy for 30 seconds, because health answers were cached.

### Added
- CodeQL, a vulnerability scan of the image, an SBOM and build provenance. GitHub Actions are pinned to exact versions.
- Tests for rights and error formats (`Journey/ApiRulesTests`), and for overselling through the real message pipeline.
- [Decision records](adr/README.md).

### Removed
- Encryption of personal data columns and token exchange. They were documented, but nothing used them.
- Events, commands, packages and settings that nothing used, and tests that could not fail.

## Release Hardening — Whole-Shop Tests

**Status:** Complete

### Fixed
- **The refund of a cancelled paid order could get lost (critical).** One short outage of Stripe was enough: the order was cancelled and the customer told so, but the money never went back and nobody was told. The refund is now retried for about three minutes, and after that, or when Stripe refuses it, the shop gets an email (`Ordering:Alerting:Email`).
- **A payment that arrived while the cancellation of its order was still queued was ignored**, so the customer could stay charged.
- The card form answered 500 instead of 503 when Stripe could not be reached.

### Added
- `Journey/ShopJourneyTests`: the real API over HTTP with PostgreSQL, Redis and a fake Stripe, from the purchase to the delivery, with refunds, disputes, coupons and outages.

### Removed
- `OrderInventoryConfirmationFailedIntegrationEvent`. Its refund path had no retry; `RefundPaymentCommand` replaces it.

## Release Hardening — Code Quality

**Status:** Complete

### Changed (needs action when upgrading)
- **Run `--migrate-only`:** Payments and Ordering each have a new migration. They only add and replace indexes.

### Fixed
- **Every refund and dispute notification from Stripe failed (critical).** They carry no payment id of their own, and the duplicate check could not store that. Only payment notifications got through.
- **A cancelled order could be refunded twice.** When the stored state of its fulfilment could not be read, the cancel path took it for finished and asked for a refund next to the one the fulfilment asks for.
- **The bulk retry of stuck orders took any N of them**, not the oldest N.
- **A new product photo could stay missing in baskets for up to an hour**, because nothing cleared the cached product.
- **Tracking stopped at the 200 oldest open shipments.** Parcels that never get a courier scan could keep newer ones from ever being marked as delivered.
- **One payment that could not be checked ended the search for charges on failed orders.**
- The webhook duplicate check grew forever. Rows older than 90 days are now deleted once a day.

### Changed
- Order lists, turnover, payment checks and the daily comparison with the payment provider use indexes. Low stock is worked out in PostgreSQL, not from every product in memory.

### Removed
- Repositories and queries that nothing called.

## Release Hardening — One Server

**Status:** Complete

### Changed (needs action when upgrading)
- **The shop runs on one server with `./shop`**, in `infra/server`. The Kubernetes files are gone. See `SERVER.md`.
- **The API opens at most 37 database connections instead of 90.** `max_connections` can be lowered to 50.
- **Set `ALERT_EMAIL`** (`Ordering__Alerting__Email` and `Finance__Alerting__FinanceAlertEmail`). Paid orders that need a person used to reach only PagerDuty or the log.
- The production realm is now in the repository, without secrets: `infra/server/keycloak/netcommerce-realm.json`. Keycloak fills the secrets in from its environment.

### Removed
- **Meilisearch.** The shop never used it: catalog and admin search run in PostgreSQL. `GET /api/v1/products/search` and `POST /api/admin/search/rebuild` are gone. Remove `ConnectionStrings__meilisearch` and `MEILI_MASTER_KEY` from the settings.

### Added
- Update with a backup first, and a return to the old version when the new one does not answer.
- An encrypted nightly backup of both databases and the photos at another company, and a restore into an empty server.
- A check every 5 minutes that reports to an outside service, so somebody learns even when the whole server is down.
- A drill on GitHub that installs, updates, breaks, loses and restores the shop.

## Release Hardening — Georgian Market

**Status:** Complete

### Changed (needs action when upgrading)
- **Set `Shop__LegalName`, `Shop__IdentificationNumber`, `Shop__Address`, `Shop__Email`, `Shop__Phone` and `Shop__WebsiteUrl` on the API.** Without them it does not start in Production. They replace `SHOP_LEGAL_NAME`, `SHOP_ADDRESS`, `SHOP_EMAIL` and `SHOP_PHONE` of the web app.
- **No VAT until you say so.** A shop that is a registered VAT payer must set `Ordering__Tax__VatRegistered` to `"true"`, or new orders carry no VAT. See `PRODUCTION_RUNBOOK.md` → VAT.
- **Delivery only in Georgia by default.** For other countries add `Shipping__Rates__Countries__0`, `__1` and so on.
- **`configmap.yaml` sends parcels by hand.** Set `Couriers__ManualShipping` to `"false"` to keep the courier APIs.
- **Administrators need a one-time code.** A realm imported earlier needs the new flows and mappers first, or nobody can manage the shop. See `PRODUCTION_RUNBOOK.md` → Administrators sign in with a code.
- **Personal data on closed orders is erased after 3 full calendar years.** Change `Ordering__Retention__Years` before upgrading if you must keep it longer.
- **Run `--migrate-only`:** Ordering has a new migration.

### Added
- What customers paid in the last 12 months, on `/admin/orders`, with a warning before the VAT registration limit.
- The order email is the full contract: items, delivery, total, seller, right of withdrawal and its form.
- Legal pages have the identification number, a withdrawal form, how to complain and how long data is kept.
- `GET /api/v1/shop`: the seller, the delivery countries and whether the shop is a VAT payer.

### Fixed
- **`AdminElevated` endpoints refused everyone**, because the realm never put `auth_time` in the token.
- VAT inside the delivery fee was not counted.
- The menu had no sign-in link. Form errors are now linked to their fields, and each product page names one canonical address.

## Release Hardening — Payment Module

**Status:** Complete

### Changed (needs action when upgrading)
- **Run `--migrate-only`:** Payments, Ordering and Inventory each have a new migration.
- **Subscribe the Stripe webhook to `refund.updated` and `refund.failed`.** Without them a refund that Stripe settles later is noticed only by the job that checks open refunds.

### Added
- **Partial refunds.** Staff choose units, the delivery fee, or both on the order page. The buyer gets back what they paid for those units, discount included, and an email with the amount. The items go back in stock only when staff say so.
- **One set of rules for every payment provider** (`IPaymentGateway`): start, block, capture, void, refund, look up. `Payments:Provider` chooses who takes new payments; an existing payment always goes back to the provider that took it. Providers that send the buyer to their own page fit the same rules. See `ARCHITECTURE.md` → Payment Providers.
- **Shared provider tests.** Stripe and a test bank with its own payment page run the same tests, lost answers and repeated notifications included.

### Fixed
- **A lost answer from Stripe was treated as a declined card**, so an order could be cancelled although its money had been taken. Such a payment now waits as `OutcomeUnknown` until Stripe says what happened.
- **The payment timeout cancelled the order without asking the provider.** It now asks first, and closes an unfinished payment at the provider before it cancels.
- **A webhook for a payment whose answer was lost found no payment.** It now finds it by the order id that Stripe keeps with the payment.
- A full refund or a cancellation after earlier refunds returns only what is left.

## Release Hardening — Audit Fixes

**Status:** Complete

### Changed (needs action when upgrading)
- **`AllowedHosts` needs the internal API name** that the storefront uses in `API_BASE_URL`, next to the public host. Without it the API answers the storefront with 400.
- **The tax table is no longer acknowledged in `configmap.yaml`.** The API refuses to start in Production until finance has checked the rates and `Ordering__Tax__AcknowledgedInProduction` is `"true"`.
- **`Finance__Alerting__FinanceAlertEmail` has no default.** It used to be an address at `company.com`. Set it, or payment alerts reach only the log.
- **Alerts on `wolverine_dlq_new_messages_total` or `wolverine_dlq_message_age_seconds`** must move to `wolverine_dlq_message_count` and `wolverine_dlq_oldest_message_age_seconds`. The old ones were never exported.

### Fixed
- **All shoppers shared one rate limit (critical).** Every storefront call came from one address, so the whole shop had 100 requests and 5 sign-ins or refreshes a minute. Limits are now per user, or per visitor address before sign-in. See `SECURITY.md` → Rate Limiting.
- **No release could be published.** The release check refused its own manifests. Pull requests now run the same check.
- **Failed messages were invisible.** The dead letter monitor and the admin list asked for columns that do not exist. They now also have tests against the real table.
- **Our own metrics were never exported**, among them the count of orders that need a person.
- **A failed reconciliation was logged as a success** and not repeated. It is now an error, and the date runs again every day within `CatchUpDays`.
- **Timed-out POST requests were sent again**, which could print a second courier label or send a second email. Only GET and other safe requests are retried.
- Error texts from .NET, EF Core and Npgsql no longer reach the caller, only our own.
- The buyer's email address is no longer written to the log.

## Release Hardening — Prices, Coupons, Language and Errors

**Status:** Complete

### Changed (needs action when upgrading)
- **Catalog prices include VAT.** The buyer pays the price shown. The VAT inside it is broken out in the checkout, and no longer added on top (100 GEL used to become 118 GEL). Check that every catalog price is the final price before upgrading. Orders placed earlier keep their totals. Run `--migrate-only`: Ordering has a new migration.
- **No coupons by default.** The sample codes, such as the 25% `FIRSTORDER`, worked in production. They now exist only in `appsettings.Development.json`. See `DEPLOYMENT.md` → Coupons.
- **Georgian is the default language**, with English one click away: every page, the order emails and the sign-in page. An existing Keycloak realm needs one setting. See `DEPLOYMENT.md` → Languages.

### Added
- `POST /api/v1/orders` accepts `language` (`ka` or `en`). The order's emails are written in it.
- Error answers carry a stable `code`. See `API_REFERENCE.md` → Order error codes.

### Fixed
- **Technical text reached the buyer.** Exception messages, setting names and English server text no longer appear in the shop. Each failure has its own text in both languages, and an unexpected one gives a reference for support. The details go to the log.
- The buyer no longer sees internal cancellation reasons, only one written by the shop or by the buyer.
- The loaded fonts were never applied, because their class names were built wrongly.
- The checkout and the basket were wider than a phone screen.

---

## Release Hardening — Reliable Messaging

**Status:** Complete

### Changed (needs action when upgrading)
- **One database.** All modules share the database in `ConnectionStrings__DefaultConnection`, one schema each. The per-module connection strings are refused at startup. See `DEPLOYMENT.md` → One database for the settings, the connection budget and how to move existing data.

### Fixed
- **Payments were never confirmed on a migrated database (critical).** The Stripe webhook answered 500, because the modules wrote messages to envelope tables of their own that lacked Wolverine's `group_id` column. All modules now write to the `wolverine` schema, which Wolverine creates and upgrades itself, also in `--migrate-only`.
- **A crash lost messages (critical).** Wolverine recovers messages only from its own schema, never from the per-module tables. The old tables are dropped when empty and kept as `*_retired` when they hold messages.
- **An order could be saved without its fulfilment (critical).** The order and the message that starts its saga were two commits. Every handler now runs in one transaction with its messages.
- **One error sent a message to the dead letter queue.** `MessageRetryPolicy` retries database conflicts at once, and every error after 5 seconds, 30 seconds and 2 minutes.
- **A Keycloak outage took all pods out of rotation.** It now reports `Degraded`, as do a full dead letter queue and a failing reservation cleanup job. PostgreSQL and Redis still fail readiness.

### Tests
- `IntegrationTestFixture` and the load suites build the database with the real migrations and use durable queues, as production does. Creating tables from the EF model had hidden the missing column.
- New tests: a signed webhook through the real bus, an order rolled back when its message cannot be stored, a retry after a failed save, readiness without Keycloak, the envelope table upgrade, and the transaction mode of query and payment handlers.

---

## Release Hardening — Inventory Concurrency

**Status:** Complete | Found by the weekly load suite, which had been red since 2026-10-11

### Fixed
- **Oversell in checkout reservations (critical).** `ReserveInventoryHandler` (the saga path every checkout takes) loaded reservations in the same statement as `SELECT ... FOR UPDATE`. Under READ COMMITTED, a waiter that acquired the lock saw the fresh stock row but a stale reservation set, so concurrent orders for one product over-allocated (40 of 40 reservations succeeded against 10 units). All stock locks now go through `StockRowLocks.LockAsync` in their own statement, with the aggregate loaded afterwards. The same fix applies to payment-lock and confirm, plus `StockRepository.GetByProductIdForUpdateAsync`.
- **Lost reservations on `POST /api/v1/inventory/reserve`.** `ReserveStockHandler` took its row lock outside any transaction, so the lock was released immediately and concurrent reservers failed with `409` on `xmin` collisions (30 of 5,000 succeeded against ample stock). It now runs in an execution-strategy transaction, clears the change tracker per attempt (a transient retry could otherwise persist a duplicate reservation), and shares the lock-then-load rule.
- Reservation loads for reserving now fetch only non-terminal reservations; unpruned Confirmed/Released history no longer slows every reservation of a popular product.

### Tests
- New `PartitionedStockHandlerTests.*_ConcurrentOrdersForOneProduct_ShouldNeverOversell` (real PostgreSQL, 40 concurrent reservers, 10 units) for both reserve paths. Both failed before the fix.
- Single-key saturation now asserts zero lost reservations and zero failed requests. Its P99/P50 ratio gate, which flagged orderly FIFO tail latency and passed while 99% of requests failed fast, is replaced by a head-of-queue stall bound. Warm-up now exercises the real reserve path.
- Load suites now capture console output (`[assembly: CaptureConsole]`), so CI logs show each suite's metrics.
- Weekly saturation burst resized from 5,000 to 1,500 requests per 10s to fit measured single-row capacity (see `INVENTORY_PATTERNS.md` → Hot-Product Capacity).

---

## Phase 10 — Documentation

**Status:** Complete

### Added
- Complete 18-document documentation suite covering all aspects of the project
- Root README with tech stack, quick start, project structure, and documentation index
- Architecture documentation with diagrams, domain model, and messaging patterns
- API reference covering all 56 endpoints across 12 endpoint groups
- Webhook reference with Stripe integration details
- Security documentation covering zero-trust auth, PII vault, rate limiting
- Financial integrity matrix documenting reconciliation engine and audit trail
- Native AOT verification guide with 5-checkpoint protocol
- Inventory patterns documenting reservation lifecycle and concurrency control
- Operations guide with DLQ management, reconciliation, and incident response
- Deployment guide with JIT/AOT comparison, Docker builds, and configuration
- Testing guide covering all 5 test projects and 608 tests
- Troubleshooting guide for common development and production issues
- Getting started, contributing, and developer workflow guides

### Removed
- 19 legacy draft documentation files superseded by new documentation suite

---

## Phase 9 — Final Corrections for Native AOT Compliance

**Status:** Complete | **Build Warnings:** 14 (down from 16)

### Fixed
- Admin endpoint 404 "black hole" — refactored `AdminFinanceEndpoints` and `AdminOrderRecoveryEndpoints` from `ControllerBase` to `IEndpointGroup` Minimal API pattern
- Wolverine `TypeLoadMode.Static` configuration for deterministic AOT handler loading
- Dockerfile `codegen write` step to pre-generate Wolverine handlers during build
- Added 12 DTOs to `ApiJsonContext` for admin endpoint JSON source generation

### Changed
- `AdminFinanceEndpoints`: 5 endpoints migrated to static Minimal API handlers
- `AdminOrderRecoveryEndpoints`: 6 endpoints migrated to static Minimal API handlers

---

## Financial Flow Hardening

**Status:** Complete | **Tests:** 608 passing (536 domain + 36 architecture + 36 integration)

### Fixed
- `PaymentWebhookEndpoints.HandleStripeWebhook` visibility changed from `private static` to `internal static` (allowing test access)
- `MultiTenancyExtensions` — fixed `AddMultiTenancyFilters` to use correct generic constraint
- `PartitionedStockHandlers` — fixed `ReserveInventoryBatchHandler` and `ConfirmInventoryBatchHandler` SQL queries to include `xmin` for optimistic concurrency
- `SagaPaymentHandlers.HandlePaymentTimeout` — fixed return type to match Wolverine handler convention
- `WolverineMessagingExtensions` — fixed `TypeLoadMode.Static` configuration reference
- `Program.cs` — removed duplicate `AddSignalR()` registration
- `FinancialAuditEntryConfiguration` — removed invalid `UseXminAsConcurrencyToken()` on non-aggregate entity
- `StockCommandHandlers` — fixed `FOR UPDATE` SQL to include `xmin` column
- `IntegrationTestFixture` — disabled `ReservationCleanupJob` during integration tests to prevent test interference

### Added
- `PaymentWebhookContractTests` — webhook idempotency and signature verification tests
- `ConcurrentInventoryStressTests` — concurrent reservation stress tests with FsCheck and NBomber

---

## Phase 6 — SharedKernel Complete Removal

**Status:** Complete | **Native AOT:** 0 IL2026 warnings

### Removed
- All legacy `SharedKernel` directories and assemblies
- Legacy type resolution infrastructure (type forwarders, assembly-level attributes)
- `SharedKernel.Domain`, `SharedKernel.Events`, `SharedKernel.Infrastructure` namespaces

### Changed
- All extension methods migrated to canonical `NetCommerce.Kernel.*` locations:
  - `KestrelExtensions` → `NetCommerce.Kernel.AspNetCore`
  - `WolverineMessagingExtensions` → `NetCommerce.Kernel.AspNetCore`
  - `MultiTenancyExtensions` → `NetCommerce.Kernel.EfCore`
- All types use canonical namespaces:
  - `NetCommerce.Domain.Shared.Money` (was `NetCommerce.SharedKernel.Domain.Money`)
  - `NetCommerce.Domain.Shared.Events.*` (was `NetCommerce.SharedKernel.Events.*`)

### Performance
- Startup time: -9.5%
- Binary size: -3.6%

---

## Phase 5 — Kernel Migration and SharedKernel Deprecation

**Status:** Complete

### Added
- `ITenantContext` interface in `NetCommerce.Kernel.Application`
- `HttpTenantContext` implementation in `NetCommerce.Kernel.Security`
- `NetCommerce.Domain.Shared` assembly for cross-module shared types
- Serialization migration guide for Wolverine outbox compatibility

### Changed
- `BaseDbContext` multi-tenancy filters now use `ITenantContext` interface
- All shared types moved to canonical `NetCommerce.Domain.Shared` namespace
- Money, PriceBreakdown, integration events, saga messages in Domain.Shared

### Deprecated
- All `SharedKernel.*` types marked `[Obsolete]` with migration guidance
- Legacy type locations retained as forwarding shims (removed in Phase 6)

---

## Initial Architecture

### Core
- .NET 10 Modular Monolith with Clean Architecture and DDD
- 9 bounded contexts: Catalog, Ordering, Inventory, Payments, Shipping, Media, Basket, Finance, Auth
- Strongly typed IDs with `IStronglyTypedId<T>` convention
- `Result<T>` pattern for business error handling (no exceptions)
- `Money` value object with GEL default currency

### Messaging
- Wolverine in-process message bus with transactional outbox
- `OrderFulfillmentSaga` — 10-state saga state machine coordinating order lifecycle
- Integration events for cross-module communication
- Domain events for intra-module side effects
- Dead letter queue with admin replay endpoints

### Data
- PostgreSQL 17 with 6 isolated schemas (catalog, ordering, inventory, payments, shipping, finance)
- EF Core 10 with `BaseDbContext`, `BaseRepository<T, TId>`, `StronglyTypedIdConvention`
- Redis 8 for basket storage and HybridCache L2
- MeiliSearch for product search with facets
- `xmin` optimistic concurrency across all aggregates

### Security
- Keycloak OIDC with zero-trust token validation
- 5 RBAC policies (AdminOnly, VendorOnly, CustomerOnly, OwnerOnly, AdminElevated)
- PII vault with AES-256-GCM encryption and blind indexes
- 5 rate limiting policies (Global, AuthStrict, Webhook, PerUser, AdminStrict)
- Enterprise Kestrel hardening (no server header, HTTP/3, request limits)

### Payments
- Stripe webhook-first payment processing with signature verification
- Webhook idempotency via `ProcessedWebhookEvent` deduplication
- Polly resilience policies for Stripe API calls

### Inventory
- Soft reservation model with 15-minute TTL
- Pessimistic locking (`SELECT ... FOR UPDATE`) with deterministic ordering
- Two-pass validate-then-reserve for atomic multi-item operations
- `ReservationCleanupJob` background service for leaked reservation recovery

### Finance
- T+1 daily reconciliation engine (internal vs external vs audit)
- Ghost charge detection via right-outer-join comparison
- Immutable `FinancialAuditEntry` append-only audit trail (SOX, PCI-DSS)
- `CriticalFinancialAlert` domain events for PagerDuty integration

### Infrastructure
- .NET Aspire 13.1 for local development orchestration
- Native AOT support with JSON source generation and Wolverine static codegen
- SignalR real-time notifications via Wolverine
- OpenTelemetry traces, metrics, and structured logging to Seq
- Idempotency filter for order creation endpoints
