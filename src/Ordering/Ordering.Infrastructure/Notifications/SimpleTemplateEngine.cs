#region

using System.Diagnostics.CodeAnalysis;
using System.Globalization;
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
            OrderConfirmationModel.TemplateName => RenderOrderConfirmation((OrderConfirmationModel)model),
            OrderEmailModel.TemplateName => RenderOrderLifecycle((OrderEmailModel)model),
            _ => throw new ArgumentException($"Unknown template: {templateName}", nameof(templateName))
        };

        return Task.FromResult(html);
    }

    // Every value is HTML-encoded: the customer name comes from the identity token or the
    // shipping form, and an unencoded "<a href=...>" in it was rendered as live markup in our
    // own branded email.
    private static string RenderOrderConfirmation(OrderConfirmationModel model)
    {
        var texts = OrderEmailTexts.For(model.Language);
        var confirmation = texts.Confirmation;
        var seller = model.Seller;
        string name = Encode(model.CustomerName, texts.DefaultName);
        string number = Encode(model.OrderNumber, "N/A");
        string Amount(decimal amount) => Encode(FormatAmount(amount, model.Currency), string.Empty);

        var rows = new StringBuilder();
        foreach (var line in model.Lines)
            rows.Append(Row($"{Encode(line.Title, string.Empty)} &times; {line.Quantity}", Amount(line.Amount)));
        rows.Append(Row(confirmation.Delivery, model.ShippingAmount > 0 ? Amount(model.ShippingAmount) : confirmation.Free));
        rows.Append(Row($"<strong>{texts.TotalLabel}</strong>", $"<strong>{Amount(model.TotalAmount)}</strong>"));
        if (model.TaxAmount > 0)
            rows.Append(Row(confirmation.VatPart, Amount(model.TaxAmount)));

        string sellerName = Encode(seller.LegalName, string.Empty);
        string sellerAddress = Encode(seller.Address, string.Empty);
        string sellerEmail = Encode(seller.Email, string.Empty);
        string formFields = string.Concat(confirmation.FormFields.Select(field => $"<br/>{field} ____________________"));

        return Page(texts, texts.ReceivedTitle,
            $"""
             <h1>{texts.ReceivedHeadline(name)}</h1>
             <p>{texts.ReceivedMessage(number)}</p>
             <p><strong>{texts.OrderNumberLabel}</strong> {number}</p>
             <h2>{confirmation.Items}</h2>
             <table style='border-collapse: collapse; background-color: #f0f0f0;'>
             {rows}
             </table>
             <p><strong>{confirmation.DeliveryAddress}</strong> {Encode(model.DeliveryAddress, string.Empty)}</p>
             <p>{confirmation.Terms} {confirmation.Payment}</p>
             <h2>{confirmation.WithdrawalTitle}</h2>
             <p>{confirmation.Withdrawal}</p>
             <h3>{confirmation.FormTitle}</h3>
             <p>{confirmation.FormTo} {sellerName}, {sellerAddress}, {sellerEmail}
             <br/>{confirmation.FormStatement}
             <br/>{texts.OrderNumberLabel} {number}{formFields}</p>
             <h2>{confirmation.SellerTitle}</h2>
             <p>{sellerName}
             <br/>{confirmation.IdentificationNumber} {Encode(seller.IdentificationNumber, string.Empty)}
             <br/>{sellerAddress}
             <br/>{sellerEmail}
             <br/>{Encode(seller.Phone, string.Empty)}</p>
             {Links(seller.WebsiteUrl, confirmation)}
             """);

        static string Row(string label, string value) =>
            $"<tr><td style='padding: 6px 12px;'>{label}</td><td style='padding: 6px 12px; text-align: right;'>{value}</td></tr>";
    }

    private static string Links(string websiteUrl, ConfirmationTexts texts)
    {
        if (string.IsNullOrWhiteSpace(websiteUrl))
            return string.Empty;

        string site = Encode(websiteUrl.TrimEnd('/'), string.Empty);
        return $"""<p><a href="{site}/legal/terms">{texts.TermsPage}</a><br/><a href="{site}/legal/returns">{texts.ReturnsPage}</a></p>""";
    }

    private static string RenderOrderLifecycle(OrderEmailModel model)
    {
        var texts = OrderEmailTexts.For(model.Language);
        string name = Encode(model.CustomerName, texts.DefaultName);
        string number = Encode(model.OrderNumber, "N/A");
        string detail = Encode(model.Detail, string.Empty);
        string amount = Encode(FormatAmount(model.TotalAmount, model.Currency), string.Empty);
        string headline = texts.Headline(model.Kind);

        bool hasReason = detail.Length > 0
            && model.Kind is (OrderEmailKind.Cancelled or OrderEmailKind.Refunded);
        string reason = hasReason ? $"<br/>{texts.ReasonLabel} {detail}" : string.Empty;

        return Page(texts, headline,
            $"""
             <h1>{headline}</h1>
             <p>{texts.Greeting(name)}</p>
             <p>{texts.Message(model.Kind, number, amount, detail)}{reason}</p>
             """);
    }

    private static string Page(OrderEmailTexts texts, string title, string content) =>
        $"""
         <!DOCTYPE html>
         <html lang="{texts.Language}">
         <head><meta charset="utf-8"><title>{title}</title></head>
         <body style='font-family: Arial, sans-serif; padding: 20px;'>
         {content}
         <p>{texts.Questions}</p>
         <p style='color: #666; font-size: 12px; margin-top: 30px;'>{texts.Automated}</p>
         </body>
         </html>
         """;

    private static string FormatAmount(decimal amount, string currency) =>
        $"{amount.ToString("N2", CultureInfo.InvariantCulture)} {currency}";

    private static string Encode(string? value, string fallback) =>
        HtmlEncoder.Default.Encode(string.IsNullOrWhiteSpace(value) ? fallback : value);
}
