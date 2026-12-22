using NetCommerce.Kernel.Core.Domain;

namespace NetCommerce.Inventory.Domain.Stock;

/// <summary>
///     Stock aggregate root for inventory management.
///     Supports soft reservations (15-minute holds).
///     Uses TimeProvider for deterministic time operations.
/// </summary>
public sealed class Stock : AggregateRoot<Guid>
{
    private readonly List<StockReservation> _reservations = [];

    private Stock()
    {
    }

    public Guid ProductId { get; private set; }
    public string Sku { get; private set; } = string.Empty;

    /// <summary>
    ///     Total quantity in stock (includes reserved).
    /// </summary>
    public int Quantity { get; private set; }

    /// <summary>
    ///     Low stock alert threshold.
    /// </summary>
    public int LowStockThreshold { get; private set; }

    public string? WarehouseLocation { get; private set; }
    public DateTime LastUpdatedAt { get; private set; }

    public IReadOnlyList<StockReservation> Reservations => _reservations.AsReadOnly();

    /// <summary>
    ///     Gets the available quantity using the specified time provider.
    ///     Calculates total minus active (non-expired) reservations.
    /// </summary>
    public int GetAvailableQuantity(TimeProvider? timeProvider = null)
    {
        var now = (timeProvider ?? TimeProvider.System).GetUtcNow().UtcDateTime;
        return Quantity - _reservations
            .Where(r => ReservationExpiryPolicy.HoldsStock(r, now))
            .Sum(r => r.Quantity);
    }

    /// <summary>
    ///     Gets the reserved quantity using the specified time provider.
    ///     Sum of active (non-expired) reservations.
    /// </summary>
    public int GetReservedQuantity(TimeProvider? timeProvider = null)
    {
        var now = (timeProvider ?? TimeProvider.System).GetUtcNow().UtcDateTime;
        return _reservations
            .Where(r => ReservationExpiryPolicy.HoldsStock(r, now))
            .Sum(r => r.Quantity);
    }

    /// <summary>
    ///     Available quantity (total minus reserved).
    ///     Uses system time - prefer GetAvailableQuantity(TimeProvider) for testability.
    /// </summary>
    public int AvailableQuantity => GetAvailableQuantity();

    /// <summary>
    ///     Reserved quantity from active reservations.
    ///     Uses system time - prefer GetReservedQuantity(TimeProvider) for testability.
    /// </summary>
    public int ReservedQuantity => GetReservedQuantity();

    public bool IsLowStock => AvailableQuantity <= LowStockThreshold;

    public static Stock Create(
        Guid productId,
        string sku,
        int initialQuantity,
        int lowStockThreshold = 10,
        string? warehouseLocation = null,
        TimeProvider? timeProvider = null)
    {
        if (initialQuantity < 0)
            throw new ArgumentException("Quantity cannot be negative", nameof(initialQuantity));
        if (lowStockThreshold < 0)
            throw new ArgumentOutOfRangeException(nameof(lowStockThreshold), "Threshold cannot be negative.");
        if (string.IsNullOrWhiteSpace(sku))
            throw new ArgumentException("SKU is required.", nameof(sku));

        var now = (timeProvider ?? TimeProvider.System).GetUtcNow().UtcDateTime;
        return new Stock
        {
            Id = Guid.NewGuid(),
            ProductId = productId,
            Sku = sku,
            Quantity = initialQuantity,
            LowStockThreshold = lowStockThreshold,
            WarehouseLocation = warehouseLocation,
            LastUpdatedAt = now
        };
    }

    /// <summary>
    ///     Creates a soft reservation that expires in 15 minutes.
    ///     Used during checkout to hold stock temporarily.
    /// </summary>
    public StockReservation Reserve(Guid orderId, int quantity, TimeProvider? timeProvider = null)
    {
        if (quantity <= 0)
            throw new ArgumentException("Quantity must be positive", nameof(quantity));

        var tp = timeProvider ?? TimeProvider.System;

        // Clean up expired reservations first
        CleanupExpiredReservations(tp);

        // One live hold per (stock, order): a redelivered reserve (at-most-once
        // pipelines are not free — Wolverine redelivers after unknown success)
        // must not double-hold. Callers that want replay semantics check for
        // the existing reservation first and reuse its id.
        if (_reservations.Any(r => r.OrderId == orderId && ReservationExpiryPolicy.HoldsStock(r, tp.GetUtcNow().UtcDateTime)))
            throw new InvalidOperationException(
                $"Order {orderId} already holds a reservation for this stock.");

        var available = GetAvailableQuantity(tp);
        if (quantity > available)
            throw new InvalidOperationException(
                $"Insufficient stock. Available: {available}, Requested: {quantity}");

        var reservation = StockReservation.Create(Id, orderId, quantity, timeProvider: tp);
        _reservations.Add(reservation);
        LastUpdatedAt = tp.GetUtcNow().UtcDateTime;

        RaiseDomainEvent(new StockReservedDomainEvent(
            Id, ProductId, orderId, quantity, GetAvailableQuantity(tp)));

        if (GetAvailableQuantity(tp) <= LowStockThreshold)
            RaiseDomainEvent(new LowStockAlertDomainEvent(Id, ProductId, Sku, GetAvailableQuantity(tp)));

        return reservation;
    }

