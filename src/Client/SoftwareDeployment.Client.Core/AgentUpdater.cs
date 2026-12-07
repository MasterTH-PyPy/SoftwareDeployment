using System.Security.Cryptography;
using SoftwareDeployment.Shared;
using SoftwareDeployment.Shared.Contracts;

namespace SoftwareDeployment.Client.Core;

/// <summary>
/// Self-update: downloads a newer agent build, then launches a detached updater
/// script that stops the service, replaces the files and starts the service
/// again — so ~2000 clients update themselves without being touched.
/// </summary>
public static class AgentUpdater
{
    private static readonly TimeSpan RetryCooldown = TimeSpan.FromHours(1);

    /// <summary>True if the offered version is a valid, strictly newer version.</summary>
    public static bool IsNewer(string offeredVersion)
    {
        if (!Version.TryParse(offeredVersion, out Version? offered)) return false;
        if (!Version.TryParse(ClientInfo.AgentVersion, out Version? current)) return true;
        return offered > current;
    }

    /// <summary>
    /// Download + verify + stage the update and launch the updater. Returns true if
    /// the updater was launched (the service will be stopped/restarted shortly).
    /// </summary>
    public static async Task<bool> TryApplyAsync(
        DeploymentApiClient api, AgentUpdateDto update, CancellationToken ct)
    {
        if (!IsNewer(update.Version)) return false;
        if (RecentlyAttempted(update.Version)) return false;

        string updateRoot = Path.Combine(AgentPaths.BaseDir, "update");
        string stageDir = Path.Combine(updateRoot, update.Version);
        string filesDir = Path.Combine(stageDir, "files");
        string zipPath = Path.Combine(stageDir, "agent.zip");

        try
        {
            CleanupOld(updateRoot, keep: update.Version);
            if (Directory.Exists(stageDir)) Directory.Delete(stageDir, true);
            Directory.CreateDirectory(stageDir);

            MarkAttempt(update.Version);

            await api.DownloadAgentUpdateAsync(zipPath, ct);

            if (!string.IsNullOrEmpty(update.Sha256))
            {
                string actual = await Sha256HexAsync(zipPath, ct);
                if (!actual.Equals(update.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    AgentLog.Error($"Agent-Update {update.Version}: SHA-256 stimmt nicht – abgebrochen.");
                    return false;
                }
            }

            System.IO.Compression.ZipFile.ExtractToDirectory(zipPath, filesDir, overwriteFiles: true);

            string installDir = AppContext.BaseDirectory.TrimEnd('\\');
            string script = WriteUpdaterScript(stageDir, filesDir, installDir);

            AgentLog.Info($"Agent-Update {update.Version}: Updater wird gestartet (Dienst wird neu gestartet).");
            LaunchDetached(script, stageDir);
            return true;
        }
        catch (Exception ex)
        {
            AgentLog.Error($"Agent-Update {update.Version} fehlgeschlagen: {ex.Message}");
            return false;
        }
    }

    private static string WriteUpdaterScript(string stageDir, string filesDir, string installDir)
    {
        string scriptPath = Path.Combine(stageDir, "apply.cmd");
        string svc = DeploymentConstants.ClientServiceName;

        // Stop service, wait until stopped, copy files, start service again. The GUI
        // runs from a per-version shadow copy (see ShadowLauncher), so it never locks
        // the installed binaries and an open GUI no longer blocks the update.
        string content =
            "@echo off\r\n" +
            "setlocal\r\n" +
            $"net stop {svc} >nul 2>&1\r\n" +
            ":waitstop\r\n" +
            $"sc query {svc} | find \"STOPPED\" >nul\r\n" +
            "if errorlevel 1 (\r\n" +
            "  timeout /t 2 /nobreak >nul\r\n" +
            "  goto waitstop\r\n" +
            ")\r\n" +
            $"xcopy \"{filesDir}\\*\" \"{installDir}\\\" /e /y /i /c /r /h >nul 2>&1\r\n" +
            $"net start {svc} >nul 2>&1\r\n" +
            "endlocal\r\n";

        File.WriteAllText(scriptPath, content);
        return scriptPath;
    }

    private static void LaunchDetached(string scriptPath, string workingDir)
    {
        var psi = new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c \"{scriptPath}\"")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = workingDir,
        };
        System.Diagnostics.Process.Start(psi);
    }

    // ---- attempt cooldown (avoid update loops on failure) ----------------

    private static string AttemptFile => Path.Combine(AgentPaths.BaseDir, "update", "last-attempt.txt");

    private static bool RecentlyAttempted(string version)
    {
        try
        {
            if (!File.Exists(AttemptFile)) return false;
            string[] parts = File.ReadAllText(AttemptFile).Split('|');
            if (parts.Length == 2 && parts[0] == version
                && DateTimeOffset.TryParse(parts[1], out DateTimeOffset when))
            {
                return DateTimeOffset.UtcNow - when < RetryCooldown;
            }
        }
        catch { /* ignore */ }
        return false;
    }

    private static void MarkAttempt(string version)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(AttemptFile)!);
            File.WriteAllText(AttemptFile, $"{version}|{DateTimeOffset.UtcNow:O}");
        }
        catch { /* ignore */ }
    }

    private static void CleanupOld(string updateRoot, string keep)
    {
        try
        {
            if (!Directory.Exists(updateRoot)) return;
            foreach (string dir in Directory.GetDirectories(updateRoot))
            {
                if (!string.Equals(Path.GetFileName(dir), keep, StringComparison.OrdinalIgnoreCase))
                    try { Directory.Delete(dir, true); } catch { /* ignore */ }
            }
        }
        catch { /* ignore */ }
    }

    private static async Task<string> Sha256HexAsync(string path, CancellationToken ct)
    {
        await using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, useAsync: true);
        byte[] hash = await SHA256.HashDataAsync(fs, ct);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}
