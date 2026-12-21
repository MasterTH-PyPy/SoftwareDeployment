using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SoftwareDeployment.Server.Services;
using SoftwareDeployment.Shared;

namespace SoftwareDeployment.Server.Data;

/// <summary>
/// Startup work: create the data directory, ensure the schema exists, make sure
/// a settings row + enrollment key are present, and apply any admin-password
/// bootstrap written by the server console.
/// </summary>
public static class DbInitializer
{
    public static async Task InitializeAsync(WebApplication app)
    {
        using IServiceScope scope = app.Services.CreateScope();
        IServiceProvider sp = scope.ServiceProvider;

        var options = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<ServerOptions>>().Value;
        var env = sp.GetRequiredService<IHostEnvironment>();
        var logger = sp.GetRequiredService<ILoggerFactory>().CreateLogger("DbInitializer");

        Directory.CreateDirectory(options.ResolveDataDirectory(env.ContentRootPath));
        Directory.CreateDirectory(options.ResolvePackagesDirectory(env.ContentRootPath));

        await sp.GetRequiredService<DatabaseBackup>().BeforeUpdateAsync(logger);

        var factory = sp.GetRequiredService<IDbContextFactory<DeploymentDbContext>>();
        await using (DeploymentDbContext db = await factory.CreateDbContextAsync())
        {
            await db.Database.EnsureCreatedAsync();
            await SchemaUpgrader.EnsureAsync(db, logger); // add columns introduced after first create
        }

        var settings = sp.GetRequiredService<SettingsService>();
        await settings.GetAsync(); // ensures settings row + enrollment key

        bool bootstrapAdvanced = await ApplyBootstrapSecretsAsync(env, settings, factory, logger);

        // Mirror the single-admin password into the Users table. The built-in "admin"
        // SuperAdmin is seeded from it; a fresh console password (revision bumped) is
        // pushed onto that account so the console reset path keeps working.
        var users = sp.GetRequiredService<UserService>();
        string? adminHash = await settings.GetAdminPasswordHashAsync();
        await users.EnsureBuiltInAdminAsync(adminHash);
        if (bootstrapAdvanced && !string.IsNullOrEmpty(adminHash))
            await users.SyncBuiltInAdminPasswordAsync(adminHash);

        if (!await users.AnyUsersAsync())
        {
            logger.LogWarning(
                "No web-interface user exists yet. Open the web interface to create the first " +
                "administrator on first run, or configure the admin password with the server console.");
        }
    }

    /// <returns>True when a newer bootstrap revision was applied this run.</returns>
    private static async Task<bool> ApplyBootstrapSecretsAsync(
        IHostEnvironment env,
        SettingsService settings,
        IDbContextFactory<DeploymentDbContext> factory,
        ILogger logger)
    {
        string path = Path.Combine(env.ContentRootPath, BootstrapSecrets.FileName);
        if (!File.Exists(path)) return false;

        try
        {
            BootstrapSecrets? secrets = JsonSerializer.Deserialize<BootstrapSecrets>(
                await File.ReadAllTextAsync(path));
            if (secrets?.AdminPasswordHash is null) return false;

            await using DeploymentDbContext db = await factory.CreateDbContextAsync();
            SettingsEntity s = await db.Settings.FirstAsync();

            if (secrets.Revision > s.AppliedSecretsRevision)
            {
                s.AdminPasswordHash = secrets.AdminPasswordHash;
                s.AppliedSecretsRevision = secrets.Revision;
                await db.SaveChangesAsync();
                logger.LogInformation(
                    "Applied admin password from {File} (revision {Rev}).",
                    BootstrapSecrets.FileName, secrets.Revision);
                return true;
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to apply bootstrap secrets from {File}.", path);
        }
        return false;
    }
}
