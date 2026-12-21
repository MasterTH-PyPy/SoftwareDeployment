using System.Security.Cryptography;
using SoftwareDeployment.Shared;
using SoftwareDeployment.Shared.Contracts;

namespace SoftwareDeployment.Client.Core;

/// <summary>
/// Self-update: downloads and verifies a newer agent build, then lets that build
/// replace the installed files (with rollback) and restart the service — so ~2000
/// clients update themselves without being touched.
/// </summary>
public static class AgentUpdater
{
    public const string ApplyCommand = "apply-update";
    public const string AgentExeName = "SoftwareDeployment.Agent.exe";

    private static readonly TimeSpan RetryCooldown = TimeSpan.FromHours(1);
    private static readonly TimeSpan FailedCooldown = TimeSpan.FromHours(24);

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

        string updateRoot = AgentPaths.UpdateDir;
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

            string actual = await Sha256HexAsync(zipPath, ct);
            if (!actual.Equals(update.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                AgentLog.Error($"Agent-Update {update.Version}: SHA-256 stimmt nicht – abgebrochen.");
                return false;
            }

            System.IO.Compression.ZipFile.ExtractToDirectory(zipPath, filesDir, overwriteFiles: true);

            string newExe = Path.Combine(filesDir, AgentExeName);
            if (!File.Exists(newExe))
            {
                AgentLog.Error($"Agent-Update {update.Version}: {AgentExeName} fehlt im ZIP (Dateien müssen direkt im ZIP liegen) – abgebrochen.");
                return false;
            }

            AgentLog.Info($"Agent-Update {update.Version}: Updater wird gestartet (Dienst wird neu gestartet).");
            LaunchApply(newExe, AppContext.BaseDirectory.TrimEnd('\\'), update.Version);
            return true;
        }
        catch (Exception ex)
        {
            AgentLog.Error($"Agent-Update {update.Version} fehlgeschlagen: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// Starts the staged new agent in "apply-update" mode, detached, so it outlives this
    /// service being stopped. See <see cref="UpdateApplier"/>.
    /// </summary>
    private static void LaunchApply(string newAgentExe, string installDir, string version)
    {
        var psi = new System.Diagnostics.ProcessStartInfo(newAgentExe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(newAgentExe)!,
        };
        foreach (string a in new[] { ApplyCommand, "--target", installDir, "--version", version })
            psi.ArgumentList.Add(a);
        System.Diagnostics.Process.Start(psi);
    }

    /// <summary>Called by the updater when it had to restore the previous version, so the
    /// same broken build is not tried again every hour.</summary>
    public static void MarkFailed(string version) => MarkAttempt(version, failed: true);

    // ---- attempt cooldown (avoid update loops on failure) ----------------

    private static string AttemptFile => Path.Combine(AgentPaths.UpdateDir, "last-attempt.txt");

    private static bool RecentlyAttempted(string version)
    {
        try
        {
            if (!File.Exists(AttemptFile)) return false;
            string[] parts = File.ReadAllText(AttemptFile).Split('|');
            if (parts.Length >= 2 && parts[0] == version
                && DateTimeOffset.TryParse(parts[1], out DateTimeOffset when))
            {
                return DateTimeOffset.UtcNow - when < (parts.Length > 2 ? FailedCooldown : RetryCooldown);
            }
        }
        catch { /* ignore */ }
        return false;
    }

    private static void MarkAttempt(string version, bool failed = false)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(AttemptFile)!);
            File.WriteAllText(AttemptFile, $"{version}|{DateTimeOffset.UtcNow:O}{(failed ? "|failed" : "")}");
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
