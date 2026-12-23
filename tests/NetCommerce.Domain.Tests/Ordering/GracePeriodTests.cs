using NetCommerce.Domain.Tests.Fakers;
using NetCommerce.Ordering.Domain.Orders;
using NetCommerce.Domain.Shared;
using Shouldly;

namespace NetCommerce.Domain.Tests.Ordering;

/// <summary>
///     Unit tests for grace period order workflow scenarios.
/// </summary>
public class GracePeriodWorkflowTests
{
    [Fact]
    public void Order_InGracePeriod_CanBeCancelledWithoutPayment()
    {
        // Arrange - User places order
        var order = CreateOrderWithItems();
        order.Status.ShouldBe(OrderStatus.Submitted);
        order.IsInGracePeriod.ShouldBeTrue();

        // Act - User cancels within grace period
        order.Cancel("Changed my mind");

        // Assert
        order.Status.ShouldBe(OrderStatus.Cancelled);
        order.PaidAt.ShouldBeNull(); // No payment was taken
    }

    [Fact]
    public void Order_AfterGracePeriod_CannotBeCancelledWithoutRefund()
    {
        // Arrange - Grace period has passed
        var order = CreateOrderWithItems();
        order.ConfirmGracePeriod();
        order.MarkAsPaid(Guid.NewGuid().ToString());

        // Act - User cancels after payment
        order.Cancel("Found a better deal");

        // Assert
        order.Status.ShouldBe(OrderStatus.Cancelled);
        order.PaidAt.ShouldNotBeNull(); // Payment was taken
    }

    [Fact]
    public void Order_FullGracePeriodWorkflow_HappyPath()
    {
        // Step 1: User places order
        var order = CreateOrderWithItems();
        order.Status.ShouldBe(OrderStatus.Submitted);

        // Step 2: Grace period passes (simulated by service)
        order.ConfirmGracePeriod();
        order.Status.ShouldBe(OrderStatus.AwaitingValidation);

        // Step 3: Payment is processed
        var paymentId = Guid.NewGuid().ToString();
        order.MarkAsPaid(paymentId);
        order.Status.ShouldBe(OrderStatus.Paid);
        order.PaymentTransactionId.ShouldBe(paymentId);

        // Step 4: Order is shipped
        order.MarkAsShipped("TRACK-12345");
        order.Status.ShouldBe(OrderStatus.Shipped);

        // Step 5: Order is delivered
        order.MarkAsDelivered();
        order.Status.ShouldBe(OrderStatus.Delivered);
    }

    private static Order CreateOrderWithItems()
    {
        var order = Order.Create(
            Guid.NewGuid(),
            ShippingAddressFaker.Generate(),
            Guid.NewGuid().ToString());

        var price = Money.Create(99.99m);
        var breakdown = PriceBreakdown.Create(price.Amount, 0, 0, 0, "None", price.Currency);
        order.AddItem(
            Guid.NewGuid(),
            "Test Product",
            price,
            2,
            3.0m,
            breakdown);

        return order;
    }
}
