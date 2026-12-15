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
    /// Get pending payments older than the specified time.
    /// Used by PaymentReconciliationJob to catch missed/delayed webhooks.
    /// </summary>
    Task<IReadOnlyList<PaymentTransaction>> GetPendingPaymentsAsync(
        DateTime olderThan,
        CancellationToken cancellationToken = default);

    /// <summary>
    ///     Get failed payments older than the given time, for ghost-charge
    ///     rescans: a PaymentIntent can succeed at the PSP after a failed
    ///     attempt was recorded locally (customer retries on the same
    ///     intent), which the terminal Failed state would otherwise hide.
    /// </summary>
    Task<IReadOnlyList<PaymentTransaction>> GetFailedPaymentsAsync(
        DateTime olderThan,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Get completed payment transactions for a specific date.
    /// Used by Financial Reconciliation System for comparing internal vs external ledgers.
    /// </summary>
    Task<IReadOnlyList<PaymentTransaction>> GetCompletedByDateAsync(
        DateTime businessDate,
        CancellationToken cancellationToken = default);
}
