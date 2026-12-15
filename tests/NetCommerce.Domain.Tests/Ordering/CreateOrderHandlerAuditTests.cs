using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NetCommerce.Domain.Shared;
using NetCommerce.Kernel.Application;
using NetCommerce.Ordering.Application.Orders.Commands;
using NetCommerce.Ordering.Application.Orders.Services;
using NetCommerce.Ordering.Domain.Orders;
using NetCommerce.Ordering.Infrastructure.Handlers;
using NetCommerce.Ordering.Infrastructure.Persistence;
using NSubstitute;
using Wolverine;

namespace NetCommerce.Domain.Tests.Ordering;

/// <summary>
///     Regression tests for CreateOrderHandler input integrity:
///     duplicate product lines must consolidate to ONE priced line (previously
///     the last line's promotion/tax overwrote the first's and the merged
///     quantity was charged at the wrong unit price), and structurally
///     invalid orders must fail as validation results instead of throwing
///     (500) or creating zero-total orders.
/// </summary>
public class CreateOrderHandlerAuditTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly TestOrderingDbContext _db;

    /// <summary>
    ///     Production maps Version as a PostgreSQL xmin concurrency token,
    ///     which SQLite cannot generate (insert fails NOT NULL). This test
    ///     double demotes it to a plain defaulted column; nothing under test
    ///     depends on optimistic-concurrency behaviour.
    /// </summary>
    private sealed class TestOrderingDbContext(DbContextOptions<OrderingDbContext> options, ITenantContext tenantContext)
        : OrderingDbContext(options, tenantContext)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);
            modelBuilder.Entity<Order>()
                .Property(o => o.Version)
                .IsConcurrencyToken(false)
                .ValueGeneratedNever()
                .HasDefaultValue(0u);
        }
    }
    private readonly IMessageBus _bus = Substitute.For<IMessageBus>();
    private readonly ILogger<CreateOrderCommand> _logger = Substitute.For<ILogger<CreateOrderCommand>>();
    private readonly Guid _customerId = Guid.NewGuid();
    private readonly Guid _productId = Guid.NewGuid();

    public CreateOrderHandlerAuditTests()
    {
        _connection = new SqliteConnection("Filename=:memory:");
        _connection.Open();

        var tenantContext = Substitute.For<ITenantContext>();
        tenantContext.HasTenant.Returns(false);

        var options = new DbContextOptionsBuilder<OrderingDbContext>()
            .UseSqlite(_connection)
            .Options;

        _db = new TestOrderingDbContext(options, tenantContext);
        _db.Database.EnsureCreated();
    }

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
    }

    private static AddressDto Address() => new(
        Street: "1 Rustaveli Ave",
        City: "Tbilisi",
        State: "",
        PostalCode: "0108",
        Country: "GE",
        RecipientName: "Nino Beridze",
        PhoneNumber: "+995555000000");

    private CreateOrderCommand CommandWithItems(List<OrderItemRequest> items) => new(
        CustomerId: _customerId,
        CustomerEmail: "nino@example.com",
        CustomerName: "Nino Beridze",
        Items: items,
        ShippingAddress: Address(),
        BillingAddress: Address(),
        PaymentMethod: "card",
        IdempotencyKey: Guid.NewGuid().ToString());

    private CreateOrderContext ContextForMergedLine(
        decimal basePrice, int mergedQuantity, decimal lineDiscountTotal)
    {
        var priceMap = new Dictionary<Guid, PriceSnapshot>
        {
            [_productId] = new PriceSnapshot("Widget", Money.Create(basePrice, "GEL"), "SKU-1", 1m, "GENERAL")
        };

        var promotionResults = new Dictionary<Guid, PromotionResult>
        {
            [_productId] = PromotionResult.WithDiscount(lineDiscountTotal, "Promo", "CODE")
        };

        var taxResults = new Dictionary<Guid, TaxCalculationResult>
        {
            [_productId] = TaxCalculationResult.NoTax("test")
        };

        _ = mergedQuantity;
        return new CreateOrderContext(priceMap, promotionResults, taxResults, null);
    }

    [Fact]
    public async Task Handle_DuplicateProductLines_ShouldChargeMergedQuantityOnce()
    {
        // Arrange: base 100 GEL, 10% coupon. Lines qty 1 + qty 9 must price
        // as ONE line of 10: (1000 - 100) = 900. The pre-fix handler charged
        // 10 units at ~10 GEL (the qty-9 line's discount spread over qty 1).
        var command = CommandWithItems(
        [
            new OrderItemRequest(_productId, 1),
            new OrderItemRequest(_productId, 9)
        ]);

        var context = ContextForMergedLine(basePrice: 100m, mergedQuantity: 10, lineDiscountTotal: 100m);

        // Act
        var result = await CreateOrderHandler.Handle(
            command, context, _db, _bus, _logger, CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue(result.Error?.Description);
        var order = await _db.Orders.AsNoTracking().Include(o => o.Items).SingleAsync();
        order.Items.Count.ShouldBe(1);
        order.Items[0].Quantity.ShouldBe(10);
        order.TotalAmount.Amount.ShouldBe(900m);
    }

    [Fact]
    public async Task Handle_EmptyItems_ShouldReturnValidationFailure()
    {
        // Act
        var result = await CreateOrderHandler.Handle(
            CommandWithItems([]),
            new CreateOrderContext([], [], [], null),
            _db, _bus, _logger, CancellationToken.None);

        // Assert: no zero-total order enters the fulfilment saga.
        result.IsSuccess.ShouldBeFalse();
        (await _db.Orders.AsNoTracking().CountAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task Handle_NonPositiveQuantity_ShouldReturnValidationFailureNotThrow()
    {
        // Act
        var result = await CreateOrderHandler.Handle(
            CommandWithItems([new OrderItemRequest(_productId, 0)]),
            new CreateOrderContext([], [], [], null),
            _db, _bus, _logger, CancellationToken.None);

        // Assert: clean validation result (previously an unhandled 500 from
        // deep inside PriceBreakdown/OrderItem construction).
        result.IsSuccess.ShouldBeFalse();
        (await _db.Orders.AsNoTracking().CountAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task Handle_ConflictingExpectedPricesOnDuplicateLines_ShouldReturnConflict()
    {
        // Act
        var result = await CreateOrderHandler.Handle(
            CommandWithItems(
            [
                new OrderItemRequest(_productId, 1, ExpectedPrice: 90m),
                new OrderItemRequest(_productId, 2, ExpectedPrice: 95m)
            ]),
            new CreateOrderContext([], [], [], null),
            _db, _bus, _logger, CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeFalse();
        (await _db.Orders.AsNoTracking().CountAsync()).ShouldBe(0);
    }
}
