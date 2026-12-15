using NetCommerce.Basket.Application;

namespace NetCommerce.Domain.Tests.Basket;

/// <summary>
///     Regression tests for ShoppingBasket guards: the basket item is a
///     persistence DTO with public setters, so AddItem must reject
///     non-positive quantities, negative prices, and overflow merges that
///     previously wrapped the quantity negative.
/// </summary>
public class BasketAuditRegressionTests
{
    [Fact]
    public void AddItem_ZeroQuantity_ShouldThrow()
    {
        var basket = ShoppingBasket.Create("customer-1");

        Should.Throw<ArgumentOutOfRangeException>(() => basket.AddItem(new BasketItem
        {
            ProductId = Guid.NewGuid(), ProductName = "Widget", Price = 10m, Quantity = 0
        }));
    }

    [Fact]
    public void AddItem_NegativeQuantity_ShouldThrow()
    {
        var basket = ShoppingBasket.Create("customer-1");

        Should.Throw<ArgumentOutOfRangeException>(() => basket.AddItem(new BasketItem
        {
            ProductId = Guid.NewGuid(), ProductName = "Widget", Price = 10m, Quantity = -3
        }));
    }

    [Fact]
    public void AddItem_NegativePrice_ShouldThrow()
    {
        var basket = ShoppingBasket.Create("customer-1");

        Should.Throw<ArgumentOutOfRangeException>(() => basket.AddItem(new BasketItem
        {
            ProductId = Guid.NewGuid(), ProductName = "Widget", Price = -0.01m, Quantity = 1
        }));
    }

    [Fact]
    public void AddItem_MergeOverflow_ShouldThrowInsteadOfWrappingNegative()
    {
        var basket = ShoppingBasket.Create("customer-1");
        var productId = Guid.NewGuid();

        basket.AddItem(new BasketItem
        {
            ProductId = productId, ProductName = "Widget", Price = 1m, Quantity = int.MaxValue
        });

        Should.Throw<ArgumentOutOfRangeException>(() => basket.AddItem(new BasketItem
        {
            ProductId = productId, ProductName = "Widget", Price = 1m, Quantity = 1
        }));

        basket.Items.Single().Quantity.ShouldBe(int.MaxValue);
    }
}
