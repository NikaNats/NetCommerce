# Deployment

Deployment guide for NetCommerce covering local development, Docker, Native AOT, and production environments.

## Deployment Modes

| Mode | Startup | Memory | Container Size | Use Case |
|---|---|---|---|---|
| **JIT (Development)** | ~2.5s | ~180 MB | ~230 MB | Local dev, debugging |
| **Native AOT (Production)** | ~80ms | ~100 MB | ~65 MB | Production |

## Local Development

### Aspire-Managed Infrastructure

```powershell
dotnet run --project src/NetCommerce.AppHost/NetCommerce.AppHost.csproj
```

Aspire provisions all infrastructure containers automatically. No manual Docker Compose setup is needed.

### Environment Variables (Aspire-Injected)

Aspire injects these automatically in development:

| Variable | Source |
|---|---|
| `ConnectionStrings__DefaultConnection` | PostgreSQL container |
| `ConnectionStrings__redis` | Redis container |
| `ConnectionStrings__blobs` | Azurite container |
| `ConnectionStrings__seq` | Seq container |
| `Auth__Audience` | `netcommerce-api` |
| `Auth__ApiScope` | `netcommerce.api` |
| `Auth__ClientId` | `netcommerce-api` |

## Docker Build

### Standard JIT Build

```dockerfile
FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
WORKDIR /src
COPY . .
RUN dotnet publish src/Api/NetCommerce.Api.csproj -c Release -o /app

FROM mcr.microsoft.com/dotnet/aspnet:11.0
WORKDIR /app
COPY --from=build /app .
ENTRYPOINT ["dotnet", "NetCommerce.Api.dll"]
```

### Native AOT Build

```powershell
docker build -t netcommerce-api-aot -f src/Api/Dockerfile .
```

**Build Timeline:**
- First build: ~5–7 minutes (ILC compilation takes 3–5 minutes)
- Subsequent builds: ~30 seconds (layer caching)

**AOT Build Requirements:**
1. Source-generated JSON via `ApiJsonContext` (~80+ types registered)
2. Wolverine `TypeLoadMode.Static` — pre-generated handler code
3. No runtime reflection in critical paths
4. All types in `ApiJsonContext` for serialization

### Native AOT Container Properties

| Property | Value |
|---|---|
| Base Image | Ubuntu Chiseled (no shell) |
| User | Non-root (UID 1654) |
| Binary Size | ~45 MB |
| Container Size | ~65 MB |
| Startup Time | ~80ms |
| Memory (Idle) | ~100 MB |

### Performance Comparison

| Metric | Native AOT (Chiseled) | JIT (Warmed) |
|---|---|---|
| Startup | ~80ms | ~2.5s |
| Memory (Idle) | ~100 MB | ~180 MB |
| Requests/sec | ~8,500 | ~7,200 |
| P95 Latency | ~12ms | ~18ms |
| Binary Size | ~45 MB | ~85 MB |
| Container Size | ~65 MB | ~230 MB |

## Production Configuration

On the server these come from `infra/server/.env`. See [The shop on one server](SERVER.md).

### Required Environment Variables

