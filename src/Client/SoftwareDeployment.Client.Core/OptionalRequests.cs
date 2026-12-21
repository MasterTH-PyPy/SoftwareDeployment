namespace SoftwareDeployment.Client.Core;

/// <summary>
/// File-based hand-off from the user-context GUI to the LocalSystem service. The GUI
/// drops one empty file per click; everything the service needs is in the file name, so
/// it can never see a half-written request. Files are only removed once the server has
/// received the request (<see cref="Remove"/>), so an offline PC does not lose a click.
/// </summary>
public static class OptionalRequests
{
    private const int MaxPerPoll = 100;

    /// <summary>Called by the GUI: request the installation of an optional package.</summary>
    public static void Write(int packageId) => Drop($"req-{packageId}-{Guid.NewGuid():N}");

    /// <summary>Called by the GUI ("Jetzt abgleichen"): only wakes the service's watcher.</summary>
    public static void Wake() => Drop($"wake-0-{Guid.NewGuid():N}");

    private static void Drop(string name)
    {
        // Users may create files here but have no further rights on them.
        using var _ = new FileStream(Path.Combine(AgentPaths.OptionalRequestsDir, name),
            FileMode.CreateNew, FileAccess.Write, FileShare.None);
    }

    /// <summary>Called by the service: requested package ids and the files they came from.</summary>
    public static (List<int> PackageIds, List<string> Files) Read()
    {
        var ids = new List<int>();
        var files = new List<string>();
        try
        {
            foreach (string file in Directory.EnumerateFiles(AgentPaths.OptionalRequestsDir).Take(MaxPerPoll))
            {
                files.Add(file);
                string[] parts = Path.GetFileName(file).Split('-');
                if (parts.Length == 3 && parts[0] == "req" && int.TryParse(parts[1], out int id) && id > 0)
                    ids.Add(id);
            }
        }
        catch { /* folder not reachable: nothing to do */ }
        return (ids.Distinct().ToList(), files);
    }

    public static void Remove(IEnumerable<string> files)
    {
        foreach (string file in files)
        {
            try { File.Delete(file); } catch { /* retried next poll */ }
        }
    }
}
