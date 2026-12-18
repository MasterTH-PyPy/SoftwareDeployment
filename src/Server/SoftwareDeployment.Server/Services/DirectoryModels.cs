using SoftwareDeployment.Shared;

namespace SoftwareDeployment.Server.Services;

/// <summary>An Active Directory principal that can be the target of an assignment.</summary>
public sealed record DirectoryPrincipal(
    string Sid,
    string SamAccountName,
    string DisplayName,
    string DistinguishedName,
    AssignmentTargetType Kind);

/// <summary>An AD computer account, as listed for agent push target selection.</summary>
public sealed record DirectoryComputer(
    string Name,
    string? DnsHostName,
    string? OperatingSystem,
    string DistinguishedName,
    DateTime? LastLogonUtc,
    bool Enabled)
{
    /// <summary>Host to connect to: the FQDN when known, else the computer name.</summary>
    public string Host => string.IsNullOrWhiteSpace(DnsHostName) ? Name : DnsHostName;

    /// <summary>Readable parent OU path, outermost first, e.g. "Clients/Rathaus".</summary>
    public string Container
    {
        get
        {
            // Split the DN on unescaped commas, drop the computer's own RDN and the DC= parts.
            var parts = new List<string>();
            var current = new System.Text.StringBuilder();
            for (int i = 0; i < DistinguishedName.Length; i++)
            {
                char ch = DistinguishedName[i];
                if (ch == '\\' && i + 1 < DistinguishedName.Length)
                {
                    current.Append(DistinguishedName[++i]);
                    continue;
                }
                if (ch == ',')
                {
                    parts.Add(current.ToString().Trim());
                    current.Clear();
                    continue;
                }
                current.Append(ch);
            }
            if (current.Length > 0) parts.Add(current.ToString().Trim());

            IEnumerable<string> containers = parts
                .Skip(1)
                .Where(p => !p.StartsWith("DC=", StringComparison.OrdinalIgnoreCase))
                .Select(p => p.Contains('=') ? p[(p.IndexOf('=') + 1)..] : p)
                .Reverse();
            return string.Join("/", containers);
        }
    }
}

/// <summary>Result of probing the directory the server is joined to.</summary>
public sealed record DomainInfo(
    bool Connected,
    string Name,
    string? DnsName,
    string? Error);
