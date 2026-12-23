using NetCommerce.Domain.Tests.Fakers;
using NetCommerce.Ordering.Domain.Orders;
using NetCommerce.Domain.Shared;
using Shouldly;

namespace NetCommerce.Domain.Tests.Ordering;

/// <summary>
///     Unit tests for Order aggregate with Grace Period pattern support.
/// </summary>
public class OrderTests
{
    #region Order Workflow - Full Lifecycle Test

    [Fact]
    public void Order_FullWorkflow_ShouldProgressThroughAllStatuses()
    {
        // Arrange & Act
        var order = Order.Create(
            Guid.NewGuid(),
            ShippingAddressFaker.Generate(),
            Guid.NewGuid().ToString());

        var price = Money.Create(499.99m);
        var breakdown = PriceBreakdown.Create(price.Amount, 0, 0, 0, "None", price.Currency);
        order.AddItem(Guid.NewGuid(), "PS5", price, 1, 4.5m, breakdown);
        order.Status.ShouldBe(OrderStatus.Submitted);

        // Grace period confirmation
        order.ConfirmGracePeriod();
        order.Status.ShouldBe(OrderStatus.AwaitingValidation);

        // Payment
        order.MarkAsPaid(Guid.NewGuid().ToString());
        order.Status.ShouldBe(OrderStatus.Paid);

        order.MarkAsShipped("TRACK-001");
        order.Status.ShouldBe(OrderStatus.Shipped);

        order.MarkAsDelivered();
        order.Status.ShouldBe(OrderStatus.Delivered);

        // Assert - all timestamps should be set
        order.CreatedAt.ShouldNotBe(default);
        order.PaidAt.ShouldNotBeNull();
        order.ShippedAt.ShouldNotBeNull();
        order.DeliveredAt.ShouldNotBeNull();
        order.CancelledAt.ShouldBeNull();
    }

    #endregion

    #region Create Tests

    [Fact]
    public void Create_WithValidData_ShouldCreateOrder()
    {
        // Arrange
        var customerId = Guid.NewGuid();
        var shippingAddress = ShippingAddressFaker.Generate();
        var idempotencyKey = Guid.NewGuid().ToString();

        // Act
        var order = Order.Create(customerId, shippingAddress, idempotencyKey);

        // Assert
        order.ShouldNotBeNull();
        order.Id.ShouldNotBe(Guid.Empty);
        order.CustomerId.ShouldBe(customerId);
        order.ShippingAddress.ShouldBe(shippingAddress);
        order.IdempotencyKey.ShouldBe(idempotencyKey);
        order.Status.ShouldBe(OrderStatus.Submitted);
        order.OrderNumber.ShouldStartWith("ORD-");
        order.TotalAmount.Amount.ShouldBe(0);
    }

    #endregion

    #region AddItem Tests (Price Snapshotting)

    [Fact]
    public void AddItem_ShouldAddItemWithSnapshotedPrice()
    {
        // Arrange
        var order = OrderFaker.Generate();
        var productId = Guid.NewGuid();
        var snapshotTitle = "PS5 Digital Edition";
        var snapshotPrice = Money.Create(499.99m);
        var quantity = 2;

        // Act
        var breakdown = PriceBreakdown.Create(snapshotPrice.Amount, 0, 0, 0, "None", snapshotPrice.Currency);
        order.AddItem(productId, snapshotTitle, snapshotPrice, quantity, 2.5m, breakdown);

        // Assert
        order.Items.ShouldHaveSingleItem();
        var item = order.Items.First();
        item.ProductId.ShouldBe(productId);
        item.AppliedTitle.ShouldBe(snapshotTitle);
        item.AppliedPrice.ShouldBe(snapshotPrice);
        item.Quantity.ShouldBe(quantity);
    }

    [Fact]
    public void AddItem_ShouldRecalculateTotal()
    {
        // Arrange
        var order = OrderFaker.Generate();
        var price = Money.Create(100m);

        // Act
        var breakdown = PriceBreakdown.Create(price.Amount, 0, 0, 0, "None", price.Currency);
        order.AddItem(Guid.NewGuid(), "Product 1", price, 2, 1.0m, breakdown);
        order.AddItem(Guid.NewGuid(), "Product 2", price, 3, 1.5m, breakdown);

        // Assert
        order.TotalAmount.Amount.ShouldBe(500m); // (100*2) + (100*3)
    }

    [Fact]
    public void AddItem_SameProduct_ShouldIncreaseQuantity()
    {
        // Arrange
        var order = OrderFaker.Generate();
        var productId = Guid.NewGuid();
        var price = Money.Create(100m);

        // Act
        var breakdown = PriceBreakdown.Create(price.Amount, 0, 0, 0, "None", price.Currency);
        order.AddItem(productId, "Product", price, 2, 1.0m, breakdown);
        order.AddItem(productId, "Product", price, 3, 1.0m, breakdown);

        // Assert
        order.Items.ShouldHaveSingleItem();
        order.Items.First().Quantity.ShouldBe(5);
    }

