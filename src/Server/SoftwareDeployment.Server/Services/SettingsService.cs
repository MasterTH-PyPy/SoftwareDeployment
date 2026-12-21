using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using SoftwareDeployment.Server.Data;
using SoftwareDeployment.Shared.Security;

namespace SoftwareDeployment.Server.Services;

/// <summary>
/// Reads and writes the single global settings row. Uses a short-lived context
/// per call (via the factory) so it is safe to use from both the request
/// pipeline and long-lived Blazor circuits.
/// </summary>
public sealed class SettingsService(
    IDbContextFactory<DeploymentDbContext> dbFactory,
    ISecretProtector protector,
    BrandingService branding)
{
    public async Task<SettingsEntity> GetAsync(CancellationToken ct = default)
    {
        await using DeploymentDbContext db = await dbFactory.CreateDbContextAsync(ct);
        SettingsEntity s = await EnsureAsync(db, ct);
        branding.OrganizationName = s.OrganizationName; // keep display name in sync
        branding.CustomCss = CssSanitizer.Sanitize(s.CustomCss); // defense in depth
        return s;
    }

    public async Task SaveCustomCssAsync(string? customCss, CancellationToken ct = default)
    {
        await using DeploymentDbContext db = await dbFactory.CreateDbContextAsync(ct);
        SettingsEntity s = await EnsureAsync(db, ct);
        string sanitized = CssSanitizer.Sanitize(customCss);
        s.CustomCss = string.IsNullOrWhiteSpace(sanitized) ? null : sanitized;
        await db.SaveChangesAsync(ct);
        branding.CustomCss = s.CustomCss ?? string.Empty; // apply on next full page load
    }

    public async Task SaveGeneralAsync(
        int pollIntervalSeconds, bool autoApprove, string organizationName,
        string? noticeSender = null, CancellationToken ct = default)
    {
        await using DeploymentDbContext db = await dbFactory.CreateDbContextAsync(ct);
        SettingsEntity s = await EnsureAsync(db, ct);
        s.PollIntervalSeconds = Math.Clamp(pollIntervalSeconds, 30, 86_400);
        s.AutoApproveClients = autoApprove;
        s.OrganizationName = string.IsNullOrWhiteSpace(organizationName) ? "Software Deployment" : organizationName.Trim();
        s.NoticeSender = string.IsNullOrWhiteSpace(noticeSender) ? null : noticeSender.Trim();
        await db.SaveChangesAsync(ct);
        branding.OrganizationName = s.OrganizationName; // reflect immediately in the UI
    }

    /// <summary>
    /// Stores the public HTTPS base URL clients connect to (host/IP + port) for the
    /// install string. TLS is enforced: a bare host or an http:// URL is upgraded to
    /// https://. Returns the normalized value (null when cleared).
    /// </summary>
    public async Task<string?> SavePublicBaseUrlAsync(string? baseUrl, CancellationToken ct = default)
    {
        string? normalized = NormalizeBaseUrl(baseUrl);
        await using DeploymentDbContext db = await dbFactory.CreateDbContextAsync(ct);
        SettingsEntity s = await EnsureAsync(db, ct);
        s.PublicBaseUrl = normalized;
        await db.SaveChangesAsync(ct);
        return normalized;
    }

    /// <summary>Trims, drops a trailing slash, and forces an https:// scheme (no plaintext).</summary>
    public static string? NormalizeBaseUrl(string? baseUrl)
    {
        string v = (baseUrl ?? string.Empty).Trim().TrimEnd('/');
        if (v.Length == 0) return null;
        if (v.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            v = "https://" + v["http://".Length..];
        else if (!v.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            v = "https://" + v;
        return v;
    }

    // ---- maintenance / access restriction ---------------------------------

    public async Task SaveMaintenanceAsync(int logRetentionDays, int backupKeepCount, CancellationToken ct = default)
    {
        await using DeploymentDbContext db = await dbFactory.CreateDbContextAsync(ct);
        SettingsEntity s = await EnsureAsync(db, ct);
        s.LogRetentionDays = Math.Clamp(logRetentionDays, 0, 3650);
        s.BackupKeepCount = Math.Clamp(backupKeepCount, 1, 365);
        await db.SaveChangesAsync(ct);
    }

    public async Task SaveNetworksAsync(string? clientNetworks, string? adminNetworks, CancellationToken ct = default)
    {
        await using DeploymentDbContext db = await dbFactory.CreateDbContextAsync(ct);
        SettingsEntity s = await EnsureAsync(db, ct);
        s.AllowedClientNetworks = string.IsNullOrWhiteSpace(clientNetworks) ? null : clientNetworks.Trim();
        s.AllowedAdminNetworks = string.IsNullOrWhiteSpace(adminNetworks) ? null : adminNetworks.Trim();
        await db.SaveChangesAsync(ct);
    }

    // ---- Active Directory login -----------------------------------------

    public async Task SaveAdLoginAsync(
        bool enabled, string? adminGroup, string? superAdminLogins, CancellationToken ct = default)
    {
        await using DeploymentDbContext db = await dbFactory.CreateDbContextAsync(ct);
        SettingsEntity s = await EnsureAsync(db, ct);
        s.AdLoginEnabled = enabled;
        s.AdAdminGroup = string.IsNullOrWhiteSpace(adminGroup) ? null : adminGroup.Trim();
        s.SuperAdminLogins = string.IsNullOrWhiteSpace(superAdminLogins) ? null : superAdminLogins.Trim();
        await db.SaveChangesAsync(ct);
    }

    // ---- agent self-update ----------------------------------------------

    /// <summary>Store new agent update metadata; returns the previous payload name (for cleanup).</summary>
    public async Task<string?> SaveAgentUpdateAsync(
        string version, string payloadName, string sha256, long size, CancellationToken ct = default)
    {
        await using DeploymentDbContext db = await dbFactory.CreateDbContextAsync(ct);
        SettingsEntity s = await EnsureAsync(db, ct);
        string? previous = s.AgentUpdatePayloadName;

        s.AgentUpdateVersion = version.Trim();
        s.AgentUpdatePayloadName = payloadName;
        s.AgentUpdateSha256 = sha256;
        s.AgentUpdateSize = size;
        s.AgentUpdateEnabled = true;
        await db.SaveChangesAsync(ct);

        return previous == payloadName ? null : previous;
    }

    public async Task SetAgentUpdateEnabledAsync(bool enabled, CancellationToken ct = default)
    {
        await using DeploymentDbContext db = await dbFactory.CreateDbContextAsync(ct);
        SettingsEntity s = await EnsureAsync(db, ct);
        s.AgentUpdateEnabled = enabled;
        await db.SaveChangesAsync(ct);
    }

    // ---- agent push ------------------------------------------------------

    /// <summary>
    /// Stores the push account. The password is DPAPI-protected at rest and never
    /// shown again; an empty <paramref name="newPassword"/> keeps the stored one.
    /// An empty username removes the account altogether.
    /// </summary>
    public async Task SavePushAccountAsync(string? username, string? newPassword, CancellationToken ct = default)
    {
        await using DeploymentDbContext db = await dbFactory.CreateDbContextAsync(ct);
        SettingsEntity s = await EnsureAsync(db, ct);
        s.PushUsername = string.IsNullOrWhiteSpace(username) ? null : username.Trim();
        if (s.PushUsername is null)
            s.PushPasswordProtected = null;
        else if (!string.IsNullOrEmpty(newPassword))
            s.PushPasswordProtected = protector.Protect(newPassword);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>The push account with its decrypted password, or null if not (fully) configured.</summary>
    public async Task<(string Username, string Password)?> GetPushCredentialAsync(CancellationToken ct = default)
    {
        await using DeploymentDbContext db = await dbFactory.CreateDbContextAsync(ct);
        SettingsEntity s = await EnsureAsync(db, ct);
        if (string.IsNullOrEmpty(s.PushUsername) || string.IsNullOrEmpty(s.PushPasswordProtected))
            return null;
        return (s.PushUsername, protector.Unprotect(s.PushPasswordProtected));
    }

    /// <summary>Stores a newly uploaded agent setup; returns the previous stored name for cleanup.</summary>
    public async Task<string?> SaveAgentSetupAsync(
        string storedName, string fileName, string sha256, long size, CancellationToken ct = default)
    {
        await using DeploymentDbContext db = await dbFactory.CreateDbContextAsync(ct);
        SettingsEntity s = await EnsureAsync(db, ct);
        string? previous = s.AgentSetupStoredName;

        s.AgentSetupStoredName = storedName;
        s.AgentSetupFileName = fileName;
        s.AgentSetupSha256 = sha256;
        s.AgentSetupSize = size;
        s.AgentSetupUploadedUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);

        return previous == storedName ? null : previous;
    }

    // ---- admin password --------------------------------------------------

    public async Task<bool> HasAdminPasswordAsync(CancellationToken ct = default)
    {
        SettingsEntity s = await GetAsync(ct);
        return !string.IsNullOrEmpty(s.AdminPasswordHash);
    }

    /// <summary>The stored bootstrap admin password hash (empty when none set yet).</summary>
    public async Task<string?> GetAdminPasswordHashAsync(CancellationToken ct = default)
    {
        SettingsEntity s = await GetAsync(ct);
        return s.AdminPasswordHash;
    }

    public async Task SetAdminPasswordAsync(string newPassword, CancellationToken ct = default)
    {
        await using DeploymentDbContext db = await dbFactory.CreateDbContextAsync(ct);
        SettingsEntity s = await EnsureAsync(db, ct);
        s.AdminPasswordHash = PasswordHasher.Hash(newPassword);
        await db.SaveChangesAsync(ct);
    }

    public async Task<bool> VerifyAdminPasswordAsync(string password, CancellationToken ct = default)
    {
        SettingsEntity s = await GetAsync(ct);
        return PasswordHasher.Verify(password, s.AdminPasswordHash);
    }

    // ---- enrollment key --------------------------------------------------

    public async Task<string> GetEnrollmentKeyAsync(CancellationToken ct = default)
    {
        await using DeploymentDbContext db = await dbFactory.CreateDbContextAsync(ct);
        SettingsEntity s = await EnsureAsync(db, ct);
        return protector.Unprotect(s.EnrollmentKeyProtected!);
    }

    public async Task<string> RegenerateEnrollmentKeyAsync(CancellationToken ct = default)
    {
        await using DeploymentDbContext db = await dbFactory.CreateDbContextAsync(ct);
        SettingsEntity s = await EnsureAsync(db, ct);
        string key = GenerateEnrollmentKey();
        s.EnrollmentKeyProtected = protector.Protect(key);
        await db.SaveChangesAsync(ct);
        return key;
    }

    public async Task<bool> VerifyEnrollmentKeyAsync(string provided, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(provided)) return false;
        string expected = await GetEnrollmentKeyAsync(ct);
        return CryptographicOperations.FixedTimeEquals(
            System.Text.Encoding.UTF8.GetBytes(Normalize(provided)),
            System.Text.Encoding.UTF8.GetBytes(Normalize(expected)));
    }

    // ---- helpers ---------------------------------------------------------

    private async Task<SettingsEntity> EnsureAsync(DeploymentDbContext db, CancellationToken ct)
    {
        SettingsEntity? s = await db.Settings.FirstOrDefaultAsync(ct);
        if (s is null)
        {
            s = new SettingsEntity { Id = 1 };
            db.Settings.Add(s);
        }
        // Always make sure an enrollment key exists.
        if (string.IsNullOrEmpty(s.EnrollmentKeyProtected))
            s.EnrollmentKeyProtected = protector.Protect(GenerateEnrollmentKey());

        await db.SaveChangesAsync(ct);
        return s;
    }

    private static string Normalize(string key)
        => key.Trim().Replace("-", string.Empty).ToUpperInvariant();

    /// <summary>Readable 20-char key in 4 groups, no ambiguous characters.</summary>
    private static string GenerateEnrollmentKey()
    {
        const string alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789"; // no I,O,0,1
        Span<char> chars = stackalloc char[20];
        for (int i = 0; i < chars.Length; i++)
            chars[i] = alphabet[RandomNumberGenerator.GetInt32(alphabet.Length)];

        // 20 characters + 3 separators ("-----" every 5) = 23.
        return string.Create(23, chars.ToArray(), static (dst, src) =>
        {
            int j = 0;
            for (int i = 0; i < src.Length; i++)
            {
                if (i > 0 && i % 5 == 0) dst[j++] = '-';
                dst[j++] = src[i];
            }
        });
    }
}
