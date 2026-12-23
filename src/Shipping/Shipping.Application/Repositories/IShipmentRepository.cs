#nullable enable

using NetCommerce.Kernel.Application;
using NetCommerce.Shipping.Domain;

namespace NetCommerce.Shipping.Application.Repositories;

/// <summary>
///     Repository interface for Shipment aggregate.
///     Follows the Repository pattern for persistence abstraction.
/// </summary>
public interface IShipmentRepository : IRepository<Shipment, Guid>
{
    /// <summary>
    ///     Gets a shipment by Order ID.
    /// </summary>
    Task<Shipment?> GetByOrderIdAsync(Guid orderId, CancellationToken cancellationToken = default);

    /// <summary>
    ///     Ids of every open shipment older than <paramref name="minAge"/>, oldest first. There is
    ///     no limit: with one, shipments that never get a courier scan would keep newer ones from
    ///     ever being checked.
    /// </summary>
    Task<IReadOnlyList<Guid>> GetIdsNeedingTrackingUpdateAsync(
        TimeSpan minAge,
        CancellationToken cancellationToken = default);
}
