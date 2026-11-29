using Microsoft.EntityFrameworkCore;
using SoftwareDeployment.Server.Data;
using SoftwareDeployment.Shared;

namespace SoftwareDeployment.Server.Services;

/// <summary>
/// Client groups ("alles": AD computers/groups/users by SID, and direct clients) and
/// the group-admin assignments that scope what a GroupAdmin may see and do.
/// </summary>
public sealed class GroupService(IDbContextFactory<DeploymentDbContext> dbFactory)
{
    // ---- groups ----------------------------------------------------------

    public async Task<List<ClientGroupEntity>> ListAsync(CancellationToken ct = default)
    {
        await using DeploymentDbContext db = await dbFactory.CreateDbContextAsync(ct);
        return await db.ClientGroups.OrderBy(g => g.Name).ToListAsync(ct);
    }

    public async Task<ClientGroupEntity?> GetAsync(int id, CancellationToken ct = default)
    {
        await using DeploymentDbContext db = await dbFactory.CreateDbContextAsync(ct);
        return await db.ClientGroups.FirstOrDefaultAsync(g => g.Id == id, ct);
    }

    public async Task<ClientGroupEntity?> CreateAsync(string name, string? description, CancellationToken ct = default)
    {
        string n = (name ?? string.Empty).Trim();
        if (n.Length == 0) return null;
        await using DeploymentDbContext db = await dbFactory.CreateDbContextAsync(ct);
        if (await db.ClientGroups.AnyAsync(g => g.Name == n, ct)) return null;
        var g = new ClientGroupEntity { Name = n, Description = description?.Trim(), CreatedUtc = DateTime.UtcNow };
        db.ClientGroups.Add(g);
        await db.SaveChangesAsync(ct);
        return g;
    }

    public async Task RenameAsync(int id, string name, string? description, CancellationToken ct = default)
    {
        await using DeploymentDbContext db = await dbFactory.CreateDbContextAsync(ct);
        ClientGroupEntity? g = await db.ClientGroups.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (g is null) return;
        if (!string.IsNullOrWhiteSpace(name)) g.Name = name.Trim();
        g.Description = description?.Trim();
        await db.SaveChangesAsync(ct);
    }

    public async Task DeleteAsync(int id, CancellationToken ct = default)
    {
        await using DeploymentDbContext db = await dbFactory.CreateDbContextAsync(ct);
        ClientGroupEntity? g = await db.ClientGroups.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (g is null) return;
        db.ClientGroupMembers.RemoveRange(db.ClientGroupMembers.Where(m => m.GroupId == id));
        db.UserGroups.RemoveRange(db.UserGroups.Where(u => u.GroupId == id));
        db.ClientGroups.Remove(g);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Member count per group id (for the overview).</summary>
    public async Task<Dictionary<int, int>> MemberCountsAsync(CancellationToken ct = default)
    {
        await using DeploymentDbContext db = await dbFactory.CreateDbContextAsync(ct);
        return await db.ClientGroupMembers
            .GroupBy(m => m.GroupId)
            .Select(x => new { x.Key, Count = x.Count() })
            .ToDictionaryAsync(x => x.Key, x => x.Count, ct);
    }

    public async Task<Dictionary<int, int>> AdminCountsAsync(CancellationToken ct = default)
    {
        await using DeploymentDbContext db = await dbFactory.CreateDbContextAsync(ct);
        return await db.UserGroups
            .GroupBy(u => u.GroupId)
            .Select(x => new { x.Key, Count = x.Count() })
            .ToDictionaryAsync(x => x.Key, x => x.Count, ct);
    }

    // ---- members ---------------------------------------------------------

    public async Task<List<ClientGroupMemberEntity>> MembersAsync(int groupId, CancellationToken ct = default)
    {
        await using DeploymentDbContext db = await dbFactory.CreateDbContextAsync(ct);
        return await db.ClientGroupMembers
            .Where(m => m.GroupId == groupId)
            .OrderBy(m => m.TargetType).ThenBy(m => m.TargetName)
            .ToListAsync(ct);
    }

    public async Task AddMemberAsync(
        int groupId, AssignmentTargetType type, string targetSid, string targetName, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(targetSid)) return;
        await using DeploymentDbContext db = await dbFactory.CreateDbContextAsync(ct);
        bool exists = await db.ClientGroupMembers
            .AnyAsync(m => m.GroupId == groupId && m.TargetType == type && m.TargetSid == targetSid, ct);
        if (exists) return;
        db.ClientGroupMembers.Add(new ClientGroupMemberEntity
        {
            GroupId = groupId,
            TargetType = type,
            TargetSid = targetSid.Trim(),
            TargetName = string.IsNullOrWhiteSpace(targetName) ? targetSid.Trim() : targetName.Trim(),
            CreatedUtc = DateTime.UtcNow,
        });
        await db.SaveChangesAsync(ct);
    }

