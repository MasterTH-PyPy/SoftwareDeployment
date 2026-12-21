using SoftwareDeployment.Shared;

namespace SoftwareDeployment.Server.Data;

/// <summary>A machine running the client agent.</summary>
public sealed class ClientEntity
{
    public Guid Id { get; set; }

    public string MachineName { get; set; } = string.Empty;
    public string Domain { get; set; } = string.Empty;
    public string OsVersion { get; set; } = string.Empty;
    public string AgentVersion { get; set; } = string.Empty;

    /// <summary>Salted PBKDF2 hash of the api key handed out at registration.</summary>
    public string ApiKeyHash { get; set; } = string.Empty;

    public ClientApprovalStatus Status { get; set; } = ClientApprovalStatus.Pending;

    public DateTime RegisteredAtUtc { get; set; }
    public DateTime LastSeenUtc { get; set; } // UTC; DateTime for reliable SQLite translation

    /// <summary>SAM account name of the user seen on the most recent poll.</summary>
    public string? LastKnownUser { get; set; }

    // ---- machine certificate (mTLS) ----
    /// <summary>Thumbprint of the machine certificate bound to this client (first
    /// valid use; updated on renewal). Once set, the client must present a valid
    /// certificate for its machine name on every request.</summary>
    public string? CertificateThumbprint { get; set; }
    public string? CertificateSubject { get; set; }
    public DateTime? CertificateNotAfterUtc { get; set; }

    /// <summary>Until when this PC may use the debug run (access to every package).</summary>
    public DateTime? DebugAllowedUntilUtc { get; set; }

    // ---- agent undeployment (remove the agent itself from this PC) ----
    /// <summary>Set when an admin asked to remove the agent. The agent uninstalls itself
    /// on its next poll; if it doesn't answer, the server removes it remotely.</summary>
    public DateTime? AgentRemovalRequestedAtUtc { get; set; }

    /// <summary>When the agent confirmed it is uninstalling itself.</summary>
    public DateTime? AgentRemovalAckAtUtc { get; set; }

    /// <summary>When the remote fallback (uninstall via the push account) was started.</summary>
    public DateTime? AgentRemovalRemoteAtUtc { get; set; }

    /// <summary>Human-readable progress or error of the removal, shown in the admin UI.</summary>
    public string? AgentRemovalStatus { get; set; }

    public ICollection<ClientPackageStateEntity> PackageStates { get; set; } = new List<ClientPackageStateEntity>();
    public ICollection<InstallLogEntity> Logs { get; set; } = new List<InstallLogEntity>();
}

/// <summary>A deployable piece of software. Holds one or more versions.</summary>
public sealed class PackageEntity
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public bool IsEnabled { get; set; } = true;
    public DateTime CreatedAtUtc { get; set; }

    /// <summary>
    /// Self-service ("app store") package: offered to all clients for on-demand
    /// installation instead of being actively deployed. Once a client has it
    /// installed, the agent still keeps it up to date (version check).
    /// </summary>
    public bool IsOptional { get; set; }

    /// <summary>Stored name of an optional icon (PNG/ICO) shown as the app tile; null = none.</summary>
    public string? IconStoredName { get; set; }

    /// <summary>Original icon file name (for the extension / display).</summary>
    public string? IconFileName { get; set; }

    /// <summary>
    /// Account that created the package. Null = created by a super-admin / system
    /// (always global). A group-admin's packages carry their user id.
    /// </summary>
    public int? OwnerUserId { get; set; }

    /// <summary>Release state: group-admin packages start Pending until approved.</summary>
    public PackageApprovalStatus ApprovalStatus { get; set; } = PackageApprovalStatus.Approved;

    /// <summary>How often this package is deployed (once / every poll / interval).</summary>
    public ExecutionMode ExecutionMode { get; set; } = ExecutionMode.OnChange;

    /// <summary>Minutes between runs when <see cref="ExecutionMode"/> is Interval.</summary>
    public int IntervalMinutes { get; set; }

    /// <summary>
    /// Comma-separated process names (without .exe) that must NOT be running for an
    /// install to proceed. If one is open the run is deferred to a later poll.
    /// </summary>
    public string? BlockingProcesses { get; set; }

    // ---- dependencies ----
    /// <summary>Comma-separated ids of packages that must be installed (current
    /// version) on the client before this package is handed out. Missing
    /// dependencies are delivered first, even if they are not assigned.</summary>
    public string? DependsOnPackageIds { get; set; }

    // ---- maintenance window (server local time) ----
    /// <summary>Start of the maintenance window, "HH:mm". Empty = no window (any time).</summary>
    public string? WindowStart { get; set; }

    /// <summary>End of the maintenance window, "HH:mm". If earlier than the start,
    /// the window spans midnight (e.g. 22:00–05:00).</summary>
    public string? WindowEnd { get; set; }

    /// <summary>Comma-separated ISO weekdays (1 = Monday … 7 = Sunday) on which the
    /// window opens. Empty = every day.</summary>
    public string? WindowDays { get; set; }

    // ---- staged rollout ----
    /// <summary>Client group that receives a new current version immediately.
    /// Null = no staging (everyone at once).</summary>
    public int? PilotGroupId { get; set; }

    /// <summary>Hours after a version became current before it goes to all
    /// other clients.</summary>
    public int RolloutDelayHours { get; set; }

    public ICollection<PackageVersionEntity> Versions { get; set; } = new List<PackageVersionEntity>();
    public ICollection<AssignmentEntity> Assignments { get; set; } = new List<AssignmentEntity>();
}

