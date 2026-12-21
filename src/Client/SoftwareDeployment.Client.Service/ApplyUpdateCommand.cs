using System.ServiceProcess;
using SoftwareDeployment.Client.Core;
using SoftwareDeployment.Shared;

namespace SoftwareDeployment.Client.Service;

/// <summary>
/// "apply-update --target &lt;install dir&gt; --version &lt;x.y.z.w&gt;": replaces the installed
/// agent with the files this executable was started from. See <see cref="UpdateApplier"/>.
/// </summary>
public static class ApplyUpdateCommand
{
    private static readonly TimeSpan HealthWindow = TimeSpan.FromSeconds(20);

    public static int Run(string[] args)
    {
        string? target = GetArg(args, "--target");
        string version = GetArg(args, "--version") ?? ClientInfo.AgentVersion;
        if (string.IsNullOrWhiteSpace(target) || !File.Exists(Path.Combine(target, AgentUpdater.AgentExeName)))
        {
            AgentLog.Error("Agent-Update: Installationsordner nicht gefunden: " + target);
            return 2;
        }

        string? error = UpdateApplier.Apply(AppContext.BaseDirectory, target, new ServiceControl(), HealthWindow,
            m => AgentLog.Info($"Agent-Update {version}: {m}"));
        if (error is null)
        {
            AgentLog.Info($"Agent-Update {version} abgeschlossen.");
            return 0;
        }
        AgentUpdater.MarkFailed(version);
        AgentLog.Error($"Agent-Update {version} zurückgenommen: {error}");
        return 1;
    }

    private static string? GetArg(string[] args, string name)
    {
        int i = Array.FindIndex(args, a => a.Equals(name, StringComparison.OrdinalIgnoreCase));
        return i >= 0 && i < args.Length - 1 ? args[i + 1] : null;
    }

    private sealed class ServiceControl : IAgentServiceControl
    {
        private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(2);

        public void Stop()
        {
            using var sc = new ServiceController(DeploymentConstants.ClientServiceName);
            if (sc.Status is not (ServiceControllerStatus.Stopped or ServiceControllerStatus.StopPending)) sc.Stop();
            sc.WaitForStatus(ServiceControllerStatus.Stopped, Timeout);
        }

        public void Start()
        {
            using var sc = new ServiceController(DeploymentConstants.ClientServiceName);
            if (sc.Status is ServiceControllerStatus.Running) return;
            sc.Start();
            sc.WaitForStatus(ServiceControllerStatus.Running, Timeout);
        }

        public bool IsRunning()
        {
            using var sc = new ServiceController(DeploymentConstants.ClientServiceName);
            return sc.Status == ServiceControllerStatus.Running;
        }
    }
}
