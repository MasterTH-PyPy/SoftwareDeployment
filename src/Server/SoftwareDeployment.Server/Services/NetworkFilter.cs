using System.Net;
using System.Net.Sockets;
using Microsoft.EntityFrameworkCore;
using SoftwareDeployment.Server.Data;

namespace SoftwareDeployment.Server.Services;

/// <summary>An address range such as 10.1.0.0/16, or a single address.</summary>
public sealed record IpRange(byte[] Network, int PrefixLength)
{
    public static bool TryParse(string text, out IpRange? range)
    {
        range = null;
        string[] parts = text.Trim().Split('/');
        if (parts.Length > 2 || !IPAddress.TryParse(parts[0], out IPAddress? ip)) return false;
        // IPAddress accepts shorthand like "10.1" (= 10.0.0.1), which is never meant here.
        if (ip.AddressFamily == AddressFamily.InterNetwork && parts[0].Count(c => c == '.') != 3) return false;
        if (ip.IsIPv4MappedToIPv6) return false;

        byte[] bytes = ip.GetAddressBytes();
        int prefix = bytes.Length * 8;
        if (parts.Length == 2 && (!int.TryParse(parts[1], System.Globalization.NumberStyles.None, null, out prefix)
                                  || prefix > bytes.Length * 8)) return false;
        range = new IpRange(bytes, prefix);
        return true;
    }

    public bool Contains(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        byte[] a = address.GetAddressBytes();
        if (a.Length != Network.Length) return false;
        int full = PrefixLength / 8, rest = PrefixLength % 8;
        if (!a.AsSpan(0, full).SequenceEqual(Network.AsSpan(0, full))) return false;
        return rest == 0 || (a[full] >> (8 - rest)) == (Network[full] >> (8 - rest));
    }
}

/// <summary>
/// Restricts which IP addresses may use the client API and the web interface (two
/// separate lists, empty = everyone). The server itself is always allowed, so an admin
/// can never be locked out completely; the server console can clear both lists.
/// </summary>
public sealed class NetworkFilter(IDbContextFactory<DeploymentDbContext> dbFactory)
{
    // Short cache: a reset through the server console takes effect without a restart.
    private static readonly TimeSpan CacheTime = TimeSpan.FromSeconds(15);

    private sealed record Rules(List<IpRange>? Clients, List<IpRange>? Admins, DateTime LoadedUtc);
    private volatile Rules? _rules;

    public void Invalidate() => _rules = null;

    public async ValueTask<bool> IsAllowedAsync(
        IPAddress? remote, IPAddress? local, bool clientApi, CancellationToken ct = default)
    {
        Rules rules = await GetAsync(ct);
        List<IpRange>? list = clientApi ? rules.Clients : rules.Admins;
        if (list is null) return true;
        if (remote is null) return false;
        return IPAddress.IsLoopback(remote) || remote.Equals(local) || list.Any(r => r.Contains(remote));
    }

    private async Task<Rules> GetAsync(CancellationToken ct)
    {
        Rules? r = _rules;
        if (r is not null && DateTime.UtcNow - r.LoadedUtc < CacheTime) return r;

        await using DeploymentDbContext db = await dbFactory.CreateDbContextAsync(ct);
        var s = await db.Settings.AsNoTracking()
            .Select(x => new { x.AllowedClientNetworks, x.AllowedAdminNetworks }).FirstOrDefaultAsync(ct);
        r = new Rules(ToRules(s?.AllowedClientNetworks), ToRules(s?.AllowedAdminNetworks), DateTime.UtcNow);
        _rules = r;
        return r;
    }

    /// <summary>null = no restriction. A list without a single valid entry blocks
    /// everyone except the server itself rather than silently opening up.</summary>
    private static List<IpRange>? ToRules(string? text)
        => string.IsNullOrWhiteSpace(text) ? null : Parse(text).Ranges;

    /// <summary>Entries separated by line breaks, commas, semicolons or spaces.</summary>
    public static (List<IpRange> Ranges, List<string> Invalid) Parse(string? text)
    {
        var ranges = new List<IpRange>();
        var invalid = new List<string>();
        foreach (string part in (text ?? "").Split(new[] { '\r', '\n', ',', ';', ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries))
        {
            if (IpRange.TryParse(part, out IpRange? range)) ranges.Add(range!);
            else invalid.Add(part);
        }
        return (ranges, invalid);
    }
}
