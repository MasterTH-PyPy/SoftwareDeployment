using System.Text.Json;

namespace SoftwareDeployment.Client.Core;

/// <summary>
/// File-based hand-off from the user-context GUI to the LocalSystem service for
/// optional (self-service) installs. The GUI drops one request file per click; the
/// service collects and deletes them on its next poll and delivers the install.
/// Each request is its own uniquely named, GUI-owned file, so there is never an
/// overwrite/permission clash between the two accounts.
/// </summary>
public static class OptionalRequests
{
    private sealed class Request
    {
        public int PackageId { get; set; }
        public DateTime RequestedUtc { get; set; }
    }

    /// <summary>Called by the GUI: records a request to install the given package.</summary>
    public static void Write(int packageId)
    {
        AgentPaths.EnsureCreated();
        string file = Path.Combine(AgentPaths.OptionalRequestsDir, $"req-{Guid.NewGuid():N}.json");
        File.WriteAllText(file, JsonSerializer.Serialize(
            new Request { PackageId = packageId, RequestedUtc = DateTime.UtcNow }));
    }

    /// <summary>Called by the service: returns all requested package ids and removes the files.</summary>
    public static List<int> ReadAndClear()
    {
        var ids = new List<int>();
        try
        {
            if (!Directory.Exists(AgentPaths.OptionalRequestsDir)) return ids;
            foreach (string file in Directory.EnumerateFiles(AgentPaths.OptionalRequestsDir, "req-*.json"))
            {
                try
                {
                    Request? r = JsonSerializer.Deserialize<Request>(File.ReadAllText(file));
                    if (r is not null && r.PackageId > 0) ids.Add(r.PackageId);
                }
                catch { /* ignore a malformed request file */ }
                finally
                {
                    try { File.Delete(file); } catch { /* retried next poll */ }
                }
            }
        }
        catch { /* directory not reachable: nothing to do */ }
        return ids.Distinct().ToList();
    }
}
