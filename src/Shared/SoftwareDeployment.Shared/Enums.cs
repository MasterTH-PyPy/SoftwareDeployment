namespace SoftwareDeployment.Shared;

/// <summary>
/// How an install command is executed on the client. Mirrors the original
/// GPO script, which supported exe / msiexec / bat.
/// </summary>
public enum InstallerType
{
    /// <summary>Run an executable directly with arguments.</summary>
    Exe = 0,

    /// <summary>Install an MSI via <c>msiexec /i &lt;file&gt; &lt;args&gt;</c>.</summary>
    Msi = 1,

    /// <summary>Run a batch file through <c>cmd.exe /c</c>.</summary>
    Bat = 2,

    /// <summary>Run a PowerShell script through <c>powershell.exe</c>.</summary>
    PowerShell = 3,
}

/// <summary>
/// Where a package step's own installation file comes from. See
/// docs/architecture.md, "Gestaffelte Installation".
/// </summary>
public enum StepSourceType
{
    /// <summary>File inside the package version's shared (usually ZIP) payload —
    /// the original, and still default, behaviour.</summary>
    ArchiveFile = 0,

    /// <summary>The step has its own uploaded file (EXE/MSI/BAT/PS1 or ZIP),
    /// independent of the package version's main payload.</summary>
    OwnPayload = 1,

    /// <summary>The step's Batch/PowerShell source was typed directly in the
    /// web interface; the server stores it as a generated script file and
    /// serves it exactly like an uploaded OwnPayload.</summary>
    InlineScript = 2,
}

/// <summary>Approval state of a registered client. New clients start as Pending.</summary>
public enum ClientApprovalStatus
{
    Pending = 0,
    Approved = 1,
    Rejected = 2,
}

/// <summary>What a package assignment targets.</summary>
public enum AssignmentTargetType
{
    // AD principals (require a domain-joined server).
    Computer = 0,
    Group = 1,
    User = 2,

    /// <summary>
    /// A directly registered client, matched by its client id — needs no AD.
    /// Used for local testing without a domain and for pilot rollouts.
    /// </summary>
    Client = 3,
}

/// <summary>How often a package is handed out to a client.</summary>
public enum ExecutionMode
{
    /// <summary>Only when the installed version differs from the current one (default).</summary>
    OnChange = 0,

    /// <summary>On every poll (e.g. a recurring timesync).</summary>
    Always = 1,

    /// <summary>
    /// When the last run on that client is longer ago than the configured interval
    /// (also the "if last run &gt; 24h then run" window for machines that missed a
    /// GPO/login run, e.g. VPN without WLAN at logon).
    /// </summary>
    Interval = 2,
}

/// <summary>Outcome of a single install attempt, reported back by the client.</summary>
public enum InstallResultStatus
{
    Pending = 0,
    Running = 1,
    Success = 2,
    Failed = 3,
    /// <summary>Install was skipped because the installed version already matched.</summary>
    Skipped = 4,

    /// <summary>Postponed because a blocking application was open on the client.</summary>
    Deferred = 5,
}

/// <summary>Role of a web-interface user.</summary>
public enum UserRole
{
    /// <summary>Full access to everything, including user management.</summary>
    SuperAdmin = 0,

    /// <summary>
    /// Scoped administrator: may only see and act on the groups assigned to them,
    /// with the rights configured per group (see <see cref="GroupAdminRights"/>).
    /// </summary>
    GroupAdmin = 1,
}

/// <summary>What a group administrator is allowed to do within their groups.</summary>
public enum GroupAdminRights
{
    /// <summary>May only view clients, package states and the protocol/log.</summary>
    ReadOnly = 0,

    /// <summary>May additionally assign packages to, and force them on, clients in the group.</summary>
    AssignAndForce = 1,
}

/// <summary>Release state of a package. Group-admin-created packages start Pending
/// and only become usable for everyone once a Super-Admin approves them.</summary>
public enum PackageApprovalStatus
{
    /// <summary>Awaiting super-admin approval; usable only by its owner.</summary>
    Pending = 0,

    /// <summary>Released: available to all admins.</summary>
    Approved = 1,
}

/// <summary>How a web-interface account is authenticated.</summary>
public enum AuthSource
{
    /// <summary>Local account with a password hash stored in the database.</summary>
    Local = 0,

    /// <summary>
    /// Active Directory account: the username is an AD login; the password is
    /// validated against the domain the server is joined to. No local password.
    /// </summary>
    ActiveDirectory = 1,
}
