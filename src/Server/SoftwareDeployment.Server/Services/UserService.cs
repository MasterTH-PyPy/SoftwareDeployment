using Microsoft.EntityFrameworkCore;
using SoftwareDeployment.Server.Data;
using SoftwareDeployment.Shared;
using SoftwareDeployment.Shared.Security;

namespace SoftwareDeployment.Server.Services;

/// <summary>
/// Manages web-interface accounts. The built-in "admin" account is a SuperAdmin
/// whose password mirrors the bootstrap admin password; additional accounts live
/// entirely in the Users table.
/// </summary>
public sealed class UserService(IDbContextFactory<DeploymentDbContext> dbFactory)
{
    public const string BuiltInAdmin = "admin";

    /// <summary>
    /// Normalizes a login name for storage and comparison: strips any domain
    /// decoration (DOMAIN\user or user@domain) to the bare account name, trims and
    /// lowercases. This keeps "DOMAIN\jdoe", "jdoe@corp" and "jdoe" one account.
    /// </summary>
    public static string Normalize(string username)
    {
        string u = (username ?? string.Empty).Trim();
        int slash = u.IndexOf('\\');
        if (slash >= 0) u = u[(slash + 1)..];
        int at = u.IndexOf('@');
        if (at >= 0) u = u[..at];
        return u.ToLowerInvariant();
    }

    /// <summary>Fresh random security stamp (see <see cref="AppUserEntity.SecurityStamp"/>).</summary>
    public static string NewSecurityStamp() => Guid.NewGuid().ToString("N");

    public async Task<bool> AnyUsersAsync(CancellationToken ct = default)
    {
        await using DeploymentDbContext db = await dbFactory.CreateDbContextAsync(ct);
        return await db.Users.AnyAsync(ct);
    }

    public async Task<List<AppUserEntity>> ListAsync(CancellationToken ct = default)
    {
        await using DeploymentDbContext db = await dbFactory.CreateDbContextAsync(ct);
        return await db.Users.OrderBy(u => u.Username).ToListAsync(ct);
    }

    public async Task<AppUserEntity?> GetAsync(int id, CancellationToken ct = default)
    {
        await using DeploymentDbContext db = await dbFactory.CreateDbContextAsync(ct);
        return await db.Users.FirstOrDefaultAsync(u => u.Id == id, ct);
    }

    public async Task<AppUserEntity?> FindByNameAsync(string username, CancellationToken ct = default)
    {
        string name = Normalize(username);
        await using DeploymentDbContext db = await dbFactory.CreateDbContextAsync(ct);
        return await db.Users.FirstOrDefaultAsync(u => u.Username == name, ct);
    }

    /// <summary>
    /// Creates or refreshes an AD-backed account on login. On create the account is
    /// active with the resolved role; on update the role is refreshed from AD but the
    /// local active/inactive state is left untouched (so a SuperAdmin can block a
    /// specific AD user by deactivating them). The built-in admin is never touched.
    /// </summary>
    public async Task<AppUserEntity> UpsertAdUserAsync(
        string username, UserRole role, string? displayName = null, CancellationToken ct = default)
    {
        string name = Normalize(username);
        await using DeploymentDbContext db = await dbFactory.CreateDbContextAsync(ct);
        AppUserEntity? user = await db.Users.FirstOrDefaultAsync(u => u.Username == name, ct);

        if (user is null)
        {
            user = new AppUserEntity
            {
                Username = name,
                DisplayName = string.IsNullOrWhiteSpace(displayName) ? name : displayName.Trim(),
                PasswordHash = string.Empty,
                AuthSource = AuthSource.ActiveDirectory,
                Role = role,
                IsActive = true,
                IsBuiltIn = false,
                CreatedUtc = DateTime.UtcNow,
                SecurityStamp = NewSecurityStamp(),
            };
            db.Users.Add(user);
            await db.SaveChangesAsync(ct);
            return user;
        }

        if (user.IsBuiltIn || user.AuthSource != AuthSource.ActiveDirectory)
            return user; // never convert the built-in admin or an existing local account

        if (user.Role != role)
        {
            user.Role = role;
            user.SecurityStamp = NewSecurityStamp(); // role changed in AD: end other sessions
        }
        if (!string.IsNullOrWhiteSpace(displayName)) user.DisplayName = displayName!.Trim();
        await db.SaveChangesAsync(ct);
        return user;
    }

