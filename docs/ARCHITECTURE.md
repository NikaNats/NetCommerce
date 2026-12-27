# Architecture

NetCommerce is a **Modular Monolith** built with .NET 11. Each bounded context is a self-contained module with its own domain, application, and infrastructure layers. Modules communicate exclusively through Wolverine messaging with transactional outbox guarantees.

## Design Principles

| Principle | Implementation |
|---|---|
| **Domain-Driven Design** | Aggregates, entities, value objects, domain events per bounded context |
| **Clean Architecture** | Domain at the center, no outward dependencies |
| **Modular Monolith** | Single deployable unit, isolated module boundaries enforced by architecture tests |
| **CQRS** | Commands via Wolverine handlers, queries via direct repository access |
| **Event-Driven** | Integration events via transactional outbox, saga orchestration |
| **Result Pattern** | No exceptions for business errors — `Result<T>` everywhere |

## Module Boundaries

```
┌──────────────────────────────────────────────────────────────────────────┐
│                            API Layer                                     │
│  Minimal APIs · JSON Source Gen · Auth · Rate Limiting                    │
├──────┬──────┬──────┬──────┬──────┬──────┬──────┬────────────────────────┤
│      │      │      │      │      │      │      │                        │
│ Cata │ Bask │ Orde │ Inve │ Paym │ Ship │ Medi │       Finance          │
│ log  │ et   │ ring │ ntory│ ents │ ping │ a    │                        │
│      │      │      │      │      │      │      │                        │
├──────┴──────┴──────┴──────┴──────┴──────┴──────┴────────────────────────┤
│                     Wolverine Message Bus                                │
│              Transactional Outbox · Saga Persistence                     │
├──────────────────────────────────────────────────────────────────────────┤
│                     Shared Kernel                                        │
│    Domain.Shared (Events, Money) · Kernel.Core · Kernel.Adapters        │
├──────────────────────────────────────────────────────────────────────────┤
│                     Infrastructure                                       │
│    PostgreSQL 17 · Redis 8 · Azure Blob · Stripe          │
└──────────────────────────────────────────────────────────────────────────┘
```

### Bounded Contexts

| Context | Database Schema | Responsibility |
|---|---|---|
| **Catalog** | `catalog` | Product lifecycle, categories, pricing, search |
| **Basket** | — (Redis) | Shopping basket with per-user isolation |
| **Ordering** | `ordering` | Order creation, saga orchestration, grace period |
| **Inventory** | `inventory` | Stock management, soft reservations, pessimistic locking |
| **Payments** | `payments` | Stripe integration, webhook processing, refunds, disputes |
| **Shipping** | `shipping` | Shipment tracking, courier adapter pattern |
| **Media** | — (Azure Blob) | Image upload, presigned URLs, content type validation |
| **Finance** | `finance` | Financial audit trail, T+1 reconciliation, ghost-charge detection |

## Clean Architecture Layers

Each module follows three layers with strict dependency rules:

```
                    ┌─────────────────┐
                    │   Domain Layer   │  Aggregates, Entities, Value Objects
                    │   (innermost)    │  Domain Events, Repository Interfaces
                    └────────▲────────┘
                             │ depends on
                    ┌────────┴────────┐
                    │ Application Layer│  Commands, Queries, Handlers
                    │                  │  Service Interfaces
                    └────────▲────────┘
                             │ depends on
                    ┌────────┴────────┐
                    │ Infrastructure   │  EF Core, External APIs
                    │   (outermost)    │  Repository Implementations
                    └─────────────────┘
```

**Dependency rules:**
- Domain depends only on `NetCommerce.Kernel.Core`
- Application depends on Domain and `NetCommerce.Kernel.Application`
- Infrastructure depends on Application and `NetCommerce.Kernel.EfCore`
- No layer may reference the API project directly

These rules are validated automatically by `NetCommerce.Architecture.Tests` using NetArchTest.

## Kernel Assemblies

The kernel provides shared primitives without introducing cross-module coupling:

