using System.Collections.Concurrent;

namespace SoftwareDeployment.Server.Api;

/// <summary>
/// Simple in-memory login throttling: after too many failures from one source,
/// logins are locked for a cooldown. Mitigates admin-password brute force.
/// </summary>
public static class LoginThrottle
{
    private const int MaxFailures = 5;
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan Lockout = TimeSpan.FromMinutes(5);

    private sealed class Entry
    {
        public int Count;
        public DateTimeOffset WindowStart;
        public DateTimeOffset? LockedUntil;
    }

    private static readonly ConcurrentDictionary<string, Entry> Map = new();

    public static bool IsLocked(string key, out TimeSpan remaining)
    {
        remaining = TimeSpan.Zero;
        if (Map.TryGetValue(key, out Entry? e) && e.LockedUntil is { } until)
        {
            if (until > DateTimeOffset.UtcNow)
            {
                remaining = until - DateTimeOffset.UtcNow;
                return true;
            }
            // lockout expired
            Map.TryRemove(key, out _);
        }
        return false;
    }

    public static void RegisterFailure(string key)
    {
        Entry e = Map.GetOrAdd(key, _ => new Entry { WindowStart = DateTimeOffset.UtcNow });
        lock (e)
        {
            if (DateTimeOffset.UtcNow - e.WindowStart > Window)
            {
                e.Count = 0;
                e.WindowStart = DateTimeOffset.UtcNow;
                e.LockedUntil = null;
            }
            e.Count++;
            if (e.Count >= MaxFailures)
                e.LockedUntil = DateTimeOffset.UtcNow + Lockout;
        }
    }

    public static void Reset(string key) => Map.TryRemove(key, out _);
}
