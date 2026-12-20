using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NetCommerce.Domain.Shared;
using NetCommerce.Domain.Shared.Events;
using NetCommerce.Domain.Tests.Fakers;
using NetCommerce.Kernel.Application;
using NetCommerce.Ordering.Application.Orders.Commands;
using NetCommerce.Ordering.Domain.Orders;
using NetCommerce.Ordering.Infrastructure.Handlers;
using NetCommerce.Ordering.Infrastructure.Persistence;
using Wolverine;

namespace NetCommerce.Domain.Tests.Ordering;

/// <summary>
///     Ordering-side guards that keep money and parcels consistent:
///     a refunded (cancelled) order must have its label voided, a label created
///     after cancellation must not ship, and a paid order whose label failed
///     must be retried rather than silently left without a shipment.
/// </summary>
public class OrderShipmentSafetyHandlerTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly TestOrderingDbContext _db;
    private readonly IMessageBus _bus = Substitute.For<IMessageBus>();

    /// <summary>
    ///     Production maps Version as a PostgreSQL xmin concurrency token,
    ///     which SQLite cannot generate; demote it to a plain column.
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

    public OrderShipmentSafetyHandlerTests()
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

    private async Task<Order> SeedOrderAsync(OrderStatus target)
    {
        var order = Order.Create(Guid.NewGuid(), ShippingAddressFaker.Generate(), Guid.NewGuid().ToString());
        var price = Money.Create(120m, "GEL");
        order.AddItem(Guid.NewGuid(), "Headphones", price, 1, 0.8m,
            PriceBreakdown.CreateFromLineTotals(120m, 1, 0, 0, 0, "None", "GEL"));

        if (target != OrderStatus.Submitted)
        {
            order.ConfirmGracePeriod();
        }

        if (target is OrderStatus.Paid or OrderStatus.Shipped or OrderStatus.Cancelled)
        {
            order.MarkAsPaid("pi_" + Guid.NewGuid().ToString("N")[..12]);
        }

        if (target == OrderStatus.Shipped)
        {
            order.MarkAsShipped("TRK-1");
        }

        if (target == OrderStatus.Cancelled)
        {
            order.Cancel("customer request");
        }

        _db.Orders.Add(order);
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
        return order;
    }

    #region CancelOrderHandler

    [Fact]
    public async Task CancelPaidOrder_ShouldRequestShipmentCancellation()
    {
        var order = await SeedOrderAsync(OrderStatus.Paid);

        var result = await CancelOrderHandler.HandleAsync(
            new CancelOrderCommand(order.Id, "customer changed mind"),
            _db, _bus, Substitute.For<ILogger<CancelOrderCommand>>(), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        await _bus.Received(1).PublishAsync(
            Arg.Is<CancelShipmentCommand>(c => c.OrderId == order.Id && c.Reason.Contains("customer changed mind")),
            Arg.Any<DeliveryOptions?>());
    }

    [Fact]
    public async Task CancelPaidOrder_ShouldTriggerARefundPath()
    {
        var order = await SeedOrderAsync(OrderStatus.Paid);

        await CancelOrderHandler.HandleAsync(
            new CancelOrderCommand(order.Id, "customer changed mind"),
            _db, _bus, Substitute.For<ILogger<CancelOrderCommand>>(), CancellationToken.None);

        // Either the live saga compensates (and refunds) or, when the saga has
        // already been purged, the ledger refund event is raised. Never neither.
        var refundRequested = _bus.ReceivedCalls().Any(c =>
            c.GetMethodInfo().Name == nameof(IMessageBus.PublishAsync)
            && c.GetArguments()[0] is CancelOrderFulfillmentCommand or OrderInventoryConfirmationFailedIntegrationEvent);
        refundRequested.ShouldBeTrue();
    }

    [Fact]
    public async Task CancelOrderInGracePeriod_ShouldNotTouchShipping()
    {
        var order = await SeedOrderAsync(OrderStatus.Submitted);

        var result = await CancelOrderHandler.HandleAsync(
            new CancelOrderCommand(order.Id, "oops"),
            _db, _bus, Substitute.For<ILogger<CancelOrderCommand>>(), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        await _bus.DidNotReceive().PublishAsync(Arg.Any<CancelShipmentCommand>(), Arg.Any<DeliveryOptions?>());
        await _bus.DidNotReceive().PublishAsync(
            Arg.Any<OrderInventoryConfirmationFailedIntegrationEvent>(), Arg.Any<DeliveryOptions?>());
    }

    [Fact]
    public async Task CancelShippedOrder_ShouldBeRejected()
    {
        var order = await SeedOrderAsync(OrderStatus.Shipped);

        var result = await CancelOrderHandler.HandleAsync(
            new CancelOrderCommand(order.Id, "too late"),
            _db, _bus, Substitute.For<ILogger<CancelOrderCommand>>(), CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        await _bus.DidNotReceive().PublishAsync(Arg.Any<CancelShipmentCommand>(), Arg.Any<DeliveryOptions?>());
    }

    [Fact]
    public async Task CancelUnknownOrder_ShouldReturnNotFound()
    {
        var result = await CancelOrderHandler.HandleAsync(
            new CancelOrderCommand(Guid.NewGuid(), "x"),
            _db, _bus, Substitute.For<ILogger<CancelOrderCommand>>(), CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        _bus.ReceivedCalls().ShouldBeEmpty();
    }

    #endregion

    #region ShipOrderHandler

    [Fact]
    public async Task ShipCancelledOrder_ShouldVoidLabelAndRefuse()
    {
        var order = await SeedOrderAsync(OrderStatus.Cancelled);

        var result = await ShipOrderHandler.HandleAsync(
            new ShipOrderCommand(order.Id, "TRK-LATE", "DHL"),
            _db, _bus, Substitute.For<ILogger<ShipOrderCommand>>(), CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        await _bus.Received(1).PublishAsync(
            Arg.Is<CancelShipmentCommand>(c => c.OrderId == order.Id),
            Arg.Any<DeliveryOptions?>());

        var reloaded = await _db.Orders.AsNoTracking().SingleAsync(o => o.Id == order.Id);
        reloaded.Status.ShouldBe(OrderStatus.Cancelled);
    }

    [Fact]
    public async Task ShipPaidOrder_ShouldMarkShippedWithoutCancellingLabel()
    {
        var order = await SeedOrderAsync(OrderStatus.Paid);

        var result = await ShipOrderHandler.HandleAsync(
            new ShipOrderCommand(order.Id, "TRK-OK", "DHL"),
            _db, _bus, Substitute.For<ILogger<ShipOrderCommand>>(), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        await _bus.DidNotReceive().PublishAsync(Arg.Any<CancelShipmentCommand>(), Arg.Any<DeliveryOptions?>());
        _db.ChangeTracker.Entries<Order>().Single().Entity.Status.ShouldBe(OrderStatus.Shipped);
    }

    #endregion

    #region ShipmentCreationFailedHandler

    [Fact]
    public async Task ShipmentFailed_ForPaidOrder_ShouldScheduleDelayedRetry()
    {
        var order = await SeedOrderAsync(OrderStatus.Paid);

        var outcome = await ShipmentCreationFailedHandler.Handle(
            new ShipmentCreationFailedEvent(order.Id, "COURIER_TIMEOUT", "DHL timed out"),
            _db, Substitute.For<ILogger<ShipmentCreationFailedEvent>>(), CancellationToken.None);

        var delayed = outcome.ShouldBeOfType<DeliveryMessage<OrderReadyForShipping>>();
        delayed.Message.OrderId.ShouldBe(order.Id);
        delayed.Message.OrderNumber.ShouldBe(order.OrderNumber);
        delayed.Message.Items.Count.ShouldBe(1);
        delayed.Options.ScheduleDelay.ShouldBe(ShipmentCreationFailedHandler.RetryDelay);
    }

    [Theory]
    [InlineData(OrderStatus.Cancelled)]
    [InlineData(OrderStatus.Shipped)]
    [InlineData(OrderStatus.AwaitingValidation)]
    public async Task ShipmentFailed_ForNonPaidOrder_ShouldNotRetry(OrderStatus status)
    {
        var order = await SeedOrderAsync(status);

        var outcome = await ShipmentCreationFailedHandler.Handle(
            new ShipmentCreationFailedEvent(order.Id, "COURIER_REJECTED", "bad address"),
            _db, Substitute.For<ILogger<ShipmentCreationFailedEvent>>(), CancellationToken.None);

        outcome.ShouldBeNull();
    }

    [Fact]
    public async Task ShipmentFailed_ForUnknownOrder_ShouldNotRetry()
    {
        var outcome = await ShipmentCreationFailedHandler.Handle(
            new ShipmentCreationFailedEvent(Guid.NewGuid(), "X", "Y"),
            _db, Substitute.For<ILogger<ShipmentCreationFailedEvent>>(), CancellationToken.None);

        outcome.ShouldBeNull();
    }

    #endregion
}
