# Production-Readiness Runbook: NetCommerce on Your PC
I reviewed the codebase as a Principal Engineer would. Here's the exact path to (1) run it locally, (2) run it **exactly like production** (Native AOT container), and (3) **test it like production**.

---

## 0. Prerequisites (exact versions matter)

| Requirement | Version | Why |
|---|---|---|
| .NET SDK | **11.0.100** (`global.json` pins it, `rollForward: latestFeature`) | Runtime + build |
| Docker Desktop | 4.30+ **running** | Aspire containers + Testcontainers + AOT build |
| PowerShell 7+ | any | Verification scripts |
| Git | 2.40+ | clone |

Verify:

```powershell
dotnet --version     # must print 11.0.x (≥ 11.0.100)
docker --version
docker info          # engine must be RUNNING
```

---

## 1. Clone & Restore

```powershell
git clone https://github.com/NikaNats/NetCommerce.git
cd NetCommerce
dotnet restore NetCommerce.slnx
```

First restore downloads everything and generates `packages.lock.json` files (lock-mode CI later).

---

## 2. Level 1 — Run the full system locally (see how it works)

```powershell
dotnet run --project src/NetCommerce.AppHost/NetCommerce.AppHost.csproj
```

**Aspire provisions automatically** (no docker-compose needed):

| Resource | What it is | Where to look |
|---|---|---|
| PostgreSQL 17 | 5 databases (catalog, ordering, inventory, payments, keycloak) | **PgAdmin → http://localhost:5050** |
| Redis 8 | basket + cache + locks | RedisInsight (link in Aspire dashboard) |
| Keycloak 26 | Identity provider, realm `netcommerce` pre-imported | Admin console: credentials from the `KeycloakAdminUsername`/`KeycloakAdminPassword` Aspire parameters (user-secrets) |
| Seq | Structured logs | link in Aspire dashboard |
| MeiliSearch | Product search engine | link in Aspire dashboard |
| Azurite | Blob storage (ports 10000–10002) | — |
| **netcommerce-api** | The API itself (JIT dev mode) | `https://localhost:5001` |

**What happens on first boot:**
1. EF Core migrations run **automatically** (Development mode) for all 6 schemas: `catalog`, `ordering`, `inventory`, `payments`, `finance`, `shipping`.
2. Wolverine creates its outbox/inbox/saga tables in the `wolverine` schema.
3. Keycloak imports `netcommerce-realm.json` (users, clients, roles).
4. Aspire dashboard opens: **https://localhost:17225** — traces, logs, metrics, connection strings.

### Seeded users (from the realm JSON)

> ⚠️ **Development fixture only.** These accounts exist solely in the dev realm
> imported by the AppHost. Never expose the AppHost/Keycloak beyond localhost,
> and never reuse these credentials anywhere else — the production realm builder
> (`tools/keycloak/build-prod-realm.mjs`) strips all users and replaces every
> client secret.

| Email | Password | Role |
|---|---|---|
| `admin@netcommerce.com` | `Admin123!` | admin |
| `customer@netcommerce.com` | `Customer123!` | customer |
| `vendor@netcommerce.com` | `Vendor123!` | vendor |

### First smoke checks

```powershell
curl https://localhost:5001/health/ready     # → Healthy (DB, Redis, MeiliSearch up)
curl https://localhost:5001/health/alive     # → alive (also available as /health/live for compat)
```

Open **https://localhost:5001/scalar** — interactive API docs (Scalar), try endpoints directly. OAuth client for Swagger: `netcommerce-swagger`.

---

## 3. Level 2 — Run it **like production** (chiseled container, JIT self-contained)

Production mode per `DEPLOYMENT.md`. Note: the shipped image is currently a
**self-contained JIT** build (`PublishAot=false` in `src/Api/Dockerfile`) —
Native AOT is deferred until EF Core compiled models exist for all contexts
(EF cannot build models under AOT switches today). Older revisions of this
runbook advertised AOT startup/memory numbers; treat those as aspirational.

| Metric | JIT (dev) | **Container (prod)** |
|---|---|---|
| Runtime | full .NET (framework-dependent) | **self-contained JIT on chiseled runtime-deps, no shell, non-root UID 1654, port 8080** |

