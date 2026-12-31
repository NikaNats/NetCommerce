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
using NetCommerce.Ordering.Infrastructure.Services;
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
        PaymentMethod: "pm_card_visa",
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
        return new CreateOrderContext(
            priceMap, promotionResults, taxResults, null,
            ShippingQuote: ShippingQuote.Of(Money.Zero("GEL")));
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

    [Theory]
    [InlineData(100, 0)]
    [InlineData(60, 40)]
    [InlineData(int.MaxValue, 1)]
    public async Task Checkout_MoreThan99PiecesOfOneProduct_ShouldBeRefused(int first, int second)
    {
        List<OrderItemRequest> items = [new(_productId, first)];
        if (second > 0) items.Add(new(_productId, second));

        var (result, _) = await PlaceAsync(CommandWithItems(items));

        result.Error!.Code.ShouldBe("Order.QuantityTooLarge");
        (await _db.Orders.AsNoTracking().CountAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task Checkout_99PiecesOfOneProduct_ShouldBeAccepted()
    {
        var (result, _) = await PlaceAsync(CommandWithItems([new OrderItemRequest(_productId, 99)]));

        result.IsSuccess.ShouldBeTrue(result.Error?.Description);
    }

    [Fact]
    public async Task Checkout_WithTooManyUnpaidOrders_ShouldWaitUntilOneIsClosed()
    {
        for (var i = 0; i < CreateOrderHandler.MaxUnpaidOrders; i++)
            (await PlaceAsync(CommandWithItems([new OrderItemRequest(_productId, 1)]))).Result.IsSuccess.ShouldBeTrue();

        var next = CommandWithItems([new OrderItemRequest(_productId, 1)]);
        (await PlaceAsync(next)).Result.Error!.Code.ShouldBe("Order.TooManyUnpaid");
        (await PlaceAsync(next with { CustomerId = Guid.NewGuid() })).Result.IsSuccess.ShouldBeTrue();

        (await _db.Orders.FirstAsync(o => o.CustomerId == _customerId)).Cancel("changed my mind");
        await _db.SaveChangesAsync();

        (await PlaceAsync(next)).Result.IsSuccess.ShouldBeTrue();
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

    private async Task<(NetCommerce.Kernel.Core.Results.Result<Guid> Result, CreateOrderContext Context)> PlaceAsync(
        CreateOrderCommand command,
        IPromotionEngine? coupons = null,
        ITaxProvider? taxes = null,
        decimal shippingFee = 0m,
        IShippingQuoteService? shippingQuotes = null)
    {
        var prices = Substitute.For<IPriceLookupService>();
        prices.GetPricesAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(new Dictionary<Guid, PriceSnapshot>
            {
                [_productId] = new PriceSnapshot("Widget", Money.Create(100m, "GEL"), "SKU-1", 1m, "GENERAL")
            });
        var noTax = Substitute.For<ITaxProvider>();
        noTax.GetTaxAsync(Arg.Any<decimal>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(TaxCalculationResult.NoTax("test"));
        var tax = taxes ?? noTax;
        var engine = coupons ?? SampleCoupons.Engine();
        var shipping = Substitute.For<IShippingQuoteService>();
        shipping.QuoteAsync(Arg.Any<ShippingQuoteRequest>(), Arg.Any<CancellationToken>())
            .Returns(call => ShippingQuote.Of(Money.Create(shippingFee, call.Arg<ShippingQuoteRequest>().MerchandiseTotal.Currency)));

        var context = await CreateOrderHandler.LoadAsync(
            command, _db, prices, engine, tax, shippingQuotes ?? shipping, _logger, CancellationToken.None);
        var result = await CreateOrderHandler.Handle(
            command, context, _db, _bus, _logger, CancellationToken.None);
        return (result, context);
    }

    [Fact]
    public async Task Checkout_UnknownCoupon_ShouldBeRejectedNotChargedFullPrice()
    {
        var command = CommandWithItems([new OrderItemRequest(_productId, 1)]) with { CouponCode = "TYPO10" };

        var (result, _) = await PlaceAsync(command);

        result.IsSuccess.ShouldBeFalse();
        result.Error.Description.ShouldContain("TYPO10");
        (await _db.Orders.AsNoTracking().CountAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task Checkout_FirstOrderCoupon_OnFirstOrder_ShouldApplyDiscount()
    {
        var command = CommandWithItems([new OrderItemRequest(_productId, 1)]) with { CouponCode = "firstorder" };

        var (result, _) = await PlaceAsync(command);

        result.IsSuccess.ShouldBeTrue(result.Error?.Description);
        var order = await _db.Orders.AsNoTracking().SingleAsync();
        order.TotalAmount.Amount.ShouldBe(75m);
    }

    [Fact]
    public async Task Checkout_FirstOrderCoupon_OnSecondOrder_ShouldBeRejected()
    {
        // FIRSTORDER (25%) was redeemable on every order.
        var first = await PlaceAsync(CommandWithItems([new OrderItemRequest(_productId, 1)]));
        first.Result.IsSuccess.ShouldBeTrue(first.Result.Error?.Description);

        var (result, _) = await PlaceAsync(
            CommandWithItems([new OrderItemRequest(_productId, 1)]) with { CouponCode = "FIRSTORDER" });

        result.IsSuccess.ShouldBeFalse();
        result.Error.Description.ShouldContain("first order");
        (await _db.Orders.AsNoTracking().CountAsync()).ShouldBe(1);
    }

    [Fact]
    public async Task Checkout_FirstOrderCoupon_AfterOnlyCancelledOrders_ShouldApply()
    {
        var first = await PlaceAsync(CommandWithItems([new OrderItemRequest(_productId, 1)]));
        var earlier = await _db.Orders.SingleAsync(o => o.Id == first.Result.Value);
        earlier.Cancel("changed my mind");
        await _db.SaveChangesAsync();

        var (result, _) = await PlaceAsync(
            CommandWithItems([new OrderItemRequest(_productId, 1)]) with { CouponCode = "FIRSTORDER" });

        result.IsSuccess.ShouldBeTrue(result.Error?.Description);
    }

    [Fact]
    public async Task Handle_InvalidShippingAddress_ShouldReturnValidationFailureNotThrow()
    {
        // ShippingAddress.Create throws ArgumentException for a blank city;
        // that escaped as an HTTP 500 at checkout.
        var command = CommandWithItems([new OrderItemRequest(_productId, 1)]) with
        {
            ShippingAddress = Address() with { City = " " }
        };

        var result = await CreateOrderHandler.Handle(
            command,
            ContextForMergedLine(basePrice: 100m, mergedQuantity: 1, lineDiscountTotal: 0m),
            _db, _bus, _logger, CancellationToken.None);

        result.IsSuccess.ShouldBeFalse();
        result.Error.StatusCode.ShouldBe(422);
        (await _db.Orders.AsNoTracking().CountAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task Handle_PlaceholderPaymentMethod_ShouldBeRejected()
    {
        // "card" (the old storefront constant) reached Stripe as no payment
        // method, failing every production payment after the grace period.
        var command = CommandWithItems([new OrderItemRequest(_productId, 1)]) with { PaymentMethod = "card" };

        var result = await CreateOrderHandler.Handle(
            command,
            ContextForMergedLine(basePrice: 100m, mergedQuantity: 1, lineDiscountTotal: 0m),
            _db, _bus, _logger, CancellationToken.None);

        result.IsSuccess.ShouldBeFalse();
        result.Error.StatusCode.ShouldBe(422);
    }

    [Fact]
    public async Task Handle_ShouldStorePaymentMethodAndChargeShipping()
    {
        var command = CommandWithItems([new OrderItemRequest(_productId, 2)]);
        var context = ContextForMergedLine(basePrice: 100m, mergedQuantity: 2, lineDiscountTotal: 0m)
            with { ShippingQuote = ShippingQuote.Of(Money.Create(12.50m, "GEL")) };

        var result = await CreateOrderHandler.Handle(command, context, _db, _bus, _logger, CancellationToken.None);

        result.IsSuccess.ShouldBeTrue(result.Error?.Description);
        var order = await _db.Orders.AsNoTracking().SingleAsync();
        order.PaymentMethodToken.ShouldBe("pm_card_visa");
        order.ShippingCost.Amount.ShouldBe(12.50m);
        order.TotalAmount.Amount.ShouldBe(212.50m);
    }

    [Fact]
    public async Task Handle_ShippingUnavailable_ShouldReturnValidationFailure()
    {
        var command = CommandWithItems([new OrderItemRequest(_productId, 1)]);
        var context = ContextForMergedLine(basePrice: 100m, mergedQuantity: 1, lineDiscountTotal: 0m)
            with { ShippingQuote = ShippingQuote.Unavailable("Shipping is not available for orders in USD.") };

        var result = await CreateOrderHandler.Handle(command, context, _db, _bus, _logger, CancellationToken.None);

        result.IsSuccess.ShouldBeFalse();
        result.Error.Description.ShouldContain("not available");
        (await _db.Orders.AsNoTracking().CountAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task Checkout_FirstOrderCoupon_ShouldBeRecordedOnOrder()
    {
        var (result, _) = await PlaceAsync(
            CommandWithItems([new OrderItemRequest(_productId, 1)]) with { CouponCode = "firstorder" });

        result.IsSuccess.ShouldBeTrue(result.Error?.Description);
        var order = await _db.Orders.AsNoTracking().SingleAsync();
        order.CouponCode.ShouldBe("FIRSTORDER");
        order.UsedFirstOrderCoupon.ShouldBeTrue();
    }

    [Fact]
    public async Task Checkout_ShouldChargeTheCatalogPrice_WithTheVatInsideIt()
    {
        // A 100 GEL product used to cost 118 GEL at checkout.
        var (result, _) = await PlaceAsync(
            CommandWithItems([new OrderItemRequest(_productId, 1)]), taxes: new LocalTaxProvider(new TaxTableOptions { VatRegistered = true }));

        result.IsSuccess.ShouldBeTrue(result.Error?.Description);
        var order = await _db.Orders.AsNoTracking().Include(o => o.Items).SingleAsync();
        order.TotalAmount.Amount.ShouldBe(100m);
        order.Items[0].AppliedPrice.Amount.ShouldBe(100m);
        order.Items[0].TaxAmount.ShouldBe(15.25m);
        order.Items[0].PriceBreakdown.TaxIncluded.ShouldBeTrue();
    }

    [Theory]
    [InlineData(false, "0")]
    [InlineData(true, "18.05")] // 15.25 inside the 100 of goods, 2.80 inside the 18.35 of delivery
    public async Task Checkout_ShouldCountVat_OnlyWhileTheShopIsAVatPayer(bool vatRegistered, string expectedTax)
    {
        var (result, _) = await PlaceAsync(
            CommandWithItems([new OrderItemRequest(_productId, 1)]),
            taxes: new LocalTaxProvider(new TaxTableOptions { VatRegistered = vatRegistered }),
            shippingFee: 18.35m);

        result.IsSuccess.ShouldBeTrue(result.Error?.Description);
        var order = await _db.Orders.AsNoTracking().Include(o => o.Items).SingleAsync();
        order.TotalAmount.Amount.ShouldBe(118.35m);
        order.TaxAmount.ShouldBe(decimal.Parse(expectedTax, System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public async Task Checkout_ToACountryTheShopDoesNotServe_ShouldBeRefused()
    {
        var command = CommandWithItems([new OrderItemRequest(_productId, 1)]);

        var (result, _) = await PlaceAsync(
            command with { ShippingAddress = Address() with { Country = "DE" } },
            taxes: new LocalTaxProvider(new TaxTableOptions()),
            shippingQuotes: new NetCommerce.Shipping.Infrastructure.Services.ShippingQuoteService(
                Microsoft.Extensions.Options.Options.Create(
                    new NetCommerce.Shipping.Infrastructure.Services.ShippingRateOptions())));

        result.Error!.Code.ShouldBe("Order.DestinationUnsupported");
        (await _db.Orders.AsNoTracking().CountAsync()).ShouldBe(0);
    }

    [Theory]
    [InlineData("WELCOME10")]
    [InlineData("SAVE20")]
    [InlineData("SUMMER15")]
    [InlineData("FIRSTORDER")]
    public async Task Checkout_ShouldRejectSampleCoupons_WhenTheShopConfiguredNone(string code)
    {
        var (result, _) = await PlaceAsync(
            CommandWithItems([new OrderItemRequest(_productId, 1)]) with { CouponCode = code },
            coupons: new SimplePromotionEngine());

        result.Error.Code.ShouldBe("Order.CouponUnknown");
    }

    [Fact]
    public async Task Checkout_ShouldRejectAChangedTotal_WithACodeTheStorefrontCanTranslate()
    {
        var (result, _) = await PlaceAsync(
            CommandWithItems([new OrderItemRequest(_productId, 1)]) with { ExpectedTotal = 118m });

        result.Error.Code.ShouldBe("Order.TotalChanged");
        result.Error.StatusCode.ShouldBe(409);
    }

    [Theory]
    [InlineData("en", "en")]
    [InlineData("EN", "en")]
    [InlineData("ka", "ka")]
    [InlineData("fr", "ka")]
    [InlineData(null, "ka")]
    public async Task Checkout_ShouldRememberTheLanguageForEmails(string? requested, string stored)
    {
        await PlaceAsync(CommandWithItems([new OrderItemRequest(_productId, 1)]) with { Language = requested });

        (await _db.Orders.AsNoTracking().SingleAsync()).Language.ShouldBe(stored);
    }
}
