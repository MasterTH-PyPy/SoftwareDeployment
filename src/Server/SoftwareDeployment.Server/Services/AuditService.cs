using Microsoft.EntityFrameworkCore;
using SoftwareDeployment.Server.Data;

namespace SoftwareDeployment.Server.Services;

/// <summary>Writes and reads the administrative audit trail.</summary>
public sealed class AuditService(IDbContextFactory<DeploymentDbContext> dbFactory)
{
    public async Task LogAsync(
        string action, string? target = null, string? detail = null,
        string actor = "admin", CancellationToken ct = default)
    {
        try
        {
            await using DeploymentDbContext db = await dbFactory.CreateDbContextAsync(ct);
            db.AuditLogs.Add(new AuditLogEntity
            {
                TimestampUtc = DateTime.UtcNow,
                Actor = actor,
                Action = action,
                Target = target,
                Detail = detail,
            });
            await db.SaveChangesAsync(ct);
        }
        catch { /* auditing must never break the action */ }
    }

    public async Task<List<AuditLogEntity>> RecentAsync(int take = 300, CancellationToken ct = default)
    {
        await using DeploymentDbContext db = await dbFactory.CreateDbContextAsync(ct);
        return await db.AuditLogs
            .OrderByDescending(a => a.TimestampUtc)
            .Take(take)
            .ToListAsync(ct);
    }
}