    /// <summary>
    ///     Confirms a reservation and deducts from actual stock.
    ///     Called after successful payment.
    /// </summary>
    public void ConfirmReservation(Guid reservationId, TimeProvider? timeProvider = null)
    {
        var tp = timeProvider ?? TimeProvider.System;
        var reservation = _reservations.FirstOrDefault(r => r.Id == reservationId);

        if (reservation is null)
            throw new InvalidOperationException($"Reservation {reservationId} not found");

        if (!ReservationExpiryPolicy.IsOpen(reservation))
            throw new InvalidOperationException($"Reservation is not active. Status: {reservation.Status}");

        // An Active soft reservation past its expiry no longer holds stock
        // (ReservationExpiryPolicy): the units may already have been
        // re-reserved by another order. Confirming it anyway would deduct
        // the same physical units twice and drive Quantity negative.
        // PendingPayment locks are exempt: their expiry is governed by the
        // stuck-payment cleanup, not the soft-reservation clock.
        if (ReservationExpiryPolicy.IsExpired(reservation, tp.GetUtcNow().UtcDateTime))
        {
            reservation.Expire(tp);
            RaiseDomainEvent(new ReservationExpiredDomainEvent(
                Id, ProductId, reservation.OrderId, reservation.Quantity));
            throw new InvalidOperationException(
                $"Reservation {reservationId} expired at {reservation.ExpiresAt:O} and can no longer be confirmed.");
        }

        reservation.Confirm(tp);
        Quantity -= reservation.Quantity;
        LastUpdatedAt = tp.GetUtcNow().UtcDateTime;

        RaiseDomainEvent(new StockDeductedDomainEvent(
            Id, ProductId, reservation.OrderId, reservation.Quantity, Quantity));
    }

    /// <summary>
    ///     Releases a reservation back to available stock.
    ///     Called when order is cancelled or reservation expires.
    /// </summary>
    public void ReleaseReservation(Guid reservationId, TimeProvider? timeProvider = null)
    {
        var tp = timeProvider ?? TimeProvider.System;
        var reservation = _reservations.FirstOrDefault(r => r.Id == reservationId);

        if (reservation is null)
            return;

        // Releasing is only meaningful while the reservation still holds
        // stock. Releasing a Confirmed reservation previously flipped it to
        // Released (erasing the deduction audit trail without returning the
        // units), and re-releasing a terminal reservation re-raised
        // StockReleased, letting compensations double-count. Terminal
        // states are a no-op so saga compensation stays idempotent.
        if (reservation.Status is ReservationStatus.Confirmed
            or ReservationStatus.Released
            or ReservationStatus.Expired)
            return;

        reservation.Release(tp);
        LastUpdatedAt = tp.GetUtcNow().UtcDateTime;

        RaiseDomainEvent(new StockReleasedDomainEvent(
            Id, ProductId, reservation.OrderId, reservation.Quantity, GetAvailableQuantity(tp)));
    }