| Assembly | Contents |
|---|---|
| `NetCommerce.Kernel.Core` | `Entity<TId>`, `AggregateRoot<TId>`, `ValueObject`, `Result<T>`, `Error`, `SlugGenerator` |
| `NetCommerce.Kernel.Application` | `ICommand<T>`, `IQuery<T>`, `IRepository<T>`, `IUnitOfWork`, `ITenantContext`, `PaginatedResponse<T>` |
| `NetCommerce.Kernel.EfCore` | `BaseDbContext`, `BaseRepository<TAggregate, TId>`, tenant filters |
| `NetCommerce.Kernel.AspNetCore` | `GlobalExceptionHandler`, API middleware, Kestrel hardening |
| `NetCommerce.Kernel.Compliance` | `AuditEntry` and the audit log of sensitive commands |
| `NetCommerce.Kernel.Security` | Sign-in, roles, elevated admin rights, token kill switch |
| `NetCommerce.Kernel.Stripe` | Stripe client and its settings |
| `NetCommerce.Kernel.Wolverine` | Outbox, retries, dead letters |

### Domain.Shared

`NetCommerce.Domain.Shared` contains cross-cutting types that multiple modules depend on:

- **Integration events** — `OrderPlacedIntegrationEvent`, `ShipmentCreatedIntegrationEvent`, etc.
- **Saga messages** — Commands, events, and timeouts for the order fulfillment saga
- **Money** — `Money` (default currency: GEL), and `MoneyRounding`, the only place that rounds it
- **Real-time messages** — `OrderStatusChanged` (SignalR)

## Messaging Architecture

All inter-module communication flows through Wolverine with PostgreSQL-backed transactional outbox:

```
Module A                     Wolverine                    Module B
   │                            │                            │
   │  Save Entity + Publish     │                            │
   │  (same transaction)        │                            │
   │ ──────────────────────────>│                            │
   │                            │  Outbox polls & delivers   │
   │                            │ ──────────────────────────>│
   │                            │                            │  Handle message
   │                            │                            │  (own transaction)
```

Key characteristics:
- **Transactional outbox** — messages are saved atomically with domain changes
- **At-least-once delivery** — handlers must be idempotent
- **TypeLoadMode.Static** — pre-generated handler code for Native AOT compatibility
- **Dead letter queue** — failed messages routed to DLQ with admin replay endpoints

See [MESSAGING_PATTERNS.md](MESSAGING_PATTERNS.md) for the complete saga state machine and event catalog.

## Payment Providers

`IPaymentGateway` (Payments.Application) is the contract of every provider. `Payments:Provider` in the configuration chooses who takes new payments. An existing payment always goes back to the provider that took it, so a switch does not strand the refunds of older orders.

- **An answer or no answer.** A successful `Result` means that the provider answered, a decline included. A failed one means that nobody knows whether the money moved. The payment then becomes `OutcomeUnknown` and the order waits.
- **Who finds out.** The provider's notification, `PaymentReconciliationJob` (payments older than 10 minutes), or the saga's 30-minute payment timer. The timer closes an unfinished payment at the provider before the order is cancelled. While the provider cannot be asked, the order is not cancelled.
- **Partial refunds.** Ordering decides what the items are worth, Payments saves the refund before it calls the provider, and the result comes back as `OrderPartRefunded` or `OrderPartRefundFailed`.

To add a bank such as BOG or TBC:

1. Implement `IPaymentGateway`. Return `RedirectUrl` for the bank's own payment page.
2. Register it in `PaymentsModule` and add it to `InstalledProviders`.
3. Add the endpoint for the bank's notifications. It only has to send `ResolvePaymentOutcomeCommand`: the module then asks the bank for the real status and never trusts the notification itself.
4. Let the checkout send the buyer to `RedirectUrl`. The checkout knows only Stripe's card form today.
5. Derive a class from `PaymentProviderContractTests` and make it pass.

## Data Architecture

### Database per Schema