| Variable | Description | Example |
|---|---|---|
| `ConnectionStrings__DefaultConnection` | The one application database (see [One database](#one-database)) | `Host=pg;Database=netcommerce;...` |
| `ConnectionStrings__Redis` | Redis (basket, BFF sessions, Data Protection ring) | `redis:6379` |
| `ConnectionStrings__blobs` | Azure Blob Storage. Selects the Azure driver; when unset the S3 driver activates and `Storage__Endpoint` + keys + `Storage__CdnBaseUrl` are required instead | Azure connection string |
| `Cors__AllowedOrigins__0` | Primary storefront origin (more as `__1`, …). Empty refuses to boot in every environment except Development/Testing (custom names like `UAT` included) | `https://shop.example.com` |
| `Keycloak__AuthServerUrl` | Keycloak base URL | `https://idp.example.com` |
| `Keycloak__Realm` | Realm name | `netcommerce` |
| `Auth__Audience` | JWT audience | `netcommerce-api` |
| `Auth__ApiScope` | API scope | `netcommerce.api` |
| `Auth__ClientId` | API client ID | `netcommerce-api` |
| `Auth__ClientSecret` | API client secret | (secret) |
| `Auth__AdminElevated__ApiKey` | Admin API key, 32+ chars (Strict fails closed without it) | (secret) |
| `Stripe__SecretKey` | Stripe API key (`sk_live_…`; `TestMode` defaults false) | `sk_live_...` |
| `Stripe__WebhookSecret` | Webhook signing secret | `whsec_...` |
| `RealtimeHub__SigningKey` | Signs the short-lived tokens for live order updates, 32+ chars. The storefront needs the same value in `REALTIME_HUB_SIGNING_KEY` | (secret) |
| `STRIPE_PUBLISHABLE_KEY` (storefront) | Stripe publishable key for the card form. Checkout is disabled without it | `pk_live_...` |
| `Shop__LegalName`, `Shop__IdentificationNumber`, `Shop__Address`, `Shop__Email`, `Shop__Phone` | The seller, as the law obliges the shop to show it | |
| `Shop__WebsiteUrl` | Address of the storefront, for the links in emails | `https://shop.example.com` |
| `Storage__CdnBaseUrl` | Public base URL product images are served from | `https://cdn.example.com/netcommerce` |

### Optional Configuration

| Variable | Default | Description |
|---|---|---|
| `Ordering__Tax__VatRegistered` | `false` | `true` once the shop is a VAT payer. See the [runbook](PRODUCTION_RUNBOOK.md#vat) |
| `Shipping__Rates__Countries__0`, … | `GE` | Where the shop delivers |
| `Shipping__Rates__*` | GEL / GE / 5 / 1.5 / 25 / 200 | Delivery price: `Currency`, `DomesticCountry`, `BaseRate`, `PerKgRate`, `InternationalSurcharge`, `FreeShippingThreshold` |
| `Auth__IntrospectionEnabled` | `false` | Asks Keycloak whether a token is still active, so a revoked one stops working. See [Security](SECURITY.md#token-introspection-kill-switch) |
| `Auth__AdminSecondFactor__Required` | On in Production, off in Development | Administrators need a one-time code |
| `Couriers__ManualShipping` | `false` (`true` in `infra/server/compose.yaml`) | Staff enter the tracking number, no courier API |
| `Ordering__Retention__Years` | `3` | When personal data on closed orders is erased (3 to 10) |
| `ReservationCleanup__IntervalMinutes` | `5` | Cleanup job interval |
| `ReservationCleanup__ExpiryMinutes` | `30` | Reservation expiry |
| `GracePeriod__DurationMinutes` | `5` | Order grace period |
| `Finance__Alerting__DiscrepancyAlertThreshold` | `100` | Dollar threshold for alerts |
| `Finance__Alerting__SendEmailAlerts` | `false` | Email alert toggle |
| `Finance__Alerting__FinanceAlertEmail` | — | Alert recipient |
| `Finance__Alerting__PagerDutyRoutingKey` | — | PagerDuty integration (empty = log-only) |

## Coupons

There are none unless you configure them. A value is the share taken off the items, from 0 to 1:

```
Ordering__Promotions__Coupons__SPRING10=0.10
Ordering__Promotions__AcknowledgedInProduction=true
```

The second setting is required as soon as a coupon exists: without it the API does not start in production.

## Languages

The shop and the sign-in page open in Georgian, and the visitor can switch to English. The realm built by
`tools/keycloak/build-prod-realm.mjs` already supports both. For a realm that was imported earlier, turn on
**Realm settings → Localization → Internationalization**, add `ka` and `en`, and make `ka` the default.

## One database

All modules share one PostgreSQL database. Each module has a schema of its own (`catalog`, `ordering`,
`inventory`, `payments`, `finance`, `shipping`), and Wolverine keeps its inbox, outbox, dead letters and
sagas in the `wolverine` schema. Sharing the database lets a handler commit its data and its messages in
one transaction, so a crash cannot lose a message. Modules still do not read each other's tables.

Only `ConnectionStrings__DefaultConnection` is read. The former per-module names (`CatalogDb`,
`OrderingDb`, `InventoryDb`, `PaymentsDb`, `FinanceDb`, `ShippingDb`) stop the API at startup, so that a
leftover setting cannot make it run on an empty database.

### Connections

The API opens at most 37 connections: Catalog 8, Ordering 6, Inventory 5, Payments 4, Finance 3,
Shipping 2, messaging 8 and the dead letter monitor 1. Keycloak opens up to 8 more, and a backup or an update a few. A
managed database with 50 connections is enough for one server. Each pool has its own `application_name`
(`netcommerce-ordering`, `netcommerce-messaging`, …) in `pg_stat_activity`. Wolverine uses session-level advisory
locks, so a PgBouncer in between must use session pooling, not transaction pooling.

### Moving from six databases to one

Only for an installation that already runs with one database per module. Try it on a copy first.

1. Stop all API pods, so that nothing writes during the move. Back up all six databases.
2. Create an empty database and copy each module's schema into it. Ordering also carries `wolverine`,
   where the running sagas are:

   ```bash
   createdb netcommerce
   for module in catalog inventory payments finance shipping; do
     pg_dump --schema="$module" "$module" | psql -v ON_ERROR_STOP=1 --single-transaction netcommerce
   done
   pg_dump --schema=ordering --schema=wolverine ordering | psql -v ON_ERROR_STOP=1 --single-transaction netcommerce
   ```

3. Replace the six connection strings with `ConnectionStrings__DefaultConnection`.
4. Run the API once with `--migrate-only`, then start the pods.
5. Look for tables named `*_retired`. The migration drops the old per-module envelope tables when they are
   empty and renames them when they still hold messages, because those may never have been handled:

   ```sql
   SELECT schemaname, tablename FROM pg_tables WHERE tablename LIKE 'wolverine%_retired';
   ```

   Compare their rows with the orders and payments they belong to, then drop the tables.

## Database Migrations

### Development (Automatic)

In development the API migrates the database on startup: the six module schemas, then Wolverine's tables.

### Production

Run the API image once with `--migrate-only` before the rollout
(`./shop update` does it by itself). It applies the same migrations, creates or upgrades Wolverine's
tables, and exits with an error if any migration is still pending.

Wolverine owns the tables in the `wolverine` schema. Do not change them by hand.

## Health Checks

| Endpoint | Purpose | Checks |
|---|---|---|
| `GET /health/ready` | Readiness probe | PostgreSQL and Redis must answer. Keycloak, dead letters and the reservation cleanup job only report `Degraded`, which stays 200, because closing the shop would not repair them |
| `GET /health/live` | Liveness probe | Process alive |

## Wolverine Codegen

For Native AOT, Wolverine handler code must be pre-generated:

```powershell
dotnet run --project src/Api/NetCommerce.Api.csproj -- codegen write
```

This writes generated handler code to `Internal/Generated/WolverineHandlers/`. These files must be committed to source control for AOT builds.

## AOT Verification

Run the 5-checkpoint AOT verification script:

```powershell
.\scripts\Verify-NativeAOT.ps1 -CheckpointsToRun "1,2,3,4,5"
```

See [NATIVE_AOT_VERIFICATION.md](NATIVE_AOT_VERIFICATION.md) for checkpoint details.

## Build Configuration

### Directory.Build.props

Key build settings applied to all projects:

| Setting | Value | Purpose |
|---|---|---|
| `TargetFramework` | `net11.0` | .NET 11 |
| `TreatWarningsAsErrors` | `true` (Release/CI) | Zero-warning policy |
| `IsAotCompatible` | `true` (non-test) | AOT compatibility |
| `EnableTrimAnalyzer` | `true` | Trim analysis |
| `EnableAotAnalyzer` | `true` (AOT projects) | AOT analysis |
| `Deterministic` | `true` | Reproducible builds |
| `RestorePackagesWithLockFile` | `true` | Lock file pinning |
| `NuGetAudit` | `true` | Vulnerability scanning |
| `NuGetAuditLevel` | `moderate` | Audit threshold |
| `ControlFlowGuard` | `Guard` | Binary hardening |

### CI Build

```powershell
# CI pipeline
dotnet restore NetCommerce.slnx --locked-mode
dotnet build NetCommerce.slnx -c Release --no-restore
dotnet test NetCommerce.slnx -c Release -v minimal --nologo --no-build
```

The `--locked-mode` flag ensures the lock file is respected and no package resolution occurs during CI.

## Rollback Procedure

1. Deploy the previous container image version
2. Verify health checks pass (`/health/ready`)
3. Check Wolverine outbox for pending messages — they will continue processing after rollback
4. Monitor DLQ for any messages that fail due to schema incompatibility

### Wolverine Serialization Compatibility

Wolverine saga state and outbox messages are serialized with fully qualified type names. Schema changes that rename types or move namespaces can break in-flight messages.

**For breaking changes:**
1. Clear Wolverine tables before deployment (development)
2. Use type forwarding for production (see [PHASE_5_SERIALIZATION_MIGRATION.md](PHASE_5_SERIALIZATION_MIGRATION.md))

## Related Documentation

- [Getting Started](GETTING_STARTED.md) — local development setup
- [Operations](OPERATIONS.md) — monitoring and maintenance
- [Native AOT](NATIVE_AOT_VERIFICATION.md) — AOT verification process
- [Architecture](ARCHITECTURE.md) — system design
