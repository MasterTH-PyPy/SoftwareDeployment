namespace SoftwareDeployment.Shared.Contracts;

/// <summary>
/// Body of the recurring poll. The client reports who is logged on and what it
/// already has installed; the server diffs this against the assigned packages.
/// </summary>
public sealed class PollRequest
{
    /// <summary>
    /// SAM account name of the interactive user currently logged on, e.g.
    /// "r.kasper", or null/empty if nobody is logged on (service context).
    /// Used to resolve user- and group-targeted assignments.
    /// </summary>
    public string? CurrentUser { get; set; }

    /// <summary>Agent version, refreshed on every poll so upgrades are visible.</summary>
    public string AgentVersion { get; set; } = string.Empty;

    /// <summary>What the client currently believes is installed (package id -> version).</summary>
    public List<InstalledPackageDto> InstalledPackages { get; set; } = new();

    /// <summary>Package ids the user asked to install from the optional-packages list.</summary>
    public List<int> RequestedOptionalPackageIds { get; set; } = new();
}

public sealed class InstalledPackageDto
{
    public int PackageId { get; set; }
    public string Version { get; set; } = string.Empty;
}

/// <summary>Server response to a poll.</summary>
/// <summary>An optional (self-service) package offered to a client.</summary>
public sealed class OptionalPackageDto
{
    public int PackageId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string Version { get; set; } = string.Empty;

    /// <summary>
    /// Opaque icon version token; null = no icon. Changes whenever the icon is
    /// replaced on the server. The agent fetches the icon bytes on demand via
    /// <see cref="SoftwareDeployment.Shared.ApiRoutes.PackageIcon"/> and only when
    /// this token differs from the one it already cached — so the icon never
    /// travels inside the (frequent) poll response.
    /// </summary>
    public string? IconVersion { get; set; }

    /// <summary>Icon file extension incl. dot (e.g. ".png"), to name the local cache file.</summary>
    public string? IconExtension { get; set; }
}

public sealed class PollResponse
{
    /// <summary>Current approval state. While Pending/Rejected, Tasks is empty.</summary>
    public ClientApprovalStatus Status { get; set; }

    /// <summary>How long the client should wait before polling again, in seconds.</summary>
    public int PollIntervalSeconds { get; set; } = 300;

    /// <summary>Packages that need to be (re)installed on this client right now.</summary>
    public List<DeploymentTaskDto> Tasks { get; set; } = new();

    /// <summary>Optional packages offered to this client for self-service installation.</summary>
    public List<OptionalPackageDto> OptionalPackages { get; set; } = new();

    /// <summary>Agent self-update offered by the server, or null if none/disabled.</summary>
    public AgentUpdateDto? AgentUpdate { get; set; }

    /// <summary>
    /// An admin asked to remove the agent from this PC (undeployment). The agent
    /// first confirms via <see cref="SoftwareDeployment.Shared.ApiRoutes.AgentRemoving"/>
    /// and only uninstalls itself when the server accepts that confirmation.
    /// Tasks and AgentUpdate are empty while this is set.
    /// </summary>
    public bool RemoveAgent { get; set; }
}

/// <summary>A newer agent build the client can update itself to.</summary>
public sealed class AgentUpdateDto
{
    /// <summary>Target agent version (e.g. "0.2.0.0").</summary>
    public string Version { get; set; } = string.Empty;

    /// <summary>SHA-256 (hex) of the update .zip, for verification.</summary>
    public string Sha256 { get; set; } = string.Empty;

    public long Size { get; set; }
}

/// <summary>Whether a task installs or removes the package on the client.</summary>
public enum DeploymentOperation
{
    Install = 0,
    Uninstall = 1,
}

/// <summary>A single unit of work handed to the client.</summary>
public sealed class DeploymentTaskDto
{
    public int PackageId { get; set; }
    public string PackageName { get; set; } = string.Empty;
    public string Version { get; set; } = string.Empty;

    /// <summary>Install (download + run installer) or Uninstall (run uninstall command).</summary>
    public DeploymentOperation Operation { get; set; } = DeploymentOperation.Install;

    public InstallerType InstallerType { get; set; }

    /// <summary>
    /// File inside the payload to execute (the setup.exe / package.msi / install.bat).
    /// Relative to the extracted payload root.
    /// </summary>
    public string CommandFileName { get; set; } = string.Empty;

    /// <summary>Arguments appended to the install command (e.g. "/qn /norestart").</summary>
    public string Arguments { get; set; } = string.Empty;

    /// <summary>
    /// For an Uninstall task: a full command line to run as-is (the per-client string
    /// the agent discovered in the registry). When set it takes precedence over
    /// CommandFileName/Arguments; the agent runs it via the shell.
    /// </summary>
    public string? UninstallString { get; set; }

    /// <summary>Original payload file name, so the client can name its download.</summary>
    public string PayloadFileName { get; set; } = string.Empty;

    /// <summary>SHA-256 (hex) of the payload, so the client can verify the download.</summary>
    public string PayloadSha256 { get; set; } = string.Empty;

    public long PayloadSize { get; set; }

    /// <summary>
    /// Exit codes that count as success, comma separated (default "0,3010").
    /// 3010 = success, reboot required.
    /// </summary>
    public string SuccessExitCodes { get; set; } = "0,3010";

    /// <summary>
    /// If true the payload is a .zip that must be extracted before running
    /// CommandFileName; if false CommandFileName is the payload itself.
    /// </summary>
    public bool PayloadIsArchive { get; set; }

    /// <summary>
    /// Comma-separated process names (without .exe) that must NOT be running; if one
    /// is open the client defers this task to a later poll.
    /// </summary>
    public string? BlockingProcesses { get; set; }

