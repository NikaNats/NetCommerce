using NetCommerce.Ordering.Domain.Orders;

namespace NetCommerce.Ordering.Infrastructure.Notifications;

/// <summary>
///     Everything the confirmation of a distance contract must contain
///     (Law of Georgia on the Protection of Consumer Rights, article 12.6).
/// </summary>
public sealed record OrderConfirmationModel(
    string OrderNumber,
    string CustomerName,
    IReadOnlyList<OrderConfirmationLine> Lines,
    decimal ShippingAmount,
    decimal TaxAmount,
    decimal TotalAmount,
    string Currency,
    string DeliveryAddress,
    SellerOptions Seller,
    string? Language = null)
{
    public const string TemplateName = "OrderConfirmation";

    public static OrderConfirmationModel For(Order order, string customerName, SellerOptions seller)
    {
        var address = order.ShippingAddress;
        string[] addressParts =
            [address.RecipientName, address.Street, address.City, address.State, address.PostalCode, address.Country];

        return new OrderConfirmationModel(
            order.OrderNumber,
            customerName,
            [.. order.Items.Select(i => new OrderConfirmationLine(i.AppliedTitle, i.Quantity, Order.LineCharge(i).Amount))],
            order.ShippingCost.Amount,
            order.TaxAmount,
            order.TotalAmount.Amount,
            order.TotalAmount.Currency,
            string.Join(", ", addressParts.Where(part => !string.IsNullOrWhiteSpace(part))),
            seller,
            order.Language);
    }
}

/// <param name="Title">The product as it was called when ordered.</param>
/// <param name="Quantity">Units ordered.</param>
/// <param name="Amount">What all the units cost together, discount and VAT included.</param>
public sealed record OrderConfirmationLine(string Title, int Quantity, decimal Amount);
