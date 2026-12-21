using SoftwareDeployment.Shared;

namespace SoftwareDeployment.Server.Services;

/// <summary>
/// Read-only access to Active Directory. Used by the admin web interface to pick
/// assignment targets, and by the deployment resolver to work out which
/// computer/group/user SIDs apply to a polling client.
/// </summary>
public interface IDirectoryService
{
    /// <summary>True when the server is domain-joined and AD APIs are usable (Windows only).</summary>
    bool IsAvailable { get; }

    /// <summary>Probe the current domain; never throws.</summary>
    DomainInfo GetDomainInfo();

    /// <summary>Search principals of a kind by (optional) name fragment.</summary>
    IReadOnlyList<DirectoryPrincipal> Search(AssignmentTargetType kind, string? filter, int max = 100);

    /// <summary>
    /// Computer accounts with host name, OS, container and last logon — used to pick
    /// targets for the agent push. Optional name fragment filter. Never throws.
    /// </summary>
    IReadOnlyList<DirectoryComputer> ListComputers(string? filter, int max = 5000);

    /// <summary>
    /// Validates a domain user's credentials by attempting an authenticated LDAP bind
    /// against the joined domain. Returns false when AD is unavailable or the
    /// credentials are wrong. Never throws.
    /// </summary>
    bool ValidateCredentials(string username, string password);

    /// <summary>
    /// True if <paramref name="username"/> is a (transitive, nested) member of the
    /// group identified by <paramref name="groupIdentifier"/> — a sAMAccountName, CN,
    /// distinguishedName or SID string. Returns false when AD is unavailable or there
    /// is no match. Never throws.
    /// </summary>
    bool IsUserInGroup(string username, string groupIdentifier);

    /// <summary>
    /// All SIDs that apply to a client: the computer account SID + its recursive
    /// group SIDs, plus the logged-on user SID + its recursive group SIDs. These
    /// are matched against assignment SIDs to decide what the client should get.
    /// Null when the directory could not be queried - which is not the same as "none".
    /// </summary>
    IReadOnlyCollection<string>? GetEffectiveSids(string machineName, string? userName);
}
