# NetCommerce

[![Build and tests](https://github.com/NikaNats/NetCommerce/actions/workflows/pr-validation.yml/badge.svg?branch=main)](https://github.com/NikaNats/NetCommerce/actions/workflows/pr-validation.yml)
[![Storefront](https://github.com/NikaNats/NetCommerce/actions/workflows/frontend.yml/badge.svg?branch=main)](https://github.com/NikaNats/NetCommerce/actions/workflows/frontend.yml)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)

NetCommerce is an online shop for the Georgian market: a storefront in Georgian and English, card payments through
Stripe, and an admin area for orders and products. The backend is a .NET 11 modular monolith, the storefront is
Next.js, and the whole shop runs on one server.

> [!NOTE]
> The shop has not been launched yet. Automated tests and an install-and-restore drill run in CI. Live Stripe payments,
> a restore on a real server and load on a real server have not been tested.

[Quick start](#quick-start) · [How it works](#how-it-works) · [Tests](#tests) · [Deployment](#deployment) · [Documentation](#documentation)

## What it does

- **Stock is held while the customer pays.** Row locks in PostgreSQL stop two customers from buying the last item.
- **Orders recover from failures.** If payment or stock fails, the shop releases the stock and refunds any payment.
  If the refund fails too, the order is flagged for a person.
- **Payments are checked every day.** Stripe webhooks are verified and handled once. A daily job compares the shop's
  payments with Stripe's.
- **Staff run the shop from `/admin`.** They manage products, stock and categories, ship orders, and refund all or part of one.
- **It follows Georgian rules.** Prices are in lari, VAT stays off until the seller is registered, and personal data on closed
  orders is erased after three full calendar years by default.
- **The browser never sees a token.** Sign-in goes through Keycloak, and the storefront server keeps the tokens.

## Quick start

You need the [.NET 11 SDK](https://dotnet.microsoft.com/download), [Node.js 24+](https://nodejs.org/) and
[Docker](https://www.docker.com/products/docker-desktop/), with Docker running.

**1. Get the code**

```shell
git clone https://github.com/NikaNats/NetCommerce.git
cd NetCommerce
npm ci --prefix src/Web/netcommerce-web
```

**2. Set the local secrets** (once per computer)

```shell
dotnet user-secrets set "Parameters:PostgresPassword" "<choose-a-password>" --project src/NetCommerce.AppHost
dotnet user-secrets set "Parameters:KeycloakAdminUsername" "admin" --project src/NetCommerce.AppHost
dotnet user-secrets set "Parameters:KeycloakAdminPassword" "<choose-a-password>" --project src/NetCommerce.AppHost
dotnet user-secrets set "Parameters:ApiClientSecret" "netcommerce-api-secret" --project src/NetCommerce.AppHost
```

`ApiClientSecret` must have exactly this value: it matches the development realm that Keycloak imports.

**3. Start everything**

```shell
dotnet run --project src/NetCommerce.AppHost
```

[Aspire](https://aspire.dev) starts PostgreSQL, Redis, Keycloak, file storage, logging, the API and the storefront, and
creates the database tables. The first start downloads the container images.

| Open | Address |
|---|---|
| Storefront | <http://localhost:3000> |
| API reference | <http://localhost:5000/scalar> |
| API health | <http://localhost:5000/health/ready> |
| Aspire dashboard, with logs and traces | The link printed in the terminal |

The catalog starts empty. Sign in with the [development admin account](docs/PRODUCTION_RUNBOOK.md#seeded-users-from-the-realm-json)
and add a category and a product at <http://localhost:3000/admin>.

> [!WARNING]
> The development accounts and secrets are public. Never expose this local setup to the internet.

<details>
<summary><strong>Turn on checkout with Stripe test keys</strong></summary>

Browsing and the basket work without Stripe. Checkout needs [test keys](https://dashboard.stripe.com/test/apikeys):

```shell
dotnet user-secrets set "Stripe:SecretKey" "sk_test_..." --project src/Api
dotnet user-secrets set "Stripe:WebhookSecret" "whsec_..." --project src/Api
```

Put the publishable key in `src/Web/netcommerce-web/.env.local`:

```ini
STRIPE_PUBLISHABLE_KEY=pk_test_...
```

Forward webhooks with the [Stripe CLI](https://docs.stripe.com/stripe-cli). It prints the `whsec_...` value used above:

```shell
stripe listen --forward-to localhost:5000/api/webhooks/stripe
```

Restart the app after changing the keys.

</details>

If something does not start, see [Troubleshooting](docs/TROUBLESHOOTING.md).

## How it works

```mermaid
flowchart LR
    Browser --> Web["Storefront<br/>Next.js"]
    Web --> API["API<br/>.NET 11 modular monolith"]
    Web --> KC["Keycloak<br/>sign-in"]
    API --> KC
    API --> PG[("PostgreSQL<br/>data and messages")]
    API --> Redis[("Redis<br/>baskets, cache")]
    Web --> Redis
    API --> Files[("Product photos<br/>S3 or Azure Blob")]
    API <--> Stripe
    API -. "live order status" .-> Browser
```

The API is one application with eight modules: Catalog, Basket, Ordering, Inventory, Payments, Shipping, Media and
Finance. Modules do not reference each other's code. They share contracts and exchange messages through
[Wolverine](https://wolverinefx.net). A module saves its data and its outgoing messages in one database transaction, so a
crash cannot lose a message.

A saga leads each order through these steps:

```mermaid
flowchart LR
    A[Reserve stock] --> B[Grace period] --> C[Lock stock] --> D[Take payment] --> E[Confirm stock] --> F([Completed])
    D -- declined --> X([Failed, stock released])
    E -- fails --> R[Refund]
    R --> X
    R -- refund fails --> M([Needs a person])
```

[Architecture](docs/ARCHITECTURE.md) explains the design, and [Messaging Patterns](docs/MESSAGING_PATTERNS.md) covers
every step, timeout and failure.

### Where things are

```text
src/
├── Api/                        HTTP endpoints and startup
├── Catalog/ … Finance/         One folder per module: Domain, Application, Infrastructure
├── Domain.Shared/              Messages and types shared by the modules
├── Kernel/, Kernel.Adapters/   Building blocks: entities, results, EF Core, security
├── NetCommerce.AppHost/        Local setup with Aspire
└── Web/netcommerce-web/        Storefront and admin
tests/                          Unit, architecture, integration, AppHost and load tests
infra/server/                   Production setup for one server
docs/                           Guides and reference
```

Exact package versions are in [`Directory.Packages.props`](Directory.Packages.props) and
[`package.json`](src/Web/netcommerce-web/package.json).

## Tests

Docker must be running, because the integration tests start their own PostgreSQL and Redis.

```shell
dotnet test NetCommerce.slnx                      # all .NET tests
dotnet test tests/NetCommerce.Domain.Tests        # unit tests only, no Docker needed
```

```shell
cd src/Web/netcommerce-web
npm test
npm run typecheck
```

See [Testing](docs/TESTING.md) for the test projects and load tests.

## Deployment

Pushing a version tag such as `v1.2.0` builds the images. On the server, one script does the rest:

```shell
./shop update v1.2.0    # back up, migrate the database, start the new version
./shop rollback         # start the previous version again
./shop restore          # fill empty databases from the newest backup
```

If the new version does not answer within four minutes, `update` starts the old one again. Follow
[The shop on one server](docs/SERVER.md) for the first install, backups and alerts, and
[Deployment](docs/DEPLOYMENT.md#production-configuration) for every setting.

## Documentation

| I want to | Read |
|---|---|
| Set up my computer in detail | [Getting Started](docs/GETTING_STARTED.md) |
| Understand the design | [Architecture](docs/ARCHITECTURE.md), [Diagrams](docs/ARCHITECTURE_DIAGRAMS.md), [Domain Model](docs/DOMAIN_MODEL.md), [Decisions](docs/adr/README.md) |
| Change how the shop looks | [Design System](docs/DESIGN_SYSTEM.md) |
| Follow messages and stock | [Messaging Patterns](docs/MESSAGING_PATTERNS.md), [Inventory Patterns](docs/INVENTORY_PATTERNS.md) |
| Call the API | [API Reference](docs/API_REFERENCE.md), [Webhook Reference](docs/WEBHOOK_REFERENCE.md) |
| Run the shop | [One server](docs/SERVER.md), [Production Runbook](docs/PRODUCTION_RUNBOOK.md), [Operations](docs/OPERATIONS.md) |
| Check security and payments | [Security](docs/SECURITY.md), [Financial Integrity](docs/FINANCIAL_INTEGRITY_MATRIX.md) |
| Work on the storefront | [Storefront README](src/Web/netcommerce-web/README.md) |
| Follow Native AOT progress | [Native AOT Verification](docs/NATIVE_AOT_VERIFICATION.md) |
| See what changed | [Changelog](docs/CHANGELOG.md) |

## Contributing

Read [Contributing](docs/CONTRIBUTING.md) first. Before you open a pull request, run `dotnet build -c Release`, which treats
warnings as errors, and the tests for the code you changed.

Found a vulnerability? Please [report it privately](https://github.com/NikaNats/NetCommerce/security/advisories/new), not in
a public issue.

## License

[MIT](LICENSE)
