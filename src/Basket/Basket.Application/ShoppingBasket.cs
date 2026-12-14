namespace NetCommerce.Basket.Application;

/// <summary>
///     Shopping basket model stored in Redis.
/// </summary>
public class ShoppingBasket
{
    public string CustomerId { get; set; } = string.Empty;
    public List<BasketItem> Items { get; set; } = [];
    public DateTime CreatedAt { get; set; }
    public DateTime LastUpdatedAt { get; set; }

    public decimal TotalPrice => Items.Sum(i => i.Price * i.Quantity);

    public static ShoppingBasket Create(string customerId)
    {
        return new ShoppingBasket
        {
            CustomerId = customerId,
            Items = [],
            CreatedAt = DateTime.UtcNow,
            LastUpdatedAt = DateTime.UtcNow
        };
    }

    public void AddItem(BasketItem item)
    {
        ArgumentNullException.ThrowIfNull(item);

        // BasketItem is a plain persistence DTO (public setters for Redis
        // serialization), so the invariants BasketPricer enforces for the
        // API path must also hold here for any other caller: a zero/negative
        // quantity or negative price would corrupt TotalPrice and flow into
        // checkout. Merging uses checked arithmetic: repeated adds near
        // int.MaxValue previously wrapped to a negative quantity.
        if (item.Quantity <= 0)
            throw new ArgumentOutOfRangeException(nameof(item), "Quantity must be positive.");

        if (item.Price < 0)
            throw new ArgumentOutOfRangeException(nameof(item), "Price cannot be negative.");

        var existingItem = Items.FirstOrDefault(i => i.ProductId == item.ProductId);
        if (existingItem != null)
        {
            var combined = (long)existingItem.Quantity + item.Quantity;
            if (combined > int.MaxValue)
                throw new ArgumentOutOfRangeException(nameof(item), "Quantity is too large.");

            existingItem.Quantity = (int)combined;
        }
        else
            Items.Add(item);
        LastUpdatedAt = DateTime.UtcNow;
    }

    public void UpdateItemQuantity(Guid productId, int quantity)
    {
        var item = Items.FirstOrDefault(i => i.ProductId == productId);
        if (item != null)
        {
            if (quantity <= 0)
                Items.Remove(item);
            else
                item.Quantity = quantity;
            LastUpdatedAt = DateTime.UtcNow;
        }
    }

    public void RemoveItem(Guid productId)
    {
        Items.RemoveAll(i => i.ProductId == productId);
        LastUpdatedAt = DateTime.UtcNow;
    }

    public void Clear()
    {
        Items.Clear();
        LastUpdatedAt = DateTime.UtcNow;
    }
}

public class BasketItem
{
    public Guid ProductId { get; set; }
    public string ProductName { get; set; } = string.Empty;
    public string? Sku { get; set; }
    public decimal Price { get; set; }
    public int Quantity { get; set; }
    public string? ImageUrl { get; set; }

    /// <summary>
    ///     ISO currency of <see cref="Price" /> from the catalog snapshot.
    ///     Previously discarded (amount only), which made every basket price
    ///     render without a currency and mixed-currency baskets sum raw
    ///     amounts across currencies. Empty for baskets persisted before
    ///     this field existed; those lines reprice on next add.
    /// </summary>
    public string Currency { get; set; } = string.Empty;
}