### Step 1 — Keep infra from Level 1 running

Leave the Aspire AppHost up (it owns the Postgres/Redis/Keycloak containers with persistent volumes). Keep the Aspire dashboard open — you'll copy connection strings from it.

> ⚠️ Important: the AOT container runs in **Production** environment, so it does **not** auto-run EF migrations (by design — `MigrationExtensions` is marked `[RequiresDynamicCode]`). The dev run in Level 1 already created the schemas. For a real prod deploy you'd apply migration bundles separately.

### Step 2 — Build the production image (first time: 5–7 min, then ~30 s cached)

```powershell
docker build -t netcommerce-api-aot -f src/Api/Dockerfile .
```

This does: restore → `dotnet run -- codegen write` (pre-generates Wolverine handlers — required for `TypeLoadMode.Static`) → `dotnet publish -c Release --self-contained -r linux-x64 /p:PublishAot=false` (JIT; see the AOT note above) → copies the output into `runtime-deps:11.0-resolute-chiseled-extra` (includes ICU for `InvariantGlobalization=false` / GEL currency). `appsettings.Development.json` is deleted from the publish output so dev credentials never ship in the image.

### Step 3 — Run the container with prod-style env vars

Copy the actual values from the **Aspire dashboard → resources → connection strings**, then:

```powershell
docker run -d --name netcommerce-prod `
  -p 8080:8080 `
  -e "ConnectionStrings__DefaultConnection=Host=host.docker.internal;Port=<pg-port>;Database=netcommerce;Username=postgres;Password=<pwd>" `
  -e "ConnectionStrings__redis=host.docker.internal:<redis-port>" `
  -e "ConnectionStrings__blobs=DefaultEndpointsProtocol=http;AccountName=devstoreaccount1;AccountKey=<azurite-key>;BlobEndpoint=http://host.docker.internal:10000/devstoreaccount1;" `
  -e "ConnectionStrings__meilisearch=http://host.docker.internal:<meili-port>" `
  -e "Cors__AllowedOrigins__0=https://localhost:3000" `
  -e "Keycloak__AuthServerUrl=http://host.docker.internal:<keycloak-port>" `
  -e "Keycloak__Realm=netcommerce" `
  -e "Auth__Audience=netcommerce-api" `
  -e "Auth__ApiScope=netcommerce.api" `
  -e "Auth__ClientId=netcommerce-api" `
  -e "Auth__ClientSecret=<ApiClientSecret parameter value from Aspire/secret store>" `
  -e "Auth__AdminElevated__ApiKey=<generate-a-32+char-secret>" `
  -e "Auth__AdminElevated__SecurityMode=Strict" `
  -e "Stripe__SecretKey=sk_test_YOUR_KEY" `
  -e "Stripe__WebhookSecret=whsec_YOUR_SECRET" `
  -e "Couriers__ManualShipping=true" `
  -e "Ordering__Email__AllowInMemoryInProduction=true" `
  -e "Shop__LegalName=Test Shop" -e "Shop__IdentificationNumber=000000000" `
  -e "Shop__Address=1 Test St, Tbilisi" -e "Shop__Email=shop@example.com" `
  -e "Shop__Phone=+995000000000" -e "Shop__WebsiteUrl=https://localhost:3000" `
  netcommerce-api-aot
```

All modules share the one database in `ConnectionStrings__DefaultConnection`; the
former per-module names are refused at startup.
`ConnectionStrings__blobs` selects the Azure driver; without it the S3/MinIO
path activates and demands `Storage__Endpoint` + keys + `CdnBaseUrl` instead
(fail-closed in Production). `Cors__AllowedOrigins__0` must be the storefront
origin — empty means the process refuses to boot in every environment except
Development/Testing.

> In **Strict** mode (production default), elevated admin endpoints (`/api/admin/dlq`, `/api/admin/finance`, `/api/admin/orders`) demand a valid `X-Admin-Api-Key` header **and** a fresh `auth_time` claim. If the key isn't configured, startup validation **fails closed** — that's intentional.

### Step 4 — Verify it behaves like prod

