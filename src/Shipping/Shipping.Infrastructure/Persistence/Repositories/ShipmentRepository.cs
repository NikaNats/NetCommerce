#nullable enable

using Microsoft.EntityFrameworkCore;
using NetCommerce.Kernel.EfCore.Persistence;
using NetCommerce.Shipping.Application.Repositories;
using NetCommerce.Shipping.Domain;

namespace NetCommerce.Shipping.Infrastructure.Persistence.Repositories;

/// <summary>
///     EF Core implementation of IShipmentRepository.
/// </summary>
public sealed class ShipmentRepository : BaseRepository<Shipment, Guid>, IShipmentRepository
{
    private readonly ShippingDbContext _context;

    public ShipmentRepository(ShippingDbContext context) : base(context)
    {
        _context = context;
    }

    public async Task<Shipment?> GetByOrderIdAsync(Guid orderId, CancellationToken cancellationToken = default)
    {
        return await _context.Shipments
            .FirstOrDefaultAsync(s => s.OrderId == orderId, cancellationToken);
    }

    public async Task<IReadOnlyList<Guid>> GetIdsNeedingTrackingUpdateAsync(
        TimeSpan minAge,
        CancellationToken cancellationToken = default)
    {
        var cutoff = DateTime.UtcNow - minAge;

        return await _context.Shipments
            // LabelCreated too: the first courier scan (pickup) is what moves a
            // shipment to InTransit, and only polling can see it.
            .Where(s => s.Status == ShipmentStatus.InTransit || s.Status == ShipmentStatus.LabelCreated)
            .Where(s => s.CreatedAt < cutoff)
            .OrderBy(s => s.CreatedAt)
            .Select(s => s.Id)
            .ToListAsync(cancellationToken);
    }
}
