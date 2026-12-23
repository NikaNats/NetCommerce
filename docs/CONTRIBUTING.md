# Contributing

Guidelines for contributing to NetCommerce. Follow these conventions to maintain codebase consistency and pass all architecture tests.

## Development Workflow

1. Create a feature branch from `main`
2. Implement changes following the conventions below
3. Run all tests: `dotnet test NetCommerce.slnx -v minimal --nologo`
4. Verify architecture boundaries: `dotnet test tests/NetCommerce.Architecture.Tests --nologo`
5. Submit a pull request

## Project Conventions

### Module Structure

Every bounded context follows this three-layer structure:

```
src/{Module}/
├── {Module}.Application/     # Commands, queries, Wolverine handlers
├── {Module}.Domain/          # Aggregates, entities, value objects
├── {Module}.Infrastructure/  # EF Core, external service adapters
```

- **Domain** depends on nothing (only `NetCommerce.Kernel.Core`)
- **Application** depends on Domain and `NetCommerce.Kernel.Application`
- **Infrastructure** depends on Application and `NetCommerce.Kernel.EfCore`

These boundaries are enforced by architecture tests in `NetCommerce.Architecture.Tests`.

### Result Pattern

Return `Result<T>` from all command handlers. Never throw exceptions for business errors:

```csharp
// Correct
if (stock is null)
    return Result.Failure<Guid>(Error.NotFound("Stock.NotFound", $"There is no stock for product '{command.ProductId}'."));

// Incorrect: do not throw for an expected failure
throw new InvalidOperationException("No stock");
```

### Wolverine Message Handlers

Use static handler classes with the `[WolverineHandler]` attribute. Return values become cascading messages published via the transactional outbox:

```csharp
[WolverineHandler]
public static class PaymentCompletedDomainEventHandler
{
    public static PaymentSucceeded Handle(PaymentCompletedDomainEvent domainEvent, ILogger logger)
        => new(domainEvent.OrderId, ...);
}
```

Handler discovery scans specific assemblies registered in `Program.cs`. New handler assemblies must be added to the Wolverine configuration.

After you add, rename or remove a handler, regenerate the committed handler code:

```shell
dotnet run --project src/Api -- codegen write
```

### Domain Events vs Integration Events

| Type | Scope | Location | Transport |
|---|---|---|---|
| Domain Events | Internal to a module | Next to the aggregate | Outbox, via `RaiseDomainEvent()` |
| Integration Events | Cross-module | `src/Domain.Shared/Events/` | Wolverine transactional outbox |

Domain events are raised on aggregate roots:

```csharp
public void Publish()
{
    Status = ProductStatus.Published;
    RaiseDomainEvent(new ProductPublishedDomainEvent(Id));
}
```

Add an event only together with the handler that needs it. Integration events are published via Wolverine and consumed by other modules:

```csharp
public sealed record ShipmentDeliveredIntegrationEvent(Guid ShipmentId, Guid OrderId, ...);
```

### EF Core DbContext

Each module has its own `DbContext` inheriting `BaseDbContext`, with an isolated schema:

```csharp
public class CatalogDbContext : BaseDbContext
{
    public const string Schema = "catalog";

    public DbSet<Product> Products => Set<Product>();
    public DbSet<Category> Categories => Set<Category>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(CatalogDbContext).Assembly);
    }
}
```

### Value Objects

Inherit from `ValueObject` and override `GetEqualityComponents()`:

```csharp
public sealed class ProductAttribute : ValueObject
{
    public string Key { get; }
    public string Value { get; }

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return Key;
        yield return Value;
    }
}
```

The `Money` value object defaults to **GEL** currency:

```csharp
Money.Create(100m);           // 100 GEL
Money.Create(50m, "USD");     // 50 USD
```

### Endpoint Registration

Endpoints implement `IEndpointGroup` and are registered explicitly in `MapNetCommerceEndpoints()` for Native AOT compatibility:

```csharp
public class ProductEndpoints : IEndpointGroup
{
    public void MapEndpoints(IEndpointRouteBuilder app, ApiVersionSet versionSet)
    {
        var group = app.MapGroup("/api/v{version:apiVersion}/products")
            .WithApiVersionSet(versionSet);

        group.MapGet("/{id:guid}", GetById).AllowAnonymous();
        group.MapPost("/", Create).RequireAuthorization("VendorOnly");
        // ...
    }
}
```