/// <summary>A concrete version of a package, with its payload and run instructions.</summary>
public sealed class PackageVersionEntity
{
    public int Id { get; set; }
    public int PackageId { get; set; }
    public PackageEntity Package { get; set; } = null!;

    public string Version { get; set; } = string.Empty;

    public InstallerType InstallerType { get; set; }
    public string CommandFileName { get; set; } = string.Empty;
    public string Arguments { get; set; } = string.Empty;
    public string SuccessExitCodes { get; set; } = "0,3010";
    public bool PayloadIsArchive { get; set; }

    /// <summary>Optional uninstall command run on the client (e.g. "msiexec" or a full
    /// path). Empty = no uninstall defined, so removal is not offered.</summary>
    public string? UninstallCommand { get; set; }

    /// <summary>Arguments for the uninstall command (e.g. "/x {ProductCode} /qn").</summary>
    public string? UninstallArguments { get; set; }

    /// <summary>Original uploaded file name (for display / download naming).</summary>
    public string PayloadFileName { get; set; } = string.Empty;

    /// <summary>File name on the server's storage disk (a GUID, to avoid clashes).</summary>
    public string PayloadStoredName { get; set; } = string.Empty;

    public string PayloadSha256 { get; set; } = string.Empty;
    public long PayloadSize { get; set; }

    /// <summary>Exactly one version per package is the one currently rolled out.</summary>
    public bool IsCurrent { get; set; }

    /// <summary>When this version was made current (start of the pilot phase).
    /// Null = released to everyone (older data or pilot phase ended early).</summary>
    public DateTime? CurrentSinceUtc { get; set; }

    public DateTime CreatedAtUtc { get; set; }

    /// <summary>
    /// True when <see cref="PayloadFileName"/>/<see cref="PayloadStoredName"/> was
    /// generated from Batch/PowerShell source typed directly in the web interface
    /// (instead of an uploaded file), so the UI offers to re-open it as text.
    /// Only meaningful when <see cref="InstallerType"/> is Bat or PowerShell.
    /// </summary>
    public bool PayloadIsInlineScript { get; set; }

    /// <summary>
    /// Staggered installation: when non-empty, the agent runs these steps in
    /// order instead of the flat InstallerType/CommandFileName/Arguments/
    /// SuccessExitCodes above (which are then ignored). Ordered by StepOrder.
    /// </summary>
    public ICollection<PackageStepEntity> Steps { get; set; } = new List<PackageStepEntity>();
}