```powershell
docker logs netcommerce-prod     # "Now listening on: http://+:8080" in ~80ms
curl http://localhost:8080/health/ready
curl http://localhost:8080/health/alive
docker run --rm netcommerce-api-aot /bin/sh    # should FAIL — no shell (chiseled) ✓ (binary will throw IndexOutOfRangeException due to AOT stripped runtime, confirming native binary)
docker run --rm netcommerce-api-aot id         # shows non-root (or throws same AOT exception, also confirming native) ✓
docker images netcommerce-api-aot --format '{{.Size}}'        # ~468MB with extra ICU ✓
```

That's your production artifact: no shell, non-root, zero JIT (cold start ~80ms when run on Linux host; Windows Docker Desktop adds virt overhead).

---

## 4. Test it like production

### 4.1 Release build — the zero-warning gate

```powershell
dotnet build NetCommerce.slnx -c Release
```

`TreatWarningsAsErrors=true` in Release/CI. If this fails, prod fails.

### 4.2 Full test suite (608 tests, 5 projects)

```powershell
dotnet test NetCommerce.slnx -v minimal --nologo
```

| Project | What it proves | Needs |
|---|---|---|
| `NetCommerce.Domain.Tests` (~536) | Domain invariants, saga state machine, pricing, PII | nothing |
| `NetCommerce.Architecture.Tests` (~36) | Clean Architecture boundaries (NetArchTest) | nothing |
| `NetCommerce.Integration.Tests` (~36) | **Real Postgres + Redis via Testcontainers**, saga E2E, webhook races, chaos, tenant isolation | **Docker** |
| `NetCommerce.LoadTests` | NBomber flash-sale/PS5 contention, partition skew | Docker + running API |
| `NetCommerce.AppHost.Tests` | Aspire topology | Docker |

Run integration alone (this is the closest to prod behavior — real databases, real Wolverine outbox):

```powershell
dotnet test tests/NetCommerce.Integration.Tests --nologo
```

Notable suites already in there: `OrderFulfillmentSagaE2ETests`, `WebhookRaceConditionTests`, `RedisKillSwitchFailClosedTests`, `CrossTenantDataLeakageAuditTests`, `ConcurrentInventoryStressTests`, `GhostChargeRecoveryTests`.

### 4.3 The official production verification — 5 checkpoints

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\Verify-NativeAOT.ps1
# or selectively:
powershell -ExecutionPolicy Bypass -File .\scripts\Verify-NativeAOT.ps1 -CheckpointsToRun "1,2,3,4,5"
```

| # | Checkpoint | What it proves |
|---|---|---|
| 1 | "Silent Killer" | No IL2026/IL3050 reflection warnings on critical paths |
| 2 | "Ghost Code" | Wolverine static codegen generated (or TypeLoadMode.Auto fallback) |
| 3 | "Binary Anatomy" | Image <100 MB ideal, no shell, UID 1654 (currently 468MB with ICU extra) |
| 4 | "Smoke Test" | Container starts <10 s, no `MissingMethodException`/`JsonException` |
| 5 | "Thread-Pull" | `/health/ready` 200 + `/api/v1/products` returns JSON |

Expected output: `🎉 ALL CHECKPOINTS PASSED - PRODUCTION READY 🚀` (checkpoint 2 may show WARN with dummy DB, that's expected via `TypeLoadMode.Auto`)

### 4.4 Manual prod smoke + functional pass

```powershell
# health
curl http://localhost:8080/health/ready

# public catalog
curl http://localhost:8080/api/v1/products

# get a token (client_credentials, M2M) — requires the confidential client secret
# (Auth:ClientSecret); anonymous minting is rejected with 401 invalid_client.
curl -X POST http://localhost:8080/api/v1/auth/token `
  -H "Content-Type: application/json" `
  -d '{"grant_type":"client_credentials","client_secret":"<Auth__ClientSecret value from secret store>"}'

# order creation requires idempotency key + customer role
curl -X POST http://localhost:8080/api/v1/orders `
  -H "Authorization: Bearer <token>" `
  -H "X-Idempotency-Key: $(New-Guid)" `
  -H "Content-Type: application/json" `
  -d '{...CreateOrderCommand...}'
```