    public async Task RemoveMemberAsync(int memberId, CancellationToken ct = default)
    {
        await using DeploymentDbContext db = await dbFactory.CreateDbContextAsync(ct);
        ClientGroupMemberEntity? m = await db.ClientGroupMembers.FirstOrDefaultAsync(x => x.Id == memberId, ct);
        if (m is null) return;
        db.ClientGroupMembers.Remove(m);
        await db.SaveChangesAsync(ct);
    }

    // ---- admin assignments ----------------------------------------------

    public async Task<List<UserGroupEntity>> AdminsAsync(int groupId, CancellationToken ct = default)
    {
        await using DeploymentDbContext db = await dbFactory.CreateDbContextAsync(ct);
        return await db.UserGroups.Where(u => u.GroupId == groupId).ToListAsync(ct);
    }

    public async Task AssignAdminAsync(int userId, int groupId, GroupAdminRights rights, CancellationToken ct = default)
    {
        await using DeploymentDbContext db = await dbFactory.CreateDbContextAsync(ct);
        UserGroupEntity? ug = await db.UserGroups
            .FirstOrDefaultAsync(x => x.UserId == userId && x.GroupId == groupId, ct);
        if (ug is null)
            db.UserGroups.Add(new UserGroupEntity { UserId = userId, GroupId = groupId, Rights = rights });
        else
            ug.Rights = rights;
        await db.SaveChangesAsync(ct);
    }

