using SoftwareDeployment.Client.Core;

namespace SoftwareDeployment.Client.Service;

/// <summary>
/// Headless registration used by the installer:
///   SoftwareDeployment.Agent.exe register --server &lt;https-url&gt; --key &lt;enrollment-key&gt;
/// The server URL and enrollment key are stored DPAPI-protected as a pending
/// enrollment, then registration is attempted immediately. If the server is
/// unreachable at install time (mass rollout at boot, server down, no network
/// yet), the command still succeeds (exit 0) and the service finishes the
/// enrollment on its next poll. The enrollment key is never written in clear text.
/// </summary>
public static class RegisterCommand
{
    public static async Task<int> RunAsync(string[] args)
    {
        string? server = GetArg(args, "--server");
        string? key = GetArg(args, "--key");
        string? fingerprint = GetArg(args, "--fingerprint") ?? GetArg(args, "--server-fingerprint");

        if (string.IsNullOrWhiteSpace(server) || string.IsNullOrWhiteSpace(key))
        {
            Console.Error.WriteLine("Verwendung: register --server <https-url> --key <enrollment-key> [--fingerprint <sha256>]");
            return 2;
        }
        if (!server.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            Console.Error.WriteLine("Die Server-URL muss mit https:// beginnen.");
            return 2;
        }

        // Persist the enrollment intent first so the service can retry even if the
        // immediate attempt below fails (unattended rollout must not depend on the
        // server being reachable at install time).
        string? pin = CertPinning.Normalize(fingerprint);
        try
        {
            FolderSecurity.Secure(resetUntrustedConfig: true);
            AgentConfigStore.SavePendingEnrollment(server, key, pin);
        }
        catch (Exception ex)
        {
            AgentLog.Error("Enrollment-Daten konnten nicht gespeichert werden: " + ex.Message);
            Console.Error.WriteLine("Enrollment-Daten konnten nicht gespeichert werden: " + ex.Message);
            return 1;
        }

        (bool ok, string? error) = await AgentEnrollment.TryRegisterAsync(server, key, pin);
        if (ok)
        {
            Console.WriteLine("Registrierung erfolgreich.");
            return 0;
        }

        // Deferred: the service will complete enrollment on its next poll.
        AgentLog.Warn("Registrierung noch nicht moeglich, wird vom Dienst nachgeholt: " + error);
        Console.WriteLine("Server derzeit nicht erreichbar - die Registrierung wird vom Dienst automatisch nachgeholt.");
        return 0;
    }

    private static string? GetArg(string[] args, string name)
    {
        for (int i = 0; i < args.Length - 1; i++)
            if (args[i].Equals(name, StringComparison.OrdinalIgnoreCase))
                return args[i + 1];
        return null;
    }
}
