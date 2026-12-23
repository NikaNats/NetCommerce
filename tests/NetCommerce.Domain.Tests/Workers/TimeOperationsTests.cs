#region

using Microsoft.Extensions.Time.Testing;
using NetCommerce.Inventory.Domain.Stock;

#endregion

namespace NetCommerce.Domain.Tests.Workers;

/// <summary>
///     Pure unit tests for time-sensitive logic and scheduling primitives.
///     Restored from the original suite to ensure deterministic time behavior.
/// </summary>
public class TimeOperationsTests
{
    private readonly FakeTimeProvider _timeProvider = new();

    [Fact]
    public void Stock_LastUpdatedAt_ShouldFollowTimeProvider()
    {
        // Verifies domain entities use the injected time provider
        var stock = Stock.Create(Guid.NewGuid(), "TIME-TEST", 100, timeProvider: _timeProvider);
        DateTime initial = stock.LastUpdatedAt;

        _timeProvider.Advance(TimeSpan.FromHours(1));
        stock.Reserve(Guid.NewGuid(), 1, _timeProvider);

        stock.LastUpdatedAt.ShouldBeGreaterThan(initial);
        stock.LastUpdatedAt.ShouldBe(initial.AddHours(1));
    }
}
