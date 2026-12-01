using System.Security.Cryptography;
using System.Text;
using SoftwareDeployment.Shared.Security;

namespace SoftwareDeployment.Server.Services;

/// <summary>Generates, hashes and verifies the opaque per-client API keys.</summary>
public static class ApiKeys
{
    private const string Sha256Prefix = "sha256:";

    /// <summary>A 256-bit URL-safe random secret.</summary>
    public static string Generate()
    {
        byte[] raw = RandomNumberGenerator.GetBytes(32);
        return Convert.ToBase64String(raw)
            .Replace('+', '-')
            .Replace('/', '_')
            .TrimEnd('=');
    }

    /// <summary>
    /// Hash for storage. The key is 256 bits of randomness, so a slow password hash
    /// (PBKDF2) adds no security but costs CPU on every client poll; a single
    /// SHA-256 is sufficient.
    /// </summary>
    public static string Hash(string apiKey)
        => Sha256Prefix + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(apiKey))).ToLowerInvariant();

    /// <summary>
    /// Constant-time verification. Also accepts the legacy PBKDF2 format; in that
    /// case <paramref name="needsUpgrade"/> is true and the caller should re-store
    /// the hash with <see cref="Hash"/>.
    /// </summary>
    public static bool Verify(string apiKey, string? stored, out bool needsUpgrade)
    {
        needsUpgrade = false;
        if (string.IsNullOrEmpty(apiKey) || string.IsNullOrEmpty(stored)) return false;

        if (stored.StartsWith(Sha256Prefix, StringComparison.Ordinal))
        {
            byte[] expected = Encoding.ASCII.GetBytes(stored);
            byte[] actual = Encoding.ASCII.GetBytes(Hash(apiKey));
            return CryptographicOperations.FixedTimeEquals(actual, expected);
        }

        bool ok = PasswordHasher.Verify(apiKey, stored);
        needsUpgrade = ok;
        return ok;
    }
}
