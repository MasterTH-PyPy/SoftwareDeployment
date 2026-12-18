using System.Text.RegularExpressions;
using System.Threading.Channels;
using Microsoft.EntityFrameworkCore;
using SoftwareDeployment.Server.Data;

namespace SoftwareDeployment.Server.Services;

/// <summary>In-memory hand-off of job ids from the UI/monitor to <see cref="AgentPushWorker"/>.</summary>
public sealed class AgentPushQueue
{
    private readonly Channel<int> _channel = Channel.CreateUnbounded<int>();

    public void Enqueue(int jobId) => _channel.Writer.TryWrite(jobId);

    public IAsyncEnumerable<int> ReadAllAsync(CancellationToken ct) => _channel.Reader.ReadAllAsync(ct);
}

/// <summary>
/// Creates and lists remote agent install/uninstall jobs. The work itself is done by
/// <see cref="AgentPushWorker"/> in the background (a push takes minutes).
/// </summary>
public sealed partial class AgentPushService(
    IDbContextFactory<DeploymentDbContext> dbFactory,
    AgentPushQueue queue)
{
    /// <summary>Windows service name of the agent (installers/client, #define ServiceName).</summary>
    public const string AgentServiceName = "SoftwareDeploymentAgent";

    /// <summary>
    /// Queues a job. If the same kind of job for the same host is already queued or
    /// running, that job's id is returned instead of starting a second one.
    /// </summary>
    public async Task<int> EnqueueAsync(
        AgentPushKind kind, string host, Guid? clientId, string requestedBy, CancellationToken ct = default)
    {
        string target = host.Trim();
        if (!IsValidHost(target))
            throw new ArgumentException($"Ungültiger Rechnername: {host}", nameof(host));

        await using DeploymentDbContext db = await dbFactory.CreateDbContextAsync(ct);

        string upper = target.ToUpperInvariant();
        AgentPushJobEntity? active = await db.AgentPushJobs
            .Where(j => j.Kind == kind
                        && (j.Status == AgentPushStatus.Queued || j.Status == AgentPushStatus.Running)
                        && j.TargetHost.ToUpper() == upper)
            .FirstOrDefaultAsync(ct);
        if (active is not null) return active.Id;

        var job = new AgentPushJobEntity
        {
            Kind = kind,
            TargetHost = target,
            ClientId = clientId,
            Status = AgentPushStatus.Queued,
            Stage = "In Warteschlange",
            RequestedBy = string.IsNullOrWhiteSpace(requestedBy) ? "admin" : requestedBy,
            CreatedUtc = DateTime.UtcNow,
        };
        db.AgentPushJobs.Add(job);
        await db.SaveChangesAsync(ct);

        queue.Enqueue(job.Id);
        return job.Id;
    }

    public async Task<List<AgentPushJobEntity>> RecentAsync(int take = 200, CancellationToken ct = default)
    {
        await using DeploymentDbContext db = await dbFactory.CreateDbContextAsync(ct);
        return await db.AgentPushJobs
            .OrderByDescending(j => j.Id)
            .Take(take)
            .ToListAsync(ct);
    }

    // ---- validation ---------------------------------------------------------

    /// <summary>
    /// A plain host name or FQDN (letters, digits, dots, hyphens). Rejects anything
    /// that could change the UNC path (\\host\ADMIN$) or the remote SCM target.
    /// </summary>
    public static bool IsValidHost(string? host)
        => !string.IsNullOrWhiteSpace(host)
           && HostPattern().IsMatch(host.Trim())
           && !host.Contains("..", StringComparison.Ordinal);

    /// <summary>True if <paramref name="value"/> can be embedded in a cmd script inside
    /// double quotes without being interpreted (printable ASCII, no cmd metacharacters).</summary>
    public static bool IsBatchSafe(string? value)
        => value is not null
           && value.All(c => c is >= ' ' and <= '~' and not ('"' or '%' or '^' or '&' or '|' or '<' or '>' or '!'));

    /// <summary>"pc01.domain.local" → "PC01" (NetBIOS-style short name for matching clients).</summary>
    public static string ShortName(string host)
    {
        string h = host.Trim();
        int dot = h.IndexOf('.');
        return (dot > 0 ? h[..dot] : h).ToUpperInvariant();
    }

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9.\-]{0,252}$")]
    private static partial Regex HostPattern();
}
