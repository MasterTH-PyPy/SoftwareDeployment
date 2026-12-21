using Microsoft.EntityFrameworkCore;
using SoftwareDeployment.Server.Data;

namespace SoftwareDeployment.Server.Services;

/// <summary>Daily database backup and removal of old installation logs and push jobs.</summary>
public sealed class MaintenanceService(
    IDbContextFactory<DeploymentDbContext> dbFactory,
    DatabaseBackup backup,
    ILogger<MaintenanceService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken);
            using var timer = new PeriodicTimer(TimeSpan.FromHours(1));
            do
            {
                try { await RunAsync(DateTime.UtcNow, stoppingToken); }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogError(ex, "Wartungslauf fehlgeschlagen");
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // shutting down
        }
    }

    public async Task RunAsync(DateTime nowUtc, CancellationToken ct)
    {
        await using DeploymentDbContext db = await dbFactory.CreateDbContextAsync(ct);
        SettingsEntity? s = await db.Settings.AsNoTracking().FirstOrDefaultAsync(ct);
        if (s is null) return;

        // Backup first: only delete logs that a backup still contains.
        BackupFile? last = backup.List().FirstOrDefault(b => !b.BeforeUpdate);
        if (last is null || nowUtc - last.CreatedUtc >= TimeSpan.FromHours(24))
            logger.LogInformation("Datenbank gesichert: {File}", await backup.CreateAsync(s.BackupKeepCount, ct));

        if (s.LogRetentionDays <= 0) return; // keep forever
        DateTime cutoff = nowUtc.AddDays(-s.LogRetentionDays);
        int logs = await db.InstallLogs.Where(l => l.ReportedAtUtc < cutoff).ExecuteDeleteAsync(ct);
        int jobs = await db.AgentPushJobs.Where(j => j.FinishedUtc != null && j.FinishedUtc < cutoff).ExecuteDeleteAsync(ct);
        if (logs + jobs > 0)
            logger.LogInformation("{Logs} Installationslogs und {Jobs} Verteilaufträge älter als {Days} Tage gelöscht.",
                logs, jobs, s.LogRetentionDays);
    }
}
