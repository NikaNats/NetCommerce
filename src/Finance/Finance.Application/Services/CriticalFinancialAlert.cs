using NetCommerce.Kernel.Core.Domain;

namespace NetCommerce.Finance.Application.Services;

/// <summary>
///     Domain event for critical financial alerts (ghost charges, etc.)
/// </summary>
public record CriticalFinancialAlert(
    string ExternalTransactionId,
    decimal Amount,
    string Reason) : IDomainEvent
{
    public Guid EventId { get; } = Guid.NewGuid();
    public DateTime OccurredOn { get; } = DateTime.UtcNow;
}
