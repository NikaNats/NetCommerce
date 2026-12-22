using Microsoft.EntityFrameworkCore;

namespace NetCommerce.Inventory.Infrastructure.Persistence;

/// <summary>
///     Runs stock changes inside the explicit transaction that <see cref="StockRowLocks"/> needs.
/// </summary>
/// <remarks>
///     Normally Wolverine has already opened the transaction and commits it after the handler
///     returns, together with the messages the handler publishes. This class never commits or
///     rolls back that transaction. When a handler is called directly it opens one itself, which
///     the caller commits.
/// </remarks>
internal static class StockTransaction
{
    public static async Task<T> ExecuteAsync<T>(InventoryDbContext db, Func<Task<T>> work, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is null)
            await db.Database.BeginTransactionAsync(ct);

        return await work();
    }

    public static Task ExecuteAsync(InventoryDbContext db, Func<Task> work, CancellationToken ct) =>
        ExecuteAsync(db, async () =>
        {
            await work();
            return true;
        }, ct);
}
