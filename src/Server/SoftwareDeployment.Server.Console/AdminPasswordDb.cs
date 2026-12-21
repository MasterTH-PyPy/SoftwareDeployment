using System.Text.Json;
using Microsoft.Data.Sqlite;
using SoftwareDeployment.Shared;
using SoftwareDeployment.Shared.Security;

namespace SoftwareDeployment.Server.Console;

/// <summary>
/// Writes the admin password directly into the server database (raw ADO.NET, no
/// EF dependency), so a reset takes effect immediately without a service restart
/// and without the bootstrap-file revision/content-root pitfalls. The built-in
/// "admin" SuperAdmin row is created or updated; the Settings mirror is kept in
/// sync and any stale bootstrap file is neutralised so it cannot overwrite this
/// password on the next start.
/// </summary>
public static class AdminPasswordDb
{
    public enum Result { Updated, Created, DbNotInitialized, Locked, Error }

    private const string BuiltInAdmin = "admin";

    public static (Result Result, string Message, string? DbPath) SetAdminPassword(string serverDir, string password)
    {
        string? dbPath = ResolveDbPath(serverDir);
        if (dbPath is null || !File.Exists(dbPath))
            return (Result.DbNotInitialized, "Keine initialisierte Datenbank gefunden.", dbPath);

        try
        {
            var csb = new SqliteConnectionStringBuilder
            {
                DataSource = dbPath,
                Mode = SqliteOpenMode.ReadWrite,
            };
            using var conn = new SqliteConnection(csb.ToString());
            conn.Open();

            using (var pragma = conn.CreateCommand())
            {
                pragma.CommandText = "PRAGMA busy_timeout = 5000;";
                pragma.ExecuteNonQuery();
            }

            // The server must have initialised the schema at least once.
            if (!TableExists(conn, "Users"))
                return (Result.DbNotInitialized, "Datenbank noch nicht initialisiert (Tabelle 'Users' fehlt).", dbPath);

            string hash = PasswordHasher.Hash(password);
            string stamp = Guid.NewGuid().ToString("N");
            string nowUtc = DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss.fffffff");

            using var tx = conn.BeginTransaction();

            long? existingId = null;
            using (var find = conn.CreateCommand())
            {
                find.Transaction = tx;
                find.CommandText = "SELECT Id FROM Users WHERE Username = $u LIMIT 1;";
                find.Parameters.AddWithValue("$u", BuiltInAdmin);
                object? r = find.ExecuteScalar();
                if (r is not null && r != DBNull.Value) existingId = Convert.ToInt64(r);
            }

            Result outcome;
            if (existingId is not null)
            {
                using var upd = conn.CreateCommand();
                upd.Transaction = tx;
                upd.CommandText =
                    "UPDATE Users SET PasswordHash = $h, AuthSource = 0, Role = 0, " +
                    "IsActive = 1, IsBuiltIn = 1, SecurityStamp = $s WHERE Id = $id;";
                upd.Parameters.AddWithValue("$h", hash);
                upd.Parameters.AddWithValue("$s", stamp);
                upd.Parameters.AddWithValue("$id", existingId.Value);
                upd.ExecuteNonQuery();
                outcome = Result.Updated;
            }
            else
            {
                using var ins = conn.CreateCommand();
                ins.Transaction = tx;
                ins.CommandText =
                    "INSERT INTO Users " +
                    "(Username, DisplayName, PasswordHash, AuthSource, Role, IsActive, IsBuiltIn, CreatedUtc, LastLoginUtc, SecurityStamp) " +
                    "VALUES ($u, $d, $h, 0, 0, 1, 1, $c, NULL, $s);";
                ins.Parameters.AddWithValue("$u", BuiltInAdmin);
                ins.Parameters.AddWithValue("$d", "Administrator");
                ins.Parameters.AddWithValue("$h", hash);
                ins.Parameters.AddWithValue("$c", nowUtc);
                ins.Parameters.AddWithValue("$s", stamp);
                ins.ExecuteNonQuery();
                outcome = Result.Created;
            }

            // Keep the Settings mirror consistent and raise AppliedSecretsRevision to at
            // least the current bootstrap-file revision, so a leftover file cannot
            // overwrite this password on the next server start.
            if (TableExists(conn, "Settings"))
            {
                int fileRevision = ReadBootstrapRevision(serverDir);
                using var s = conn.CreateCommand();
                s.Transaction = tx;
                s.CommandText =
                    "UPDATE Settings SET AdminPasswordHash = $h, " +
                    "AppliedSecretsRevision = MAX(AppliedSecretsRevision, $rev) WHERE Id = 1;";
                s.Parameters.AddWithValue("$h", hash);
                s.Parameters.AddWithValue("$rev", fileRevision);
                s.ExecuteNonQuery();
            }

            tx.Commit();
            return (outcome,
                outcome == Result.Created
                    ? "Konto 'admin' angelegt und Kennwort direkt in der Datenbank gesetzt."
                    : "Kennwort fuer 'admin' direkt in der Datenbank gesetzt.",
                dbPath);
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode is 5 or 6) // SQLITE_BUSY / SQLITE_LOCKED
        {
            return (Result.Locked, "Datenbank gesperrt (Dienst aktiv).", dbPath);
        }
        catch (Exception ex)
        {
            return (Result.Error, ex.Message, dbPath);
        }
    }

    private static bool TableExists(SqliteConnection conn, string table)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = $n LIMIT 1;";
        cmd.Parameters.AddWithValue("$n", table);
        return cmd.ExecuteScalar() is not null;
    }

    private static int ReadBootstrapRevision(string serverDir)
    {
        try
        {
            string path = Path.Combine(serverDir, BootstrapSecrets.FileName);
            if (!File.Exists(path)) return 0;
            BootstrapSecrets? s = JsonSerializer.Deserialize<BootstrapSecrets>(File.ReadAllText(path));
            return s?.Revision ?? 0;
        }
        catch { return 0; }
    }

    /// <summary>
    /// Resolves the SQLite path the server uses: ServerDir + Server:DataDirectory +
    /// Server:DatabaseFileName from appsettings.json (defaults data/deployment.db).
    /// A relative data directory is taken relative to the server directory (which is
    /// the server's content root).
    /// </summary>
    internal static string? ResolveDbPath(string serverDir)
    {
        string dataDir = "data";
        string dbFile = "deployment.db";
        try
        {
            string appsettings = Path.Combine(serverDir, "appsettings.json");
            if (File.Exists(appsettings))
            {
                using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(appsettings));
                if (doc.RootElement.TryGetProperty("Server", out JsonElement server))
                {
                    if (server.TryGetProperty("DataDirectory", out JsonElement dd) && dd.ValueKind == JsonValueKind.String)
                        dataDir = dd.GetString() ?? dataDir;
                    if (server.TryGetProperty("DatabaseFileName", out JsonElement df) && df.ValueKind == JsonValueKind.String)
                        dbFile = df.GetString() ?? dbFile;
                }
            }
        }
        catch { /* fall back to defaults */ }

        string dataRoot = Path.IsPathRooted(dataDir) ? dataDir : Path.Combine(serverDir, dataDir);
        return Path.Combine(dataRoot, dbFile);
    }
}
