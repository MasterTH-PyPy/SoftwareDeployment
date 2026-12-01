using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Extensions.Options;
using SoftwareDeployment.Server.Data;

namespace SoftwareDeployment.Server.Services;

public enum ClientCertificateMode
{
    /// <summary>No machine certificates (API key only) — previous behaviour.</summary>
    Off,

    /// <summary>Certificates are checked and bound when presented; once a client
    /// has a bound certificate it must keep presenting one.</summary>
    Optional,

    /// <summary>Every client API request needs a valid machine certificate.</summary>
    Required,
}

/// <summary>"ClientCertificates" section of appsettings.json.</summary>
public sealed class ClientCertificateOptions
{
    public const string SectionName = "ClientCertificates";

    public ClientCertificateMode Mode { get; set; } = ClientCertificateMode.Off;

    /// <summary>Optional allow-list of issuing CA thumbprints (intermediate or root).
    /// Empty = any CA trusted by the server's Windows certificate store.</summary>
    public string[] TrustedIssuerThumbprints { get; set; } = [];

    /// <summary>Check revocation (CRL/OCSP) of the client certificate chain.</summary>
    public bool CheckRevocation { get; set; } = true;
}

public sealed record CertificateCheck(bool Present, bool Valid, string? Thumbprint, string? Subject, DateTime? NotAfterUtc, string? Error)
{
    public static readonly CertificateCheck None = new(false, false, null, null, null, null);
}

/// <summary>
/// Validates the TLS client certificate of an agent request: time, purpose
/// (Client Authentication), chain to a trusted CA (optionally a specific one),
/// revocation, and that the certificate names the client's machine. Kestrel
/// accepts any certificate at the handshake; the decision is made here.
/// </summary>
public sealed class ClientCertificateValidator(IOptions<ClientCertificateOptions> options, ILogger<ClientCertificateValidator> logger)
{
    private const string ClientAuthOid = "1.3.6.1.5.5.7.3.2";

    public ClientCertificateOptions Options => options.Value;
    public bool Enabled => options.Value.Mode != ClientCertificateMode.Off;

    public async Task<CertificateCheck> CheckAsync(HttpContext http, string machineName, CancellationToken ct)
    {
        if (!Enabled) return CertificateCheck.None;

        X509Certificate2? cert = http.Connection.ClientCertificate
                                 ?? await http.Connection.GetClientCertificateAsync(ct);
        if (cert is null) return CertificateCheck.None;

        string? error = Validate(cert, machineName);
        if (error is not null)
            logger.LogWarning("Client-Zertifikat für {Machine} abgelehnt: {Error} ({Subject}, {Thumb})",
                machineName, error, cert.Subject, cert.Thumbprint);

        return new CertificateCheck(true, error is null, cert.Thumbprint, cert.Subject, cert.NotAfter.ToUniversalTime(), error);
    }

    private string? Validate(X509Certificate2 cert, string machineName)
    {
        DateTime now = DateTime.Now;
        if (now < cert.NotBefore || now >= cert.NotAfter)
            return "Zertifikat ist abgelaufen oder noch nicht gültig.";

        var eku = cert.Extensions.OfType<X509EnhancedKeyUsageExtension>().FirstOrDefault();
        if (eku is not null && !eku.EnhancedKeyUsages.Cast<Oid>().Any(o => o.Value == ClientAuthOid))
            return "Zertifikat ist nicht für Client-Authentifizierung ausgestellt.";

        if (!NamesOf(cert).Any(n => MatchesMachine(n, machineName)))
            return $"Zertifikat lautet nicht auf den Computer „{machineName}“.";

        using var chain = new X509Chain();
        chain.ChainPolicy.RevocationMode = Options.CheckRevocation ? X509RevocationMode.Online : X509RevocationMode.NoCheck;
        chain.ChainPolicy.RevocationFlag = X509RevocationFlag.ExcludeRoot;
        chain.ChainPolicy.ApplicationPolicy.Add(new Oid(ClientAuthOid));
        if (!chain.Build(cert))
        {
            string status = string.Join(", ", chain.ChainStatus.Select(s => s.Status.ToString()).Distinct());
            return $"Zertifikatskette ungültig ({status}).";
        }

        if (Options.TrustedIssuerThumbprints.Length > 0)
        {
            var allowed = Options.TrustedIssuerThumbprints
                .Select(t => t.Replace(" ", "").Trim())
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            bool issuerOk = chain.ChainElements.Cast<X509ChainElement>().Skip(1)
                .Any(e => allowed.Contains(e.Certificate.Thumbprint));
            if (!issuerOk) return "Zertifikat stammt nicht von einer zugelassenen Zertifizierungsstelle.";
        }

        return null;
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

    /// <summary>"PC01" matches "PC01" and "PC01.firma.local" (not "PC010").</summary>
    internal static bool MatchesMachine(string name, string machine)
        => !string.IsNullOrWhiteSpace(machine)
           && (name.Equals(machine, StringComparison.OrdinalIgnoreCase)
               || name.StartsWith(machine + ".", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Decides whether an authenticated (API-key) request is acceptable with respect
    /// to certificates and updates the client's bound certificate. Returns an error
    /// text when the request must be rejected.
    /// </summary>
    public string? Enforce(ClientEntity client, CertificateCheck cert, out bool changed)
    {
        changed = false;
        if (!Enabled) return null;

        bool bound = !string.IsNullOrEmpty(client.CertificateThumbprint);
        if (!cert.Present)
        {
            if (Options.Mode == ClientCertificateMode.Required) return "Maschinenzertifikat erforderlich.";
            if (bound) return "Für diesen Client ist ein Maschinenzertifikat hinterlegt, es wurde aber keines vorgelegt.";
            return null;
        }
        if (!cert.Valid) return cert.Error ?? "Maschinenzertifikat ungültig.";

        // Valid certificate for this machine: bind it (first use or renewal).
        if (!string.Equals(client.CertificateThumbprint, cert.Thumbprint, StringComparison.OrdinalIgnoreCase))
        {
            client.CertificateThumbprint = cert.Thumbprint;
            changed = true;
        }
        client.CertificateSubject = cert.Subject;
        client.CertificateNotAfterUtc = cert.NotAfterUtc;
        return null;
    }
}
