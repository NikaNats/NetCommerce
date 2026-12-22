#region

using System.Diagnostics.CodeAnalysis;
using System.Globalization;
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

    // Every value is HTML-encoded: the customer name comes from the identity token or the
    // shipping form, and an unencoded "<a href=...>" in it was rendered as live markup in our
    // own branded email.
    private static string RenderOrderConfirmation(object model)
    {
        var texts = OrderEmailTexts.For(Read("Language")?.ToString());
        string name = Encode(Read("CustomerName")?.ToString(), texts.DefaultName);
        string number = Encode(Read("OrderNumber")?.ToString(), "N/A");
        string total = Encode(FormatAmount(Read("TotalAmount") as decimal? ?? 0m, Read("Currency")?.ToString() ?? "GEL"), string.Empty);

        return Page(texts, texts.ReceivedTitle,
            $"""
             <h1>{texts.ReceivedHeadline(name)}</h1>
             <p>{texts.ReceivedMessage(number)}</p>
             <div style='background-color: #f0f0f0; padding: 15px; margin: 20px 0;'>
             <p><strong>{texts.OrderNumberLabel}</strong> {number}</p>
             <p><strong>{texts.TotalLabel}</strong> {total}</p>
             </div>
             """);

        object? Read(string property) => model.GetType().GetProperty(property)?.GetValue(model);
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
