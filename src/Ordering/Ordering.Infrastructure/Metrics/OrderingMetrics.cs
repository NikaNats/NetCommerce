using System.Diagnostics.Metrics;
using NetCommerce.Ordering.Application.Sagas;

namespace NetCommerce.Ordering.Infrastructure.Metrics;

/// <summary>
///     Publishes how many order fulfilment sagas are in each state.
///     <see cref="SagaMonitorService"/> refreshes the counts from the database, so they stay
///     correct after a restart.
/// </summary>
public sealed class OrderingMetrics
{
    public const string MeterName = "NetCommerce.Ordering";

    private static readonly OrderFulfillmentState[] InProgressStates =
    [
        OrderFulfillmentState.ReservingInventory,
        OrderFulfillmentState.InGracePeriod,
        OrderFulfillmentState.LockingInventory,
        OrderFulfillmentState.ProcessingPayment,
        OrderFulfillmentState.ConfirmingInventory,
        OrderFulfillmentState.Compensating
    ];

    private static readonly OrderFulfillmentState[] ReportedStates =
    [
        .. InProgressStates,
        OrderFulfillmentState.Completed,
        OrderFulfillmentState.Failed,
        OrderFulfillmentState.ManualInterventionRequired
    ];

    // Indexed by OrderFulfillmentState.
    private readonly long[] _counts = new long[Enum.GetValues<OrderFulfillmentState>().Length];

    // CA2000: the Meter outlives the constructor; this singleton owns it.
    private readonly Meter _meter;

    public OrderingMetrics(IMeterFactory meterFactory)
    {
        _meter = meterFactory.Create(MeterName);

        _meter.CreateObservableGauge(
            name: "ordering.fulfillment.sagas.total",
            observeValue: () => InProgressStates.Sum(GetCount),
            unit: "{sagas}",
            description: "Total count of active order fulfillment sagas (excludes Completed/Failed)");

        _meter.CreateObservableGauge(
            name: "ordering.fulfillment.sagas.active",
            observeValues: () => ReportedStates.Select(state => new Measurement<long>(
                GetCount(state), new KeyValuePair<string, object?>("state", state.ToString()))),
            unit: "{sagas}",
            description: "Current count of order fulfillment sagas grouped by state");

        // Alert on this one: more than 10 stuck orders should reach the on-call engineer.
        _meter.CreateObservableGauge(
            name: "ordering.fulfillment.stuck",
            observeValue: () => ManualInterventionCount,
            unit: "orders",
            description: "Number of orders requiring manual support intervention (ManualInterventionRequired state)");
    }

    public long ReservingInventoryCount
    {
        get => GetCount(OrderFulfillmentState.ReservingInventory);
        set => SetCount(OrderFulfillmentState.ReservingInventory, value);
    }

    public long InGracePeriodCount
    {
        get => GetCount(OrderFulfillmentState.InGracePeriod);
        set => SetCount(OrderFulfillmentState.InGracePeriod, value);
    }

    public long LockingInventoryCount
    {
        get => GetCount(OrderFulfillmentState.LockingInventory);
        set => SetCount(OrderFulfillmentState.LockingInventory, value);
    }

    public long ProcessingPaymentCount
    {
        get => GetCount(OrderFulfillmentState.ProcessingPayment);
        set => SetCount(OrderFulfillmentState.ProcessingPayment, value);
    }

    public long ConfirmingInventoryCount
    {
        get => GetCount(OrderFulfillmentState.ConfirmingInventory);
        set => SetCount(OrderFulfillmentState.ConfirmingInventory, value);
    }

    public long CompensatingCount
    {
        get => GetCount(OrderFulfillmentState.Compensating);
        set => SetCount(OrderFulfillmentState.Compensating, value);
    }

    public long CompletedCount
    {
        get => GetCount(OrderFulfillmentState.Completed);
        set => SetCount(OrderFulfillmentState.Completed, value);
    }

    public long FailedCount
    {
        get => GetCount(OrderFulfillmentState.Failed);
        set => SetCount(OrderFulfillmentState.Failed, value);
    }

    public long ManualInterventionCount
    {
        get => GetCount(OrderFulfillmentState.ManualInterventionRequired);
        set => SetCount(OrderFulfillmentState.ManualInterventionRequired, value);
    }

    private long GetCount(OrderFulfillmentState state) => Interlocked.Read(ref _counts[(int)state]);

    private void SetCount(OrderFulfillmentState state, long value) =>
        Interlocked.Exchange(ref _counts[(int)state], value);
}
