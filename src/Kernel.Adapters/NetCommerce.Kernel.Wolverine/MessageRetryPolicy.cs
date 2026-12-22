#nullable enable
using JasperFx.Core.Reflection;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Wolverine;
using Wolverine.ErrorHandling;

namespace NetCommerce.Kernel.Wolverine;

/// <summary>
///     What happens when a message handler throws. Without these rules Wolverine moves the message
///     to the dead letter queue on its first error, so one dropped connection could stop an order.
/// </summary>
/// <remarks>
///     A retry is safe because the failed attempt was rolled back with its outgoing messages, and
///     because calls to payment and courier providers carry idempotency keys.
/// </remarks>
public static class MessageRetryPolicy
{
    /// <summary>
    ///     Pauses before the immediate retries of a database conflict. These also apply to
    ///     <c>InvokeAsync</c>, where an HTTP caller is waiting, so they stay well under a second.
    /// </summary>
    private static readonly TimeSpan[] ConflictCooldowns =
        [TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(150), TimeSpan.FromMilliseconds(400)];

    /// <summary>
    ///     Pauses before the later retries. The message waits in the database, so these survive a
    ///     restart. Together they must stay below the shortest saga timeout (5 minutes), or a step
    ///     could still run after the saga has given up on it.
    /// </summary>
    public static IReadOnlyList<TimeSpan> ScheduledDelays { get; } =
        [TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(2)];

    public static WolverineOptions ConfigureMessageRetries(this WolverineOptions opts)
    {
        ArgumentNullException.ThrowIfNull(opts);

        TimeSpan[] scheduled = [.. ScheduledDelays];

        opts.Policies.OnException(IsPassingDatabaseFault, "Database conflict or connection fault")
            .RetryWithCooldown(ConflictCooldowns)
            .Then.ScheduleRetry(scheduled)
            .Then.MoveToErrorQueue();

        opts.Policies.OnAnyException()
            .ScheduleRetry(scheduled)
            .Then.MoveToErrorQueue();

        return opts;
    }

    /// <summary>
    ///     True for faults that usually disappear when the handler runs again: a lost connection,
    ///     a deadlock, a concurrent update, or two inserts racing for the same unique key (the
    ///     second run finds the row of the first).
    /// </summary>
    public static bool IsPassingDatabaseFault(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            switch (current)
            {
                case DbUpdateConcurrencyException:
                case SagaConcurrencyException:
                case PostgresException { SqlState: PostgresErrorCodes.UniqueViolation }:
                case NpgsqlException { IsTransient: true }:
                    return true;
            }
        }

        return false;
    }
}
