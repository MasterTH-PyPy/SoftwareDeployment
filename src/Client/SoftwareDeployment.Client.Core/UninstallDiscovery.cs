using System.Runtime.Versioning;
using Microsoft.Win32;

namespace SoftwareDeployment.Client.Core;

/// <summary>
/// Discovers the real uninstall command of a product by diffing the Windows
/// "Uninstall" registry entries around an install: snapshot before, then find the
/// newly added entry afterwards and read its QuietUninstallString / UninstallString.
/// Works for MSI, NSIS, Inno and most EXE installers (machine-wide / HKLM).
/// </summary>
public static class UninstallDiscovery
{
    private const string UninstallPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";

    private sealed record Entry(string Key, string? DisplayName, string? Quiet, string? Uninstall);

    /// <summary>Identifiers of all current Uninstall entries (64- and 32-bit views).</summary>
    public static HashSet<string> Snapshot()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!OperatingSystem.IsWindows()) return set;
        try
        {
            foreach (Entry e in ReadAll()) set.Add(e.Key);
        }
        catch { /* best effort */ }
        return set;
    }

    /// <summary>
    /// After an install, return the (best-effort silent) uninstall command line of the
    /// product that was just added (an Uninstall entry not present in
    /// <paramref name="before"/>), or null if none could be found.
    /// </summary>
    public static string? FindNew(HashSet<string> before, string? displayNameHint = null)
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            List<Entry> added = ReadAll().Where(e => !before.Contains(e.Key)).ToList();
            if (added.Count == 0) return null;

            // Prefer an entry whose DisplayName matches the package name, then one that
            // already has a quiet string.
            IEnumerable<Entry> ordered = added
                .OrderByDescending(e => !string.IsNullOrWhiteSpace(displayNameHint)
                    && e.DisplayName is not null
                    && e.DisplayName.Contains(displayNameHint!, StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(e => !string.IsNullOrWhiteSpace(e.Quiet));

            foreach (Entry e in ordered)
            {
                string? resolved = Resolve(e);
                if (resolved is not null) return resolved;
            }
        }
        catch { /* best effort */ }
        return null;
    }

    /// <summary>
    /// Fallback when no *new* entry appeared (e.g. the product was already installed and
    /// just re-forced): find an existing Uninstall entry whose DisplayName matches the
    /// package name and return its (best-effort silent) uninstall command line.
    /// </summary>
    public static string? FindByDisplayName(string? displayNameHint)
    {
        if (!OperatingSystem.IsWindows() || string.IsNullOrWhiteSpace(displayNameHint)) return null;
        try
        {
            IEnumerable<Entry> matches = ReadAll()
                .Where(e => e.DisplayName is not null
                            && e.DisplayName.Contains(displayNameHint!, StringComparison.OrdinalIgnoreCase))
                // Prefer a quiet string, then the closest (shortest) DisplayName.
                .OrderByDescending(e => !string.IsNullOrWhiteSpace(e.Quiet))
                .ThenBy(e => e.DisplayName!.Length);

            foreach (Entry e in matches)
            {
                string? resolved = Resolve(e);
                if (resolved is not null) return resolved;
            }
        }
        catch { /* best effort */ }
        return null;
    }

    private static string? Resolve(Entry e)
    {
        if (!string.IsNullOrWhiteSpace(e.Quiet)) return e.Quiet!.Trim();
        if (string.IsNullOrWhiteSpace(e.Uninstall)) return null;

        string u = e.Uninstall!.Trim();
        // MSI's UninstallString is usually "MsiExec.exe /X{GUID}" with no silent switch.
        if (u.Contains("msiexec", StringComparison.OrdinalIgnoreCase)
            && !u.Contains("/qn", StringComparison.OrdinalIgnoreCase)
            && !u.Contains("/quiet", StringComparison.OrdinalIgnoreCase))
            u += " /qn /norestart";
        return u;
    }

    [SupportedOSPlatform("windows")]
    private static IEnumerable<Entry> ReadAll()
    {
        // The agent runs as SYSTEM and installs machine-wide, so uninstall entries land
        // in HKLM, or (for a "per-user" install under the SYSTEM profile) in the HKCU
        // the SYSTEM process sees. Scan both, in the 64- and 32-bit views.
        foreach (RegistryHive hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
        foreach (RegistryView view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            RegistryKey? unins = null;
            try
            {
                RegistryKey baseKey = RegistryKey.OpenBaseKey(hive, view);
                unins = baseKey.OpenSubKey(UninstallPath);
            }
            catch { unins = null; }
            if (unins is null) continue;

            using (unins)
            {
                foreach (string sub in unins.GetSubKeyNames())
                {
                    Entry? entry = null;
                    try
                    {
                        using RegistryKey? k = unins.OpenSubKey(sub);
                        if (k is not null)
                        {
                            entry = new Entry(
                                $"{hive}\\{view}\\{sub}",
                                k.GetValue("DisplayName") as string,
                                k.GetValue("QuietUninstallString") as string,
                                k.GetValue("UninstallString") as string);
                        }
                    }
                    catch { entry = null; }

                    if (entry is not null) yield return entry;
                }
            }
        }
    }
}