    /// <summary>Records a successful login timestamp.</summary>
    public async Task StampLoginAsync(int id, CancellationToken ct = default)
    {
        await using DeploymentDbContext db = await dbFactory.CreateDbContextAsync(ct);
        AppUserEntity? user = await db.Users.FirstOrDefaultAsync(u => u.Id == id, ct);
        if (user is null) return;
        user.LastLoginUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Verifies a password for an account without any side effects (no login stamp).</summary>
    public async Task<bool> CheckPasswordAsync(int id, string password, CancellationToken ct = default)
    {
        await using DeploymentDbContext db = await dbFactory.CreateDbContextAsync(ct);
        AppUserEntity? user = await db.Users.FirstOrDefaultAsync(u => u.Id == id, ct);
        return user is not null && PasswordHasher.Verify(password, user.PasswordHash);
    }

    /// <summary>
    /// Creates a new account. Returns null if the username already exists. For an
    /// Active Directory account, pass <paramref name="authSource"/> = ActiveDirectory
    /// and leave <paramref name="password"/> empty — no local hash is stored.
    /// </summary>
    public async Task<AppUserEntity?> CreateAsync(
        string username, string displayName, string password, UserRole role,
        AuthSource authSource = AuthSource.Local, CancellationToken ct = default)
    {
        string name = Normalize(username);
        await using DeploymentDbContext db = await dbFactory.CreateDbContextAsync(ct);
        if (await db.Users.AnyAsync(u => u.Username == name, ct)) return null;

        var user = new AppUserEntity
        {
            Username = name,
            DisplayName = string.IsNullOrWhiteSpace(displayName) ? name : displayName.Trim(),
            PasswordHash = authSource == AuthSource.Local ? PasswordHasher.Hash(password) : string.Empty,
            AuthSource = authSource,
            Role = role,
            IsActive = true,
            IsBuiltIn = false,
            CreatedUtc = DateTime.UtcNow,
            SecurityStamp = NewSecurityStamp(),
        };
        db.Users.Add(user);
        await db.SaveChangesAsync(ct);
        return user;
    }

    /// <summary>Marks an account as the protected built-in admin (first-run bootstrap).</summary>
    public async Task MarkBuiltInAsync(int id, CancellationToken ct = default)
    {
        await using DeploymentDbContext db = await dbFactory.CreateDbContextAsync(ct);
        AppUserEntity? user = await db.Users.FirstOrDefaultAsync(u => u.Id == id, ct);
        if (user is null) return;
        user.IsBuiltIn = true;
        user.Role = UserRole.SuperAdmin;
        user.IsActive = true;
        await db.SaveChangesAsync(ct);
    }

    public async Task SetPasswordAsync(int id, string password, CancellationToken ct = default)
    {
        await using DeploymentDbContext db = await dbFactory.CreateDbContextAsync(ct);
        AppUserEntity? user = await db.Users.FirstOrDefaultAsync(u => u.Id == id, ct);
        if (user is null) return;
        user.PasswordHash = PasswordHasher.Hash(password);
        user.SecurityStamp = NewSecurityStamp(); // log out all existing sessions
        await db.SaveChangesAsync(ct);
    }

    public async Task SetActiveAsync(int id, bool active, CancellationToken ct = default)
    {
        await using DeploymentDbContext db = await dbFactory.CreateDbContextAsync(ct);
        AppUserEntity? user = await db.Users.FirstOrDefaultAsync(u => u.Id == id, ct);
        if (user is null || user.IsBuiltIn) return; // never disable the built-in admin
        if (user.IsActive != active)
        {
            user.IsActive = active;
            user.SecurityStamp = NewSecurityStamp();
        }
        await db.SaveChangesAsync(ct);
    }

    public async Task SetRoleAsync(int id, UserRole role, CancellationToken ct = default)
    {
        await using DeploymentDbContext db = await dbFactory.CreateDbContextAsync(ct);
        AppUserEntity? user = await db.Users.FirstOrDefaultAsync(u => u.Id == id, ct);
        if (user is null || user.IsBuiltIn) return; // built-in admin stays SuperAdmin
        if (user.Role != role)
        {
            user.Role = role;
            user.SecurityStamp = NewSecurityStamp();
        }
        await db.SaveChangesAsync(ct);
    }

    public async Task SetDisplayNameAsync(int id, string displayName, CancellationToken ct = default)
    {
        await using DeploymentDbContext db = await dbFactory.CreateDbContextAsync(ct);
        AppUserEntity? user = await db.Users.FirstOrDefaultAsync(u => u.Id == id, ct);
        if (user is null) return;
        user.DisplayName = string.IsNullOrWhiteSpace(displayName) ? user.Username : displayName.Trim();
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Deletes an account. The built-in admin cannot be deleted.</summary>
    public async Task<bool> DeleteAsync(int id, CancellationToken ct = default)
    {
        await using DeploymentDbContext db = await dbFactory.CreateDbContextAsync(ct);
        AppUserEntity? user = await db.Users.FirstOrDefaultAsync(u => u.Id == id, ct);
        if (user is null || user.IsBuiltIn) return false;
        db.Users.Remove(user);
        await db.SaveChangesAsync(ct);
        return true;
    }

    /// <summary>
    /// Ensures the built-in "admin" SuperAdmin exists, seeding it from the bootstrap
    /// admin password hash when one is present. Does NOT overwrite the password of an
    /// existing admin (a UI/console password change must survive restarts) — it only
    /// enforces the structural invariants (built-in, SuperAdmin, active). Called at startup.
    /// </summary>
    public async Task EnsureBuiltInAdminAsync(string? bootstrapHash, CancellationToken ct = default)
    {
        await using DeploymentDbContext db = await dbFactory.CreateDbContextAsync(ct);
        AppUserEntity? admin = await db.Users.FirstOrDefaultAsync(u => u.Username == BuiltInAdmin, ct);

        if (admin is null)
        {
            if (string.IsNullOrEmpty(bootstrapHash)) return; // nothing to seed yet (first-run form will create it)
            db.Users.Add(new AppUserEntity
            {
                Username = BuiltInAdmin,
                DisplayName = "Administrator",
                PasswordHash = bootstrapHash,
                Role = UserRole.SuperAdmin,
                IsActive = true,
                IsBuiltIn = true,
                CreatedUtc = DateTime.UtcNow,
                SecurityStamp = NewSecurityStamp(),
            });
            await db.SaveChangesAsync(ct);
            return;
        }

        bool changed = false;
        if (!admin.IsBuiltIn) { admin.IsBuiltIn = true; changed = true; }
        if (admin.Role != UserRole.SuperAdmin) { admin.Role = UserRole.SuperAdmin; changed = true; }
        if (!admin.IsActive) { admin.IsActive = true; changed = true; }
        if (changed) await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Pushes a new bootstrap password onto the built-in admin (used when the server
    /// console supplies a fresh password via the revision-gated bootstrap file). Creates
    /// the admin if it does not exist yet.
    /// </summary>
    public async Task SyncBuiltInAdminPasswordAsync(string bootstrapHash, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(bootstrapHash)) return;
        await using DeploymentDbContext db = await dbFactory.CreateDbContextAsync(ct);
        AppUserEntity? admin = await db.Users.FirstOrDefaultAsync(u => u.Username == BuiltInAdmin, ct);
        if (admin is null)
        {
            db.Users.Add(new AppUserEntity
            {
                Username = BuiltInAdmin,
                DisplayName = "Administrator",
                PasswordHash = bootstrapHash,
                Role = UserRole.SuperAdmin,
                IsActive = true,
                IsBuiltIn = true,
                CreatedUtc = DateTime.UtcNow,
                SecurityStamp = NewSecurityStamp(),
            });
        }
        else
        {
            admin.PasswordHash = bootstrapHash;
            admin.IsActive = true;
            admin.SecurityStamp = NewSecurityStamp(); // console reset ends existing sessions
        }
        await db.SaveChangesAsync(ct);
    }
}
