using System.Data.Common;
using Microsoft.EntityFrameworkCore;

namespace SoftwareDeployment.Server.Data;

/// <summary>
/// Lightweight forward-only schema upgrade for the SQLite database. Runs after
/// <see cref="Microsoft.EntityFrameworkCore.Infrastructure.DatabaseFacade.EnsureCreatedAsync"/>,
/// which creates missing tables but never alters existing ones. Here we add any
/// columns that were introduced after a database was first created, so upgrades
/// don't require deleting the database. SQLite is dynamically typed, so a plain
/// <c>ALTER TABLE ADD COLUMN</c> is enough for additive changes.
/// </summary>
public static class SchemaUpgrader
{
    /// <summary>Columns that must exist; added if missing. Extend this list when
    /// new columns are introduced.</summary>
    private static readonly (string Table, string Column, string Type)[] RequiredColumns =
    {
        ("Settings", "CustomCss", "TEXT"),
        ("Packages", "ExecutionMode", "INTEGER NOT NULL DEFAULT 0"),
        ("Packages", "IntervalMinutes", "INTEGER NOT NULL DEFAULT 0"),
        ("Packages", "BlockingProcesses", "TEXT"),
        ("InstallLogs", "Command", "TEXT"),
        ("Settings", "AgentUpdateEnabled", "INTEGER NOT NULL DEFAULT 0"),
        ("Settings", "AgentUpdateVersion", "TEXT"),
        ("Settings", "AgentUpdatePayloadName", "TEXT"),
        ("Settings", "AgentUpdateSha256", "TEXT"),
        ("Settings", "AgentUpdateSize", "INTEGER NOT NULL DEFAULT 0"),
        ("ClientPackageStates", "ForceRequestedAtUtc", "TEXT"),
        ("ClientPackageStates", "UninstallRequestedAtUtc", "TEXT"),
        ("ClientPackageStates", "UninstallString", "TEXT"),
        ("PackageVersions", "UninstallCommand", "TEXT"),
        ("PackageVersions", "UninstallArguments", "TEXT"),
        ("Users", "AuthSource", "INTEGER NOT NULL DEFAULT 0"),
        ("Packages", "OwnerUserId", "INTEGER NULL"),
        ("Packages", "ApprovalStatus", "INTEGER NOT NULL DEFAULT 1"),
        ("Settings", "AdLoginEnabled", "INTEGER NOT NULL DEFAULT 0"),
        ("Settings", "AdAdminGroup", "TEXT"),
        ("Settings", "SuperAdminLogins", "TEXT"),
        ("Settings", "PublicBaseUrl", "TEXT"),
        ("Settings", "NoticeSender", "TEXT"),
        ("PackageSteps", "UserNotice", "TEXT"),
        ("PackageSteps", "UserNoticeTitle", "TEXT"),
        ("PackageSteps", "UserNoticeWait", "INTEGER NOT NULL DEFAULT 0"),
        ("PackageSteps", "UserNoticeAfter", "INTEGER NOT NULL DEFAULT 0"),
        ("PackageSteps", "IsEnabled", "INTEGER NOT NULL DEFAULT 1"),
        ("Users", "SecurityStamp", "TEXT"),
        ("Packages", "DependsOnPackageIds", "TEXT"),
        ("Packages", "WindowStart", "TEXT"),
        ("Packages", "WindowEnd", "TEXT"),
        ("Packages", "WindowDays", "TEXT"),
        ("Packages", "PilotGroupId", "INTEGER NULL"),
        ("Packages", "RolloutDelayHours", "INTEGER NOT NULL DEFAULT 0"),
        ("PackageVersions", "CurrentSinceUtc", "TEXT NULL"),
        ("Clients", "CertificateThumbprint", "TEXT NULL"),
        ("Clients", "CertificateSubject", "TEXT NULL"),
        ("Clients", "CertificateNotAfterUtc", "TEXT NULL"),
        ("Assignments", "IsExclusion", "INTEGER NOT NULL DEFAULT 0"),
        ("Assignments", "IsOptional", "INTEGER NOT NULL DEFAULT 0"),
        ("Packages", "IsOptional", "INTEGER NOT NULL DEFAULT 0"),
        ("Packages", "IconStoredName", "TEXT"),
        ("Packages", "IconFileName", "TEXT"),
        ("PackageVersions", "PayloadIsInlineScript", "INTEGER NOT NULL DEFAULT 0"),
        ("PackageSteps", "SourceType", "INTEGER NOT NULL DEFAULT 0"),
        ("PackageSteps", "PayloadFileName", "TEXT NOT NULL DEFAULT ''"),
        ("PackageSteps", "PayloadStoredName", "TEXT NOT NULL DEFAULT ''"),
        ("PackageSteps", "PayloadSha256", "TEXT NOT NULL DEFAULT ''"),
        ("PackageSteps", "PayloadSize", "INTEGER NOT NULL DEFAULT 0"),
        ("PackageSteps", "PayloadIsArchive", "INTEGER NOT NULL DEFAULT 0"),
        ("InstallLogs", "IsDebugRun", "INTEGER NOT NULL DEFAULT 0"),
        ("Settings", "PushUsername", "TEXT"),
        ("Settings", "PushPasswordProtected", "TEXT"),
        ("Settings", "AgentSetupStoredName", "TEXT"),
        ("Settings", "AgentSetupFileName", "TEXT"),
        ("Settings", "AgentSetupSha256", "TEXT"),
        ("Settings", "AgentSetupSize", "INTEGER NOT NULL DEFAULT 0"),
        ("Settings", "AgentSetupUploadedUtc", "TEXT NULL"),
        ("Clients", "AgentRemovalRequestedAtUtc", "TEXT NULL"),
        ("Clients", "AgentRemovalAckAtUtc", "TEXT NULL"),
        ("Clients", "AgentRemovalRemoteAtUtc", "TEXT NULL"),
        ("Clients", "AgentRemovalStatus", "TEXT NULL"),
        ("Clients", "DebugAllowedUntilUtc", "TEXT NULL"),
        ("Settings", "LogRetentionDays", "INTEGER NOT NULL DEFAULT 180"),
        ("Settings", "BackupKeepCount", "INTEGER NOT NULL DEFAULT 14"),
        ("Settings", "AllowedClientNetworks", "TEXT NULL"),
        ("Settings", "AllowedAdminNetworks", "TEXT NULL"),
    };

