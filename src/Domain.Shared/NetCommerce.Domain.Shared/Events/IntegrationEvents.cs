#nullable enable
using NetCommerce.Kernel.Application;

namespace NetCommerce.Domain.Shared.Events;

/// <summary>
///     An order was placed. Sends the confirmation email.
/// </summary>
public sealed record OrderPlacedIntegrationEvent(
    Guid OrderId,
    string OrderNumber,
    string CustomerEmail,
    string CustomerName,
    Money TotalAmount,
    string Language = "ka") : IntegrationEvent;