    /// <summary>
    /// Forced push (admin pressed "Force"): run now regardless of version/interval,
    /// and if a blocking app is open, terminate it, install, then restart the app.
    /// </summary>
    public bool Force { get; set; }

    /// <summary>
    /// Staggered installation: when non-empty, the agent runs these steps in order
    /// (within the single downloaded/extracted payload) instead of the flat
    /// CommandFileName/Arguments/SuccessExitCodes above, which are then ignored.
    /// Needed for products (e.g. TeamViewer) where a later step only makes sense
    /// once an earlier one has actually taken effect, not just exited.
    /// </summary>
    public List<DeploymentStepDto> Steps { get; set; } = new();

    /// <summary>
    /// Sender/title shown on any step's <see cref="DeploymentStepDto.UserNotice"/>
    /// dialog (e.g. "EDV Stadt Pfungstadt"). Server-configured; same for all tasks.
    /// </summary>
    public string? NoticeSender { get; set; }

    /// <summary>
    /// True only for a task built by <c>DeploymentService.BuildDebugTaskAsync</c>
    /// for the agent GUI's "Debug-Lauf": the client must then download the
    /// payload/step payloads via the debug-payload endpoints (no assignment
    /// check) and, on report, the server must log the result without touching
    /// ClientPackageStates (a test run is not a real rollout). Never set by the
    /// normal poll path.
    /// </summary>
    public bool IsDebugRun { get; set; }
}

/// <summary>
/// One step of a staggered installation. Runs after the previous step's
/// completion check has succeeded or timed out; a step whose own exit code is
/// not in <see cref="SuccessExitCodes"/> fails the whole package immediately.
/// </summary>
public sealed class DeploymentStepDto
{
    /// <summary>Database id; needed by the agent to build the download URL for
    /// an OwnPayload/InlineScript step (see <see cref="SourceType"/>).</summary>
    public int Id { get; set; }

    public int StepOrder { get; set; }

    /// <summary>Label for logs/UI, e.g. "TeamViewer Host installieren".</summary>
    public string Name { get; set; } = string.Empty;

    public InstallerType InstallerType { get; set; }

    /// <summary>
    /// Where the file executed by this step comes from. ArchiveFile (default):
    /// <see cref="CommandFileName"/> is a path inside the package version's
    /// shared payload (downloaded once for the whole task). OwnPayload/
    /// InlineScript: the step has its own payload, downloaded separately via
    /// <see cref="ApiRoutes.StepPayload"/>; CommandFileName is then only used
    /// when that own payload is itself an archive (<see cref="PayloadIsArchive"/>).
    /// </summary>
    public StepSourceType SourceType { get; set; } = StepSourceType.ArchiveFile;

    /// <summary>File inside the extracted payload to execute for this step
    /// (ArchiveFile), or inside the step's own extracted archive (OwnPayload/
    /// InlineScript with PayloadIsArchive). Otherwise unused — the downloaded
    /// own payload file itself is the command.</summary>
    public string CommandFileName { get; set; } = string.Empty;

    public string Arguments { get; set; } = string.Empty;

    /// <summary>Original file name of this step's own payload (OwnPayload/InlineScript).</summary>
    public string PayloadFileName { get; set; } = string.Empty;

    /// <summary>SHA-256 (hex) of this step's own payload, for download verification.</summary>
    public string PayloadSha256 { get; set; } = string.Empty;

    public long PayloadSize { get; set; }

    /// <summary>True if this step's own payload is a ZIP that must be extracted
    /// before running <see cref="CommandFileName"/>.</summary>
    public bool PayloadIsArchive { get; set; }

    /// <summary>Exit codes of CommandFileName that count as this step having run
    /// successfully (comma separated, default "0,3010").</summary>
    public string SuccessExitCodes { get; set; } = "0,3010";

    /// <summary>
    /// Optional freely defined command/script that confirms the step is truly
    /// done (not just that the installer process exited) — e.g. polling for a
    /// service, a registry value or a generated device id. Empty = no
    /// additional check; the step counts as done right after its exit code
    /// matches <see cref="SuccessExitCodes"/>.
    /// </summary>
    public string? CompletionCheckCommand { get; set; }

    public string? CompletionCheckArguments { get; set; }

    /// <summary>Exit codes of the completion check that mean "done" (default "0").</summary>
    public string CompletionCheckSuccessExitCodes { get; set; } = "0";

    /// <summary>How often the completion check is re-run while waiting.</summary>
    public int CompletionCheckPollIntervalSeconds { get; set; } = 5;

    /// <summary>
    /// Maximum time to wait for the completion check to succeed. If it never
    /// does, the agent proceeds to the next step anyway (timeout counts as
    /// "probably fine") and notes this in the step's part of the report.
    /// </summary>
    public int TimeoutSeconds { get; set; } = 60;

    /// <summary>
    /// Optional message shown to the logged-on user before this step runs (e.g.
    /// "Gleich erscheint ein Fenster, bitte auf 'Zulassen' klicken"). Displayed as a
    /// branded dialog (title = the task's <see cref="DeploymentTaskDto.NoticeSender"/>)
    /// in the interactive session. Empty = no notice.
    /// </summary>
    public string? UserNotice { get; set; }

    /// <summary>Optional per-step title for the notice dialog; empty = task's NoticeSender.</summary>
    public string? UserNoticeTitle { get; set; }

    /// <summary>When true, block until the user acknowledges the notice before running the step.</summary>
    public bool UserNoticeWait { get; set; }

    /// <summary>True = show the notice after the step; false = before it runs.</summary>
    public bool UserNoticeAfter { get; set; }
}
