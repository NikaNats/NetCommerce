#nullable enable

using NetCommerce.Kernel.Application;

namespace NetCommerce.Domain.Shared.Events;

/// <summary>
///     Cross-module command: Create a shadow order during financial reconciliation.
///     Shadow orders account for "ghost charges" — payments that exist in the PSP
///     but have no corresponding internal order record.
///     Sent from Finance module to Ordering module via Wolverine messaging.
///     Note: Audit logging is handled by the receiving handler in Ordering,
///     not via IAuditableCommand (which lives in Kernel.Compliance, a layer
///     Domain.Shared should not depend on).
/// </summary>
public record CreateShadowOrderCommand(
    string ExternalTransactionId,
    decimal Amount,
    string Currency,
    string ResolvedBy,
    string Reason) : ICommand<Guid>;

/// <summary>
///     Cross-module command: Ordering has erased a customer's personal data from
///     their closed orders; Shipping erases the recipient details from the
///     shipments of those orders. Sent through the outbox in the same
///     transaction as the Ordering erasure, so the two cannot drift apart.
/// </summary>
public sealed record EraseShipmentPersonalDataCommand(
    Guid CustomerId,
    IReadOnlyList<Guid> OrderIds) : ICommand;
