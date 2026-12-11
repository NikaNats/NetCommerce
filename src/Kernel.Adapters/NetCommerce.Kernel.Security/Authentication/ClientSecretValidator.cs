#nullable enable
using System.Security.Cryptography;
using System.Text;

namespace NetCommerce.Kernel.Security.Authentication;

/// <summary>
///     Validates caller-supplied client secrets against the configured confidential
///     client secret (constant-time). Used by the BFF token endpoint's
///     client_credentials branch, which mints tokens with server-side credentials —
///     callers must prove possession of the same secret.
/// </summary>
public static class ClientSecretValidator
{
    /// <summary>
    ///     Returns true only when a non-empty configured secret exists and the
    ///     provided secret matches it in constant time. Fails closed when the
    ///     configured secret is missing (misconfiguration must never mint tokens).
    /// </summary>
    public static bool IsValid(string? provided, string? expected)
    {
        if (string.IsNullOrEmpty(expected) || string.IsNullOrEmpty(provided))
            return false;

        // Hash both sides first so FixedTimeEquals always compares equal-length
        // buffers (length itself leaks nothing via timing).
        var providedHash = SHA256.HashData(Encoding.UTF8.GetBytes(provided));
        var expectedHash = SHA256.HashData(Encoding.UTF8.GetBytes(expected));
        return CryptographicOperations.FixedTimeEquals(providedHash, expectedHash);
    }
}
