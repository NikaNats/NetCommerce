using NetCommerce.Shipping.Domain;

namespace NetCommerce.Domain.Tests.Shipping;

/// <summary>
///     Regression tests for Shipment terminal-state guards: a delivered
///     shipment must never be rewritable as failed.
/// </summary>
public class ShipmentAuditRegressionTests
{
    private static Shipment CreateShipment() => Shipment.Create(
        Guid.NewGuid(),
        "TRK-1",
        "DHL",
        new Address("Nino", "1 Rustaveli Ave", "Tbilisi", "", "GE", "0108", "+995555000000"),
        1.5m,
        new ShipmentDimensions(10m, 10m, 10m));

    [Fact]
    public void MarkFailed_OnDeliveredShipment_ShouldThrow()
    {
        var shipment = CreateShipment();
        shipment.MarkPickedUp();
        shipment.MarkDelivered();

        Should.Throw<InvalidOperationException>(() => shipment.MarkFailed("late failure"))
            .Message.ShouldContain("Delivered");

        shipment.Status.ShouldBe(ShipmentStatus.Delivered);
    }

    [Fact]
    public void MarkFailed_AlreadyFailed_ShouldThrow()
    {
        var shipment = CreateShipment();
        shipment.MarkFailed("address unknown");

        Should.Throw<InvalidOperationException>(() => shipment.MarkFailed("again"));
        shipment.FailureReason.ShouldBe("address unknown");
    }

    [Fact]
    public void MarkFailed_FromLabelCreated_ShouldSucceed()
    {
        var shipment = CreateShipment();

        shipment.MarkFailed("courier rejected");

        shipment.Status.ShouldBe(ShipmentStatus.Failed);
        shipment.FailureReason.ShouldBe("courier rejected");
    }
}
