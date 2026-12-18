using System.Diagnostics;

namespace SoftwareDeployment.Client.Core;

/// <summary>
/// Agent undeployment: runs the agent's own Inno uninstaller (unins000.exe next to the
/// agent) detached, so it survives the uninstaller stopping and deleting this very
/// service. Only used after the server has accepted the removal confirmation.
/// </summary>
public static class AgentUninstaller
{
    /// <summary>Minimum gap between attempts, so a failing uninstall doesn't loop every poll.</summary>
    private static readonly TimeSpan RetryCooldown = TimeSpan.FromMinutes(30);

    private static string AttemptFile => Path.Combine(AgentPaths.BaseDir, "update", "uninstall-attempt.txt");

    /// <summary>False while a previous attempt is younger than the cooldown.</summary>
    public static bool ShouldAttempt()
    {
        try
        {
            if (!File.Exists(AttemptFile)) return true;
            return !DateTimeOffset.TryParse(File.ReadAllText(AttemptFile), out DateTimeOffset last)
                   || DateTimeOffset.UtcNow - last >= RetryCooldown;
        }
        catch
        {
            return true;
        }
    }

    /// <summary>Starts the silent uninstall detached. Returns false if the uninstaller is missing.</summary>
    public static bool TryLaunch()
    {
        string installDir = AppContext.BaseDirectory.TrimEnd('\\');
        string uninstaller = Path.Combine(installDir, "unins000.exe");
        if (!File.Exists(uninstaller))
        {
            AgentLog.Error("Agent-Deinstallation: Deinstallationsprogramm nicht gefunden: " + uninstaller);
            return false;
        }

        MarkAttempt();

        // The script lives in the temp folder, not under ProgramData\SoftwareDeployment\Agent:
        // the uninstaller deletes that folder. "ping" as delay works without a console
        // (unlike "timeout"); the pause lets this poll finish before the service stops.
        string script = Path.Combine(Path.GetTempPath(), $"sd-agent-uninstall-{Guid.NewGuid():N}.cmd");
        File.WriteAllText(script,
            "@echo off\r\n" +
            "ping -n 6 127.0.0.1 >nul\r\n" +
            $"\"{uninstaller}\" /VERYSILENT /SUPPRESSMSGBOXES /NORESTART\r\n" +
            "del \"%~f0\"\r\n");

        var psi = new ProcessStartInfo("cmd.exe", $"/c \"{script}\"")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetTempPath(),
        };
        Process.Start(psi);

        AgentLog.Info("Agent-Deinstallation gestartet (vom Server angefordert).");
        return true;
    }

    private static void MarkAttempt()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(AttemptFile)!);
            File.WriteAllText(AttemptFile, DateTimeOffset.UtcNow.ToString("O"));
        }
        catch
        {
            // best effort
        }
    }
}
