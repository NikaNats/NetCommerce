#nullable enable
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace NetCommerce.Kernel.Security.Authorization;

/// <summary>
///     Whether administrators must sign in with a second factor, bound from
///     <c>Auth:AdminSecondFactor</c>.
/// </summary>
public sealed class AdminSecondFactorOptions
{
    public const string SectionName = "Auth:AdminSecondFactor";

    /// <summary>On by default everywhere but Development and Testing; cannot be turned off in Production.</summary>
    public bool? Required { get; set; }

    /// <summary>
    ///     Values of the token's <c>amr</c> claim that prove a second factor. The identity
    ///     provider's sign-in flow must send one of them.
    /// </summary>
    public List<string> AcceptedMethods { get; set; } = [];

    internal static readonly string[] DefaultMethods = ["otp"];
}

/// <summary>Fills in the defaults of the environment and keeps the requirement on in Production.</summary>
public sealed class AdminSecondFactorOptionsSetup(IHostEnvironment environment)
    : IPostConfigureOptions<AdminSecondFactorOptions>, IValidateOptions<AdminSecondFactorOptions>
{
    public void PostConfigure(string? name, AdminSecondFactorOptions options)
    {
        options.Required ??= !environment.IsDevelopment() && !environment.IsEnvironment("Testing");
        if (options.AcceptedMethods.Count == 0)
            options.AcceptedMethods.AddRange(AdminSecondFactorOptions.DefaultMethods);
    }

    public ValidateOptionsResult Validate(string? name, AdminSecondFactorOptions options) =>
        options.Required is false && (environment.IsProduction() || environment.IsStaging())
            ? ValidateOptionsResult.Fail(
                $"{AdminSecondFactorOptions.SectionName}:Required cannot be false in Production/Staging: one stolen password would open every order and refund.")
            : ValidateOptionsResult.Success;
}
