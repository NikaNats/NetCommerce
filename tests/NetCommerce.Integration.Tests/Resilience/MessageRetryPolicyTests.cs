#nullable enable
using Microsoft.EntityFrameworkCore;
using NetCommerce.Domain.Shared.Events;
using NetCommerce.Kernel.Wolverine;
using Npgsql;
using Shouldly;
using Wolverine;

namespace NetCommerce.Integration.Tests.Resilience;

/// <summary>
///     Which faults are retried at once, and how long all retries may take. The retry itself is
///     covered by <c>FinalizeOrderShippingTests</c>. Pure unit tests, no containers.
/// </summary>
public sealed class MessageRetryPolicyTests
{
    public static TheoryData<Exception> PassingFaults =>
    [
        new DbUpdateConcurrencyException("another handler changed the row"),
        new NpgsqlException("connection lost", new IOException("reset by peer")),
        new DbUpdateException("wrapped", Postgres(PostgresErrorCodes.DeadlockDetected)),
        new DbUpdateException("wrapped", Postgres(PostgresErrorCodes.UniqueViolation))
    ];

    public static TheoryData<Exception> LastingFaults =>
    [
        new InvalidOperationException("a bug"),
        new HttpRequestException("the payment provider is down"),
        new DbUpdateException("wrapped", Postgres(PostgresErrorCodes.CheckViolation))
    ];

    [Theory]
    [MemberData(nameof(PassingFaults))]
    public void PassingFault_ShouldBeRetriedAtOnce(Exception fault) =>
        MessageRetryPolicy.IsPassingDatabaseFault(fault).ShouldBeTrue();

    [Theory]
    [MemberData(nameof(LastingFaults))]
    public void LastingFault_ShouldWaitForAScheduledRetry(Exception fault) =>
        MessageRetryPolicy.IsPassingDatabaseFault(fault).ShouldBeFalse();

    [Fact]
    public void AllRetries_ShouldEndBeforeTheSagaGivesUpOnTheStep()
    {
        var shortestSagaTimeout = new TimeoutMessage[]
        {
            new InventoryReservationTimeoutMessage(),
            new PaymentTimeoutMessage(),
            new InventoryConfirmationTimeoutMessage()
        }.Min(timeout => timeout.DelayTime);

        var allRetries = MessageRetryPolicy.ScheduledDelays.Aggregate((sum, delay) => sum + delay);

        allRetries.ShouldBeLessThan(shortestSagaTimeout);
    }

    private static PostgresException Postgres(string sqlState) => new("test", "ERROR", "ERROR", sqlState);
}
