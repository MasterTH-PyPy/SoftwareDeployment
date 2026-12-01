using System.Globalization;
using SoftwareDeployment.Server.Data;

namespace SoftwareDeployment.Server.Services;

/// <summary>
/// Pure rules for dependencies, maintenance windows and staged rollouts, kept free
/// of database access so they are easy to reason about and test.
/// </summary>
public static class RolloutRules
{
    // ---- dependencies ------------------------------------------------------

    public static List<int> ParseIds(string? csv)
        => string.IsNullOrWhiteSpace(csv)
            ? []
            : csv.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries)
                 .Select(x => int.TryParse(x, out int id) ? id : 0)
                 .Where(id => id > 0)
                 .Distinct()
                 .ToList();

    public static string? FormatIds(IEnumerable<int> ids)
    {
        var list = ids.Where(i => i > 0).Distinct().OrderBy(i => i).ToList();
        return list.Count == 0 ? null : string.Join(",", list);
    }

    /// <summary>True if adding <paramref name="newDeps"/> to <paramref name="packageId"/>
    /// would create a cycle (A → B → … → A).</summary>
    public static bool CreatesCycle(int packageId, IEnumerable<int> newDeps, IReadOnlyDictionary<int, List<int>> depsByPackage)
    {
        var stack = new Stack<int>(newDeps);
        var seen = new HashSet<int>();
        while (stack.Count > 0)
        {
            int id = stack.Pop();
            if (id == packageId) return true;
            if (!seen.Add(id)) continue;
            if (depsByPackage.TryGetValue(id, out List<int>? next))
                foreach (int n in next) stack.Push(n);
        }
        return false;
    }

    // ---- maintenance window ------------------------------------------------

    public static bool TryParseTime(string? s, out TimeOnly t)
        => TimeOnly.TryParseExact(s?.Trim(), ["HH:mm", "H:mm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out t);

    public static bool HasWindow(PackageEntity p)
        => TryParseTime(p.WindowStart, out _) && TryParseTime(p.WindowEnd, out _);

    /// <summary>ISO weekday 1 = Monday … 7 = Sunday.</summary>
    public static int IsoDay(DayOfWeek d) => d == DayOfWeek.Sunday ? 7 : (int)d;

    /// <summary>
    /// Whether <paramref name="localNow"/> lies inside the package's maintenance
    /// window. No (valid) window = always open. A window that spans midnight
    /// belongs to the day it starts on (Mon 22:00–05:00 also covers Tue 03:00).
    /// </summary>
    public static bool IsInWindow(PackageEntity p, DateTime localNow)
    {
        if (!TryParseTime(p.WindowStart, out TimeOnly start) || !TryParseTime(p.WindowEnd, out TimeOnly end))
            return true;
        if (start == end) return DayAllowed(p.WindowDays, localNow.DayOfWeek); // full day

        var now = TimeOnly.FromDateTime(localNow);
        if (start < end)
            return now >= start && now < end && DayAllowed(p.WindowDays, localNow.DayOfWeek);

        // spans midnight
        if (now >= start) return DayAllowed(p.WindowDays, localNow.DayOfWeek);
        if (now < end) return DayAllowed(p.WindowDays, localNow.AddDays(-1).DayOfWeek);
        return false;
    }

    private static bool DayAllowed(string? days, DayOfWeek d)
    {
        List<int> list = ParseIds(days).Where(x => x is >= 1 and <= 7).ToList();
        return list.Count == 0 || list.Contains(IsoDay(d));
    }

    public static string DescribeWindow(PackageEntity p)
    {
        if (!HasWindow(p)) return "jederzeit";
        string[] names = ["", "Mo", "Di", "Mi", "Do", "Fr", "Sa", "So"];
        List<int> days = ParseIds(p.WindowDays).Where(x => x is >= 1 and <= 7).ToList();
        string d = days.Count is 0 or 7 ? "täglich" : string.Join(", ", days.OrderBy(x => x).Select(x => names[x]));
        return $"{d} {p.WindowStart}–{p.WindowEnd}";
    }

    // ---- staged rollout ----------------------------------------------------

    /// <summary>End of the pilot phase of the given current version, or null if
    /// the version is released to everyone.</summary>
    public static DateTime? PilotEndsUtc(PackageEntity p, PackageVersionEntity v)
        => p.PilotGroupId is null || p.RolloutDelayHours <= 0 || v.CurrentSinceUtc is null
            ? null
            : v.CurrentSinceUtc.Value.AddHours(p.RolloutDelayHours);

    /// <summary>Whether a client may receive the version now, given whether it is
    /// a member of the package's pilot group.</summary>
    public static bool RolloutAllows(PackageEntity p, PackageVersionEntity v, bool isPilotClient, DateTime nowUtc)
    {
        DateTime? end = PilotEndsUtc(p, v);
        return end is null || isPilotClient || nowUtc >= end.Value;
    }
}
