using System.Security.Claims;
using SoftwareDeployment.Server.Api;
using SoftwareDeployment.Shared;

namespace SoftwareDeployment.Server.Services;

/// <summary>Reads the web-interface account's identity and role off its claims.</summary>
public static class PrincipalExtensions
{
    public static bool IsSuperAdmin(this ClaimsPrincipal? p)
        => p?.IsInRole(nameof(UserRole.SuperAdmin)) == true;

    public static bool IsGroupAdmin(this ClaimsPrincipal? p)
        => p?.IsInRole(nameof(UserRole.GroupAdmin)) == true;

    /// <summary>The numeric account id from the custom claim, or null.</summary>
    public static int? UserId(this ClaimsPrincipal? p)
        => int.TryParse(p?.FindFirst(AccountEndpoints.UserIdClaim)?.Value, out int id) ? id : null;

    /// <summary>The display name (falls back to empty).</summary>
    public static string DisplayName(this ClaimsPrincipal? p)
        => p?.Identity?.Name ?? string.Empty;
}
