using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace NetCommerce.Ordering.Infrastructure.Notifications;

/// <summary>
///     The company behind the shop, bound from <c>Shop</c> (e.g. <c>Shop__LegalName</c>). The law
///     requires these details before and after an order, so the site and the order emails show them.
/// </summary>
public sealed class SellerOptions
{
    public const string SectionName = "Shop";

    public string LegalName { get; set; } = string.Empty;

    /// <summary>The number in the register of companies (საიდენტიფიკაციო კოდი).</summary>
    public string IdentificationNumber { get; set; } = string.Empty;

    public string Address { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public string Phone { get; set; } = string.Empty;

    /// <summary>Address of the storefront, for the links in emails.</summary>
    public string WebsiteUrl { get; set; } = string.Empty;
}

/// <summary>A shop that hides who it is breaks the law, so Production does not start without the details.</summary>
public sealed class SellerOptionsValidator(IHostEnvironment environment) : IValidateOptions<SellerOptions>
{
    public ValidateOptionsResult Validate(string? name, SellerOptions options)
    {
        if (!environment.IsProduction() && !environment.IsStaging())
            return ValidateOptionsResult.Success;

        (string Name, string Value)[] required =
        [
            (nameof(options.LegalName), options.LegalName),
            (nameof(options.IdentificationNumber), options.IdentificationNumber),
            (nameof(options.Address), options.Address),
            (nameof(options.Email), options.Email),
            (nameof(options.Phone), options.Phone)
        ];
        var failures = required
            .Where(setting => string.IsNullOrWhiteSpace(setting.Value))
            .Select(setting => $"{SellerOptions.SectionName}:{setting.Name} is required: the law obliges the shop to say who sells.")
            .ToList();

        if (!Uri.TryCreate(options.WebsiteUrl, UriKind.Absolute, out var website) || website.Scheme != Uri.UriSchemeHttps)
            failures.Add($"{SellerOptions.SectionName}:{nameof(options.WebsiteUrl)} must be the https address of the storefront.");

        return failures.Count > 0 ? ValidateOptionsResult.Fail(failures) : ValidateOptionsResult.Success;
    }
}