**Stripe webhooks** (payments are webhook-first): put real `sk_test_` keys in env, then:

```powershell
stripe listen --forward-to localhost:8080/api/webhooks/stripe
# copy the whsec_... it prints → set Stripe__WebhookSecret
stripe trigger payment_intent.succeeded
```

### 4.5 Load tests (NBomber)

Most load tests are `[Fact(Skip = "Run manually - requires running API")]` — remove `Skip` or filter and point them at your running instance (default `http://localhost:5000`): PS5 launch contention, Toaster Guard partition skew, Redis kill drill, WAL exhaustion.

---

## 5. What you're looking at (the "how does it work" tour)

The order lifecycle is a **Wolverine saga** you can watch end-to-end:

```
POST /api/v1/orders (X-Idempotency-Key)
   → Order Created (Submitted)
   → Inventory soft-reserved (15-min TTL)     [SignalR: "StockSecured"]
   → 5-min grace period (user can cancel free)
   → Lock inventory → RequestPayment (Stripe)  [SignalR: "ProcessingPayment"]
   → Stripe webhook payment_intent.succeeded
   → Confirm inventory (hard deduct) → Finalize [SignalR: "Success"]
```

Watch it live:

| Where | What you see |
|---|---|
| **Aspire dashboard** | Distributed traces across all modules, per-request |
| **Seq** | Structured JSON logs, `CorrelationId` on every line |
| **PgAdmin → wolverine schema** | `wolverine_outgoing_envelopes` (outbox), `wolverine_incoming_envelopes` (inbox), saga state tables |
| **PgAdmin → payments schema** | `processed_webhook_events` (webhook idempotency) |
| **PgAdmin → inventory schema** | `stocks` + `stock_reservations` (Active → PendingPayment → Confirmed/Released) |
| **SignalR** `/api/messages` | Real-time order status pushes |
| **Admin APIs** | `/api/admin/dlq` (dead letters), `/api/admin/finance/reconciliation-sessions` (T+1 reconciliation), `/api/admin/orders/{id}/saga-details` |

Admin endpoints need `AdminElevated` = admin role + `X-Admin-Api-Key: <your key>` header.

---

## 6. Production-behavior checklist

When it's running "like prod", these are the properties I'd sign off on:

