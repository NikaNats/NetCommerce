#nullable enable
using Microsoft.EntityFrameworkCore;
using NetCommerce.Payments.Domain.Transactions;
using NetCommerce.Kernel.EfCore.Persistence;

namespace NetCommerce.Payments.Infrastructure.Persistence.Repositories;

public class PaymentTransactionRepository : BaseRepository<PaymentTransaction, Guid>, IPaymentTransactionRepository
{
    public PaymentTransactionRepository(PaymentsDbContext dbContext) : base(dbContext)
    {
    }

    public async Task<PaymentTransaction?> GetByOrderIdAsync(Guid orderId,
        CancellationToken cancellationToken = default)
    {
        return await DbSet
            .Include(pt => pt.Refunds)
            .Where(pt => pt.OrderId == orderId)
            .OrderByDescending(pt => pt.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<PaymentTransaction>> GetByOrderIdHistoryAsync(Guid orderId,
        CancellationToken cancellationToken = default)
    {
        return await DbSet
            .Where(pt => pt.OrderId == orderId)
            .OrderByDescending(pt => pt.CreatedAt)
            .ToListAsync(cancellationToken);
    }

    public async Task<PaymentTransaction?> GetByExternalIdAsync(string externalId,
        CancellationToken cancellationToken = default)
    {
        return await DbSet
            .Include(pt => pt.Refunds)
            .FirstOrDefaultAsync(pt => pt.ExternalTransactionId == externalId, cancellationToken);
    }

    public async Task<IReadOnlyList<PaymentTransaction>> GetPendingPaymentsAsync(
        DateTime olderThan,
        DateTime notOlderThan,
        int limit,
        CancellationToken cancellationToken = default)
    {
        return await DbSet
            .Where(pt => (pt.Status == PaymentStatus.Pending || pt.Status == PaymentStatus.OutcomeUnknown)
                         && pt.CreatedAt < olderThan
                         && pt.CreatedAt >= notOlderThan)
            .OrderByDescending(pt => pt.CreatedAt)
            .Take(limit)
            .ToListAsync(cancellationToken);
    }

    public async Task<int> CountPendingCreatedBeforeAsync(
        DateTime createdBefore,
        CancellationToken cancellationToken = default)
    {
        return await DbSet
            .CountAsync(
                pt => (pt.Status == PaymentStatus.Pending || pt.Status == PaymentStatus.OutcomeUnknown)
                      && pt.CreatedAt < createdBefore,
                cancellationToken);
    }

    public async Task<IReadOnlyList<Guid>> GetOpenRefundIdsAsync(
        DateTime createdBefore,
        int limit,
        CancellationToken cancellationToken = default)
    {
        return await DbSet
            .SelectMany(pt => pt.Refunds)
            .Where(r => r.Status == PaymentRefundStatus.Requested && r.CreatedAt < createdBefore)
            .OrderBy(r => r.CreatedAt)
            .Select(r => r.Id)
            .Take(limit)
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<PaymentTransaction>> GetFailedPaymentsAsync(
        DateTime olderThan,
        DateTime notOlderThan,
        int limit,
        CancellationToken cancellationToken = default)
    {
        return await DbSet
            .Where(pt => pt.Status == PaymentStatus.Failed
                         && pt.CreatedAt < olderThan
                         && pt.CreatedAt >= notOlderThan)
            .OrderByDescending(pt => pt.CreatedAt)
            .Take(limit)
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<PaymentTransaction>> GetCompletedByDateAsync(
        DateTime businessDate,
        CancellationToken cancellationToken = default)
    {
        var startOfDay = businessDate.Date;
        var endOfDay = startOfDay.AddDays(1);

        return await DbSet
            // Refunded payments were still captured that day (Stripe keeps
            // the charge as "succeeded"); leaving them out made every refund
            // surface as a GHOST CHARGE in the next reconciliation run.
            .Where(pt => (pt.Status == PaymentStatus.Completed || pt.Status == PaymentStatus.Refunded) &&
                        pt.CompletedAt >= startOfDay &&
                        pt.CompletedAt < endOfDay)
            .OrderBy(pt => pt.CompletedAt)
            .ToListAsync(cancellationToken);
    }
}