/// <summary>
/// One step of a package version's staggered installation. See
/// docs/architecture.md, "Gestaffelte Installation (Steps innerhalb eines
/// Pakets)", for the full rationale and the agent-side algorithm.
/// </summary>
public sealed class PackageStepEntity
{
    public int Id { get; set; }
    public int PackageVersionId { get; set; }
    public PackageVersionEntity PackageVersion { get; set; } = null!;

    /// <summary>Order within the package version; unique together with PackageVersionId.</summary>
    public int StepOrder { get; set; }

    /// <summary>Label for logs/UI, e.g. "TeamViewer Host installieren".</summary>
    public string Name { get; set; } = string.Empty;

    public InstallerType InstallerType { get; set; }

    /// <summary>
    /// Where <see cref="CommandFileName"/> comes from. ArchiveFile (default): a
    /// path inside the package version's shared payload. OwnPayload: this step
    /// has its own uploaded file (Payload* below). InlineScript: same as
    /// OwnPayload, but the file was generated from Batch/PowerShell source typed
    /// directly in the web interface (<see cref="PayloadFileName"/>/
    /// <see cref="PayloadStoredName"/> still point at the generated file, so
    /// serving it to the agent needs no special casing).
    /// </summary>
    public StepSourceType SourceType { get; set; } = StepSourceType.ArchiveFile;

    /// <summary>File inside the extracted payload to execute for this step.</summary>
    public string CommandFileName { get; set; } = string.Empty;

    public string Arguments { get; set; } = string.Empty;

    /// <summary>Original file name of this step's own payload (OwnPayload/InlineScript only).</summary>
    public string PayloadFileName { get; set; } = string.Empty;

    /// <summary>File name on the server's storage disk (a GUID) for this step's own payload.</summary>
    public string PayloadStoredName { get; set; } = string.Empty;

    public string PayloadSha256 { get; set; } = string.Empty;
    public long PayloadSize { get; set; }

    /// <summary>True if this step's own payload is a ZIP that must be extracted
    /// before running <see cref="CommandFileName"/> (OwnPayload/InlineScript only).</summary>
    public bool PayloadIsArchive { get; set; }

    /// <summary>Exit codes of CommandFileName that count as this step having run
    /// successfully (comma separated, default "0,3010").</summary>
    public string SuccessExitCodes { get; set; } = "0,3010";

    /// <summary>
    /// Optional freely defined command/script that confirms the step is truly
    /// done (not just that the installer process exited), e.g. polling for a
    /// service, a registry value or a generated device id. Null/empty = no
    /// additional check.
    /// </summary>
    public string? CompletionCheckCommand { get; set; }

    public string? CompletionCheckArguments { get; set; }

    /// <summary>Exit codes of the completion check that mean "done" (default "0").</summary>
    public string CompletionCheckSuccessExitCodes { get; set; } = "0";

    /// <summary>How often the completion check is re-run while waiting (seconds).</summary>
    public int CompletionCheckPollIntervalSeconds { get; set; } = 5;

    /// <summary>
    /// Maximum time to wait for the completion check to succeed (seconds). If it
    /// never does, the agent proceeds to the next step anyway (timeout counts as
    /// "probably fine").
    /// </summary>
    public int TimeoutSeconds { get; set; } = 60;

    /// <summary>
    /// Optional message shown to the logged-on user before this step runs, as a
    /// branded dialog in the interactive session. Null/empty = no notice.
    /// </summary>
    public string? UserNotice { get; set; }

    /// <summary>
    /// Optional title for this step's <see cref="UserNotice"/> dialog. Empty = fall
    /// back to the global notice sender (Settings.NoticeSender / OrganizationName).
    /// </summary>
    public string? UserNoticeTitle { get; set; }

    /// <summary>
    /// When true, the agent blocks until the user acknowledges the notice (clicks OK)
    /// before running this step; otherwise it shows the notice and continues.
    /// </summary>
    public bool UserNoticeWait { get; set; }

    /// <summary>True = show the notice after the step completed; false = before it runs.</summary>
    public bool UserNoticeAfter { get; set; }

    /// <summary>Disabled steps are skipped entirely (install and debug runs).</summary>
    public bool IsEnabled { get; set; } = true;
}

