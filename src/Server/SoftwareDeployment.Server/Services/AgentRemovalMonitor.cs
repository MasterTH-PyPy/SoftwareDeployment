using Microsoft.EntityFrameworkCore;
using SoftwareDeployment.Server.Data;

namespace SoftwareDeployment.Server.Services;

/// <summary>
/// Drives agent undeployment once an admin requested it:
/// <list type="bullet">
/// <item>The agent confirmed and went quiet → it uninstalled itself; the client record is deleted.</item>
/// <item>The agent never confirms (offline, broken) → remote uninstall via the push account.</item>
/// <item>The agent keeps polling after confirming → its uninstall failed; it retries on its
///       own, and the remote fallback kicks in if that keeps failing.</item>
/// </list>
/// </summary>
public sealed class AgentRemovalMonitor(
    IServiceScopeFactory scopes,
    IDbContextFactory<DeploymentDbContext> dbFactory,
    AgentPushService push,
    ILogger<AgentRemovalMonitor> logger) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            using var timer = new PeriodicTimer(Interval);
            do
            {
                try
                {
                    await SweepAsync(stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogError(ex, "Agent-Entfernung: Prüflauf fehlgeschlagen");
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // shutting down
        }
    }

    private async Task SweepAsync(CancellationToken ct)
    {
        await using DeploymentDbContext db = await dbFactory.CreateDbContextAsync(ct);
        List<ClientEntity> pending = await db.Clients
            .Where(c => c.AgentRemovalRequestedAtUtc != null)
            .ToListAsync(ct);
        if (pending.Count == 0) return;

        int pollSeconds = (await db.Settings.FirstOrDefaultAsync(ct))?.PollIntervalSeconds ?? 300;
        TimeSpan poll = TimeSpan.FromSeconds(Math.Max(pollSeconds, 30));
        TimeSpan ackTimeout = Max(poll * 3, TimeSpan.FromMinutes(15)); // no answer → remote fallback
        TimeSpan grace = Max(poll * 2, TimeSpan.FromMinutes(5));       // quiet after ack → gone
        DateTime now = DateTime.UtcNow;

        foreach (ClientEntity c in pending)
        {
            if (c.AgentRemovalAckAtUtc is DateTime ack)
            {
                // The poll that led to the confirmation set LastSeen just before it.
                bool quietSinceAck = c.LastSeenUtc <= ack.AddSeconds(30);
                if (quietSinceAck)
                {
                    if (now - ack > grace)
                    {
                        string? machine = await ClientRemoval.DeleteAsync(db, c.Id, ct);
                        if (machine is not null)
                            await AuditAsync("Agent entfernt (Selbst-Deinstallation)", machine);
                    }
                    continue;
                }

                c.AgentRemovalStatus =
                    "Agent meldet sich weiterhin – Deinstallation offenbar fehlgeschlagen, neuer Versuch folgt";
                if (c.AgentRemovalRemoteAtUtc is null && now - ack > ackTimeout)
                    await StartRemoteAsync(db, c, "Agent meldet sich trotz Deinstallation weiter – Fernentfernung gestartet", ct);
            }
            else if (c.AgentRemovalRemoteAtUtc is null && now - c.AgentRemovalRequestedAtUtc!.Value > ackTimeout)
            {
                await StartRemoteAsync(db, c, "Agent hat nicht reagiert – Fernentfernung gestartet", ct);
            }
        }

        await db.SaveChangesAsync(ct);
    }

    /// <summary>Marks the client and queues a remote uninstall (saved first, so the job's
    /// own result can't be overwritten by this sweep).</summary>
    private async Task StartRemoteAsync(DeploymentDbContext db, ClientEntity c, string status, CancellationToken ct)
    {
        c.AgentRemovalRemoteAtUtc = DateTime.UtcNow;
        if (!AgentPushService.IsValidHost(c.MachineName))
        {
            c.AgentRemovalStatus = "Fernentfernung nicht möglich: ungültiger Rechnername";
            await db.SaveChangesAsync(ct);
            return;
        }

        c.AgentRemovalStatus = status;
        await db.SaveChangesAsync(ct);
        await push.EnqueueAsync(AgentPushKind.Uninstall, c.MachineName, c.Id, "System", ct);
    }

    private async Task AuditAsync(string action, string target)
    {
        using IServiceScope scope = scopes.CreateScope();
        await scope.ServiceProvider.GetRequiredService<AuditService>().LogAsync(action, target, null, "System");
    }

    private static TimeSpan Max(TimeSpan a, TimeSpan b) => a > b ? a : b;
}
