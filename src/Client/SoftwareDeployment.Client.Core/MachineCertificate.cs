using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace SoftwareDeployment.Client.Core;

/// <summary>
/// Finds the computer's own certificate for mutual TLS (mTLS): a certificate in
/// LocalMachine\My with a private key, the "Client Authentication" purpose and
/// the computer name as subject/DNS name — typically issued automatically by the
/// domain's certificate authority (AD CS auto-enrollment, "Computer" template).
/// The server only asks for it when mTLS is enabled; otherwise it is ignored.
/// </summary>
public static class MachineCertificate
{
    private const string ClientAuthOid = "1.3.6.1.5.5.7.3.2";
    private static readonly object Gate = new();
    private static X509Certificate2? _cached;
    private static DateTime _cachedAtUtc;

    /// <summary>The best matching machine certificate, or null (cached for 1 hour).</summary>
    public static X509Certificate2? Find()
    {
        lock (Gate)
        {
            if (DateTime.UtcNow - _cachedAtUtc < TimeSpan.FromHours(1)
                && (_cached is null || _cached.NotAfter > DateTime.Now))
                return _cached;
            _cached = Search();
            _cachedAtUtc = DateTime.UtcNow;
            return _cached;
        }
    }

    private static X509Certificate2? Search()
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            using var store = new X509Store(StoreName.My, StoreLocation.LocalMachine);
            store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);
            DateTime now = DateTime.Now;
            string machine = Environment.MachineName;

            return store.Certificates
                .Where(c => c.HasPrivateKey && c.NotBefore <= now && c.NotAfter > now)
                .Where(HasClientAuth)
                .Where(c => NamesOf(c).Any(n => MatchesMachine(n, machine)))
                .Where(CanUsePrivateKey) // e.g. the GUI running as a normal user cannot
                .OrderByDescending(c => c.NotAfter)
                .FirstOrDefault();
        }
        catch (Exception ex)
        {
            AgentLog.Warn("Maschinenzertifikat konnte nicht gelesen werden: " + ex.Message);
            return null;
        }
    }

    private static bool HasClientAuth(X509Certificate2 c)
    {
        var eku = c.Extensions.OfType<X509EnhancedKeyUsageExtension>().FirstOrDefault();
        if (eku is null) return true; // no EKU = any purpose
        foreach (Oid o in eku.EnhancedKeyUsages)
            if (o.Value == ClientAuthOid) return true;
        return false;
    }

    internal static IEnumerable<string> NamesOf(X509Certificate2 c)
    {
        string? cn = c.GetNameInfo(X509NameType.SimpleName, false);
        if (!string.IsNullOrWhiteSpace(cn)) yield return cn;
        var san = c.Extensions.OfType<X509SubjectAlternativeNameExtension>().FirstOrDefault();
        if (san is not null)
            foreach (string dns in san.EnumerateDnsNames())
                yield return dns;
    }

    internal static bool MatchesMachine(string name, string machine)
        => name.Equals(machine, StringComparison.OrdinalIgnoreCase)
           || name.StartsWith(machine + ".", StringComparison.OrdinalIgnoreCase);

    private static bool CanUsePrivateKey(X509Certificate2 c)
    {
        try
        {
            using AsymmetricAlgorithm? key = (AsymmetricAlgorithm?)c.GetRSAPrivateKey() ?? c.GetECDsaPrivateKey();
            return key is not null;
        }
        catch (CryptographicException)
        {
            return false;
        }
    }
}
