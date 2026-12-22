using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NetCommerce.Domain.Shared;
using NetCommerce.Domain.Shared.Events;
using NetCommerce.Domain.Tests.Fakers;
using NetCommerce.Kernel.Application;
using NetCommerce.Ordering.Application.Orders.Commands;
using NetCommerce.Ordering.Domain.Orders;
using NetCommerce.Ordering.Infrastructure.BackgroundJobs;
using NetCommerce.Ordering.Infrastructure.Handlers;
using NetCommerce.Ordering.Infrastructure.Persistence;
using NetCommerce.Shipping.Application.Adapters;
using NetCommerce.Shipping.Application.Handlers;
using NetCommerce.Shipping.Application.Repositories;
using NetCommerce.Shipping.Application.Services;
using NetCommerce.Shipping.Domain;
using NetCommerce.Shipping.Infrastructure.Services;
using Wolverine;

namespace NetCommerce.Domain.Tests.Privacy;

/// <summary>
///     Right to erasure: personal data leaves closed orders and their
///     shipments, tax-relevant location data stays, and open orders block
///     the request so fulfilment and refunds never lose the address.
/// </summary>
public sealed class PersonalDataErasureTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly TestOrderingDbContext _db;
    private readonly IMessageBus _bus = Substitute.For<IMessageBus>();

    /// <summary>SQLite cannot generate PostgreSQL xmin; demote Version.</summary>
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

    public PersonalDataErasureTests()
    {
        _connection = new SqliteConnection("Filename=:memory:");
        _connection.Open();

        var tenantContext = Substitute.For<ITenantContext>();
        tenantContext.HasTenant.Returns(false);

        var options = new DbContextOptionsBuilder<OrderingDbContext>().UseSqlite(_connection).Options;
        _db = new TestOrderingDbContext(options, tenantContext);
        _db.Database.EnsureCreated();
    }

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
    }

    private static Order NewOrder(Guid customerId, OrderStatus target)
    {
        var order = Order.Create(customerId, ShippingAddressFaker.Generate(), Guid.NewGuid().ToString(), "Leave at door, call 555-0100");
        order.SetCustomerContact("jane@example.com", "Jane Doe");
        order.SetBillingAddress(BillingAddress.Create("Jane Doe", "1 Rustaveli Ave", "Tbilisi", "", "GE", "0108"));
        order.AddItem(Guid.NewGuid(), "Headphones", Money.Create(120m, "GEL"), 1, 0.8m,
            PriceBreakdown.CreateFromLineTotals(120m, 1, 0, 0, 0, "None", "GEL"));

        if (target is OrderStatus.Cancelled)
        {
            order.Cancel("customer request");
            return order;
        }

        if (target != OrderStatus.Submitted)
            order.ConfirmGracePeriod();
        if (target is OrderStatus.Paid or OrderStatus.Shipped or OrderStatus.Delivered)
            order.MarkAsPaid("pi_" + Guid.NewGuid().ToString("N")[..12]);
        if (target is OrderStatus.Shipped or OrderStatus.Delivered)
            order.MarkAsShipped("TRK-1");
        if (target is OrderStatus.Delivered)
            order.MarkAsDelivered();

        return order;
    }

    private async Task<Order> SeedAsync(Guid customerId, OrderStatus target)
    {
        var order = NewOrder(customerId, target);
        _db.Orders.Add(order);
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
        return order;
    }

    private Task<NetCommerce.Kernel.Core.Results.Result<PersonalDataErasureResult>> EraseAsync(Guid customerId) =>
        ErasePersonalDataHandler.HandleAsync(
            new ErasePersonalDataCommand(customerId, "ops@example.com", "TICKET-1"),
            _db, _bus, Substitute.For<ILogger<ErasePersonalDataCommand>>(), CancellationToken.None);

    #region Retention period

    [Fact]
    public async Task Retention_ShouldEraseOnlyClosedOrdersPastTheirPeriod()
    {
        var firstDayKept = new DateTime(DateTime.UtcNow.Year - 3, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var expired = await SeedAsync(Guid.NewGuid(), OrderStatus.Delivered);
        var recent = await SeedAsync(Guid.NewGuid(), OrderStatus.Delivered);
        var closedLater = await SeedAsync(Guid.NewGuid(), OrderStatus.Delivered);
        var open = await SeedAsync(Guid.NewGuid(), OrderStatus.Paid);
        await DateAsync(expired, firstDayKept.AddDays(-1), firstDayKept.AddDays(-1));
        await DateAsync(recent, firstDayKept, firstDayKept);
        await DateAsync(closedLater, firstDayKept.AddDays(-1), firstDayKept.AddDays(1));
        await DateAsync(open, firstDayKept.AddDays(-1), null);

        await EraseExpiredPersonalDataHandler.HandleAsync(
            new EraseExpiredPersonalDataCommand(), _db, _bus,
            Microsoft.Extensions.Options.Options.Create(new PersonalDataRetentionOptions()),
            Substitute.For<ILogger<EraseExpiredPersonalDataCommand>>(), CancellationToken.None);
        await _db.SaveChangesAsync();

        var kept = await _db.Orders.AsNoTracking().Where(o => o.CustomerEmail != null).Select(o => o.Id).ToListAsync();
        kept.ShouldBe([recent.Id, closedLater.Id, open.Id], ignoreOrder: true);
        await _bus.Received(1).SendAsync(
            Arg.Is<EraseShipmentPersonalDataCommand>(c => c.OrderIds.Single() == expired.Id), Arg.Any<DeliveryOptions?>());
    }

    private Task DateAsync(Order order, DateTime created, DateTime? delivered) =>
        _db.Orders.Where(o => o.Id == order.Id).ExecuteUpdateAsync(s => s
            .SetProperty(o => o.CreatedAt, created)
            .SetProperty(o => o.DeliveredAt, delivered));

    #endregion

    #region Order domain

    [Theory]
    [InlineData(OrderStatus.Submitted)]
    [InlineData(OrderStatus.Paid)]
    [InlineData(OrderStatus.Shipped)]
    public void ErasePersonalData_OpenOrder_ShouldThrow(OrderStatus status)
    {
        var order = NewOrder(Guid.NewGuid(), status);

        Should.Throw<InvalidOperationException>(() => order.ErasePersonalData());
        order.CustomerEmail.ShouldBe("jane@example.com");
    }

    [Theory]
    [InlineData(OrderStatus.Delivered)]
    [InlineData(OrderStatus.Cancelled)]
    public void ErasePersonalData_ClosedOrder_ShouldRemovePiiAndKeepTaxLocation(OrderStatus status)
    {
        var order = NewOrder(Guid.NewGuid(), status);
        var country = order.ShippingAddress.Country;
        var city = order.ShippingAddress.City;
        var postal = order.ShippingAddress.PostalCode;
        var total = order.TotalAmount;

        order.ErasePersonalData();

        order.CustomerEmail.ShouldBeNull();
        order.CustomerName.ShouldBeNull();
        order.Notes.ShouldBeNull();
        order.ShippingAddress.RecipientName.ShouldBe(ShippingAddress.RedactedValue);
        order.ShippingAddress.Street.ShouldBe(ShippingAddress.RedactedValue);
        order.ShippingAddress.Phone.ShouldBeEmpty();
        order.ShippingAddress.Country.ShouldBe(country);
        order.ShippingAddress.City.ShouldBe(city);
        order.ShippingAddress.PostalCode.ShouldBe(postal);
        order.BillingAddress!.Name.ShouldBe(ShippingAddress.RedactedValue);
        order.BillingAddress.Street.ShouldBe(ShippingAddress.RedactedValue);
        order.BillingAddress.Country.ShouldBe("GE");
        order.TotalAmount.ShouldBe(total);
    }

    [Fact]
    public void ErasePersonalData_Twice_ShouldBeIdempotent()
    {
        var order = NewOrder(Guid.NewGuid(), OrderStatus.Cancelled);

        order.ErasePersonalData();
        var first = order.ShippingAddress;
        order.ErasePersonalData();

        order.ShippingAddress.ShouldBe(first);
    }

    #endregion

    #region ErasePersonalDataHandler

    [Fact]
    public async Task Handler_AllOrdersClosed_ShouldEraseAndTellShipping()
    {
        var customerId = Guid.NewGuid();
        var delivered = await SeedAsync(customerId, OrderStatus.Delivered);
        var cancelled = await SeedAsync(customerId, OrderStatus.Cancelled);
        var otherCustomer = await SeedAsync(Guid.NewGuid(), OrderStatus.Delivered);

        var result = await EraseAsync(customerId);
        await _db.SaveChangesAsync(); // AutoApplyTransactions does this in production
        _db.ChangeTracker.Clear();

        result.IsSuccess.ShouldBeTrue();
        result.Value.OrdersErased.ShouldBe(2);

        var erased = await _db.Orders.Where(o => o.CustomerId == customerId).ToListAsync();
        erased.ShouldAllBe(o => o.CustomerEmail == null && o.ShippingAddress.RecipientName == ShippingAddress.RedactedValue);

        var untouched = await _db.Orders.SingleAsync(o => o.Id == otherCustomer.Id);
        untouched.CustomerEmail.ShouldBe("jane@example.com");

        await _bus.Received(1).SendAsync(
            Arg.Is<EraseShipmentPersonalDataCommand>(c =>
                c.CustomerId == customerId
                && c.OrderIds.Count == 2
                && c.OrderIds.Contains(delivered.Id)
                && c.OrderIds.Contains(cancelled.Id)),
            Arg.Any<DeliveryOptions?>());
    }

    [Fact]
    public async Task Handler_AnyOrderOpen_ShouldRefuseAndChangeNothing()
    {
        var customerId = Guid.NewGuid();
        await SeedAsync(customerId, OrderStatus.Delivered);
        var open = await SeedAsync(customerId, OrderStatus.Paid);

        var result = await EraseAsync(customerId);
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        result.IsFailure.ShouldBeTrue();
        result.Error.Description.ShouldContain(open.OrderNumber);
        (await _db.Orders.CountAsync(o => o.CustomerId == customerId && o.CustomerEmail != null)).ShouldBe(2);
        await _bus.DidNotReceiveWithAnyArgs().SendAsync<EraseShipmentPersonalDataCommand>(default!, default);
    }

    [Fact]
    public async Task Handler_NoOrders_ShouldSucceedWithoutTellingShipping()
    {
        var result = await EraseAsync(Guid.NewGuid());

        result.IsSuccess.ShouldBeTrue();
        result.Value.OrdersErased.ShouldBe(0);
        await _bus.DidNotReceiveWithAnyArgs().SendAsync<EraseShipmentPersonalDataCommand>(default!, default);
    }

    #endregion

    #region Shipping

    private static Shipment NewShipment(Guid orderId) =>
        Shipment.Create(
            orderId,
            "TRK-" + Guid.NewGuid().ToString("N")[..10],
            "DHL",
            new Address("Jane Doe", "1 Rustaveli Ave", "Tbilisi", "Tbilisi", "GE", "0108", "+995555000000"),
            2m,
            new ShipmentDimensions(30, 20, 15));

    [Fact]
    public void Shipment_ErasePersonalData_ShouldKeepCustomsLocation()
    {
        var shipment = NewShipment(Guid.NewGuid());

        shipment.ErasePersonalData();

        shipment.ShippingAddress.RecipientName.ShouldBe(Shipment.RedactedValue);
        shipment.ShippingAddress.Street.ShouldBe(Shipment.RedactedValue);
        shipment.ShippingAddress.Phone.ShouldBeEmpty();
        shipment.ShippingAddress.City.ShouldBe("Tbilisi");
        shipment.ShippingAddress.Country.ShouldBe("GE");
        shipment.ShippingAddress.PostalCode.ShouldBe("0108");
    }

    [Fact]
    public async Task ShippingHandler_ShouldEraseExistingShipmentsAndSkipMissing()
    {
        var repository = Substitute.For<IShipmentRepository>();
        var unitOfWork = Substitute.For<IUnitOfWork>();
        var courier = Substitute.For<ICourierAdapter>();
        courier.CourierName.Returns("DHL");

        var withShipment = Guid.NewGuid();
        var withoutShipment = Guid.NewGuid();
        var shipment = NewShipment(withShipment);
        repository.GetByOrderIdAsync(withShipment, Arg.Any<CancellationToken>()).Returns(shipment);
        repository.GetByOrderIdAsync(withoutShipment, Arg.Any<CancellationToken>()).Returns((Shipment?)null);

        IShippingService service = new ShippingService(
            [courier], repository, unitOfWork, Substitute.For<ILogger<ShippingService>>());
        var handler = new EraseShipmentPersonalDataHandler(
            service, Substitute.For<ILogger<EraseShipmentPersonalDataHandler>>());

        await handler.Handle(
            new EraseShipmentPersonalDataCommand(Guid.NewGuid(), [withShipment, withoutShipment]),
            CancellationToken.None);

        shipment.ShippingAddress.RecipientName.ShouldBe(Shipment.RedactedValue);
        await unitOfWork.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    #endregion
}