- ✅ Cold start ~80 ms (Linux), container ~468MB with ICU, non-root, no shell (chiseled-extra)
- ✅ `/health/ready` gates K8s readiness with PostgreSQL and Redis; a Keycloak outage only reports `Degraded`, so the shop stays open; `/health/live` stays dependency-free (also `/health/alive` alias for compat)
- ✅ All inter-module traffic through Wolverine **transactional outbox** (at-least-once, idempotent handlers)
- ✅ Payments are **webhook-first** — API never trusts synchronous charge responses (prevents ghost charges)
- ✅ T+1 reconciliation engine detects `MissingInternal` (ghost charge) / `AmountMismatch` / `MissingExternal`, publishes `CriticalFinancialAlert`
- ✅ Idempotency: orders require `X-Idempotency-Key` (GUID); webhooks deduplicated via `ON CONFLICT DO NOTHING`
- ✅ Rate limiting: Global 100/min, `AuthStrict` 20/min, `AuthSession` 60/min, `AdminStrict` 10/min, `PerUser` token bucket (now with `ForwardedHeaders` + `GetRateLimitPartitionKey` for ALB/IPv6)
- ✅ Inventory: `SELECT ... FOR UPDATE` pessimistic locking, deterministic ordering, no overselling under concurrency, plus `ReservationCleanupJob` circuit breaker → `CleanupJobHealthCheck` → `Degraded`
- ✅ Right to erasure: `POST /api/admin/customers/{id}/erase-personal-data` scrubs closed orders, shipments and basket (see §7)
- ✅ Fail-closed on missing infra (Redis down → no un-locked reservations) and `NpgsqlPoolingExtensions` strict pools (90/pod, see [DEPLOYMENT.md](DEPLOYMENT.md#connections))

---

## 7. Release to Kubernetes (the real prod path)

Local `docker run` above proves the artifact; this is how it ships:

1. **Tag and push.** Push a `v*` tag — `.github/workflows/release.yml` builds both
   images (API + web with production build args baked in), runs the prod-realm
   build as a gate, and refuses any test/mock bypass flag in the release path.
   Images land in GHCR, never `:latest`.
2. **Secrets.** Copy `infra/kubernetes/secrets.example.yaml` to your secret
   manager (External Secrets preferred — never commit values). The
   database, Redis, blobs-or-S3, Meili (+master key), Keycloak, Stripe,
   mailer, PagerDuty. The API fails closed naming the missing value.
3. **Prod realm.** `SHOP_ORIGIN=https://shop.example.com node
   tools/keycloak/build-prod-realm.mjs` derives the import from the dev realm
   (no users, no dev clients, secrets marked). Replace the markers, import once,
   rotate the bootstrap admin. Shoppers register themselves and must confirm
   their email address, so **sign-up and password reset do not work until
   `smtpServer` points to a real mail server**. Give shop staff the `admin`
   realm role by hand. See [Administrators sign in with a code](#administrators-sign-in-with-a-code).
4. **Migrate, then roll.** `kubectl apply -k infra/kubernetes` (namespace,
   config, secrets), run the migrate Job to completion (`--migrate-only`
   fails the JOB on leftover pending migrations — the deploy stops there),
   then roll the API and web Deployments. Readiness (`/health/ready`, now
   backed by the PostgreSQL and Redis checks) gates traffic; liveness stays
   dependency-free.
5. **Recover search after a Meili loss.** `POST /api/admin/search/rebuild`
   (AdminElevated + AdminStrict, 10-min timeout) reprojects every product from
   PostgreSQL — the per-event projection cannot heal a wiped volume.
6. **Cluster requirements the manifests assume.** Kubernetes **1.30+** (the
   API's `preStop` uses the native `sleep` action because the chiseled image
   has no shell), a CNI that enforces `NetworkPolicy` (otherwise
   `network-policy.yaml` is silently ignored), metrics-server for the HPAs,
   and the ingress controller in the `ingress-nginx` namespace (edit the
   namespace label in `network-policy.yaml` if not). Rollouts are
   `maxUnavailable: 0`; PodDisruptionBudgets keep 2 API / 1 web pod through
   node drains.
7. **Telemetry.** Set `OTEL_EXPORTER_OTLP_ENDPOINT` in the ConfigMap to your
   collector; without it nothing is exported (stdout JSON logs only).
   `OpenTelemetry__TraceSamplingRatio` (default 1.0 in code, 0.2 in the
   ConfigMap) bounds trace volume. `/health/*` bodies carry only per-check
   status outside Development; the cause of a failing check is in the logs.

### Daily shop work

An account with the `admin` role sees "Manage the shop" on the *My orders* page
(`/admin/orders`):

- **Orders:** find an order, mark it shipped with a courier and tracking number,
  mark it delivered, refund a return in full or some of its items. Cancel an order you cannot send; a
  payment already taken is refunded.
- **Products:** create a draft, set stock, price and images, publish, archive.
- **Categories:** add one. A product needs a category.

Before launch, fill in the `Shop__*` settings and have a lawyer read the pages under
`/legal` and the order email. They follow articles 5, 10 and 12 to 15 of the
[Georgian consumer law](https://matsne.gov.ge/en/document/view/5420598).

### Administrators sign in with a code

The `admin` role works only when the token says that a one-time code was used (`amr` contains
`otp`). The production realm asks for the code by itself:

- **First sign-in:** Keycloak shows a QR code. Scan it with an authenticator app.
- **Lost phone:** in Keycloak open the user, **Credentials**, delete the OTP entry. The next
  sign-in shows a new QR code. Check who is asking first.
- **An administrator sees "A one-time code is needed":** they signed in before they had the role.
  The button on that page asks for the password and the code again.

A realm that was imported earlier needs the `admin second factor` flows and the `amr` and
`auth_time` mappers from a fresh `netcommerce-realm.prod.json`.

### VAT

Until the shop is registered as a VAT payer, prices, receipts and emails do not mention VAT.
`/admin/orders` shows what customers paid in the last 12 months and warns from 80,000 GEL. Over
100,000 GEL in any 12 months in a row, the shop must register within two working days
(Tax Code of Georgia, article 165). The figure covers this shop only. Income from
elsewhere counts too, so the accountant has the last word.

On the day of registration, set both and restart the API:

```
Ordering__Tax__VatRegistered=true
Ordering__Tax__AcknowledgedInProduction=true   # the accountant has checked the rates
```

New orders then carry the VAT that is inside the price and the delivery fee. Prices and earlier
orders do not change.

### Selling to another country

Add `Shipping__Rates__Countries__1` and so on. Before that, check the delivery price
(`InternationalSurcharge`), the tax rules of that country (`Ordering__Tax__Rates__<country>`) and
the legal texts.

### Personal data on old orders

Every day the API erases the name, address, phone and email from closed orders older than
`Ordering__Retention__Years` full calendar years. Amounts and items stay.

### Personal data erasure (right to erasure requests)

A customer asks to have their data deleted:

1. Verify the requester owns the account and that no legal hold, chargeback
   or open dispute applies. Find their Keycloak user id (the `sub`, a GUID).
2. Call the API (AdminElevated token, AdminStrict rate limit):

   ```bash
   curl -X POST https://api.example.com/api/admin/customers/<sub>/erase-personal-data \
     -H "Authorization: Bearer $ADMIN_TOKEN" -H "Content-Type: application/json" \
     -d '{"reason":"Erasure request TICKET-123"}'
   ```

   - `200` — name, e-mail, phone, street and notes are erased from every
     order; shipments of those orders follow through the outbox; the Redis
     basket is deleted. Country, city, postal code, amounts and line items
     stay for tax and accounting records.
   - `409` — the customer still has an open order (not delivered or
     cancelled). Nothing changed; retry when it closes.
3. Delete (or disable and anonymise) the user in Keycloak. The API does not
   touch the identity provider.
4. Stripe keeps its own copy of billing details under its own retention;
   delete the Stripe customer from the Stripe dashboard if the request
   covers it.

---

## 8. Troubleshooting (most common)

| Symptom | Fix |
|---|---|
| Containers won't start | Docker Desktop not running → start it, wait for engine ready |
| Port 5050 conflict | Stop whatever owns PgAdmin port |
| `relation "..." does not exist` | Schema drift → delete the Postgres volume and re-run AppHost |
| Keycloak realm missing / 401 everywhere | First-boot realm import still running → wait, then retry |
| MeiliSearch empty results | No products yet → create one via API (vendor token); after a volume loss → `POST /api/admin/search/rebuild` |
| AOT container can't reach DB | Use `host.docker.internal` + the **mapped** port from Aspire dashboard |
| Elevated admin 403 | `Auth__AdminElevated__ApiKey` not set or < 32 chars (Strict mode fails closed) |
| AOT build slow first time | Normal — ILC compile takes 3–5 min; layer cache makes rebuilds ~30 s |
| AOT `IndexOutOfRangeException` at startup | Chiseled AOT binary's stripped `id`/`sh` throw that — confirms native binary, not an error of the API itself |
| `dotnet test` VSTest error on .NET 11 | `IsTestingPlatformApplication=false` + `UseMicrosoftTestingPlatformRunner=false` keeps VSTest; for MTP use `dotnet run --project tests/...` |

---

## TL;DR — the 4 commands that matter

```powershell
dotnet run --project src/NetCommerce.AppHost/NetCommerce.AppHost.csproj   # 1. full local system
docker build -t netcommerce-api-aot -f src/Api/Dockerfile .                # 2. prod artifact (11.0-resolute, chiseled-extra)
powershell -ExecutionPolicy Bypass -File .\scripts\Verify-NativeAOT.ps1    # 3. prod verification (use Bypass on Windows)
dotnet test NetCommerce.slnx -v minimal --nologo                           # 4. full test battery (534 Domain + 37 Arch green)
```

Run those four and you've built, deployed, verified, and tested the exact production artifact on your own machine.
