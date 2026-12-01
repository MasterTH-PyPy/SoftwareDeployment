using System.Security.Claims;
using SoftwareDeployment.Server.Api;
using SoftwareDeployment.Server.Data;

namespace SoftwareDeployment.Server.Services;

/// <summary>
/// Checks a login cookie against the current database state, so that deactivating
/// a user, changing their role or resetting their password takes effect at once
/// instead of only when the cookie expires.
/// </summary>
public static class SessionValidator
{
    /// <summary>Claim carrying the user's security stamp at sign-in time.</summary>
    public const string SecurityStampClaim = "sd:stamp";

    public static async Task<bool> IsValidAsync(ClaimsPrincipal? principal, UserService users, CancellationToken ct = default)
    {
        if (principal?.Identity?.IsAuthenticated != true) return false;
        if (!int.TryParse(principal.FindFirst(AccountEndpoints.UserIdClaim)?.Value, out int uid)) return false;

        AppUserEntity? user = await users.GetAsync(uid, ct);
        if (user is null || !user.IsActive) return false;

        if (principal.FindFirst(ClaimTypes.Role)?.Value != user.Role.ToString()) return false;

        // Sessions issued before stamps existed carry no claim; they stay valid
        // until the user's stamp is first set (by any password/role/state change).
        string cookieStamp = principal.FindFirst(SecurityStampClaim)?.Value ?? string.Empty;
        string dbStamp = user.SecurityStamp ?? string.Empty;
        return string.Equals(cookieStamp, dbStamp, StringComparison.Ordinal);
    }
}
