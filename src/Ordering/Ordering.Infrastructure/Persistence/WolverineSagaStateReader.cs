#nullable enable
using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NetCommerce.Domain.Shared;
using NetCommerce.Ordering.Application.Sagas;

namespace NetCommerce.Ordering.Infrastructure.Persistence;

/// <summary>
///     Snapshot of one live <see cref="OrderFulfillmentSaga"/> row.
/// </summary>
public sealed record SagaStateRow(
    Guid OrderId,
    string OrderNumber,
    OrderFulfillmentState State,
    string? PaymentTransactionId,
    string? FailureReason,
    DateTime StartedAt,
    Money TotalAmount);

/// <summary>
///     Reads live saga state directly from Wolverine's saga store table
///     (<c>wolverine.orderfulfillmentsaga_saga</c>, auto-provisioned by Wolverine's
///     own PostgreSQL message store).
///
///     WHY NOT <c>db.Set&lt;OrderFulfillmentSaga&gt;()</c>? Wolverine persists sagas
///     through its message-store storage, NOT through any module DbContext model —
///     the saga type is not mapped, so <c>Set&lt;&gt;</c> throws
///     <see cref="InvalidOperationException"/> ("Cannot create a DbSet ... not
///     included in the model"). That previously crash-looped SagaMonitorService
///     and StuckSagaAlertService and broke every admin recovery path that
///     touched saga state. Raw SQL against Wolverine's table (the same approach
///     as the DLQ/test dead-letter readers) is the supported read path here;
///     messages arriving for removed sagas land in the saga's NotFound handlers.
/// </summary>
public static class WolverineSagaStateReader
{
    /// <summary>
    ///     Lists live sagas, oldest first, optionally filtered by state and limited to the
    ///     <paramref name="maxRows"/> oldest. Only live sagas are stored (completed ones are
    ///     deleted), so the table stays small and is filtered in memory after tolerant JSON
    ///     parsing (unparseable rows are skipped, never fatal).
    /// </summary>
    public static async Task<IReadOnlyList<SagaStateRow>> QuerySagasAsync(
        DbContext db,
        OrderFulfillmentState? state = null,
        int? maxRows = null,
        CancellationToken cancellationToken = default)
    {
        var stored = await db.Database
            .SqlQuery<StoredSaga>($"""SELECT id AS "Id", body::text AS "Body" FROM wolverine.orderfulfillmentsaga_saga""")
            .ToListAsync(cancellationToken);

        return stored
            .Select(saga => TryParseRow(saga.Id, saga.Body))
            .OfType<SagaStateRow>()
            .Where(row => state is null || row.State == state)
            .OrderBy(row => row.StartedAt)
            .Take(maxRows ?? int.MaxValue)
            .ToList();
    }

    /// <summary>
    ///     True while the order's saga is running. Also true when the state cannot be read:
    ///     callers then leave the refund decision to the saga instead of risking a second refund.
    /// </summary>
    public static async Task<bool> IsSagaAliveAsync(
        DbContext db,
        Guid orderId,
        ILogger logger,
        CancellationToken cancellationToken)
    {
#pragma warning disable CA1031 // Any failure to read the saga state means "assume alive"
        try
        {
            return await db.Database
                .SqlQuery<bool>(
                    $"""SELECT EXISTS (SELECT 1 FROM wolverine.orderfulfillmentsaga_saga WHERE id = {orderId}) AS "Value" """)
                .SingleAsync(cancellationToken);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not determine saga liveness for Order {OrderId}; assuming alive.", orderId);
            return true;
        }
#pragma warning restore CA1031
    }

    /// <summary>
    ///     Deletes a saga row (force-complete). Late messages for the removed
    ///     saga are handled by the saga's NotFound handlers by design.
    ///     Returns the number of rows deleted (0 when already gone).
    /// </summary>
    public static Task<int> DeleteSagaAsync(
        DbContext db,
        Guid orderId,
        CancellationToken cancellationToken = default) =>
        db.Database.ExecuteSqlAsync(
            $"DELETE FROM wolverine.orderfulfillmentsaga_saga WHERE id = {orderId}", cancellationToken);

    /// <summary>A saga row as Wolverine stores it.</summary>
    private sealed record StoredSaga(Guid Id, string Body);

    private static SagaStateRow? TryParseRow(Guid id, string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;

            var state = ParseState(GetProperty(root, "State"));
            if (state is null)
                return null;

            var totalAmount = ParseMoney(GetProperty(root, "TotalAmount"));

            return new SagaStateRow(
                id,
                GetString(GetProperty(root, "OrderNumber")) ?? id.ToString("N")[..8],
                state.Value,
                GetString(GetProperty(root, "PaymentTransactionId")),
                GetString(GetProperty(root, "FailureReason")),
                GetDateTime(GetProperty(root, "StartedAt")) ?? DateTime.UtcNow,
                totalAmount);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static JsonElement? GetProperty(JsonElement root, string name)
    {
        foreach (var property in root.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                return property.Value;
        }

        return null;
    }

    private static string? GetString(JsonElement? element)
    {
        return element is { ValueKind: JsonValueKind.String } e
            ? e.GetString()
            : null;
    }

    private static OrderFulfillmentState? ParseState(JsonElement? element)
    {
        if (element is not { } e)
            return null;

        if (e.ValueKind == JsonValueKind.Number && e.TryGetInt32(out var numeric))
            return Enum.IsDefined(typeof(OrderFulfillmentState), numeric)
                ? (OrderFulfillmentState)numeric
                : null;

        if (e.ValueKind == JsonValueKind.String
            && Enum.TryParse<OrderFulfillmentState>(e.GetString(), ignoreCase: true, out var named))
            return named;

        return null;
    }

    private static DateTime? GetDateTime(JsonElement? element)
    {
        if (element is { ValueKind: JsonValueKind.String } e
            && DateTime.TryParse(
                e.GetString(),
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out var parsed))
            return parsed;

        return null;
    }

    private static Money ParseMoney(JsonElement? element)
    {
        if (element is { ValueKind: JsonValueKind.Object } obj)
        {
            var amount = GetDecimal(GetProperty(obj, "Amount")) ?? 0m;
            var currency = GetString(GetProperty(obj, "Currency")) ?? "GEL";
            return Money.Create(amount, currency);
        }

        return Money.Zero();
    }

    private static decimal? GetDecimal(JsonElement? element)
    {
        if (element is not { } e)
            return null;

        return e.ValueKind switch
        {
            JsonValueKind.Number when e.TryGetDecimal(out var d) => d,
            JsonValueKind.String when decimal.TryParse(
                e.GetString(), NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed) => parsed,
            _ => null
        };
    }
}
