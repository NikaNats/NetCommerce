using NetCommerce.Kernel.Core.Domain;
using Wolverine;

namespace NetCommerce.Catalog.Infrastructure.Handlers;

/// <summary>
///     Hands an aggregate's pending domain events to Wolverine.
/// </summary>
/// <remarks>
///     The EF interceptor that used to dispatch domain events on SaveChanges is
///     not registered, so product events (price changed, published, archived,
///     updated) were raised and then silently dropped: the HybridCache kept serving
///     the old price and Meilisearch never saw the change. Publishing through
///     <see cref="IMessageBus" /> inside the handler enlists the events in the
///     Wolverine outbox of the handler's transaction, so they are delivered only
///     after the product row commits, and the cache/search handlers run then.
/// </remarks>
internal static class CatalogDomainEvents
{
    public static async ValueTask PublishAndClearAsync(IMessageBus bus, IHasDomainEvents aggregate)
    {
        if (aggregate.DomainEvents.Count == 0)
            return;

        var pending = aggregate.DomainEvents.ToArray();
        aggregate.ClearDomainEvents();

        foreach (var domainEvent in pending)
            await bus.PublishAsync<object>(domainEvent);
    }
}
