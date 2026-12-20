#region

using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Encodings.Web;
using NetCommerce.Kernel.Application.Notifications;

#endregion

namespace NetCommerce.Ordering.Infrastructure.Notifications;

/// <summary>
///     Simple template engine using string interpolation.
///     Production systems should use RazorTemplateEngine or ScribanTemplateEngine for complex templates.
/// </summary>
[UnconditionalSuppressMessage("AOT", "IL2026:RequiresUnreferencedCode",
    Justification = "Template model types are known at compile time. All callers pass concrete types with public properties preserved.")]
[UnconditionalSuppressMessage("AOT", "IL3050:RequiresDynamicCode",
    Justification = "Template rendering uses basic reflection on known model types. No dynamic code generation involved.")]
public class SimpleTemplateEngine : ITemplateEngine
{
    public Task<string> RenderAsync(string templateName, object model, CancellationToken cancellationToken = default)
    {
        string html = templateName switch
        {
            "OrderConfirmation" => RenderOrderConfirmation(model),
            OrderEmailModel.TemplateName => RenderOrderLifecycle((OrderEmailModel)model),
            _ => throw new ArgumentException($"Unknown template: {templateName}", nameof(templateName))
        };

        return Task.FromResult(html);
    }

    private static string RenderOrderConfirmation(object model)
    {
        PropertyInfo[] props = model.GetType().GetProperties();
        // Every value is HTML-encoded: the customer name comes from the identity
        // token / shipping form, and an unencoded "<a href=...>" in it was
        // rendered as live markup in our own branded email.
        string customerName = Encode(props.First(p => p.Name == "CustomerName").GetValue(model)?.ToString(), "Customer");
        string orderNumber = Encode(props.First(p => p.Name == "OrderNumber").GetValue(model)?.ToString(), "N/A");
        string orderId = Encode(props.First(p => p.Name == "OrderId").GetValue(model)?.ToString(), Guid.Empty.ToString());
        object? totalAmount = props.First(p => p.Name == "TotalAmount").GetValue(model);
        string currency = Encode(props.First(p => p.Name == "Currency").GetValue(model)?.ToString(), "GEL");

        // Format amount using invariant culture for consistency
        string formattedAmount = totalAmount != null
            ? ((decimal)totalAmount).ToString("N2", CultureInfo.InvariantCulture)
            : "0.00";

        var sb = new StringBuilder();
        sb.AppendLine("<!DOCTYPE html>");
        sb.AppendLine("<html>");
        sb.AppendLine("<head><title>Order Received</title></head>");
        sb.AppendLine("<body style='font-family: Arial, sans-serif; padding: 20px;'>");
        sb.AppendLine(CultureInfo.InvariantCulture, $"<h1>Thank you for your order, {customerName}!</h1>");
        // "Received", not "confirmed": at this point the card has only been
        // authorised for a later charge, stock is not yet reserved, and the
        // customer can still cancel for a few minutes.
        sb.AppendLine(CultureInfo.InvariantCulture, $"<p>We have received your order <strong>{orderNumber}</strong>. We will email you again once the payment has gone through.</p>");
        sb.AppendLine("<div style='background-color: #f0f0f0; padding: 15px; margin: 20px 0;'>");
        sb.AppendLine(CultureInfo.InvariantCulture, $"<p><strong>Order ID:</strong> {orderId}</p>");
        sb.AppendLine(CultureInfo.InvariantCulture, $"<p><strong>Order Number:</strong> {orderNumber}</p>");
        sb.AppendLine(CultureInfo.InvariantCulture, $"<p><strong>Total Amount:</strong> {formattedAmount} {currency}</p>");
        sb.AppendLine("</div>");
        sb.AppendLine("<p>If you have any questions, please contact our support team.</p>");
        sb.AppendLine(
            "<p style='color: #666; font-size: 12px; margin-top: 30px;'>This is an automated message from NetCommerce. Please do not reply.</p>");
        sb.AppendLine("</body>");
        sb.AppendLine("</html>");

        return sb.ToString();
    }

    private static string Encode(string? value, string fallback) =>
        HtmlEncoder.Default.Encode(string.IsNullOrWhiteSpace(value) ? fallback : value);

    private static string RenderOrderLifecycle(OrderEmailModel model)
    {
        string name = Encode(model.CustomerName, "Customer");
        string number = Encode(model.OrderNumber, "N/A");
        string detail = Encode(model.Detail, string.Empty);
        string amount = Encode(
            model.TotalAmount.ToString("N2", CultureInfo.InvariantCulture) + " " + model.Currency, string.Empty);

        string headline = model.Kind switch
        {
            OrderEmailKind.PaymentConfirmed => "Payment received",
            OrderEmailKind.Shipped => "Your order is on its way",
            OrderEmailKind.Delivered => "Your order was delivered",
            OrderEmailKind.Cancelled => "Your order was cancelled",
            OrderEmailKind.Refunded => "Your order was refunded",
            _ => "Order update"
        };

        string message = model.Kind switch
        {
            OrderEmailKind.PaymentConfirmed =>
                $"We have charged <strong>{amount}</strong> for order <strong>{number}</strong>. We are preparing it for shipping now.",
            OrderEmailKind.Shipped => detail.Length > 0
                ? $"Order <strong>{number}</strong> has been handed to the courier. Tracking number: <strong>{detail}</strong>."
                : $"Order <strong>{number}</strong> has been handed to the courier.",
            OrderEmailKind.Delivered =>
                $"The courier reports that order <strong>{number}</strong> has been delivered.",
            OrderEmailKind.Cancelled =>
                $"Order <strong>{number}</strong> was cancelled. If you were charged, the money is returned to your card; banks usually show it within 5-10 business days."
                + (detail.Length > 0 ? $"<br/>Reason: {detail}" : string.Empty),
            OrderEmailKind.Refunded =>
                $"We have refunded order <strong>{number}</strong>. Banks usually show the refund within 5-10 business days."
                + (detail.Length > 0 ? $"<br/>Reason: {detail}" : string.Empty),
            _ => $"There is an update on order <strong>{number}</strong>."
        };

        var sb = new StringBuilder();
        sb.AppendLine("<!DOCTYPE html>");
        sb.AppendLine("<html>");
        sb.AppendLine(CultureInfo.InvariantCulture, $"<head><title>{headline}</title></head>");
        sb.AppendLine("<body style='font-family: Arial, sans-serif; padding: 20px;'>");
        sb.AppendLine(CultureInfo.InvariantCulture, $"<h1>{headline}</h1>");
        sb.AppendLine(CultureInfo.InvariantCulture, $"<p>Hello {name},</p>");
        sb.AppendLine(CultureInfo.InvariantCulture, $"<p>{message}</p>");
        sb.AppendLine("<p>If you have any questions, please contact our support team.</p>");
        sb.AppendLine(
            "<p style='color: #666; font-size: 12px; margin-top: 30px;'>This is an automated message from NetCommerce. Please do not reply.</p>");
        sb.AppendLine("</body>");
        sb.AppendLine("</html>");
        return sb.ToString();
    }
}
