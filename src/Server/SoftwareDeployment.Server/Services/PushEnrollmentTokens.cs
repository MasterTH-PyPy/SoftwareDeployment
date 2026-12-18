using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;

namespace SoftwareDeployment.Server.Services;

/// <summary>
/// One-time enrollment tokens for the agent push, so the real enrollment key never
/// leaves the server during a push. The push has to hand the installer a secret via
/// a script on the target, which travels over SMB (not necessarily encrypted) and
/// sits briefly on the target's disk. A token is therefore random, bound to the
/// target PC's name, valid for a limited time and consumed by the first successful
/// registration — read off the wire it is worthless.
/// Tokens live in memory only: they are needed for minutes, and a server restart
/// during a push fails that push anyway.
/// </summary>
public sealed class PushEnrollmentTokens
{
    public const string Prefix = "PUSH-";

    /// <summary>Long enough for an agent to retry a registration that failed at install
    /// time (e.g. machine certificate not enrolled yet), short enough to be useless later.</summary>
    private static readonly TimeSpan Lifetime = TimeSpan.FromHours(2);

    private readonly ConcurrentDictionary<string, Entry> _tokens = new(StringComparer.Ordinal);

    private sealed record Entry(string? MachineName, DateTime ExpiresUtc);

    /// <summary>Issues a token for <paramref name="targetHost"/> (bound to its short name;
    /// for an IP address target only single use and expiry apply).</summary>
    public string Issue(string targetHost)
    {
        Purge();
        string token = Prefix + Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
        string? machine = IPAddress.TryParse(targetHost.Trim(), out _) ? null : AgentPushService.ShortName(targetHost);
        _tokens[token] = new Entry(machine, DateTime.UtcNow + Lifetime);
        return token;
    }

    /// <summary>True if <paramref name="token"/> is a live push token issued for this machine.
    /// Does not consume it; call <see cref="Consume"/> after the registration succeeded.</summary>
    public bool IsValid(string? token, string? machineName)
    {
        if (string.IsNullOrWhiteSpace(token)) return false;
        string t = token.Trim();
        if (!t.StartsWith(Prefix, StringComparison.Ordinal) || !_tokens.TryGetValue(t, out Entry? entry))
            return false;

        if (entry.ExpiresUtc < DateTime.UtcNow)
        {
            _tokens.TryRemove(t, out _);
            return false;
        }

        return entry.MachineName is null
               || string.Equals(entry.MachineName, AgentPushService.ShortName(machineName ?? string.Empty),
                                StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Invalidates a token after use (successful registration).</summary>
    public void Consume(string? token)
    {
        if (!string.IsNullOrWhiteSpace(token)) _tokens.TryRemove(token.Trim(), out _);
    }

    /// <summary>Invalidates a token that will not be used (push failed).</summary>
    public void Revoke(string token) => _tokens.TryRemove(token, out _);

    private void Purge()
    {
        DateTime now = DateTime.UtcNow;
        foreach (KeyValuePair<string, Entry> kv in _tokens)
        {
            if (kv.Value.ExpiresUtc < now) _tokens.TryRemove(kv.Key, out _);
        }
    }
}
