using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;

namespace SoftwareDeployment.Server.Services;

/// <summary>
/// Reads the SHA-256 fingerprint of the certificate this server actually serves on
/// HTTPS, by probing its own loopback endpoint. This reflects whatever Kestrel
/// presents (dev certificate, a configured certificate, ...) without having to know
/// how it was configured. The fingerprint is shown in the admin UI so it can be
/// pinned on the clients (install string / agent GUI). Cached after first read.
/// </summary>
public sealed class ServerTlsInfo(IServer server)
{
    private string? _cached;

    /// <summary>Uppercase hex SHA-256 fingerprint (no separators), or null if unavailable.</summary>
    public async Task<string?> GetFingerprintSha256Async(CancellationToken ct = default)
    {
        if (_cached is not null) return _cached;

        IServerAddressesFeature? feature = server.Features.Get<IServerAddressesFeature>();
        string? httpsAddr = feature?.Addresses.FirstOrDefault(
            a => a.StartsWith("https://", StringComparison.OrdinalIgnoreCase));
        if (httpsAddr is null) return null;

        int port = ExtractPort(httpsAddr);
        if (port <= 0) return null;

        try
        {
            using var tcp = new TcpClient();
            await tcp.ConnectAsync(ProbeAddress(httpsAddr), port, ct);
            await using var ssl = new SslStream(tcp.GetStream(), leaveInnerStreamOpen: false,
                userCertificateValidationCallback: (_, _, _, _) => true); // read-only probe over loopback
            await ssl.AuthenticateAsClientAsync(
                new SslClientAuthenticationOptions { TargetHost = "localhost" }, ct);
            if (ssl.RemoteCertificate is null) return null;

            // Identical computation to the client's CertPinning.Sha256.
            _cached = Convert.ToHexString(ssl.RemoteCertificate.GetCertHash(HashAlgorithmName.SHA256));
            return _cached;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Formats a plain hex fingerprint with colons for readability (AB:CD:...).</summary>
    public static string WithColons(string hex) =>
        hex.Length < 2
            ? hex
            : string.Join(':', Enumerable.Range(0, hex.Length / 2).Select(i => hex.Substring(i * 2, 2)));

    /// <summary>Loopback, unless the server listens on one specific address only.</summary>
    private static IPAddress ProbeAddress(string address)
        => Uri.TryCreate(address, UriKind.Absolute, out Uri? uri)
           && IPAddress.TryParse(uri.Host.Trim('[', ']'), out IPAddress? ip)
           && !ip.Equals(IPAddress.Any) && !ip.Equals(IPAddress.IPv6Any)
            ? ip
            : IPAddress.Loopback;

    private static int ExtractPort(string address)
    {
        // https://0.0.0.0:8443, https://localhost:7443, https://[::]:8443 ...
        int lastColon = address.LastIndexOf(':');
        if (lastColon < 0) return 443;
        string portPart = address[(lastColon + 1)..].TrimEnd('/');
        return int.TryParse(portPart, out int p) ? p : 443;
    }
}