/// <summary>Links a package to an AD principal (computer / group / user) by SID.</summary>
public sealed class AssignmentEntity
{
    public int Id { get; set; }
    public int PackageId { get; set; }
    public PackageEntity Package { get; set; } = null!;

    public AssignmentTargetType TargetType { get; set; }

    /// <summary>The principal's SID — stable even if it is renamed.</summary>
    public string TargetSid { get; set; } = string.Empty;

    /// <summary>Display name captured at assignment time (for the admin UI).</summary>
    public string TargetName { get; set; } = string.Empty;

    /// <summary>
    /// When true, this row EXCLUDES the target from the package instead of
    /// assigning it: even though it is covered by a broader include (e.g. an
    /// "all computers" group, or the package was forced server-wide), this
    /// specific user/group/computer/client never receives it. Exclusions always
    /// win over an include for the same package. A per-client "Force" click on
    /// the client page still overrides an exclusion (same as it already
    /// overrides "not assigned"); an "Uninstall" request always wins last.
    /// Exclusions do not block a package that is pulled in only as a hard
    /// dependency of another package the target IS assigned.
    /// </summary>
    public bool IsExclusion { get; set; }

    /// <summary>
    /// When true, this (include) assignment OFFERS the package for self-service
    /// instead of installing it automatically: covered clients see it in their
    /// optional-packages list and install it on demand. Ignored on exclusions.
    /// </summary>
    public bool IsOptional { get; set; }

    public DateTime CreatedAtUtc { get; set; }
}

/// <summary>Current installed state of one package on one client (for the overview).</summary>
public sealed class ClientPackageStateEntity
{
    public long Id { get; set; }
    public Guid ClientId { get; set; }
    public ClientEntity Client { get; set; } = null!;

    public int PackageId { get; set; }
    public string InstalledVersion { get; set; } = string.Empty;
    public InstallResultStatus Status { get; set; }
    public DateTime UpdatedAtUtc { get; set; }

    /// <summary>Set when an admin forced this package; cleared when the client reports back.</summary>
    public DateTime? ForceRequestedAtUtc { get; set; }

    /// <summary>Set when an admin requested removal; cleared when the client reports the
    /// uninstall (on success the whole state row is removed).</summary>
    public DateTime? UninstallRequestedAtUtc { get; set; }

    /// <summary>Uninstall command line the agent discovered in the registry after
    /// installing on THIS client (preferred over the version's manual command).</summary>
    public string? UninstallString { get; set; }
}

/// <summary>Historical log line for one install attempt.</summary>
public sealed class InstallLogEntity
{
    public long Id { get; set; }
    public Guid ClientId { get; set; }
    public ClientEntity Client { get; set; } = null!;

    public int PackageId { get; set; }
    public string PackageName { get; set; } = string.Empty;
    public string Version { get; set; } = string.Empty;

    public InstallResultStatus Status { get; set; }
    public int? ExitCode { get; set; }
    public string? Message { get; set; }

    /// <summary>The command that was executed (installer type + file + arguments).</summary>
    public string? Command { get; set; }

    /// <summary>
    /// True for a "Debug-Lauf" (see docs/architecture.md): an admin-triggered
    /// test run of a package version directly on one client, outside the
    /// normal rollout. Logged here for traceability, but never reflected in
    /// ClientPackageStates.
    /// </summary>
    public bool IsDebugRun { get; set; }

    public DateTime StartedAtUtc { get; set; }
    public DateTime FinishedAtUtc { get; set; }
    public DateTime ReportedAtUtc { get; set; }
}

/// <summary>Audit trail of administrative actions (who did what, when).</summary>
public sealed class AuditLogEntity
{
    public long Id { get; set; }
    public DateTime TimestampUtc { get; set; }
    public string Actor { get; set; } = "admin";
    public string Action { get; set; } = string.Empty;
    public string? Target { get; set; }
    public string? Detail { get; set; }
}

/// <summary>A web-interface account. The built-in "admin" account is a SuperAdmin
/// and is kept in sync with the bootstrap admin password.</summary>
public sealed class AppUserEntity
{
    public int Id { get; set; }

