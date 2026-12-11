#nullable enable
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace NetCommerce.Kernel.Security.Authentication;

/// <summary>
///     Fail-fast validation for <see cref="RealtimeHubOptions" />.
///     A missing/short signing key would silently disable hub authentication
///     (tokens could be forged with an empty/known key), so Production/Staging
///     refuse to start without a proper one. Development ships a marked dev-only
///     key in appsettings.Development.json; Testing injects its own.
/// </summary>
public sealed class RealtimeHubOptionsValidator(
    IHostEnvironment environment,
    ILogger<RealtimeHubOptionsValidator> logger) : IValidateOptions<RealtimeHubOptions>
{
    /// <summary>Minimum accepted signing-key length (256-bit HMAC secret).</summary>
    public const int MinimumKeyLength = 32;

    public ValidateOptionsResult Validate(string? name, RealtimeHubOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.SigningKey) || options.SigningKey.Length < MinimumKeyLength)
        {
            if (environment.IsProduction() || environment.IsStaging())
            {
                logger.LogCritical(
                    "FATAL: RealtimeHub:SigningKey must be configured (minimum {Minimum} characters) in {Environment}. " +
                    "The realtime hub cannot authenticate BFF-minted tokens without it.",
                    MinimumKeyLength,
                    environment.EnvironmentName);

                return ValidateOptionsResult.Fail(
                    $"RealtimeHub:SigningKey (minimum {MinimumKeyLength} characters) must be configured in Production/Staging.");
            }

            logger.LogWarning(
                "RealtimeHub:SigningKey is missing/short in {Environment}; hub tokens will fail validation until configured.",
                environment.EnvironmentName);
        }

        return ValidateOptionsResult.Success;
    }
}