    /// <summary>Tables introduced after the first release; created on existing DBs.
    /// EnsureCreated() already builds them for brand-new databases.</summary>
    private static readonly (string Table, string CreateSql)[] RequiredTables =
    {
        ("AuditLogs",
            """
            CREATE TABLE IF NOT EXISTS "AuditLogs" (
                "Id" INTEGER NOT NULL CONSTRAINT "PK_AuditLogs" PRIMARY KEY AUTOINCREMENT,
                "TimestampUtc" TEXT NOT NULL,
                "Actor" TEXT NOT NULL,
                "Action" TEXT NOT NULL,
                "Target" TEXT NULL,
                "Detail" TEXT NULL
            )
            """),
        ("Users",
            """
            CREATE TABLE IF NOT EXISTS "Users" (
                "Id" INTEGER NOT NULL CONSTRAINT "PK_Users" PRIMARY KEY AUTOINCREMENT,
                "Username" TEXT NOT NULL,
                "DisplayName" TEXT NOT NULL,
                "PasswordHash" TEXT NOT NULL,
                "AuthSource" INTEGER NOT NULL DEFAULT 0,
                "Role" INTEGER NOT NULL,
                "IsActive" INTEGER NOT NULL,
                "IsBuiltIn" INTEGER NOT NULL,
                "CreatedUtc" TEXT NOT NULL,
                "LastLoginUtc" TEXT NULL
            )
            """),
        ("UsersUsernameIndex",
            """
            CREATE UNIQUE INDEX IF NOT EXISTS "IX_Users_Username" ON "Users" ("Username")
            """),
        ("ClientGroups",
            """
            CREATE TABLE IF NOT EXISTS "ClientGroups" (
                "Id" INTEGER NOT NULL CONSTRAINT "PK_ClientGroups" PRIMARY KEY AUTOINCREMENT,
                "Name" TEXT NOT NULL,
                "Description" TEXT NULL,
                "CreatedUtc" TEXT NOT NULL
            )
            """),
        ("ClientGroupsNameIndex",
            """
            CREATE UNIQUE INDEX IF NOT EXISTS "IX_ClientGroups_Name" ON "ClientGroups" ("Name")
            """),
        ("ClientGroupMembers",
            """
            CREATE TABLE IF NOT EXISTS "ClientGroupMembers" (
                "Id" INTEGER NOT NULL CONSTRAINT "PK_ClientGroupMembers" PRIMARY KEY AUTOINCREMENT,
                "GroupId" INTEGER NOT NULL,
                "TargetType" INTEGER NOT NULL,
                "TargetSid" TEXT NOT NULL,
                "TargetName" TEXT NOT NULL,
                "CreatedUtc" TEXT NOT NULL
            )
            """),
        ("ClientGroupMembersGroupIndex",
            """
            CREATE INDEX IF NOT EXISTS "IX_ClientGroupMembers_GroupId" ON "ClientGroupMembers" ("GroupId")
            """),
        ("UserGroups",
            """
            CREATE TABLE IF NOT EXISTS "UserGroups" (
                "Id" INTEGER NOT NULL CONSTRAINT "PK_UserGroups" PRIMARY KEY AUTOINCREMENT,
                "UserId" INTEGER NOT NULL,
                "GroupId" INTEGER NOT NULL,
                "Rights" INTEGER NOT NULL
            )
            """),
        ("UserGroupsUniqueIndex",
            """
            CREATE UNIQUE INDEX IF NOT EXISTS "IX_UserGroups_UserId_GroupId" ON "UserGroups" ("UserId", "GroupId")
            """),
        ("ClientSids",
            """
            CREATE TABLE IF NOT EXISTS "ClientSids" (
                "Id" INTEGER NOT NULL CONSTRAINT "PK_ClientSids" PRIMARY KEY AUTOINCREMENT,
                "ClientId" TEXT NOT NULL,
                "Sid" TEXT NOT NULL
            )
            """),
        ("ClientSidsClientIndex",
            """
            CREATE INDEX IF NOT EXISTS "IX_ClientSids_ClientId" ON "ClientSids" ("ClientId")
            """),
        ("ClientSidsSidIndex",
            """
            CREATE INDEX IF NOT EXISTS "IX_ClientSids_Sid" ON "ClientSids" ("Sid")
            """),
        ("PackageSteps",
            """
            CREATE TABLE IF NOT EXISTS "PackageSteps" (
                "Id" INTEGER NOT NULL CONSTRAINT "PK_PackageSteps" PRIMARY KEY AUTOINCREMENT,
                "PackageVersionId" INTEGER NOT NULL,
                "StepOrder" INTEGER NOT NULL,
                "Name" TEXT NOT NULL,
                "InstallerType" INTEGER NOT NULL,
                "SourceType" INTEGER NOT NULL DEFAULT 0,
                "CommandFileName" TEXT NOT NULL,
                "Arguments" TEXT NOT NULL,
                "PayloadFileName" TEXT NOT NULL DEFAULT '',
                "PayloadStoredName" TEXT NOT NULL DEFAULT '',
                "PayloadSha256" TEXT NOT NULL DEFAULT '',
                "PayloadSize" INTEGER NOT NULL DEFAULT 0,
                "PayloadIsArchive" INTEGER NOT NULL DEFAULT 0,
                "SuccessExitCodes" TEXT NOT NULL,
                "CompletionCheckCommand" TEXT NULL,
                "CompletionCheckArguments" TEXT NULL,
                "CompletionCheckSuccessExitCodes" TEXT NOT NULL,
                "CompletionCheckPollIntervalSeconds" INTEGER NOT NULL,
                "TimeoutSeconds" INTEGER NOT NULL,
                CONSTRAINT "FK_PackageSteps_PackageVersions_PackageVersionId"
                    FOREIGN KEY ("PackageVersionId") REFERENCES "PackageVersions" ("Id") ON DELETE CASCADE
            )
            """),
        ("PackageStepsUniqueIndex",
            """
            CREATE UNIQUE INDEX IF NOT EXISTS "IX_PackageSteps_PackageVersionId_StepOrder"
                ON "PackageSteps" ("PackageVersionId", "StepOrder")
            """),
        ("AgentPushJobs",
            """
            CREATE TABLE IF NOT EXISTS "AgentPushJobs" (
                "Id" INTEGER NOT NULL CONSTRAINT "PK_AgentPushJobs" PRIMARY KEY AUTOINCREMENT,
                "Kind" INTEGER NOT NULL,
                "TargetHost" TEXT NOT NULL,
                "ClientId" TEXT NULL,
                "Status" INTEGER NOT NULL,
                "Stage" TEXT NULL,
                "Message" TEXT NULL,
                "Log" TEXT NULL,
                "ExitCode" INTEGER NULL,
                "RequestedBy" TEXT NOT NULL,
                "CreatedUtc" TEXT NOT NULL,
                "StartedUtc" TEXT NULL,
                "FinishedUtc" TEXT NULL
            )
            """),
        ("AgentPushJobsCreatedIndex",
            """
            CREATE INDEX IF NOT EXISTS "IX_AgentPushJobs_CreatedUtc" ON "AgentPushJobs" ("CreatedUtc")
            """),
    };

