using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NetCommerce.Domain.Shared.Events;
using NetCommerce.Kernel.Core.Results;
using NetCommerce.Ordering.Application.Orders.Commands;
using NetCommerce.Ordering.Infrastructure.Persistence;
using Wolverine;
using Wolverine.Attributes;

namespace NetCommerce.Ordering.Infrastructure.Handlers;

/// <summary>
///     Right to erasure for one customer. Erases name, e-mail, phone, street and
///     notes from every order of the customer, then tells Shipping to do the same
///     for the shipments of those orders.
///     <para>
///     All or nothing: when any order is still open (not delivered or
///     cancelled) the request is refused with a conflict and nothing changes,
///     because fulfilment, returns and refunds still need the data. The caller
///     retries once the orders close.
///     </para>
///     <para>
///     The Ordering update and the Shipping command commit in one outbox
///     transaction (AutoApplyTransactions), so Shipping is never told about an
///     erasure that rolled back, and never misses one that committed.
///     </para>
/// </summary>
[WolverineHandler]
public static class ErasePersonalDataHandler
{
    public static async Task<Result<PersonalDataErasureResult>> HandleAsync(
        ErasePersonalDataCommand command,
        OrderingDbContext db,
        IMessageBus messageBus,
        ILogger<ErasePersonalDataCommand> logger,
        CancellationToken cancellationToken)
    {
        if (command.CustomerId == Guid.Empty)
            return Result.Failure<PersonalDataErasureResult>(Error.Validation("Customer id is required."));

        var orders = await db.Orders
            .Where(o => o.CustomerId == command.CustomerId)
            .ToListAsync(cancellationToken);

        var open = orders.Where(o => !o.IsClosed).Select(o => o.OrderNumber).ToList();
        if (open.Count > 0)
        {
            logger.LogWarning(
                "Personal data erasure for customer {CustomerId} refused: {OpenCount} open order(s).",
                command.CustomerId, open.Count);
            return Result.Failure<PersonalDataErasureResult>(Error.Conflict(
                $"Customer has {open.Count} open order(s) ({string.Join(", ", open)}). " +
                "Personal data can be erased once every order is delivered or cancelled."));
        }

        foreach (var order in orders)
            order.ErasePersonalData();

        if (orders.Count > 0)
        {
            await messageBus.SendAsync(new EraseShipmentPersonalDataCommand(
                command.CustomerId,
                orders.Select(o => o.Id).ToList()));
        }

        // No PII in the log line: ids and counts only.
        logger.LogWarning(
            "PERSONAL DATA ERASED for customer {CustomerId}: {OrderCount} order(s). Requested by {RequestedBy}.",
            command.CustomerId, orders.Count, command.RequestedBy);

        return Result.Success(new PersonalDataErasureResult(command.CustomerId, orders.Count));
    }
}
