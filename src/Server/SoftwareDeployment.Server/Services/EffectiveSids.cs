using Microsoft.EntityFrameworkCore;
using SoftwareDeployment.Server.Data;

namespace SoftwareDeployment.Server.Services;

/// <param name="Sids">SIDs that apply to the client (computer, user, groups).</param>
/// <param name="FromDirectory">Freshly read from AD (not the stored copy).</param>
/// <param name="Unknown">AD is unreachable and nothing is stored: it cannot be told
/// whether an AD-based exclusion applies to this client.</param>
public sealed record ClientSids(List<string> Sids, bool FromDirectory, bool Unknown);

/// <summary>
/// Resolves a client's SIDs, falling back to the last known ones while AD is
/// unreachable. Without the fallback an outage would look like "member of nothing", and
/// packages would reach PCs that are excluded through a group.
/// </summary>
public static class EffectiveSids
{
    public static async Task<ClientSids> ResolveAsync(
        DeploymentDbContext db, IDirectoryService directory, ClientEntity client, string? user, CancellationToken ct)
    {
        IReadOnlyCollection<string>? live = directory.GetEffectiveSids(client.MachineName, user);
        if (live is not null) return new ClientSids(live.ToList(), FromDirectory: true, Unknown: false);

        List<string> stored = await db.ClientSids
            .Where(x => x.ClientId == client.Id).Select(x => x.Sid).ToListAsync(ct);
        return new ClientSids(stored, FromDirectory: false, Unknown: stored.Count == 0);
    }

    /// <summary>Packages with an AD-based exclusion; withheld while SIDs are unknown.</summary>
    public static Task<List<int>> PackagesWithDirectoryExclusionAsync(DeploymentDbContext db, CancellationToken ct)
        => db.Assignments
            .Where(a => a.IsExclusion && a.TargetType != SoftwareDeployment.Shared.AssignmentTargetType.Client)
            .Select(a => a.PackageId).Distinct().ToListAsync(ct);
}
