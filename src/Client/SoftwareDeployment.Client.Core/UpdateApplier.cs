namespace SoftwareDeployment.Client.Core;

/// <summary>What the updater needs from the Windows service (replaceable in tests).</summary>
public interface IAgentServiceControl
{
    /// <summary>Stops the service and waits; throws if it does not stop in time.</summary>
    void Stop();
    void Start();
    bool IsRunning();
}

/// <summary>
/// Replaces the installed agent files with a new version - completely or not at all.
/// Runs from the NEW version's staged files, so a build that cannot even start (e.g.
/// missing .NET runtime) fails before the running service is touched.
///
/// Existing files are renamed instead of overwritten: Windows allows that for files in
/// use, so an open GUI neither blocks the update nor has to be closed. If copying fails
/// or the new service does not stay up, the old files are put back.
/// </summary>
public static class UpdateApplier
{
    public const string BackupPrefix = ".backup-";

    /// <returns>null on success, otherwise the reason (the old version is running again).</returns>
    public static string? Apply(string filesDir, string installDir, IAgentServiceControl service,
        TimeSpan healthWindow, Action<string> log)
    {
        string backupDir = Path.Combine(installDir, BackupPrefix + Guid.NewGuid().ToString("N"));
        var moved = new List<string>();
        var copied = new List<string>();
        bool stopped = false;

        try
        {
            service.Stop();
            stopped = true;

            foreach (string source in Directory.EnumerateFiles(filesDir, "*", SearchOption.AllDirectories).ToList())
            {
                string rel = Path.GetRelativePath(filesDir, source);
                string target = Path.Combine(installDir, rel);
                if (File.Exists(target))
                {
                    MoveFile(target, Path.Combine(backupDir, "old", rel));
                    moved.Add(rel);
                }
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                copied.Add(rel);
                File.Copy(source, target);
            }
            log($"{copied.Count} Dateien ersetzt.");

            service.Start();
            DateTime until = DateTime.UtcNow + healthWindow;
            do
            {
                if (!service.IsRunning())
                    throw new InvalidOperationException("Der neue Agent-Dienst läuft nicht stabil.");
                Thread.Sleep(500);
            }
            while (DateTime.UtcNow < until);

            RemoveBackups(installDir);
            return null;
        }
        catch (Exception ex)
        {
            log("Update fehlgeschlagen, vorherige Version wird wiederhergestellt: " + ex.Message);
            if (stopped)
            {
                try { service.Stop(); } catch (Exception e) { log("Stoppen vor der Wiederherstellung: " + e.Message); }
            }

            foreach (string rel in copied)
            {
                string target = Path.Combine(installDir, rel);
                try { if (File.Exists(target)) MoveFile(target, Path.Combine(backupDir, "new", rel)); }
                catch (Exception e) { log($"{rel}: {e.Message}"); }
            }
            foreach (string rel in moved)
            {
                try { File.Move(Path.Combine(backupDir, "old", rel), Path.Combine(installDir, rel), overwrite: true); }
                catch (Exception e) { log($"{rel}: {e.Message}"); }
            }
            try { service.Start(); }
            catch (Exception e) { log("Dienststart nach der Wiederherstellung: " + e.Message); }
            return ex.Message;
        }
    }

    /// <summary>Removes leftovers of earlier updates; files still in use stay until next time.</summary>
    public static void RemoveBackups(string installDir)
    {
        foreach (string dir in Directory.GetDirectories(installDir, BackupPrefix + "*"))
        {
            // Never drop a backup that still holds the only copy of a file.
            string old = Path.Combine(dir, "old");
            bool needed = Directory.Exists(old) && Directory.EnumerateFiles(old, "*", SearchOption.AllDirectories)
                .Any(f => !File.Exists(Path.Combine(installDir, Path.GetRelativePath(old, f))));
            if (needed) continue;
            try { Directory.Delete(dir, recursive: true); } catch { /* still in use */ }
        }
    }

    private static void MoveFile(string from, string to)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        File.Move(from, to);
    }
}