    [Fact]
    public void AddItem_WhenNotSubmitted_ShouldThrowException()
    {
        // Arrange
        var order = OrderFaker.GenerateWithItems();
        order.ConfirmGracePeriod();
        order.MarkAsPaid(Guid.NewGuid().ToString());

        // Act & Assert
        var testPrice = Money.Create(10);
        var breakdown = PriceBreakdown.Create(testPrice.Amount, 0, 0, 0, "None", testPrice.Currency);
        Should.Throw<InvalidOperationException>(() =>
                order.AddItem(Guid.NewGuid(), "New Product", testPrice, 1, 0.5m, breakdown))
            .Message.ShouldContain("non-submitted");
    }

    #endregion

    #region Grace Period Tests

    [Fact]
    public void ConfirmGracePeriod_WhenSubmitted_ShouldTransitionToAwaitingValidation()
    {
        // Arrange
        var order = OrderFaker.GenerateWithItems();

        // Act
        order.ConfirmGracePeriod();

        // Assert
        order.Status.ShouldBe(OrderStatus.AwaitingValidation);
    }

    [Fact]
    public void ConfirmGracePeriod_WhenNotSubmitted_ShouldBeIdempotent()
    {
        // Arrange
        var order = OrderFaker.GenerateWithItems();
        order.ConfirmGracePeriod();

        // Act - calling again should be idempotent
        order.ConfirmGracePeriod();

        // Assert
        order.Status.ShouldBe(OrderStatus.AwaitingValidation);
    }

    [Fact]
    public void IsInGracePeriod_WhenSubmitted_ShouldReturnTrue()
    {
        // Arrange
        var order = OrderFaker.GenerateWithItems();

        // Assert
        order.IsInGracePeriod.ShouldBeTrue();
    }

    [Fact]
    public void IsInGracePeriod_WhenAwaitingValidation_ShouldReturnFalse()
    {
        // Arrange
        var order = OrderFaker.GenerateWithItems();
        order.ConfirmGracePeriod();

        // Assert
        order.IsInGracePeriod.ShouldBeFalse();
    }

    #endregion

    #region Status Workflow Tests

    [Fact]
    public void MarkAsPaid_WhenAwaitingValidation_ShouldTransitionToPaid()
    {
        // Arrange
        var order = OrderFaker.GenerateWithItems();
        order.ConfirmGracePeriod();

        // Act
        order.MarkAsPaid(Guid.NewGuid().ToString());

        // Assert
        order.Status.ShouldBe(OrderStatus.Paid);
        order.PaidAt.ShouldNotBeNull();
    }

    [Fact]
    public void MarkAsPaid_WhenSubmitted_ShouldThrowException()
    {
        // Arrange
        var order = OrderFaker.GenerateWithItems();

        // Act & Assert
        Should.Throw<InvalidOperationException>(() => order.MarkAsPaid(Guid.NewGuid().ToString()));
    }

    [Fact]
    public void MarkAsShipped_WhenPaid_ShouldTransitionToShipped()
    {
        // Arrange
        var order = OrderFaker.GenerateWithItems();
        order.ConfirmGracePeriod();
        order.MarkAsPaid(Guid.NewGuid().ToString());

        // Act
        order.MarkAsShipped("TRACK-123");

        // Assert
        order.Status.ShouldBe(OrderStatus.Shipped);
        order.ShippedAt.ShouldNotBeNull();

        order.TrackingNumber.ShouldBe("TRACK-123");
    }

    [Fact]
    public void MarkAsDelivered_WhenShipped_ShouldTransitionToDelivered()
    {
        // Arrange
        var order = OrderFaker.GenerateWithItems();
        order.ConfirmGracePeriod();
        order.MarkAsPaid(Guid.NewGuid().ToString());
        order.MarkAsShipped();

        // Act
        order.MarkAsDelivered();

        // Assert
        order.Status.ShouldBe(OrderStatus.Delivered);
        order.DeliveredAt.ShouldNotBeNull();
    }

    #endregion

    #region Cancel Tests - Grace Period Scenarios

    [Fact]
    public void Cancel_WhenSubmitted_ShouldTransitionToCancelled()
    {
        // Arrange
        var order = OrderFaker.GenerateWithItems();
        var reason = "Customer requested cancellation";

        // Act
        order.Cancel(reason);

        // Assert
        order.Status.ShouldBe(OrderStatus.Cancelled);
        order.CancelledAt.ShouldNotBeNull();
        order.CancellationReason.ShouldBe(reason);
    }

    [Fact]
    public void Cancel_WhenDelivered_ShouldThrowException()
    {
        // Arrange
        var order = OrderFaker.GenerateWithItems();
        order.ConfirmGracePeriod();
        order.MarkAsPaid(Guid.NewGuid().ToString());
        order.MarkAsShipped();
        order.MarkAsDelivered();

        // Act & Assert
        Should.Throw<InvalidOperationException>(() => order.Cancel("Too late"));
    }

    [Fact]
    public void Cancel_WhenAlreadyCancelled_ShouldThrowException()
    {
        // Arrange
        var order = OrderFaker.GenerateWithItems();
        order.Cancel("First cancellation");

        // Act & Assert
        Should.Throw<InvalidOperationException>(() => order.Cancel("Second cancellation"));
    }

    #endregion
}