    public static async Task EnsureAsync(DeploymentDbContext db, ILogger logger)
    {
        await db.Database.OpenConnectionAsync();
        try
        {
            DbConnection conn = db.Database.GetDbConnection();

            // 1) create any missing tables
            foreach ((string table, string createSql) in RequiredTables)
            {
                if ((await GetColumnsAsync(conn, table)).Count == 0)
                {
                    await db.Database.ExecuteSqlRawAsync(createSql);
                    logger.LogInformation("Schema aktualisiert: Tabelle {Table} angelegt.", table);
                }
            }

            // 2) add any missing columns
            foreach (IGrouping<string, (string Table, string Column, string Type)> group in
                     RequiredColumns.GroupBy(c => c.Table))
            {
                HashSet<string> existing = await GetColumnsAsync(conn, group.Key);
                if (existing.Count == 0)
                    continue; // table not present (EnsureCreated handles brand-new DBs)

                foreach ((string table, string column, string type) in group)
                {
                    if (existing.Contains(column))
                        continue;

                    await db.Database.ExecuteSqlRawAsync(
                        $"ALTER TABLE \"{table}\" ADD COLUMN \"{column}\" {type}");
                    logger.LogInformation("Schema aktualisiert: Spalte {Table}.{Column} ergänzt.", table, column);
                }
            }
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }
    }

    private static async Task<HashSet<string>> GetColumnsAsync(DbConnection conn, string table)
    {
        var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await using DbCommand cmd = conn.CreateCommand();
        cmd.CommandText = $"PRAGMA table_info(\"{table}\")";
        await using DbDataReader reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            columns.Add(reader.GetString(1)); // 0=cid, 1=name
        return columns;
    }
}