    /// <summary>
    ///     Returns the units of a CONFIRMED reservation to stock: the order was
    ///     paid (stock deducted) and then cancelled or returned. Only a
    ///     Confirmed reservation is restocked, and never more than its units; any
    ///     other status is a no-op, so compensation retries cannot inflate stock.
    /// </summary>
    /// <param name="reservationId">The reservation whose units came back.</param>
    /// <param name="reason">Why, for the stock history.</param>
    /// <param name="units">How many came back; all that are left when null.</param>
    /// <param name="timeProvider">Clock, for tests.</param>
    /// <returns>How many units were returned.</returns>
    public int RestockConfirmedReservation(
        Guid reservationId, string reason, int? units = null, TimeProvider? timeProvider = null)
    {
        var tp = timeProvider ?? TimeProvider.System;
        var reservation = _reservations.FirstOrDefault(r => r.Id == reservationId);

        var left = reservation?.RestockableQuantity ?? 0;
        var returned = Math.Min(units ?? left, left);
        if (reservation is null || returned <= 0)
            return 0;

        reservation.Restock(returned, tp);
        Quantity = checked(Quantity + returned);
        LastUpdatedAt = tp.GetUtcNow().UtcDateTime;

        RaiseDomainEvent(new StockAddedDomainEvent(Id, ProductId, returned, Quantity, reason));
        return returned;
    }

    /// <summary>
    ///     Promotes a soft reservation to a pending-payment lock to protect it from cleanup.
    /// </summary>
    public void LockReservationForPayment(Guid reservationId, TimeSpan? safetyBuffer = null, TimeProvider? timeProvider = null)
    {
        var tp = timeProvider ?? TimeProvider.System;
        var reservation = _reservations.FirstOrDefault(r => r.Id == reservationId);

        if (reservation is null)
            throw new InvalidOperationException($"Reservation {reservationId} not found");

        if (reservation.Status != ReservationStatus.Active)
            throw new InvalidOperationException($"Reservation cannot be locked from status {reservation.Status}");

        // Locking an already-expired soft reservation would resurrect a hold
        // the availability calculation has already given away (see
        // ConfirmReservation). Expire it and fail so the saga compensates
        // instead of charging against stock it no longer holds.
        if (ReservationExpiryPolicy.IsExpired(reservation, tp.GetUtcNow().UtcDateTime))
        {
            reservation.Expire(tp);
            RaiseDomainEvent(new ReservationExpiredDomainEvent(
                Id, ProductId, reservation.OrderId, reservation.Quantity));
            throw new InvalidOperationException(
                $"Reservation {reservationId} expired at {reservation.ExpiresAt:O} and can no longer be locked for payment.");
        }

        reservation.MarkAsPendingPayment(safetyBuffer ?? StockReservation.DefaultPaymentSafetyBuffer, tp);
        LastUpdatedAt = tp.GetUtcNow().UtcDateTime;
    }

    /// <summary>
    ///     Adds stock (receiving inventory).
    /// </summary>
    public void AddStock(int quantity, string? reason = null, TimeProvider? timeProvider = null)
    {
        if (quantity <= 0)
            throw new ArgumentException("Quantity must be positive", nameof(quantity));

        var tp = timeProvider ?? TimeProvider.System;
        Quantity = checked(Quantity + quantity);
        LastUpdatedAt = tp.GetUtcNow().UtcDateTime;

        RaiseDomainEvent(new StockAddedDomainEvent(Id, ProductId, quantity, Quantity, reason));
    }

    /// <summary>
    ///     Removes stock directly (adjustments, damage, etc.).
    /// </summary>
    public void RemoveStock(int quantity, string reason, TimeProvider? timeProvider = null)
    {
        if (quantity <= 0)
            throw new ArgumentException("Quantity must be positive", nameof(quantity));

        var tp = timeProvider ?? TimeProvider.System;
        var available = GetAvailableQuantity(tp);
        if (quantity > available)
            throw new InvalidOperationException($"Cannot remove more than available. Available: {available}");

        Quantity -= quantity;
        LastUpdatedAt = tp.GetUtcNow().UtcDateTime;

        RaiseDomainEvent(new StockRemovedDomainEvent(Id, ProductId, quantity, Quantity, reason));
    }

    public void UpdateLowStockThreshold(int threshold)
    {
        if (threshold < 0)
            throw new ArgumentOutOfRangeException(nameof(threshold), "Threshold cannot be negative.");
        LowStockThreshold = threshold;
    }

    /// <summary>
    ///     Cleans up expired reservations using the specified time provider.
    /// </summary>
    public void CleanupExpiredReservations(TimeProvider? timeProvider = null)
    {
        var now = (timeProvider ?? TimeProvider.System).GetUtcNow().UtcDateTime;
        var expired = _reservations
            .Where(r => ReservationExpiryPolicy.IsExpired(r, now))
            .ToList();

        foreach (var reservation in expired)
        {
            reservation.Expire(timeProvider);
            RaiseDomainEvent(new ReservationExpiredDomainEvent(
                Id, ProductId, reservation.OrderId, reservation.Quantity));
        }
    }
}
