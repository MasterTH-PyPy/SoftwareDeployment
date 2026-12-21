using System.Reflection;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Options;

namespace SoftwareDeployment.Server.Services;

public sealed record BackupFile(string Path, DateTime CreatedUtc, long Size, bool BeforeUpdate);

/// <summary>
/// Consistent copies of the SQLite database while the server is running (SQLite online
/// backup), stored in the "backups" folder next to it. Package files are not included.
/// </summary>
public sealed class DatabaseBackup
{
    private const string RegularPrefix = "deployment-";
    private const string UpdatePrefix = "vor-update-";
    private const int KeepBeforeUpdate = 5;

    private readonly string _dbPath;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public string Directory { get; }

    public DatabaseBackup(IOptions<ServerOptions> options, IHostEnvironment env)
    {
        _dbPath = options.Value.ResolveDatabasePath(env.ContentRootPath);
        Directory = Path.Combine(Path.GetDirectoryName(_dbPath)!, "backups");
    }

    public Task<string> CreateAsync(int keep, CancellationToken ct = default)
        => CreateAsync(RegularPrefix, keep, ct);

    /// <summary>Once per server version, before the schema is touched.</summary>
    public async Task BeforeUpdateAsync(ILogger logger)
    {
        string version = Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "0";
        string marker = Path.Combine(Path.GetDirectoryName(_dbPath)!, "last-version.txt");
        try
        {
            if (File.Exists(marker) && (await File.ReadAllTextAsync(marker)).Trim() == version) return;
            if (File.Exists(_dbPath))
            {
                string file = await CreateAsync($"{UpdatePrefix}{version}-", KeepBeforeUpdate, CancellationToken.None);
                logger.LogInformation("Datenbank vor dem Update gesichert: {File}", file);
            }
            await File.WriteAllTextAsync(marker, version);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Sicherung der Datenbank vor dem Update fehlgeschlagen");
        }
    }

    public List<BackupFile> List()
        => !System.IO.Directory.Exists(Directory)
            ? new()
            : new DirectoryInfo(Directory).GetFiles("*.db")
                .Select(f => new BackupFile(f.FullName, f.LastWriteTimeUtc, f.Length,
                    f.Name.StartsWith(UpdatePrefix, StringComparison.Ordinal)))
                .OrderByDescending(b => b.CreatedUtc)
                .ToList();

    private async Task<string> CreateAsync(string prefix, int keep, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            System.IO.Directory.CreateDirectory(Directory);
            string final = Path.Combine(Directory, $"{prefix}{DateTime.Now:yyyyMMdd-HHmmss-fff}.db");
            string tmp = final + ".tmp";
            try
            {
                await Task.Run(() => Copy(tmp), ct);
                File.Move(tmp, final);
            }
            finally
            {
                if (File.Exists(tmp)) File.Delete(tmp);
            }

            bool update = prefix.StartsWith(UpdatePrefix, StringComparison.Ordinal);
            foreach (BackupFile old in List().Where(b => b.BeforeUpdate == update).Skip(Math.Max(keep, 1)))
                File.Delete(old.Path);
            return final;
        }
        finally
        {
            _gate.Release();
        }
    }

    private void Copy(string target)
    {
        using var source = new SqliteConnection(new SqliteConnectionStringBuilder
        { DataSource = _dbPath, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        using var dest = new SqliteConnection(new SqliteConnectionStringBuilder
        { DataSource = target, Pooling = false }.ToString());
        source.Open();
        dest.Open();
        source.BackupDatabase(dest);

        // A backup that cannot be read back is worse than none: it looks like safety.
        using SqliteCommand check = dest.CreateCommand();
        check.CommandText = "PRAGMA quick_check;";
        if (check.ExecuteScalar() as string is not "ok")
            throw new InvalidOperationException("Die Sicherung ist beschädigt (quick_check).");
    }
}
