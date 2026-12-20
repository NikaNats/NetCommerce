using Microsoft.Extensions.Logging;
using NetCommerce.Domain.Shared.Events;
using NetCommerce.Kernel.Application;
using NetCommerce.Kernel.Core.Results;
using NetCommerce.Shipping.Application.Adapters;
using NetCommerce.Shipping.Application.Handlers;
using NetCommerce.Shipping.Application.Repositories;
using NetCommerce.Shipping.Application.Services;
using NetCommerce.Shipping.Domain;
using NetCommerce.Shipping.Infrastructure.Services;

namespace NetCommerce.Domain.Tests.Shipping;

/// <summary>
///     A refunded order must never be dispatched. These tests pin the label
///     void path: the Shipment state guard, the service's decision table
///     (no shipment / already voided / too late / courier failure), and the
///     handler that consumes CancelShipmentCommand.
/// </summary>
public class ShipmentCancellationTests
{
    private const string Courier = "DHL";

    private readonly IShipmentRepository _repository = Substitute.For<IShipmentRepository>();
    private readonly IUnitOfWork _unitOfWork = Substitute.For<IUnitOfWork>();
    private readonly ICourierAdapter _courier = Substitute.For<ICourierAdapter>();
    private readonly ILogger<ShippingService> _logger = Substitute.For<ILogger<ShippingService>>();

    public ShipmentCancellationTests()
    {
        _courier.CourierName.Returns(Courier);
    }

    private ShippingService CreateService(params ICourierAdapter[] adapters) =>
        new(adapters.Length == 0 ? new[] { _courier } : adapters, _repository, _unitOfWork, _logger);

    private static Shipment NewShipment(Guid? orderId = null, string courier = Courier) =>
        Shipment.Create(
            orderId ?? Guid.NewGuid(),
            "TRK-" + Guid.NewGuid().ToString("N")[..10],
            courier,
            new Address("Recipient", "1 Rustaveli Ave", "Tbilisi", "Tbilisi", "Georgia", "0108", "+995555000000"),
            2m,
            new ShipmentDimensions(30, 20, 15),
            DateTime.UtcNow.AddDays(3));

    #region Shipment.Cancel domain guard

    [Fact]
    public void Cancel_FromLabelCreated_ShouldMarkCancelledWithReason()
    {
        var shipment = NewShipment();

        shipment.Cancel("Order cancelled");

        shipment.Status.ShouldBe(ShipmentStatus.Cancelled);
        shipment.FailureReason.ShouldBe("Order cancelled");
    }

    [Fact]
    public void Cancel_InTransit_ShouldThrow()
    {
        var shipment = NewShipment();
        shipment.MarkPickedUp();

        Should.Throw<InvalidOperationException>(() => shipment.Cancel("too late"));
        shipment.Status.ShouldBe(ShipmentStatus.InTransit);
    }

    [Fact]
    public void Cancel_Delivered_ShouldThrow()
    {
        var shipment = NewShipment();
        shipment.MarkPickedUp();
        shipment.MarkDelivered();

        Should.Throw<InvalidOperationException>(() => shipment.Cancel("too late"));
        shipment.Status.ShouldBe(ShipmentStatus.Delivered);
    }

    [Fact]
    public void Cancel_Twice_ShouldThrow()
    {
        var shipment = NewShipment();
        shipment.Cancel("first");

        Should.Throw<InvalidOperationException>(() => shipment.Cancel("second"));
        shipment.FailureReason.ShouldBe("first");
    }

    [Fact]
    public void CancelledShipment_CannotBePickedUp()
    {
        var shipment = NewShipment();
        shipment.Cancel("Order cancelled");

        Should.Throw<InvalidOperationException>(() => shipment.MarkPickedUp());
    }

    #endregion

    #region ShippingService.CancelShipmentAsync