    /// <summary>Login name, unique, case-insensitive.</summary>
    public string Username { get; set; } = string.Empty;

    /// <summary>Friendly name shown in the UI; falls back to the username.</summary>
    public string DisplayName { get; set; } = string.Empty;

    /// <summary>Salted PBKDF2 hash of the account password (empty for AD accounts).</summary>
    public string PasswordHash { get; set; } = string.Empty;

    /// <summary>Where the password is checked: local hash or Active Directory.</summary>
    public AuthSource AuthSource { get; set; } = AuthSource.Local;

    public UserRole Role { get; set; } = UserRole.GroupAdmin;

    public bool IsActive { get; set; } = true;

    /// <summary>True for the protected, undeletable built-in "admin" account.</summary>
    public bool IsBuiltIn { get; set; }

    public DateTime CreatedUtc { get; set; }
    public DateTime? LastLoginUtc { get; set; }

    /// <summary>
    /// Random value that changes whenever the account's credentials or privileges
    /// change (password, role, active state). It is copied into the login cookie;
    /// a mismatch invalidates every existing session of that user.
    /// </summary>
    public string? SecurityStamp { get; set; }
}

/// <summary>Single-row table holding global server configuration.</summary>
/// <summary>A named collection of clients ("alles": AD computers/groups/users by SID,
/// and directly-registered clients). Group admins are scoped to these.</summary>
public sealed class ClientGroupEntity
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public DateTime CreatedUtc { get; set; }
}

/// <summary>One member of a client group. Mirrors the assignment target shape so the
/// same matching rules apply: AD principals by SID, or a direct client by its id.</summary>
public sealed class ClientGroupMemberEntity
{
    public int Id { get; set; }
    public int GroupId { get; set; }
    public AssignmentTargetType TargetType { get; set; }

    /// <summary>AD principal SID, or (for TargetType.Client) the client's id as text.</summary>
    public string TargetSid { get; set; } = string.Empty;

    /// <summary>Display name captured when the member was added.</summary>
    public string TargetName { get; set; } = string.Empty;

    public DateTime CreatedUtc { get; set; }
}

/// <summary>Assigns a (group-admin) user to a client group with a rights level.</summary>
public sealed class UserGroupEntity
{
    public int Id { get; set; }
    public int UserId { get; set; }
    public int GroupId { get; set; }
    public GroupAdminRights Rights { get; set; } = GroupAdminRights.ReadOnly;
}

/// <summary>Effective SIDs of a client (computer + nested groups + last user),
/// cached at poll time so group membership is a pure database intersection.</summary>
public sealed class ClientSidEntity
{
    public long Id { get; set; }
    public Guid ClientId { get; set; }
    public string Sid { get; set; } = string.Empty;
}

/// <summary>Kind of remote operation on the agent itself.</summary>
public enum AgentPushKind
{
    Install = 0,
    Uninstall = 1,
}

public enum AgentPushStatus
{
    Queued = 0,
    Running = 1,
    Succeeded = 2,
    Failed = 3,
}

/// <summary>
/// One remote install or uninstall of the agent on a target PC, carried out by the
/// server via the target's ADMIN$ share and a temporary remote service, running
/// under the configured push account.
/// </summary>
public sealed class AgentPushJobEntity
{
    public int Id { get; set; }
    public AgentPushKind Kind { get; set; }

    /// <summary>Host name or FQDN as selected/entered.</summary>
    public string TargetHost { get; set; } = string.Empty;

    /// <summary>Linked client: for an uninstall the client being removed; for an
    /// install the client that registered afterwards (if found).</summary>
    public Guid? ClientId { get; set; }

    public AgentPushStatus Status { get; set; }

    /// <summary>Current step while running, e.g. "Kopiere Setup".</summary>
    public string? Stage { get; set; }

    /// <summary>Result or error message.</summary>
    public string? Message { get; set; }

    /// <summary>Tail of the remote setup/uninstall log, for diagnostics.</summary>
    public string? Log { get; set; }

