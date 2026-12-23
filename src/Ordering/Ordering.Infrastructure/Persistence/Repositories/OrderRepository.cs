#nullable enable
using Microsoft.EntityFrameworkCore;
using NetCommerce.Ordering.Domain.Orders;
using NetCommerce.Kernel.EfCore.Persistence;

namespace NetCommerce.Ordering.Infrastructure.Persistence.Repositories;

public class OrderRepository : BaseRepository<Order, Guid>, IOrderRepository
{
    public OrderRepository(OrderingDbContext dbContext) : base(dbContext)
    {
    }

    public override async Task<Order?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        return await DbSet
            .Include(o => o.Items)
            .Include(o => o.Refunds)
            .FirstOrDefaultAsync(o => o.Id == id, cancellationToken);
    }
}
