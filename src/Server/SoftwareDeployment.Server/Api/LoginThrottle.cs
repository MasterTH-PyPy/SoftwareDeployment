using System.Collections.Concurrent;

namespace SoftwareDeployment.Server.Api;

/// <summary>
/// In-memory login throttling, keyed both by source address and by user name:
/// after too many failures for either key, logins are locked for a cooldown.
/// The per-user limit also keeps an attacker from hammering Active Directory with
/// one account (which would otherwise trip the domain's account lockout).
/// Stale entries are swept periodically so the map cannot grow without bound.
/// </summary>
public static class LoginThrottle
{
    private const int MaxFailuresPerSource = 10;
    private const int MaxFailuresPerUser = 5;
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan Lockout = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan SweepInterval = TimeSpan.FromMinutes(5);
    private const int HardCap = 50_000;

    private sealed class Entry
    {
        public int Count;
        public DateTimeOffset WindowStart;
        public DateTimeOffset? LockedUntil;
    }

    private static readonly ConcurrentDictionary<string, Entry> Map = new();
    private static long _lastSweepTicks = DateTimeOffset.UtcNow.UtcTicks;

    private static string SourceKey(string source) => "ip:" + source;
    private static string UserKey(string user) => "user:" + user;

    /// <summary>True if either the source or the user name is currently locked.</summary>
    public static bool IsLocked(string source, string user, out TimeSpan remaining)
    {
        Sweep();
        TimeSpan a = Remaining(SourceKey(source));
        TimeSpan b = string.IsNullOrEmpty(user) ? TimeSpan.Zero : Remaining(UserKey(user));
        remaining = a > b ? a : b;
        return remaining > TimeSpan.Zero;
    }

    public static void RegisterFailure(string source, string user)
    {
        Register(SourceKey(source), MaxFailuresPerSource);
        if (!string.IsNullOrEmpty(user)) Register(UserKey(user), MaxFailuresPerUser);
    }

    public static void Reset(string source, string user)
    {
        Map.TryRemove(SourceKey(source), out _);
        if (!string.IsNullOrEmpty(user)) Map.TryRemove(UserKey(user), out _);
    }

    private static TimeSpan Remaining(string key)
    {
        if (Map.TryGetValue(key, out Entry? e) && e.LockedUntil is { } until)
        {
            DateTimeOffset now = DateTimeOffset.UtcNow;
            if (until > now) return until - now;
            Map.TryRemove(key, out _); // lockout expired
        }
        return TimeSpan.Zero;
    }

    private static void Register(string key, int maxFailures)
    {
        if (Map.Count >= HardCap) Sweep(force: true);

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
            if (e.Count >= maxFailures)
                e.LockedUntil = DateTimeOffset.UtcNow + Lockout;
        }
    }

    /// <summary>Drops entries whose window and lockout have both expired.</summary>
    private static void Sweep(bool force = false)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        long last = Interlocked.Read(ref _lastSweepTicks);
        if (!force && now.UtcTicks - last < SweepInterval.Ticks) return;
        if (Interlocked.CompareExchange(ref _lastSweepTicks, now.UtcTicks, last) != last && !force) return;

        foreach (KeyValuePair<string, Entry> kv in Map)
        {
            Entry e = kv.Value;
            bool windowOver = now - e.WindowStart > Window;
            bool lockOver = e.LockedUntil is null || e.LockedUntil <= now;
            if (windowOver && lockOver) Map.TryRemove(kv.Key, out _);
        }
    }
}
