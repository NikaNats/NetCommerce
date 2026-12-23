using NetCommerce.Kernel.Application;

namespace NetCommerce.Ordering.Domain.Orders;

/// <summary>
///     Repository interface for Order aggregate.
/// </summary>
public interface IOrderRepository : IRepository<Order, Guid>;