Each module owns an isolated PostgreSQL schema, with no joins or foreign keys between them. The tables are listed in
[Architecture Diagrams](ARCHITECTURE_DIAGRAMS.md#the-database).

### Concurrency Control

- **Optimistic concurrency** — EF Core `xmin` system column as concurrency token on all aggregates
- **Pessimistic locking** — `SELECT ... FOR UPDATE` for inventory operations under high contention

### Caching Strategy

| Layer | Technology | TTL | Purpose |
|---|---|---|---|
| Site | Next.js data cache | 30 s to 5 min | Catalog pages. A change made in the admin pages empties it at once |
| L1 (in-process) | HybridCache | 5 min | Hot product data |
| L2 (distributed) | Redis | 60 min | Cross-instance consistency |

Cache invalidation is event-driven: product changes publish domain events that trigger cache eviction handlers.

## API Architecture

### Endpoint Organization

Endpoints are grouped by module in `src/Api/Endpoints/{Module}/` using the `IEndpointGroup` pattern:

```
src/Api/Endpoints/
├── Catalog/
│   ├── ProductEndpoints.cs      # /api/v{version}/products
│   ├── CategoryEndpoints.cs     # /api/v{version}/categories
├── Ordering/
│   └── OrderEndpoints.cs        # /api/v{version}/orders
├── Basket/
│   └── BasketEndpoints.cs       # /api/v{version}/basket
├── Inventory/
│   └── InventoryEndpoints.cs    # /api/v{version}/inventory
├── Media/
│   └── MediaEndpoints.cs        # /api/v{version}/media
├── Payments/
│   └── PaymentWebhookEndpoints.cs  # /api/webhooks/stripe
├── Auth/
│   └── AuthEndpoints.cs         # /api/v{version}/auth
└── Admin/
    ├── AdminDlqEndpoints.cs           # /api/admin/dlq
    ├── AdminFinanceEndpoints.cs       # /api/admin/finance
    └── AdminOrderRecoveryEndpoints.cs # /api/admin/orders
```

### API Versioning

URL-based versioning via `Asp.Versioning.Http`:

```
/api/v1/products
/api/v1/orders
```

Admin endpoints are unversioned (`/api/admin/...`).

### Middleware Pipeline

The order is part of the security design. It is set in
[`PipelineExtensions.cs`](../src/Api/Extensions/Hosting/PipelineExtensions.cs), with the reasons next to it:

1. Forwarded headers: the visitor's real address, only from known proxies
2. Security headers
3. Exception handler and status code pages: every error becomes problem details
4. Response compression
5. Correlation ID
6. Request timeouts and HSTS
7. HTTPS redirection
8. CORS
9. Authentication
10. Rate limiter: counts signed-in users by id, others by address
11. Authorization
12. Token introspection (kill switch)
13. Antiforgery
14. Endpoints, health checks and the SignalR hub (`/api/messages`)

## Native AOT

Production does not use Native AOT yet: EF Core still needs compiled models for it. The rest of the code is ready, and the
same choices make the normal build start faster:

- **Source-generated JSON** via `ApiJsonContext`; a type that is missing there fails at once
- **Wolverine `TypeLoadMode.Static`**: handler code is generated and committed
- **Trim and AOT analyzers** report code that would not work

See [Native AOT Verification](NATIVE_AOT_VERIFICATION.md).

## Aspire Orchestration

The `NetCommerce.AppHost` project defines all infrastructure as code:

```csharp
var postgres = builder.AddPostgres("postgres")
    .WithDataVolume()
    .WithPgAdmin(c => c.WithHostPort(5050))
    .WithLifetime(ContainerLifetime.Persistent);

// One database: a schema per module, plus "wolverine" for messages and sagas
var database = postgres.AddDatabase("netcommerce-db", "netcommerce");

var redis = builder.AddRedis("redis")
    .WithDataVolume()
    .WithRedisInsight()
    .WithLifetime(ContainerLifetime.Persistent);
```

All connection strings, service endpoints, and configuration values are injected into the API project automatically.

## Cross-Cutting Concerns

| Concern | Implementation |
|---|---|
| **Observability** | OpenTelemetry (ASP.NET Core, HTTP, EF Core, Redis, runtime instrumentation) → Seq |
| **Correlation** | `CorrelationIdMiddleware` propagates `X-Correlation-Id` across all requests |
| **Resilience** | Polly (retry + circuit breaker) for Stripe, Keycloak, external HTTP |
| **Rate Limiting** | Per-user and per-policy limits (`AuthStrict`, `AdminStrict`) |
| **Personal data** | Erased from closed orders after the retention period, see [Security](SECURITY.md#personal-data) |
| **Audit Trail** | `AuditMiddleware` records order cancellations; `FinancialAuditEntry` records refunds and disputes |
| **Idempotency** | `X-Idempotency-Key` header on order creation, webhook deduplication |

## Related Documentation

- [Decisions](adr/README.md) — why it is built this way
- [Architecture Diagrams](ARCHITECTURE_DIAGRAMS.md) — visual representations
- [Domain Model](DOMAIN_MODEL.md) — aggregate and entity details
- [Messaging Patterns](MESSAGING_PATTERNS.md) — events, sagas, outbox
- [Security](SECURITY.md) — auth, PII, rate limiting
- [API Reference](API_REFERENCE.md) — all endpoints
