namespace NetCommerce.Ordering.Domain.Orders;

/// <summary>Languages the shop writes to customers in.</summary>
public static class OrderLanguage
{
    public const string Georgian = "ka";
    public const string English = "en";
    public const string Default = Georgian;

    public static string Normalize(string? language) =>
        string.Equals(language?.Trim(), English, StringComparison.OrdinalIgnoreCase) ? English : Default;
}
