using SoftwareDeployment.Server.Data;
using SoftwareDeployment.Shared;

namespace SoftwareDeployment.Server.Services;

/// <summary>
/// AD-backed web login: validates domain credentials, derives the role from the
/// configured super-admin list and admin group, and provisions/refreshes a local
/// shadow account so audit and group scoping work.
/// </summary>
public sealed class AdLoginService(
    IDirectoryService directory,
    SettingsService settings,
    UserService users,
    ILogger<AdLoginService> logger)
{
    /// <summary>
    /// Attempts an AD login. Returns the (provisioned/refreshed) account on success,
    /// or null when AD login is disabled, the credentials are wrong, or the user is
    /// authenticated but not authorized (neither super-admin nor in the admin group).
    /// The caller still checks IsActive.
    /// </summary>
    public async Task<AppUserEntity?> TryLoginAsync(string username, string password, CancellationToken ct = default)
    {
        SettingsEntity s = await settings.GetAsync(ct);
        if (!s.AdLoginEnabled) return null;
        if (!directory.ValidateCredentials(username, password)) return null;

        UserRole? role = ResolveRole(username, s);
        if (role is null)
        {
            logger.LogInformation(
                "AD login for {User}: credentials valid but not authorized (not a super-admin and not in the admin group).",
                username);
            return null;
        }

        return await users.UpsertAdUserAsync(username, role.Value, ct: ct);
    }

    /// <summary>Resolves the role for an AD user from settings, or null if not an admin at all.</summary>
    public UserRole? ResolveRole(string username, SettingsEntity s)
    {
        if (IsListedSuperAdmin(username, s.SuperAdminLogins)) return UserRole.SuperAdmin;
        if (!string.IsNullOrWhiteSpace(s.AdAdminGroup) && directory.IsUserInGroup(username, s.AdAdminGroup!))
            return UserRole.GroupAdmin;
        return null;
    }

    /// <summary>True if the (bare) login name appears in the semicolon/comma/newline list.</summary>
    public static bool IsListedSuperAdmin(string username, string? superAdminLogins)
    {
        if (string.IsNullOrWhiteSpace(superAdminLogins)) return false;
        string u = UserService.Normalize(username);
        return superAdminLogins
            .Split([';', ',', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Any(entry => UserService.Normalize(entry) == u);
    }
}
