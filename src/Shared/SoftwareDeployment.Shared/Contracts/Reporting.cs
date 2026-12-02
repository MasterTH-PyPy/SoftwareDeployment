namespace SoftwareDeployment.Shared.Contracts;

/// <summary>Client -> server after it has processed one or more tasks.</summary>
public sealed class InstallReportRequest
{
    public List<InstallResultDto> Results { get; set; } = new();
}

public sealed class InstallResultDto
{
    public int PackageId { get; set; }
    public string Version { get; set; } = string.Empty;

    /// <summary>Whether this result is for an install or an uninstall.</summary>
    public DeploymentOperation Operation { get; set; } = DeploymentOperation.Install;

    public InstallResultStatus Status { get; set; }

    /// <summary>Process exit code (null if the process never started).</summary>
    public int? ExitCode { get; set; }

    /// <summary>
    /// On a successful install, the uninstall command line the agent discovered in the
    /// registry for this product (QuietUninstallString / UninstallString), or null if
    /// none was found. The server stores it per client for later removal.
    /// </summary>
    public string? DiscoveredUninstall { get; set; }

    /// <summary>Free-text detail: last log lines, exception message, etc. (truncated server side).</summary>
    public string? Message { get; set; }

    public DateTimeOffset StartedAtUtc { get; set; }
    public DateTimeOffset FinishedAtUtc { get; set; }

    /// <summary>
    /// Mirrors <see cref="DeploymentTaskDto.IsDebugRun"/>: set by the agent for a
    /// result it got from a "Debug-Lauf" task, so the server logs it for
    /// traceability but never updates ClientPackageStates or requires the
    /// package to be assigned to this client.
    /// </summary>
    public bool IsDebugRun { get; set; }
}