    public int? ExitCode { get; set; }
    public string RequestedBy { get; set; } = string.Empty;
    public DateTime CreatedUtc { get; set; }
    public DateTime? StartedUtc { get; set; }
    public DateTime? FinishedUtc { get; set; }
}

public sealed class SettingsEntity
{
    public int Id { get; set; } = 1;

    public int PollIntervalSeconds { get; set; } = 300;
    public bool AutoApproveClients { get; set; }
    public string OrganizationName { get; set; } = "Software Deployment";

    /// <summary>
    /// Customer-specific CSS injected after the base stylesheet, so the look can be
    /// rebranded (overriding the :root CSS variables) without recompiling.
    /// </summary>
    public string? CustomCss { get; set; }

    /// <summary>Admin password for the web interface (PBKDF2 hash).</summary>
    public string? AdminPasswordHash { get; set; }

    /// <summary>
    /// Enrollment key required at client installation, stored DPAPI-protected
    /// (never in clear text). Decrypted only to display it in the admin UI and
    /// to verify incoming registrations.
    /// </summary>
    public string? EnrollmentKeyProtected { get; set; }

    /// <summary>Last bootstrap-secrets revision applied, so we re-seed only on change.</summary>
    public int AppliedSecretsRevision { get; set; }

    /// <summary>
    /// Public HTTPS base URL (host/IP + port) that clients should connect to, e.g.
    /// https://deploy.example.local:8443. Persisted so the admin UI can build a
    /// ready-to-use install string. Does not affect how the server binds.
    /// </summary>
    public string? PublicBaseUrl { get; set; }

    /// <summary>
    /// Sender/title shown on user-notice dialogs the agent raises before a step
    /// (e.g. "EDV Stadt Pfungstadt"). Empty = fall back to <see cref="OrganizationName"/>.
    /// </summary>
    public string? NoticeSender { get; set; }

    // ---- Active Directory login ----
    /// <summary>When true, users may log in with their AD credentials.</summary>
    public bool AdLoginEnabled { get; set; }

    /// <summary>
    /// AD group (sAMAccountName, CN, DN or SID) whose members become normal admins
    /// (GroupAdmin, scoped to their assigned client groups). Empty = no AD admins.
    /// </summary>
    public string? AdAdminGroup { get; set; }

    /// <summary>
    /// Semicolon-separated AD login names that are elevated to Super-Admin. The
    /// built-in local "admin" is always Super-Admin regardless of this list.
    /// </summary>
    public string? SuperAdminLogins { get; set; }

    // ---- agent self-update ----
    public bool AgentUpdateEnabled { get; set; }
    public string? AgentUpdateVersion { get; set; }
    public string? AgentUpdatePayloadName { get; set; }
    public string? AgentUpdateSha256 { get; set; }
    public long AgentUpdateSize { get; set; }

    // ---- agent push (remote installation of the agent itself) ----
    /// <summary>
    /// Account the server uses to reach target PCs (ADMIN$ share + remote service
    /// control), e.g. "PFUNGSTADT\svc-agentpush". Must be a local administrator on
    /// the clients; a dedicated account (not a domain admin) is recommended.
    /// </summary>
    public string? PushUsername { get; set; }

    /// <summary>Password of <see cref="PushUsername"/>, DPAPI-protected (never clear text).</summary>
    public string? PushPasswordProtected { get; set; }

    /// <summary>Stored agent setup (SoftwareDeployment-Agent-Setup.exe) pushed to new PCs.</summary>
    public string? AgentSetupStoredName { get; set; }
    public string? AgentSetupFileName { get; set; }
    public string? AgentSetupSha256 { get; set; }
    public long AgentSetupSize { get; set; }
    public DateTime? AgentSetupUploadedUtc { get; set; }

    // ---- maintenance ----
    /// <summary>Installation logs older than this are deleted; 0 = keep forever.</summary>
    public int LogRetentionDays { get; set; } = 180;

    /// <summary>Number of daily database backups to keep.</summary>
    public int BackupKeepCount { get; set; } = 14;

    // ---- access restriction (see NetworkFilter); empty = everyone ----
    public string? AllowedClientNetworks { get; set; }
    public string? AllowedAdminNetworks { get; set; }
}
