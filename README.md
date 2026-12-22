# NetCommerce

[![PR Validation](https://github.com/NikaNats/NetCommerce/actions/workflows/pr-validation.yml/badge.svg)](https://github.com/NikaNats/NetCommerce/actions/workflows/pr-validation.yml)
[![Native AOT & Production Verification](https://github.com/NikaNats/NetCommerce/actions/workflows/native-aot-verification.yml/badge.svg)](https://github.com/NikaNats/NetCommerce/actions/workflows/native-aot-verification.yml)
[![Frontend](https://github.com/NikaNats/NetCommerce/actions/workflows/frontend.yml/badge.svg)](https://github.com/NikaNats/NetCommerce/actions/workflows/frontend.yml)
[![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](LICENSE)

A production-grade **modular monolith** e-commerce platform on **.NET 11**, **.NET Aspire 17**, and **Wolverine 7.2** — Domain-Driven Design with Clean Architecture, a transactional-outbox messaging backbone, a 10-state order-fulfilment saga, and an enterprise financial-integrity story (idempotent Stripe webhooks, T+1 reconciliation, immutable audit ledger). The storefront is a Next.js BFF that never exposes tokens to the browser.

## Contents

- [Architecture](#architecture)
- [Key capabilities](#key-capabilities)
- [Tech stack](#tech-stack)
- [Quick start](#quick-start)
- [Configuration](#configuration)
- [Project structure](#project-structure)
- [Testing](#testing)
- [Deployment](#deployment)
- [Documentation](#documentation)
- [Build quality gates](#build-quality-gates)
- [Contributing & security](#contributing--security)
- [License](#license)

## Architecture

```mermaid
flowchart TB
    Browser["Browser (Next.js storefront)"]
    BFF["Web BFF<br/>Next.js 16 · server-side sessions"]
    API["NetCommerce.Api<br/>Minimal APIs · Wolverine.Http"]
    Bus["Wolverine message bus<br/>transactional outbox · durable inbox · DLQ"]
    Saga["OrderFulfillmentSaga<br/>10 states · compensation · timeouts"]
    Hub["Realtime hub<br/>authenticated · per-user groups"]

    subgraph Contexts["Bounded contexts"]
        Catalog["Catalog"]
        Basket["Basket (Redis)"]
        Ordering["Ordering"]
        Inventory["Inventory"]
        Payments["Payments"]
        Shipping["Shipping"]
        Media["Media"]
        Finance["Finance"]
    end

    PG[("PostgreSQL 17<br/>schema per context")]
    Redis[("Redis 8")]
    Meili[("MeiliSearch")]
    Blob[("Azure Blob / S3")]
    KC["Keycloak 26<br/>OIDC + introspection kill-switch"]

    Browser --> BFF --> API
    API --> Bus
    Bus --> Saga
    Saga --> Contexts
    Contexts --> Bus
    Bus --> Hub --> Browser
    Contexts --> PG
    Basket --> Redis
    Catalog --> Meili
    Media --> Blob
    API --> KC
```

**8 bounded contexts**, each with its own PostgreSQL schema (Basket is Redis-only), communicating exclusively through asynchronous messaging with guaranteed delivery. Design highlights:

- **Transactional outbox everywhere** — business writes and emitted integration events commit in one database transaction; nothing is published on a bare `SaveChanges`.
- **Saga-driven fulfilment** — grace period → soft reservation → payment lock → payment → stock confirm, with timeouts and compensating releases/refunds at every step.
- **Pessimistic inventory locking** — deterministic `SELECT … FOR UPDATE` ordering (lock first, load second) eliminates oversell under contention.
- **Zero-trust auth** — Keycloak JWT validation everywhere, optional RFC 7662 introspection kill-switch, step-up `AdminElevated` policy (role + API key + fresh `auth_time`) for recovery operations.
- **Authenticated realtime** — order notifications are relayed only to the owning customer's SignalR group using short-lived BFF-minted hub tokens; the hub exposes no client-callable methods.

## Key capabilities

| Capability | Implementation |
|---|---|
| **Order fulfilment** | 10-state saga with compensation, timeouts, and manual-intervention escalation |
| **Inventory** | Soft reservation → payment lock → confirm, pessimistic locking, expiry cleanup job |
| **Payments** | Stripe webhook-first integration, signature-verified and idempotent; manual payment overrides are audited |
| **Financial integrity** | T+1 reconciliation engine with ghost-charge detection and a PII access-audit trail |
| **Search** | MeiliSearch faceted search with typed, server-built filters and a CQRS read-model projection |
| **Realtime** | Per-user authenticated order-status push (SignalR), REST reconciliation as source of truth |
| **Auth** | Keycloak OIDC, RBAC policies, token introspection kill-switch, BFF-held sessions (no browser tokens) |
| **Observability** | OpenTelemetry traces/metrics/logs, Serilog structured logging, Seq, health checks |
| **Production image** | Self-contained JIT build on a chiseled (shell-less) runtime image — Native AOT is deferred until EF Core compiled models exist (see [Deployment](docs/DEPLOYMENT.md)) |

## Tech stack

| Layer | Technology | Version |
|---|---|---|
| Runtime | .NET | 11.0.100 |
| Orchestration | .NET Aspire | 17.0.2 |
| Messaging | Wolverine (outbox, sagas, HTTP) | 7.2.0 |
| Storefront | Next.js / React (BFF) | 16.5 / 19.3 |
| ORM | EF Core + Npgsql | 11.0.1 / 11.0.0 |
| Database | PostgreSQL | 17 |
| Cache / basket / locks | Redis 8 | 8.x |
| Search | MeiliSearch | 0.21.0 |
| Payments | Stripe.net | 53.3.0 |
| Identity | Keycloak 26 (OIDC + RBAC) | 26.x |
| Blob storage | Azure Blob / S3-compatible | 12.30.2 |
| API docs | Scalar (OpenAPI) | 3.6.0 |

## Quick start

### Prerequisites

- [.NET 11 SDK](https://dotnet.microsoft.com/download) (11.0.100+, pinned by `global.json`)
- [Docker Desktop](https://www.docker.com/products/docker-desktop/) (Aspire-managed infrastructure)
- [Node.js 24+](https://nodejs.org/) (storefront only)

### Run the platform (Aspire)

```powershell
dotnet run --project src/NetCommerce.AppHost/NetCommerce.AppHost.csproj
```

Aspire prompts for (or reads from user-secrets) the secret parameters
`PostgresPassword`, `KeycloakAdminUsername`, `KeycloakAdminPassword`,
`ApiClientSecret`, and `meilisearch-masterkey`, then provisions PostgreSQL 17
(PgAdmin on port 5050, one schema per context), Redis 8, Keycloak with the
pre-imported `netcommerce` realm, Seq, MeiliSearch, and Azurite, and starts
the API and web storefront. Use the **Aspire dashboard** for the assigned
endpoint URLs.

> ⚠️ The seeded realm users (`admin@` / `customer@` / `vendor@netcommerce.com`)
> are a **development fixture only**. Never expose the AppHost or its Keycloak
> beyond localhost; the production realm builder
> (`tools/keycloak/build-prod-realm.mjs`) strips users and secrets.

### Run the storefront

```powershell
cd src/Web/netcommerce-web
npm ci
npm run dev   # http://localhost:3000
```

Verify locally:

```powershell
curl http://localhost:5000/health/ready   # or the API URL from the Aspire dashboard
```

In Development the API also serves interactive docs (Scalar) at `/scalar`.

See [Getting Started](docs/GETTING_STARTED.md) for the detailed walkthrough.

## Configuration

Configuration is environment-driven; secrets come from user-secrets / your
secret store, never from committed files. Key settings:

| Variable | Purpose |
|---|---|
| `ConnectionStrings__DefaultConnection` | The PostgreSQL database shared by all modules, one schema each |
| `ConnectionStrings__Redis` | Redis (basket, cache, locks, Data Protection keys) |
| `Auth__Audience`, `Auth__ApiScope`, `Auth__ClientId`, `Auth__ClientSecret` | Keycloak OIDC validation + confidential client |
| `Auth__IntrospectionEnabled` | RFC 7662 revocation kill-switch (fail-closed) |
| `RealtimeHub__SigningKey` | Shared HMAC secret for BFF-minted hub tokens (min. 32 chars) |
| `Stripe__SecretKey`, `Stripe__WebhookSecret` | Stripe integration (webhook secret verified on every call) |
| `REALTIME_HUB_SIGNING_KEY` (web) | Must match `RealtimeHub__SigningKey` above |
| `STRIPE_PUBLISHABLE_KEY` (web) | Stripe publishable key (`pk_...`) for the checkout card field; checkout is disabled without it |
| `Shop__LegalName`, `Shop__IdentificationNumber`, `Shop__Address`, `Shop__Email`, `Shop__Phone`, `Shop__WebsiteUrl` | The seller, shown on the legal pages and in the order email. Required in Production |
| `Ordering__Tax__VatRegistered` | `true` once the shop is a registered VAT payer (default `false`: no VAT anywhere) |
| `Ordering__Retention__Years` | Full calendar years after which personal data on closed orders is erased (default 3) |
| `Auth__AdminSecondFactor__Required` | Admins need a one-time code. Always on in Production, off in Development |
| `Couriers__ManualShipping` | `true`: no courier API; staff enter the courier and tracking number at `/admin/orders` |
| `Shipping__Rates__*` | Delivery: `Countries__0`, `__1`… (default: `DomesticCountry` only), `Currency`, `DomesticCountry`, `BaseRate`, `PerKgRate`, `InternationalSurcharge`, `FreeShippingThreshold` (defaults GEL / GE / 5 / 1.5 / 25 / 200) |

## Project structure

```
src/
├── Api/                          # Minimal API endpoints, middleware pipeline, JSON source generation
├── Catalog/                      # Catalog context (Domain / Application / Infrastructure)
├── Basket/                       # Redis-backed basket
├── Ordering/                     # Orders + fulfilment saga orchestration
├── Inventory/                    # Stock reservations and locking
├── Payments/                     # Stripe webhooks, payment lifecycle
├── Shipping/                     # Shipments and courier adapters
├── Media/                        # Image upload (Azure Blob / S3) with validation
├── Finance/                      # Reconciliation engine, PII vault, audit
├── Domain.Shared/                # Integration events, shared kernel types
├── Kernel/                       # Core primitives (Entity, AggregateRoot, Result)
├── Kernel.Adapters/              # EF Core, ASP.NET Core, Wolverine, Security, Stripe adapters
├── NetCommerce.AppHost/          # Aspire orchestration (dev topology)
├── NetCommerce.ServiceDefaults/  # OpenTelemetry, health checks, resilience
└── Web/netcommerce-web/          # Next.js storefront + BFF (App Router, Tailwind)
tests/
├── NetCommerce.Domain.Tests/        # Unit tests (domain, handlers, security)
├── NetCommerce.Integration.Tests/   # Testcontainers integration (Postgres + Redis)
├── NetCommerce.Architecture.Tests/  # Clean-Architecture boundary rules
├── NetCommerce.AppHost.Tests/       # Aspire topology tests
└── NetCommerce.LoadTests/           # NBomber load/stress scenarios (manual/CI-gated)
```

## Testing

Over **1,400 automated tests** (1,000+ .NET plus the web suite). Integration
tests self-provision PostgreSQL/Redis via Testcontainers — Docker must be running.

```powershell
# Everything (solution-wide; integration tests included)
dotnet test NetCommerce.slnx

# Focused suites
dotnet test tests/NetCommerce.Domain.Tests        # unit tests
dotnet test tests/NetCommerce.Architecture.Tests  # boundary rules
dotnet test tests/NetCommerce.Integration.Tests   # Testcontainers end-to-end

# Web storefront
cd src/Web/netcommerce-web
npm test            # Vitest
npm run typecheck   # tsc --noEmit
npm run build       # production build
```

See [Testing](docs/TESTING.md) for strategy, fixtures, and categories.

## Deployment

```powershell
# API (chiseled runtime image, non-root, self-contained)
docker build -f src/Api/Dockerfile -t netcommerce-api .

# Storefront (Next.js standalone output)
docker build -f src/Web/netcommerce-web/Dockerfile `
  --build-arg NEXT_PUBLIC_API_ORIGIN=https://api.example.com `
  --build-arg PUBLIC_API_ORIGIN=https://api.example.com `
  --build-arg STORAGE_ORIGIN=https://cdn.example.com `
  -t netcommerce-web src/Web/netcommerce-web
```

Schema changes are applied with EF Core migrations (`--migrate-only` runner);
the production runbook covers the full release flow, required environment
variables, and container smoke checks. See [Deployment](docs/DEPLOYMENT.md)
and the [Production Runbook](docs/PRODUCTION_RUNBOOK.md).

## Documentation

| Document | Description |
|---|---|
| [Getting Started](docs/GETTING_STARTED.md) | Prerequisites, setup, first run |
| [Architecture](docs/ARCHITECTURE.md) | Modular monolith design, Clean Architecture layers |
| [Architecture Diagrams](docs/ARCHITECTURE_DIAGRAMS.md) | Visual system diagrams |
| [Domain Model](docs/DOMAIN_MODEL.md) | Aggregates, entities, value objects per context |
| [Messaging Patterns](docs/MESSAGING_PATTERNS.md) | Wolverine messaging, saga state machine, events |
| [API Reference](docs/API_REFERENCE.md) | All REST endpoints with parameters |
| [Webhook Reference](docs/WEBHOOK_REFERENCE.md) | Stripe webhook processing |
| [Testing](docs/TESTING.md) | Test strategy, fixtures, categories |
| [The shop on one server](docs/SERVER.md) | Install, update, back up, restore, alerts |
| [Deployment](docs/DEPLOYMENT.md) | Docker, CI/CD, all settings |
| [Production Runbook](docs/PRODUCTION_RUNBOOK.md) | Day-2 operations, smoke checks, Level-2 container run |
| [Operations](docs/OPERATIONS.md) | Health checks, monitoring, DLQ management |
| [Security](docs/SECURITY.md) | Auth, PII isolation, rate limiting |
| [Financial Integrity](docs/FINANCIAL_INTEGRITY_MATRIX.md) | Reconciliation, audit trail |
| [Native AOT Verification](docs/NATIVE_AOT_VERIFICATION.md) | AOT readiness checkpoints and blockers |
| [Inventory Patterns](docs/INVENTORY_PATTERNS.md) | Reservation lifecycle, contention handling |
| [Troubleshooting](docs/TROUBLESHOOTING.md) | Common issues and resolution |
| [Contributing](docs/CONTRIBUTING.md) | Development workflow, conventions |
| [Changelog](docs/CHANGELOG.md) | Version history |

## Build quality gates

The solution enforces strict quality standards in CI:

- **TreatWarningsAsErrors** in Release/CI for production projects (test projects warn visibly but never fail the build on style)
- **Central Package Management with transitive pinning** — one version per package, no silent downgrades
- **NuGet Audit** (moderate) for vulnerability scanning; restore diagnostics are not suppressed
- **Deterministic builds** with package lock files verified in locked-mode CI restores
- **Native AOT / trim analyzers** (IL2026, IL3050) on executable projects; source-generated JSON throughout the API surface
- **Control Flow Guard** binary hardening

## Contributing & security

Contributions follow the workflow and conventions in
[Contributing](docs/CONTRIBUTING.md). Please keep the zero-error build green
(`dotnet build -c Release`) and run the affected test suites before opening a PR.

Security posture (auth model, token introspection, rate limiting, PII
isolation, secrets handling) is documented in [Security](docs/SECURITY.md).
Never commit real secrets — configuration is environment-injected and the
production Keycloak realm is generated with secrets stripped
(`tools/keycloak/build-prod-realm.mjs`).

## License

MIT — see [LICENSE](LICENSE) for details.
