using System.Text.Json;
using SoftwareDeployment.Shared;

namespace SoftwareDeployment.Client.Core;

/// <summary>Snapshot of what the agent is doing, written by the service and read
/// by the GUI.</summary>
public sealed class AgentState
{
    public ClientApprovalStatus Status { get; set; } = ClientApprovalStatus.Pending;
    public DateTime LastPollUtc { get; set; }
    public int PollIntervalSeconds { get; set; } = 300;
    public string? LastError { get; set; }
    public List<AgentPackageState> Packages { get; set; } = new();

    /// <summary>Optional (self-service) packages offered to this client, from the server.</summary>
    public List<AgentOptionalPackage> OptionalPackages { get; set; } = new();

    /// <summary>Optional packages the user asked for that have not been installed yet
    /// (e.g. because a dependency has to be installed first).</summary>
    public List<int> RequestedOptionalIds { get; set; } = new();

    /// <summary>What the service is working on right now.</summary>
    public List<AgentRunningTask> RunningTasks { get; set; } = new();

    // Connection details for display: the GUI usually runs without administrator rights
    // and cannot read config.json (it holds the credentials).
    public bool IsRegistered { get; set; }
    public string ServerBaseUrl { get; set; } = string.Empty;
    public Guid? ClientId { get; set; }
}

public sealed class AgentRunningTask
{
    public int PackageId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Version { get; set; } = string.Empty;
    public bool Uninstall { get; set; }
}

/// <summary>An optional package the user can install from the GUI on demand.</summary>
public sealed class AgentOptionalPackage
{
    public int PackageId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string Version { get; set; } = string.Empty;

    /// <summary>Local path to the cached icon file the GUI shows, or null.</summary>
    public string? IconPath { get; set; }

    /// <summary>Version token of the cached icon, so the service refetches the icon
    /// only when the server reports a different one (never on every poll).</summary>
    public string? IconVersion { get; set; }
}

public sealed class AgentPackageState
{
    public int PackageId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Version { get; set; } = string.Empty;
    public InstallResultStatus Status { get; set; }
    public DateTime UpdatedUtc { get; set; }
    public string? Message { get; set; }
}

public static class AgentStateStore
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private static readonly object Gate = new();

    public static AgentState Load()
    {
        try
        {
            if (File.Exists(AgentPaths.StateFile))
                return JsonSerializer.Deserialize<AgentState>(File.ReadAllText(AgentPaths.StateFile))
                       ?? new AgentState();
        }
        catch { /* fall through */ }
        return new AgentState();
    }

    public static void Save(AgentState state)
    {
        AgentPaths.EnsureCreated();
        lock (Gate)
        {
            // Write-then-replace so a reader never sees a half-written file.
            string tmp = AgentPaths.StateFile + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(state, Json));
            File.Move(tmp, AgentPaths.StateFile, overwrite: true);
        }
    }
}
