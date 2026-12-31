using NetCommerce.Kernel.Application;

namespace NetCommerce.Inventory.Application.Stock.Queries;

/// <summary>
///     DTO for stock information.
/// </summary>
public record StockDto(
    Guid Id,
    Guid ProductId,
    string Sku,
    int Quantity,
    int ReservedQuantity,
    int AvailableQuantity,
    int LowStockThreshold,
    bool IsLowStock,
    DateTime LastUpdatedAt);

/// <summary>
///     What a product list tells everyone about stock. It is open to strangers and answers for many
///     products at once, so it leaves out what the shop holds, has promised and when that changed.
/// </summary>
public record ProductAvailabilityDto(Guid ProductId, int AvailableQuantity, bool IsLowStock);

/// <summary>
///     Query to get stock by product ID.
/// </summary>
public record GetStockByProductIdQuery(Guid ProductId) : IQuery<StockDto>;

/// <summary>
///     Query to get the stock of several products at once, for a product list. A product without
///     a stock record is left out of the answer.
/// </summary>
public record GetStockByProductIdsQuery(Guid[] ProductIds) : IQuery<IReadOnlyList<StockDto>>;

/// <summary>
///     Query to get low stock items.
/// </summary>
public record GetLowStockItemsQuery : IQuery<IReadOnlyList<StockDto>>;

/// <summary>
///     Query for the product a stock record belongs to.
/// </summary>
public record GetStockProductQuery(Guid StockId) : IQuery<StockProduct>;

/// <summary>The product a stock record belongs to.</summary>
public record StockProduct(Guid ProductId);
