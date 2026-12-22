using NetCommerce.Kernel.Application;

namespace NetCommerce.Payments.Domain.Transactions;

/// <summary>
///     Repository interface for PaymentTransaction aggregate.
/// </summary>
public interface IPaymentTransactionRepository : IRepository<PaymentTransaction, Guid>
{
    Task<PaymentTransaction?> GetByOrderIdAsync(Guid orderId, CancellationToken cancellationToken = default);
    Task<PaymentTransaction?> GetByExternalIdAsync(string externalId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<PaymentTransaction>> GetByOrderIdHistoryAsync(Guid orderId,
        CancellationToken cancellationToken = default);

    /// <summary>
    ///     One page of open payments (Pending, or with an unknown outcome) created in <c>[notOlderThan, olderThan)</c>,
    ///     newest first. Used by PaymentReconciliationJob to catch missed webhooks.
    ///     The caller pages by passing the last row's CreatedAt as the next
    ///     <paramref name="olderThan" />. (The old "oldest 100, forever" query let
    ///     100 permanently stuck rows starve every newer payment.)
    /// </summary>
    Task<IReadOnlyList<PaymentTransaction>> GetPendingPaymentsAsync(
        DateTime olderThan,
        DateTime notOlderThan,
        int limit,
        CancellationToken cancellationToken = default);

    /// <summary>Partial refunds asked for before <paramref name="createdBefore" /> without a final result, oldest first.</summary>
    Task<IReadOnlyList<Guid>> GetOpenRefundIdsAsync(
        DateTime createdBefore,
        int limit,
        CancellationToken cancellationToken = default);

    /// <summary>
    ///     Number of payments still open that were created before
    ///     <paramref name="createdBefore" />: outside the reconciliation window,
    ///     so a person has to look at them.
    /// </summary>
    Task<int> CountPendingCreatedBeforeAsync(
        DateTime createdBefore,
        CancellationToken cancellationToken = default);

    /// <summary>
    ///     One page of Failed payments created in <c>[notOlderThan, olderThan)</c>,
    ///     newest first, for ghost-charge rescans: a PaymentIntent can succeed at
    ///     the PSP after a failed attempt was recorded locally (customer retries on
    ///     the same intent), which the terminal Failed state would otherwise hide.
    /// </summary>
    Task<IReadOnlyList<PaymentTransaction>> GetFailedPaymentsAsync(
        DateTime olderThan,
        DateTime notOlderThan,
        int limit,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Get completed payment transactions for a specific date.
    /// Used by Financial Reconciliation System for comparing internal vs external ledgers.
    /// </summary>
    Task<IReadOnlyList<PaymentTransaction>> GetCompletedByDateAsync(
        DateTime businessDate,
        CancellationToken cancellationToken = default);
}
