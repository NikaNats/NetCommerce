namespace NetCommerce.Kernel.AspNetCore;

/// <summary>
/// Configuration options for RFC 9457 Problem Details responses.
/// </summary>
public sealed class ProblemDetailsOptions
{
    /// <summary>
    /// Gets or sets the base URI for problem type URIs.
    /// Should point to documentation explaining the errors.
    /// </summary>
    /// <example>
    /// Development: "http://localhost:5000/docs/problems"
    /// Production: "https://docs.netcommerce.io/problems"
    /// </example>
    public string BaseUri { get; set; } = "https://netcommerce.io/problems";
}
