using Microsoft.EntityFrameworkCore;
using SoftwareDeployment.Server.Data;

namespace SoftwareDeployment.Server.Services;

/// <summary>Deletes a client record together with everything that hangs off it.</summary>
public static class ClientRemoval
{
    /// <summary>
    /// Removes the client. Package states and install logs go via cascade; the
    /// resolved SIDs are not foreign-key linked and are removed explicitly.
    /// Returns the machine name, or null if the client no longer exists.
    /// </summary>
    public static async Task<string?> DeleteAsync(DeploymentDbContext db, Guid clientId, CancellationToken ct = default)
    {
        ClientEntity? client = await db.Clients.FirstOrDefaultAsync(c => c.Id == clientId, ct);
        if (client is null) return null;

        string machine = client.MachineName;
        List<ClientSidEntity> sids = await db.ClientSids.Where(s => s.ClientId == clientId).ToListAsync(ct);
        db.ClientSids.RemoveRange(sids);
        db.Clients.Remove(client);
        await db.SaveChangesAsync(ct);
        return machine;
    }
}
