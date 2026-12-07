using System.Diagnostics;

namespace SoftwareDeployment.Client.Gui;

/// <summary>
/// Runs the GUI from a per-version shadow copy instead of straight from the install
/// directory. The installed binaries (incl. the shared Client.Core / Shared DLLs the
/// service also uses) are then never locked by an open GUI, so the agent can
/// self-update while the window is open and the update is no longer skipped on
/// locked files. The installed exe is only a short-lived launcher: it copies itself
/// to the shadow directory, starts that copy and exits, releasing the install dir.
/// </summary>
internal static class ShadowLauncher
{
    private const string ShadowArg = "--shadow";
    private const string CompleteMarker = ".shadow-complete";

    /// <summary>Shadow root under ProgramData (the GUI is elevated, so it can write here).</summary>
    private static string ShadowRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        "SoftwareDeployment", "AgentGui");

    public static bool IsShadowArg(string[] args)
        => args.Any(a => a.Equals(ShadowArg, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// If running from the install dir, copies the app to a version-stamped shadow dir,
    /// starts that copy and returns true (the caller must then exit). Returns false if
    /// already running from the shadow dir or if anything fails — in which case the
    /// caller simply runs in place (same behaviour as before).
    /// </summary>
    public static bool TryRelaunchFromShadow(string[] args)
    {
        try
        {
            string baseDir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
            string root = ShadowRoot.TrimEnd(Path.DirectorySeparatorChar);

            // Already running from the shadow area (or somehow launched from inside it)?
            if (baseDir.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                return false;

            string exeName = Path.GetFileName(Environment.ProcessPath ?? "SoftwareDeployment.Agent.Gui.exe");
            string version = typeof(ShadowLauncher).Assembly.GetName().Version?.ToString() ?? "0";
            string shadowDir = Path.Combine(root, version);
            string shadowExe = Path.Combine(shadowDir, exeName);

            if (!IsComplete(shadowDir, shadowExe))
            {
                CopyTree(baseDir, shadowDir);
                File.WriteAllText(Path.Combine(shadowDir, CompleteMarker), version);
                CleanupOldShadows(root, keep: version);
            }

            if (!File.Exists(shadowExe)) return false; // copy failed → run in place

            var psi = new ProcessStartInfo(shadowExe)
            {
                UseShellExecute = false,
                WorkingDirectory = shadowDir,
            };
            psi.ArgumentList.Add(ShadowArg);
            foreach (string a in args) psi.ArgumentList.Add(a); // forward any original args
            Process.Start(psi);
            return true;
        }
        catch
        {
            return false; // never block the GUI from starting because of shadowing
        }
    }

    private static bool IsComplete(string shadowDir, string shadowExe)
        => File.Exists(shadowExe) && File.Exists(Path.Combine(shadowDir, CompleteMarker));

    private static void CopyTree(string sourceDir, string destDir)
    {
        Directory.CreateDirectory(destDir);
        foreach (string dir in Directory.GetDirectories(sourceDir, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(destDir, Path.GetRelativePath(sourceDir, dir)));

        foreach (string file in Directory.GetFiles(sourceDir, "*", SearchOption.AllDirectories))
        {
            string target = Path.Combine(destDir, Path.GetRelativePath(sourceDir, file));
            File.Copy(file, target, overwrite: true);
        }
    }

    private static void CleanupOldShadows(string root, string keep)
    {
        try
        {
            foreach (string dir in Directory.GetDirectories(root))
            {
                if (string.Equals(Path.GetFileName(dir), keep, StringComparison.OrdinalIgnoreCase)) continue;
                try { Directory.Delete(dir, recursive: true); } catch { /* still in use by an old GUI → leave it */ }
            }
        }
        catch { /* best effort */ }
    }
}
