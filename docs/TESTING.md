# Testing

## The projects

| Project | What it proves | Needs Docker |
|---|---|---|
| `NetCommerce.Domain.Tests` | Rules inside one class: prices, stock, order states, refunds, sign-in checks | No |
| `NetCommerce.Architecture.Tests` | Modules and layers do not reach into each other; handlers have generated code; every response type can be serialized | No |
| `NetCommerce.Integration.Tests` | The real API, PostgreSQL and Redis working together | Yes |
| `NetCommerce.LoadTests` | No overselling and no server errors under load | Yes |
| `NetCommerce.AppHost.Tests` | The local Aspire setup is complete | No |
| `src/Web/netcommerce-web` (Vitest) | Storefront logic | No |

## Running them

```shell
dotnet test NetCommerce.slnx --filter "Category!=AutomatedLoadTest"     # what CI runs for every pull request
dotnet test tests/NetCommerce.Domain.Tests                              # seconds, no Docker
dotnet test --filter "FullyQualifiedName~ShopJourneyTests"              # one class
```

```shell
cd src/Web/netcommerce-web
npm test
npm run typecheck
```

## Where to look first

| Question | Tests |
|---|---|
| Does a purchase work, from the basket to the delivery? | `Journey/ShopJourneyTests` |
| What do the recovery buttons do to the money and the stock? | `Journey/ShopRecoveryTests`, `Ordering/ForceCancelTests` |
| Who may do what, and what does an error look like? | `Journey/ApiRulesTests` |
| Can the last unit be sold twice? | `Inventory/ConcurrentInventoryStressTests`, `PartitionedStockHandlerTests` |
| Does the stock add up after any history of an order? | `Inventory/InventoryStepsTests`, `StockInvariantTests` |
| Can a customer get back more than they paid, or less? | `OrderRefundInvariantTests`, `PaymentLedgerInvariantTests`, `ReturnedOrderRefundTests` |
| Which step is allowed in which order status? | `OrderStatusRulesTests` |
| What if a payment fails, is late, or arrives twice? | `Ordering/OrderFulfillmentSagaSadPathTests`, `Payments/Webhook*Tests` |
| Is a message lost when the server dies? | `Resilience/OutboxAtomicityTests` |
| Do the daily payment checks find a missing payment? | `Finance/*` |
| Can one tenant or customer see another's data? | `Security/CrossTenantDataLeakageAuditTests` |
| Do old and new versions run side by side during an update? | `Migrations/*`, `Resilience/SagaBlueGreenCompatibilityTests` |

## The fixtures

- **`Journey/ShopFixture`** starts the whole API over HTTP with PostgreSQL, Redis and a fake Stripe. Prefer it for
  anything that a customer or an admin can do.
- **`Fixtures/IntegrationTestFixture`** starts PostgreSQL and Redis, applies the migrations and gives access to the
  services. Respawn empties the tables between tests.

`LiveStripeSandboxContractTests` talks to Stripe's real test mode. It is skipped unless a Stripe test key is set.

## Load tests

They run on pull requests in a short form and once a week for two hours. Set the size with environment variables:

| Variable | Meaning |
|---|---|
| `LOAD_PS5_STOCK`, `LOAD_PS5_USERS`, `LOAD_PS5_SECONDS` | Units, buyers and length of the flash sale |
| `SOAK_DURATION_SECONDS`, `SOAK_TARGET_RPS` | Length and speed of the endurance test |
| `LOAD_TEST_REPORTS_DIR` | Where the reports go |

They check that nothing is oversold and nothing breaks. They do not measure how fast a real server is.

## What makes a good test here

- It goes through the code that runs in production. A test with its own copy of the SQL or the logic proves nothing.
- It can fail. Break the code and see the test turn red before you commit it.
- It is named after the rule: `OrdersForTheLastUnits_ShouldSellExactlyTheStock`.
- It waits for a result, not for a fixed time.

## In CI

Every pull request builds in Release, where a warning is an error, and runs all projects except the long load tests.
Separate workflows scan the code (CodeQL) and the container image (Trivy).

## Related Documentation

- [Contributing](CONTRIBUTING.md)
- [Troubleshooting](TROUBLESHOOTING.md)