### JSON Source Generation

All request/response types must be registered in `ApiJsonContext` for Native AOT:

```csharp
[JsonSerializable(typeof(CreateProductCommand))]
[JsonSerializable(typeof(ProductDto))]
[JsonSerializable(typeof(PaginatedResponse<ProductDto>))]
public partial class ApiJsonContext : JsonSerializerContext { }
```

Forgetting to register a type causes runtime serialization failures in AOT builds.

## Code Quality

### Analysis Rules

The solution enforces:

- `AnalysisLevel: latest-all` with all analyzers enabled
- `TreatWarningsAsErrors` in Release and CI builds
- `EnforceCodeStyleInBuild: true`
- Nullable reference types enabled globally

Suppressed warnings (with justification):

| Warning | Reason |
|---|---|
| `CS1591` | XML doc comments not required on all public members |
| `CA1014` | Assembly-level `CLSCompliant` attribute not needed |
| `NETSDK1210` | Aspire implicit usings conflict |
| `NU1608` | Transitive dependency version resolution |

### Naming Conventions

Architecture tests enforce these naming rules:

- Command handler classes end with `Handler`
- Integration events end with `IntegrationEvent` or appear in `Events` namespace
- DbContext classes end with `DbContext`
- Repository classes end with `Repository`

### Architecture Boundaries

The `NetCommerce.Architecture.Tests` project uses NetArchTest to validate:

- **Forbidden dependencies** — Domain layers never reference Infrastructure or Application
- **Layer dependencies** — Application does not reference UI/API layer
- **Naming conventions** — consistent naming across all modules

Run before every PR:

```powershell
dotnet test tests/NetCommerce.Architecture.Tests --nologo
```

## Testing Guidelines

### Test Categories

| Project | Type | Infrastructure |
|---|---|---|
| `NetCommerce.Domain.Tests` | Unit tests | In-memory, no external deps |
| `NetCommerce.Architecture.Tests` | Architecture tests | Static analysis, no runtime |
| `NetCommerce.Integration.Tests` | Integration tests | Testcontainers (PostgreSQL, Redis) |
| `NetCommerce.LoadTests` | Load/stress tests | NBomber, requires PostgreSQL |
| `NetCommerce.AppHost.Tests` | Topology tests | Aspire hosting |

### Writing Unit Tests

Use xUnit, Shouldly and NSubstitute. Name the test after the rule it protects, and assert what the shop would notice:

```csharp
[Fact]
public void ConfirmReservation_ShouldDeductTheStockOnce()
```

### Writing Integration Tests

`IntegrationTestFixture` starts PostgreSQL and Redis in containers. `Journey/ShopFixture` starts the whole API over HTTP
with a fake Stripe: prefer it for anything a customer or an admin can do.

A test must be able to fail. Before you commit it, break the code it covers and see it turn red. See
[Testing](TESTING.md).

## Commit Conventions

Use conventional commit messages:

```
feat(catalog): add product image management endpoints
fix(inventory): prevent partial reservation leak on concurrent requests
refactor(kernel): migrate Result pattern to Kernel.Core
test(ordering): add saga compensation sad-path tests
docs(api): update webhook reference with dispute events
```

## Pull Request Checklist

- [ ] All tests pass: `dotnet test NetCommerce.slnx -v minimal --nologo`
- [ ] Architecture tests pass: `dotnet test tests/NetCommerce.Architecture.Tests --nologo`
- [ ] No new analyzer warnings in Release build
- [ ] New types registered in `ApiJsonContext` if exposed via API
- [ ] Handler code regenerated if a handler or message changed
- [ ] EF Core migration added if schema changes
- [ ] Documentation updated for public API changes

## Related Documentation

- [Architecture](ARCHITECTURE.md) — design principles and module boundaries
- [Testing](TESTING.md) — full test strategy and fixture setup
- [API Reference](API_REFERENCE.md) — endpoint documentation standards
- [Native AOT](NATIVE_AOT_VERIFICATION.md) — AOT compatibility verification