    public async Task UnassignAdminAsync(int userId, int groupId, CancellationToken ct = default)
    {
        await using DeploymentDbContext db = await dbFactory.CreateDbContextAsync(ct);
        UserGroupEntity? ug = await db.UserGroups
            .FirstOrDefaultAsync(x => x.UserId == userId && x.GroupId == groupId, ct);
        if (ug is null) return;
        db.UserGroups.Remove(ug);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>The groups a user administers, with their rights.</summary>
    public async Task<List<(ClientGroupEntity Group, GroupAdminRights Rights)>> GroupsForUserAsync(
        int userId, CancellationToken ct = default)
    {
        await using DeploymentDbContext db = await dbFactory.CreateDbContextAsync(ct);
        var rows = await db.UserGroups
            .Where(u => u.UserId == userId)
            .Join(db.ClientGroups, u => u.GroupId, g => g.Id, (u, g) => new { g, u.Rights })
            .OrderBy(x => x.g.Name)
            .ToListAsync(ct);
        return rows.Select(x => (x.g, x.Rights)).ToList();
    }

    // ---- scoping ---------------------------------------------------------

    /// <summary>All client ids a group-admin may see (union over their groups).</summary>
    public async Task<HashSet<Guid>> VisibleClientIdsForUserAsync(int userId, CancellationToken ct = default)
    {
        await using DeploymentDbContext db = await dbFactory.CreateDbContextAsync(ct);
        List<int> groupIds = await db.UserGroups.Where(u => u.UserId == userId).Select(u => u.GroupId).ToListAsync(ct);
        if (groupIds.Count == 0) return [];
        return await ResolveClientIdsAsync(db, groupIds, ct);
    }

    /// <summary>All client ids contained in the given groups.</summary>
    public async Task<HashSet<Guid>> ClientIdsInGroupsAsync(IEnumerable<int> groupIds, CancellationToken ct = default)
    {
        var ids = groupIds.Distinct().ToList();
        if (ids.Count == 0) return [];
        await using DeploymentDbContext db = await dbFactory.CreateDbContextAsync(ct);
        return await ResolveClientIdsAsync(db, ids, ct);
    }

    private static async Task<HashSet<Guid>> ResolveClientIdsAsync(
        DeploymentDbContext db, List<int> groupIds, CancellationToken ct)
    {
        List<ClientGroupMemberEntity> members = await db.ClientGroupMembers
            .Where(m => groupIds.Contains(m.GroupId))
            .ToListAsync(ct);

        var result = new HashSet<Guid>();

        // Direct client members: TargetSid is the client id (GUID) as text.
        foreach (ClientGroupMemberEntity m in members.Where(m => m.TargetType == AssignmentTargetType.Client))
            if (Guid.TryParse(m.TargetSid, out Guid cid)) result.Add(cid);

        // AD members: clients whose cached effective SIDs include the member SID.
        var adSids = members
            .Where(m => m.TargetType != AssignmentTargetType.Client)
            .Select(m => m.TargetSid)
            .Distinct()
            .ToList();
        if (adSids.Count > 0)
        {
            List<Guid> byAd = await db.ClientSids
                .Where(cs => adSids.Contains(cs.Sid))
                .Select(cs => cs.ClientId)
                .Distinct()
                .ToListAsync(ct);
            result.UnionWith(byAd);
        }

        return result;
    }

    /// <summary>
    /// The effective rights a user has over a specific client (max across the groups
    /// that both the user administers and that contain the client), or null if none.
    /// </summary>
    public async Task<GroupAdminRights?> RightsForClientAsync(int userId, Guid clientId, CancellationToken ct = default)
    {
        await using DeploymentDbContext db = await dbFactory.CreateDbContextAsync(ct);
        List<UserGroupEntity> userGroups = await db.UserGroups.Where(u => u.UserId == userId).ToListAsync(ct);
        if (userGroups.Count == 0) return null;

        List<int> userGroupIds = userGroups.Select(u => u.GroupId).ToList();
        HashSet<int> containing = await GroupsContainingClientAsync(db, userGroupIds, clientId, ct);
        if (containing.Count == 0) return null;

        GroupAdminRights best = GroupAdminRights.ReadOnly;
        foreach (UserGroupEntity ug in userGroups)
            if (containing.Contains(ug.GroupId) && ug.Rights == GroupAdminRights.AssignAndForce)
                best = GroupAdminRights.AssignAndForce;
        return best;
    }

    /// <summary>Which of the candidate groups contain the given client.</summary>
    private static async Task<HashSet<int>> GroupsContainingClientAsync(
        DeploymentDbContext db, List<int> candidateGroupIds, Guid clientId, CancellationToken ct)
    {
        string clientKey = clientId.ToString();
        List<string> clientSids = await db.ClientSids
            .Where(cs => cs.ClientId == clientId).Select(cs => cs.Sid).ToListAsync(ct);

        List<ClientGroupMemberEntity> members = await db.ClientGroupMembers
            .Where(m => candidateGroupIds.Contains(m.GroupId))
            .ToListAsync(ct);

        var result = new HashSet<int>();
        foreach (ClientGroupMemberEntity m in members)
        {
            bool match = m.TargetType == AssignmentTargetType.Client
                ? m.TargetSid == clientKey
                : clientSids.Contains(m.TargetSid);
            if (match) result.Add(m.GroupId);
        }
        return result;
    }
}
