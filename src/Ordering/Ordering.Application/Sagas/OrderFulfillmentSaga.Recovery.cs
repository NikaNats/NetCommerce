using Microsoft.Extensions.Logging;
using NetCommerce.Domain.Shared.Events;

namespace NetCommerce.Ordering.Application.Sagas;

/// <summary>
///     Operator recovery for a saga stuck waiting on a step.
/// </summary>
public sealed partial class OrderFulfillmentSaga
{
    /// <summary>
    ///     Re-sends the command of the step the saga is waiting on, with a new
    ///     timeout. Every downstream handler is idempotent for a repeat
    ///     (reservation and lock by order id, payment de-duplicated by order,
    ///     confirmation by reservation status), so this nudges a lost message
    ///     without changing the outcome.
    ///     <para>
    ///     The admin "Retry" used to publish the step's TIMEOUT message, which
    ///     is the failure path: the order was cancelled (and refunded when
    ///     paid), and bulk retry did that to every stuck order at once.
    ///     </para>
    ///     The retry applies only when the saga is still in the state the
    ///     operator saw; anything else is a no-op.
    /// </summary>
    public object[] Handle(
        RetryOrderFulfillmentStep command,
        ILogger<OrderFulfillmentSaga> logger)
    {
        if (!string.Equals(State.ToString(), command.ExpectedState, StringComparison.Ordinal))
        {
            logger.LogWarning(
                "Retry for Order {OrderId} skipped: requested for {Expected} but the saga is {State}. Requested by {User}.",
                Id, command.ExpectedState, State, command.RequestedBy);
            return [];
        }

        logger.LogWarning(
            "Operator {User} retrying step {State} for Order {OrderId}.",
            command.RequestedBy, State, Id);

        return State switch
        {
            OrderFulfillmentState.ReservingInventory =>
            [
                new ReserveInventoryCommand(Id, Items),
                new InventoryReservationTimeoutMessage { Id = Id }
            ],
            OrderFulfillmentState.LockingInventory when ReservedItems is not null =>
            [
                new LockInventoryForPaymentCommand(Id, ReservedItems)
            ],
            OrderFulfillmentState.ProcessingPayment =>
            [
                new RequestPaymentCommand(Id, CustomerId, TotalAmount, OrderNumber, PaymentMethodId ?? string.Empty),
                new PaymentTimeoutMessage { Id = Id }
            ],
            OrderFulfillmentState.ConfirmingInventory when !string.IsNullOrWhiteSpace(PaymentTransactionId) =>
            [
                new ConfirmInventoryCommand(Id, PaymentTransactionId!),
                new InventoryConfirmationTimeoutMessage { Id = Id }
            ],
            // Grace period: the timer is the next step; re-arming it is safe
            // because the handler only advances from InGracePeriod once.
            OrderFulfillmentState.InGracePeriod =>
            [
                new GracePeriodTimeout { Id = Id }
            ],
            _ => LogNothingToRetry(logger)
        };
    }

    private object[] LogNothingToRetry(ILogger logger)
    {
        logger.LogWarning(
            "Order {OrderId} is {State}; there is no step to retry. Use force-complete or force-cancel instead.",
            Id, State);
        return [];
    }
}
