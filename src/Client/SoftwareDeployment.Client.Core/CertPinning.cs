using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace SoftwareDeployment.Client.Core;

/// <summary>
/// Server-certificate pinning by SHA-256 fingerprint. Lets the agent trust one
/// specific certificate (e.g. an internal or self-signed cert) in addition to the
/// normal OS trust store — without ever disabling TLS validation globally. A pin
/// only ever *adds* trust for exactly one certificate; everything else is still
/// validated the usual way.
/// </summary>
public static class CertPinning
{
    /// <summary>
    /// Normalizes a fingerprint for storage/comparison: keeps hex digits only
    /// (dropping colons, spaces, "sha256:" prefixes) and upper-cases them.
    /// Returns null for empty input.
    /// </summary>
    public static string? Normalize(string? fingerprint)
    {
        if (string.IsNullOrWhiteSpace(fingerprint)) return null;
        var sb = new System.Text.StringBuilder(fingerprint.Length);
        foreach (char c in fingerprint)
            if (Uri.IsHexDigit(c)) sb.Append(char.ToUpperInvariant(c));
        return sb.Length == 0 ? null : sb.ToString();
    }

    /// <summary>SHA-256 fingerprint of a certificate as uppercase hex without separators.</summary>
    public static string Sha256(X509Certificate certificate) =>
        Convert.ToHexString(certificate.GetCertHash(HashAlgorithmName.SHA256));
}
