using Microsoft.EntityFrameworkCore;

namespace NetCommerce.Inventory.Infrastructure.Persistence;

/// <summary>
///     Runs stock changes inside the explicit transaction that <see cref="StockRowLocks"/> needs.
/// </summary>
/// <remarks>
///     <para>
///     <b>No commit here, on purpose.</b> The Wolverine pipeline writes the outgoing envelopes
///     into this same transaction and commits it after the handler returns. Committing earlier
///     would persist the stock change before its event is durably queued, and a crash in between
///     would lose the event. The transaction is disposed with the scoped context.
///     </para>
///     <para>
///     The execution strategy retries the whole unit on transient faults (Wolverine's Eager
///     transaction mode is incompatible with EnableRetryOnFailure). Tracked entities are cleared
///     first, because a retry would otherwise persist the failed attempt's changes a second time.
///     </para>
/// </remarks>
internal static class StockTransaction
{
    public static Task<T> ExecuteAsync<T>(InventoryDbContext db, Func<Task<T>> work, CancellationToken ct) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();

            var transaction = await db.Database.BeginTransactionAsync(ct);
            try
            {
                return await work();
            }
            catch
            {
                await transaction.RollbackAsync(ct);
                throw;
            }
        });

    public static Task ExecuteAsync(InventoryDbContext db, Func<Task> work, CancellationToken ct) =>
        ExecuteAsync(db, async () =>
        {
            await work();
            return true;
        }, ct);
}
