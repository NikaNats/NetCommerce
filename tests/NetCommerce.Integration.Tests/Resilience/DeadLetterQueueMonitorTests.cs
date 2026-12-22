#nullable enable
using System.Diagnostics.Metrics;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NetCommerce.Integration.Tests.Fixtures;
using NetCommerce.Kernel.Wolverine.DeadLetters;
using Npgsql;
using Shouldly;

namespace NetCommerce.Integration.Tests.Resilience;

/// <summary>
///     The monitor and the admin list against the dead letter table that Wolverine really creates.
///     Both once asked for columns that do not exist, so failed messages stayed invisible.
/// </summary>
[Collection(nameof(IntegrationTestCollection))]
public sealed class DeadLetterQueueMonitorTests(IntegrationTestFixture fixture) : IntegrationTestBase(fixture)
{
    [Fact]
    public async Task Monitor_CountsDeadLetters_AndPublishesThemAsMetrics()
    {
        await AddDeadLetterAsync();
        using var monitor = new DeadLetterQueueMonitor(
            Options.Create(new DeadLetterQueueMonitorOptions { ConnectionString = Fixture.PostgresConnectionString }),
            NullLogger<DeadLetterQueueMonitor>.Instance);

        var state = await monitor.CheckDeadLetterQueueAsync(TestContext.Current.CancellationToken);

        state.TotalCount.ShouldBe(1);
        state.RecentCount.ShouldBe(0);
        state.OldestMessageAge.ShouldBeGreaterThan(TimeSpan.FromHours(1.9));
        state.MessagesByType.ShouldContainKeyAndValue("Test.Message", 1);

        var values = new Dictionary<string, double>();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, l) =>
        {
            if (instrument.Meter.Name == DeadLetterQueueMonitor.MeterName) l.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<long>((i, v, _, _) => values[i.Name] = Math.Max(v, values.GetValueOrDefault(i.Name)));
        listener.SetMeasurementEventCallback<double>((i, v, _, _) => values[i.Name] = Math.Max(v, values.GetValueOrDefault(i.Name)));
        listener.Start();
        listener.RecordObservableInstruments();

        values["wolverine_dlq_message_count"].ShouldBe(1);
        values["wolverine_dlq_oldest_message_age_seconds"].ShouldBeGreaterThan(3600);
    }

    [Fact]
    public async Task AdminList_ShowsWhyTheMessageFailed_AndCanReplayIt()
    {
        var id = await AddDeadLetterAsync();
        var repository = new DeadLetterEnvelopeRepository(Fixture.PostgresConnectionString);
        var ct = TestContext.Current.CancellationToken;

        var letter = (await repository.ListAsync(cancellationToken: ct)).ShouldHaveSingleItem();
        letter.Id.ShouldBe(id);
        letter.Explanation.ShouldBe("System.TimeoutException: too slow");
        letter.IsReplayable.ShouldBeFalse();

        (await repository.ListAsync(messageTypeFilter: "message", cancellationToken: ct)).Count.ShouldBe(1);
        (await repository.BulkMarkAsReplayableAsync(cancellationToken: ct)).ShouldBe(1);
    }

    private async Task<Guid> AddDeadLetterAsync()
    {
        var id = Guid.NewGuid();
        await using var connection = new NpgsqlConnection(Fixture.PostgresConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO wolverine.wolverine_dead_letters
                (id, body, message_type, received_at, source, exception_type, exception_message, sent_at, replayable)
            VALUES ($1, ''::bytea, 'Test.Message', 'local://test', 'test', 'System.TimeoutException', 'too slow',
                    now() - interval '2 hours', false)
            """, connection);
        command.Parameters.AddWithValue(id);
        await command.ExecuteNonQueryAsync();
        return id;
    }
}