    [Fact]
    public async Task CancelShipment_NoShipmentYet_ShouldSucceedWithoutTouchingCourier()
    {
        var orderId = Guid.NewGuid();
        _repository.GetByOrderIdAsync(orderId, Arg.Any<CancellationToken>()).Returns((Shipment?)null);

        var result = await CreateService().CancelShipmentAsync(orderId, "cancelled");

        result.IsSuccess.ShouldBeTrue();
        await _courier.DidNotReceiveWithAnyArgs().CancelLabelAsync(default!, default);
        await _unitOfWork.DidNotReceiveWithAnyArgs().SaveChangesAsync(default);
    }

    [Fact]
    public async Task CancelShipment_LabelCreated_ShouldVoidLabelAndPersist()
    {
        var shipment = NewShipment();
        _repository.GetByOrderIdAsync(shipment.OrderId, Arg.Any<CancellationToken>()).Returns(shipment);
        _courier.CancelLabelAsync(shipment.TrackingNumber, Arg.Any<CancellationToken>()).Returns(true);

        var result = await CreateService().CancelShipmentAsync(shipment.OrderId, "Order cancelled: customer");

        result.IsSuccess.ShouldBeTrue();
        shipment.Status.ShouldBe(ShipmentStatus.Cancelled);
        shipment.FailureReason.ShouldBe("Order cancelled: customer");
        await _courier.Received(1).CancelLabelAsync(shipment.TrackingNumber, Arg.Any<CancellationToken>());
        await _unitOfWork.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task CancelShipment_CourierRefusesVoid_ShouldStillStopParcelOnOurSide()
    {
        var shipment = NewShipment();
        _repository.GetByOrderIdAsync(shipment.OrderId, Arg.Any<CancellationToken>()).Returns(shipment);
        _courier.CancelLabelAsync(shipment.TrackingNumber, Arg.Any<CancellationToken>()).Returns(false);

        var result = await CreateService().CancelShipmentAsync(shipment.OrderId, "cancelled");

        result.IsSuccess.ShouldBeTrue();
        shipment.Status.ShouldBe(ShipmentStatus.Cancelled);
        await _unitOfWork.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task CancelShipment_CourierThrows_ShouldStillStopParcelOnOurSide()
    {
        var shipment = NewShipment();
        _repository.GetByOrderIdAsync(shipment.OrderId, Arg.Any<CancellationToken>()).Returns(shipment);
        _courier.CancelLabelAsync(shipment.TrackingNumber, Arg.Any<CancellationToken>())
            .Returns<Task<bool>>(_ => throw new HttpRequestException("courier down"));

        var result = await CreateService().CancelShipmentAsync(shipment.OrderId, "cancelled");

        result.IsSuccess.ShouldBeTrue();
        shipment.Status.ShouldBe(ShipmentStatus.Cancelled);
        await _unitOfWork.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task CancelShipment_CourierCancellationRequested_ShouldPropagate()
    {
        var shipment = NewShipment();
        _repository.GetByOrderIdAsync(shipment.OrderId, Arg.Any<CancellationToken>()).Returns(shipment);
        _courier.CancelLabelAsync(shipment.TrackingNumber, Arg.Any<CancellationToken>())
            .Returns<Task<bool>>(_ => throw new OperationCanceledException());

        await Should.ThrowAsync<OperationCanceledException>(
            () => CreateService().CancelShipmentAsync(shipment.OrderId, "cancelled"));

        shipment.Status.ShouldBe(ShipmentStatus.LabelCreated);
        await _unitOfWork.DidNotReceiveWithAnyArgs().SaveChangesAsync(default);
    }

    [Fact]
    public async Task CancelShipment_UnknownCourier_ShouldStillStopParcelOnOurSide()
    {
        var shipment = NewShipment(courier: "UNKNOWN-COURIER");
        _repository.GetByOrderIdAsync(shipment.OrderId, Arg.Any<CancellationToken>()).Returns(shipment);

        var result = await CreateService().CancelShipmentAsync(shipment.OrderId, "cancelled");

        result.IsSuccess.ShouldBeTrue();
        shipment.Status.ShouldBe(ShipmentStatus.Cancelled);
        await _courier.DidNotReceiveWithAnyArgs().CancelLabelAsync(default!, default);
    }

    [Fact]
    public async Task CancelShipment_AlreadyCancelled_ShouldBeIdempotent()
    {
        var shipment = NewShipment();
        shipment.Cancel("first");
        _repository.GetByOrderIdAsync(shipment.OrderId, Arg.Any<CancellationToken>()).Returns(shipment);

        var result = await CreateService().CancelShipmentAsync(shipment.OrderId, "again");

        result.IsSuccess.ShouldBeTrue();
        shipment.FailureReason.ShouldBe("first");
        await _courier.DidNotReceiveWithAnyArgs().CancelLabelAsync(default!, default);
        await _unitOfWork.DidNotReceiveWithAnyArgs().SaveChangesAsync(default);
    }

    [Fact]
    public async Task CancelShipment_AlreadyFailed_ShouldSucceedWithoutChanges()
    {
        var shipment = NewShipment();
        shipment.MarkFailed("courier rejected");
        _repository.GetByOrderIdAsync(shipment.OrderId, Arg.Any<CancellationToken>()).Returns(shipment);

        var result = await CreateService().CancelShipmentAsync(shipment.OrderId, "cancelled");

        result.IsSuccess.ShouldBeTrue();
        shipment.Status.ShouldBe(ShipmentStatus.Failed);
        await _unitOfWork.DidNotReceiveWithAnyArgs().SaveChangesAsync(default);
    }

    [Fact]
    public async Task CancelShipment_InTransit_ShouldFailWithCannotCancel()
    {
        var shipment = NewShipment();
        shipment.MarkPickedUp();
        _repository.GetByOrderIdAsync(shipment.OrderId, Arg.Any<CancellationToken>()).Returns(shipment);

        var result = await CreateService().CancelShipmentAsync(shipment.OrderId, "cancelled");

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("Shipping.CannotCancel");
        shipment.Status.ShouldBe(ShipmentStatus.InTransit);
        await _courier.DidNotReceiveWithAnyArgs().CancelLabelAsync(default!, default);
        await _unitOfWork.DidNotReceiveWithAnyArgs().SaveChangesAsync(default);
    }

    [Fact]
    public async Task CancelShipment_Delivered_ShouldFailWithCannotCancel()
    {
        var shipment = NewShipment();
        shipment.MarkPickedUp();
        shipment.MarkDelivered();
        _repository.GetByOrderIdAsync(shipment.OrderId, Arg.Any<CancellationToken>()).Returns(shipment);

        var result = await CreateService().CancelShipmentAsync(shipment.OrderId, "cancelled");

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("Shipping.CannotCancel");
        shipment.Status.ShouldBe(ShipmentStatus.Delivered);
    }

    #endregion

    #region CancelShipmentHandler

    [Fact]
    public async Task Handler_ShouldDelegateToShippingService()
    {
        var service = Substitute.For<IShippingService>();
        var orderId = Guid.NewGuid();
        service.CancelShipmentAsync(orderId, "Order cancelled: x", Arg.Any<CancellationToken>())
            .Returns(Result.Success());
        var handler = new CancelShipmentHandler(service, Substitute.For<ILogger<CancelShipmentHandler>>());

        await handler.Handle(new CancelShipmentCommand(orderId, "Order cancelled: x"), CancellationToken.None);

        await service.Received(1).CancelShipmentAsync(orderId, "Order cancelled: x", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Handler_TerminalFailure_ShouldNotThrow()
    {
        // A parcel already in transit cannot be voided; retrying would never
        // succeed, so the handler must swallow the failure rather than loop.
        var service = Substitute.For<IShippingService>();
        service.CancelShipmentAsync(Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Result.Failure(new Error("Shipping.CannotCancel", "Shipment is already InTransit.")));
        var handler = new CancelShipmentHandler(service, Substitute.For<ILogger<CancelShipmentHandler>>());

        await Should.NotThrowAsync(
            () => handler.Handle(new CancelShipmentCommand(Guid.NewGuid(), "cancelled"), CancellationToken.None));
    }

    #endregion
}
