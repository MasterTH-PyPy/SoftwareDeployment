using System.Collections.Immutable;
using Microsoft.EntityFrameworkCore;
using SoftwareDeployment.Server.Data;
using SoftwareDeployment.Shared;
using SoftwareDeployment.Shared.Contracts;

namespace SoftwareDeployment.Server.Services;

/// <summary>
/// Turns a client poll into the list of packages it still needs. This is the
/// server-side successor to the old GPO script's computerinclude/groupinclude
/// logic: assignments are matched against the SIDs that apply to the polling
/// machine and user, and a package is handed out only when the client's
/// reported installed version differs from the current one.
/// </summary>
public sealed class DeploymentService(
    DeploymentDbContext db,
    IDirectoryService directory,
    SettingsService settings,
    PackageStorage storage,
    ILogger<DeploymentService> logger)
{
    public async Task<PollResponse> BuildPollResponseAsync(
        ClientEntity client, PollRequest req, CancellationToken ct = default)
    {
        SettingsEntity cfg = await settings.GetAsync(ct);

        var response = new PollResponse
        {
            Status = client.Status,
            PollIntervalSeconds = cfg.PollIntervalSeconds,
        };

        // Offer the agent self-update (the client decides whether its version is older).
        if (cfg.AgentUpdateEnabled
            && !string.IsNullOrWhiteSpace(cfg.AgentUpdateVersion)
            && !string.IsNullOrWhiteSpace(cfg.AgentUpdatePayloadName))
        {
            response.AgentUpdate = new AgentUpdateDto
            {
                Version = cfg.AgentUpdateVersion!,
                Sha256 = cfg.AgentUpdateSha256 ?? string.Empty,
                Size = cfg.AgentUpdateSize,
            };
        }

        // Refresh the "last seen" fields on every contact.
        client.LastSeenUtc = DateTime.UtcNow;
        client.LastKnownUser = req.CurrentUser;
        if (!string.IsNullOrWhiteSpace(req.AgentVersion))
            client.AgentVersion = req.AgentVersion;

        if (client.Status != ClientApprovalStatus.Approved)
        {
            await db.SaveChangesAsync(ct);
            return response; // Pending/Rejected clients get no work.
        }

        IReadOnlyCollection<string> effectiveSids =
            directory.GetEffectiveSids(client.MachineName, req.CurrentUser);

        if (effectiveSids.Count == 0 && !directory.IsAvailable)
            logger.LogWarning(
                "Directory unavailable; client {Machine} only receives direct (client-targeted) assignments.",
                client.MachineName);

        var sidList = effectiveSids.ToList();
        string clientIdKey = client.Id.ToString();

        // Cache the client's effective SIDs so group-admin scoping is a pure DB
        // intersection (rewritten only when the set actually changed).
        List<string> storedSids = await db.ClientSids
            .Where(x => x.ClientId == client.Id)
            .Select(x => x.Sid)
            .ToListAsync(ct);
        if (!storedSids.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(sidList))
        {
            List<ClientSidEntity> toRemove = await db.ClientSids
                .Where(x => x.ClientId == client.Id).ToListAsync(ct);
            db.ClientSids.RemoveRange(toRemove);
            foreach (string sid in sidList)
                db.ClientSids.Add(new ClientSidEntity { ClientId = client.Id, Sid = sid });
        }

        // AD-based assignments (computer/group/user via SID) AND direct client
        // assignments (no AD needed). The direct path makes local/no-domain
        // testing and pilot rollouts work. Each row either includes or (if
        // IsExclusion) excludes the target from the package.
        List<(int PackageId, bool IsExclusion)> matchingAssignments = await db.Assignments
            .Where(a => (a.TargetType == AssignmentTargetType.Client && a.TargetSid == clientIdKey)
                        || (a.TargetType != AssignmentTargetType.Client && sidList.Contains(a.TargetSid)))
            .Select(a => new ValueTuple<int, bool>(a.PackageId, a.IsExclusion))
            .ToListAsync(ct);

        List<int> assignedPackageIds = matchingAssignments
            .Where(a => !a.IsExclusion).Select(a => a.PackageId).Distinct().ToList();

        // Exclusions win over an include for the same package (e.g. "all
        // computers" assigned, but this user/group/PC excluded) — unless the
        // admin forces it or a hard dependency pulls it in anyway (see below).
        HashSet<int> excludedPackageIds = matchingAssignments
            .Where(a => a.IsExclusion).Select(a => a.PackageId).ToHashSet();

        // Forced packages (admin pressed "Force") are delivered even if not assigned.
        HashSet<int> forcedPackageIds = (await db.ClientPackageStates
            .Where(s => s.ClientId == client.Id && s.ForceRequestedAtUtc != null)
            .Select(s => s.PackageId)
            .ToListAsync(ct)).ToHashSet();

        // Uninstall requests (admin pressed "Deinstallieren"); these take precedence
        // over (re)installing the same package.
        HashSet<int> uninstallPackageIds = (await db.ClientPackageStates
            .Where(s => s.ClientId == client.Id && s.UninstallRequestedAtUtc != null)
            .Select(s => s.PackageId)
            .ToListAsync(ct)).ToHashSet();

        // Self-service ("app store") packages: optional packages are offered to every
        // client. Build the catalog for the GUI from their current versions.
        List<PackageVersionEntity> optionalVersions = await db.PackageVersions
            .Include(v => v.Package)
            .Where(v => v.IsCurrent && v.Package.IsEnabled && v.Package.IsOptional
                        && v.Package.ApprovalStatus == PackageApprovalStatus.Approved)
            .ToListAsync(ct);

        HashSet<int> optionalSet = optionalVersions.Select(v => v.PackageId).ToHashSet();
        foreach (PackageVersionEntity v in optionalVersions)
        {
            var dto = new OptionalPackageDto
            {
                PackageId = v.PackageId,
                Name = v.Package.Name,
                Description = v.Package.Description,
                Version = v.Version,
            };
            if (!string.IsNullOrEmpty(v.Package.IconStoredName) && storage.Exists(v.Package.IconStoredName))
            {
                try
                {
                    byte[] bytes = await File.ReadAllBytesAsync(storage.GetPath(v.Package.IconStoredName), ct);
                    if (bytes.Length <= 512 * 1024) // guard against oversized icons in the poll
                    {
                        dto.IconBase64 = Convert.ToBase64String(bytes);
                        dto.IconExtension = Path.GetExtension(v.Package.IconFileName ?? v.Package.IconStoredName);
                    }
                }
                catch { /* ignore an unreadable icon */ }
            }
            response.OptionalPackages.Add(dto);
        }

        // An optional package already installed on this client still gets version
        // checks (auto-update to a newer current version).
        HashSet<int> installedIds = req.InstalledPackages.Select(p => p.PackageId).ToHashSet();
        HashSet<int> installedOptional = optionalSet.Where(installedIds.Contains).ToHashSet();

        // A user-requested optional install is delivered this poll (treated like a
        // Force), but only if it is actually an offered optional package.
        HashSet<int> requestedOptional = (req.RequestedOptionalPackageIds ?? new List<int>())
            .Where(optionalSet.Contains).ToHashSet();
        forcedPackageIds.UnionWith(requestedOptional);

        var candidateIds = assignedPackageIds.ToHashSet();
        candidateIds.ExceptWith(excludedPackageIds);  // exclusion beats a plain assignment
        candidateIds.UnionWith(forcedPackageIds);     // Force / user-requested optional install
        candidateIds.UnionWith(installedOptional);    // keep installed optional packages updated
        candidateIds.ExceptWith(uninstallPackageIds); // an explicit Uninstall request wins last

        if (candidateIds.Count == 0 && uninstallPackageIds.Count == 0)
        {
            await db.SaveChangesAsync(ct);
            return response;
        }

        var candidateList = candidateIds.ToList();

        List<PackageVersionEntity> current = await db.PackageVersions
            .Include(v => v.Package)
            .Include(v => v.Steps)
            .Where(v => v.IsCurrent
                        && v.Package.IsEnabled
                        && candidateList.Contains(v.PackageId))
            .ToListAsync(ct);

        Dictionary<int, string> installed = req.InstalledPackages
            .GroupBy(p => p.PackageId)
            .ToDictionary(g => g.Key, g => g.Last().Version);

        // All known states of THIS client (last run for interval mode, and
        // whether dependencies are already satisfied).
        Dictionary<int, ClientPackageStateEntity> states = await db.ClientPackageStates
            .Where(s => s.ClientId == client.Id)
            .ToDictionaryAsync(s => s.PackageId, ct);
        Dictionary<int, DateTime> lastRun = states.ToDictionary(kv => kv.Key, kv => kv.Value.UpdatedAtUtc);

        DateTime nowUtc = DateTimeOffset.UtcNow.UtcDateTime;
        DateTime localNow = DateTime.Now; // maintenance windows are in server local time

        // Pilot groups (staged rollout) this client belongs to.
        HashSet<int> pilotGroups = await PilotGroupsOfClientAsync(
            current.Select(v => v.Package.PilotGroupId), clientIdKey, sidList, ct);

        // Current versions by package id, extended on demand for dependencies.
        Dictionary<int, PackageVersionEntity?> currentById = current.ToDictionary(v => v.PackageId, v => (PackageVersionEntity?)v);
        async Task<PackageVersionEntity?> CurrentOfAsync(int packageId)
        {
            if (currentById.TryGetValue(packageId, out PackageVersionEntity? cached)) return cached;
            PackageVersionEntity? v = await db.PackageVersions
                .Include(x => x.Package)
                .Include(x => x.Steps)
                .FirstOrDefaultAsync(x => x.PackageId == packageId && x.IsCurrent && x.Package.IsEnabled, ct);
            currentById[packageId] = v;
            return v;
        }

        bool IsSatisfied(PackageVersionEntity dep)
        {
            if (installed.TryGetValue(dep.PackageId, out string? have) && VersionMatches(have, dep.Version))
                return true;
            // Always/Interval packages don't necessarily report a version: a
            // successful run is enough.
            return dep.Package.ExecutionMode != ExecutionMode.OnChange
                   && states.TryGetValue(dep.PackageId, out ClientPackageStateEntity? st)
                   && st.Status is InstallResultStatus.Success or InstallResultStatus.Skipped;
        }

        var delivered = new HashSet<int>();
        void AddInstallTask(PackageVersionEntity v, bool force)
        {
            if (!delivered.Add(v.PackageId)) return;
            response.Tasks.Add(ToInstallTask(v, force));
        }

        // Returns true when every dependency of v is already installed on the
        // client. Missing dependencies are delivered in this poll (if their own
        // dependencies are met); v itself then follows on a later poll, once the
        // client has reported the dependencies as installed. This keeps the order
        // strict without relying on the agent's (parallel) task execution.
        async Task<bool> DependenciesMetAsync(PackageVersionEntity v, ImmutableStack<int> path)
        {
            bool allMet = true;
            foreach (int depId in RolloutRules.ParseIds(v.Package.DependsOnPackageIds))
            {
                if (depId == v.PackageId || path.Contains(depId))
                {
                    logger.LogWarning("Zyklische Abhängigkeit bei Paket {Package} ignoriert.", v.Package.Name);
                    return false;
                }

                PackageVersionEntity? dep = await CurrentOfAsync(depId);
                if (dep is null)
                {
                    logger.LogWarning(
                        "Paket {Package} wartet auf Abhängigkeit #{Dep}, die keine aktive aktuelle Version hat.",
                        v.Package.Name, depId);
                    allMet = false;
                    continue;
                }

                if (IsSatisfied(dep)) continue;

                allMet = false;
                if (uninstallPackageIds.Contains(depId)) continue; // being removed: don't reinstall
                if (await DependenciesMetAsync(dep, path.Push(v.PackageId)))
                    AddInstallTask(dep, force: false);
            }
            return allMet;
        }

        foreach (PackageVersionEntity v in current)
        {
            bool force = forcedPackageIds.Contains(v.PackageId);
            if (!force)
            {
                if (!ShouldRun(v.Package, v.Version, installed, lastRun, nowUtc)) continue;
                if (!RolloutRules.IsInWindow(v.Package, localNow)) continue;
                bool isPilot = v.Package.PilotGroupId is int g && pilotGroups.Contains(g);
                if (!RolloutRules.RolloutAllows(v.Package, v, isPilot, nowUtc)) continue;
            }

            if (await DependenciesMetAsync(v, ImmutableStack<int>.Empty))
                AddInstallTask(v, force);
        }

        // Uninstall tasks (no payload download). Prefer the per-client uninstall string
        // the agent discovered in the registry; otherwise fall back to the version's
        // manually defined uninstall command.
        if (uninstallPackageIds.Count > 0)
        {
            List<int> uninstallList = uninstallPackageIds.ToList();

            List<ClientPackageStateEntity> uninstallStates = await db.ClientPackageStates
                .Where(s => s.ClientId == client.Id && uninstallList.Contains(s.PackageId))
                .ToListAsync(ct);

            Dictionary<int, PackageVersionEntity> versionByPkg = (await db.PackageVersions
                .Include(v => v.Package)
                .Where(v => v.IsCurrent && uninstallList.Contains(v.PackageId))
                .ToListAsync(ct))
                .ToDictionary(v => v.PackageId);

            Dictionary<int, string> nameByPkg = await db.Packages
                .Where(p => uninstallList.Contains(p.Id))
                .ToDictionaryAsync(p => p.Id, p => p.Name, ct);

            foreach (ClientPackageStateEntity st in uninstallStates)
            {
                versionByPkg.TryGetValue(st.PackageId, out PackageVersionEntity? ver);
                string name = ver?.Package.Name ?? nameByPkg.GetValueOrDefault(st.PackageId, $"#{st.PackageId}");

                var task = new DeploymentTaskDto
                {
                    PackageId = st.PackageId,
                    PackageName = name,
                    Version = ver?.Version ?? st.InstalledVersion,
                    Operation = DeploymentOperation.Uninstall,
                    InstallerType = ver?.InstallerType ?? InstallerType.Exe,
                    PayloadIsArchive = false,
                    BlockingProcesses = ver?.Package.BlockingProcesses,
                    Force = true,
                };

                if (!string.IsNullOrWhiteSpace(st.UninstallString))
                {
                    task.UninstallString = st.UninstallString;
                }
                else if (ver is not null && !string.IsNullOrWhiteSpace(ver.UninstallCommand))
                {
                    task.CommandFileName = ver.UninstallCommand!;
                    task.Arguments = ver.UninstallArguments ?? string.Empty;
                }
                else
                {
                    logger.LogWarning(
                        "Uninstall requested for {Package} but no uninstall command is available " +
                        "(neither discovered nor defined); skipping.", name);
                    continue;
                }

                response.Tasks.Add(task);
            }
        }

        // Stamp the user-notice sender (shown on any step notice dialog) on every task.
        if (response.Tasks.Count > 0)
        {
            SettingsEntity noticeSettings = await settings.GetAsync(ct);
            string noticeSender = string.IsNullOrWhiteSpace(noticeSettings.NoticeSender)
                ? noticeSettings.OrganizationName
                : noticeSettings.NoticeSender!.Trim();
            foreach (DeploymentTaskDto t in response.Tasks)
                t.NoticeSender = noticeSender;
        }

        await db.SaveChangesAsync(ct);
        return response;
    }

    private static DeploymentTaskDto ToInstallTask(PackageVersionEntity v, bool force) => new()
    {
        PackageId = v.PackageId,
        PackageName = v.Package.Name,
        Version = v.Version,
        Operation = DeploymentOperation.Install,
        InstallerType = v.InstallerType,
        CommandFileName = v.CommandFileName,
        Arguments = v.Arguments,
        PayloadFileName = v.PayloadFileName,
        PayloadSha256 = v.PayloadSha256,
        PayloadSize = v.PayloadSize,
        SuccessExitCodes = v.SuccessExitCodes,
        PayloadIsArchive = v.PayloadIsArchive,
        BlockingProcesses = v.Package.BlockingProcesses,
        Force = force,
        Steps = v.Steps
            .Where(s => s.IsEnabled)
            .OrderBy(s => s.StepOrder)
            .Select(s => new DeploymentStepDto
            {
                Id = s.Id,
                StepOrder = s.StepOrder,
                Name = s.Name,
                InstallerType = s.InstallerType,
                SourceType = s.SourceType,
                CommandFileName = s.CommandFileName,
                Arguments = s.Arguments,
                PayloadFileName = s.PayloadFileName,
                PayloadSha256 = s.PayloadSha256,
                PayloadSize = s.PayloadSize,
                PayloadIsArchive = s.PayloadIsArchive,
                SuccessExitCodes = s.SuccessExitCodes,
                CompletionCheckCommand = s.CompletionCheckCommand,
                CompletionCheckArguments = s.CompletionCheckArguments,
                CompletionCheckSuccessExitCodes = s.CompletionCheckSuccessExitCodes,
                CompletionCheckPollIntervalSeconds = s.CompletionCheckPollIntervalSeconds,
                TimeoutSeconds = s.TimeoutSeconds,
                UserNotice = s.UserNotice,
                UserNoticeTitle = s.UserNoticeTitle,
                UserNoticeWait = s.UserNoticeWait,
                UserNoticeAfter = s.UserNoticeAfter,
            })
            .ToList(),
    };

    /// <summary>
    /// Every package and its versions, for the agent GUI's "Debug-Lauf" picker
    /// (see docs/architecture.md). Returned regardless of IsEnabled, assignment
    /// or approval state — the whole point is to let an admin pick something
    /// that is NOT normally rolled out yet and test it on one machine.
    /// </summary>
    public async Task<List<DebugPackageDto>> GetDebugCatalogAsync(CancellationToken ct = default)
    {
        List<PackageVersionEntity> versions = await db.PackageVersions
            .Include(v => v.Package)
            .ToListAsync(ct);

        return versions
            .GroupBy(v => v.Package)
            .OrderBy(g => g.Key.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g => new DebugPackageDto
            {
                PackageId = g.Key.Id,
                PackageName = g.Key.Name,
                IsEnabled = g.Key.IsEnabled,
                Versions = g
                    .OrderByDescending(v => v.CreatedAtUtc)
                    .Select(v => new DebugVersionDto { Version = v.Version, IsCurrent = v.IsCurrent })
                    .ToList(),
            })
            .Where(p => p.Versions.Count > 0)
            .ToList();
    }

    /// <summary>
    /// Builds the deployment task for one specific package version, completely
    /// bypassing IsEnabled, assignments, the maintenance window, dependencies
    /// and staged rollout — for the agent GUI's "Debug-Lauf" (see
    /// docs/architecture.md). Not used by the normal poll path; the returned
    /// task is marked <see cref="DeploymentTaskDto.IsDebugRun"/> so the client
    /// knows to use the debug-payload download endpoints and the server knows
    /// not to touch ClientPackageStates when the result is reported back.
    /// </summary>
    public async Task<DeploymentTaskDto?> BuildDebugTaskAsync(
        int packageId, string version, CancellationToken ct = default)
    {
        PackageVersionEntity? v = await db.PackageVersions
            .Include(x => x.Package)
            .Include(x => x.Steps)
            .FirstOrDefaultAsync(x => x.PackageId == packageId && x.Version == version, ct);
        if (v is null) return null;

        DeploymentTaskDto task = ToInstallTask(v, force: true);
        task.IsDebugRun = true;
        return task;
    }

    /// <summary>Which of the given pilot groups contain this client (direct
    /// membership or via one of its effective AD SIDs).</summary>
    private async Task<HashSet<int>> PilotGroupsOfClientAsync(
        IEnumerable<int?> groupIds, string clientIdKey, List<string> sids, CancellationToken ct)
    {
        List<int> ids = groupIds.Where(g => g.HasValue).Select(g => g!.Value).Distinct().ToList();
        if (ids.Count == 0) return [];
        return (await db.ClientGroupMembers
                .Where(m => ids.Contains(m.GroupId)
                            && ((m.TargetType == AssignmentTargetType.Client && m.TargetSid == clientIdKey)
                                || (m.TargetType != AssignmentTargetType.Client && sids.Contains(m.TargetSid))))
                .Select(m => m.GroupId)
                .Distinct()
                .ToListAsync(ct))
            .ToHashSet();
    }

    /// <summary>Decide whether a package is handed to the client this poll, by its
    /// execution mode.</summary>
    private static bool ShouldRun(
        PackageEntity package, string currentVersion,
        Dictionary<int, string> installed, Dictionary<int, DateTime> lastRun, DateTime nowUtc)
    {
        switch (package.ExecutionMode)
        {
            case ExecutionMode.Always:
                return true;

            case ExecutionMode.Interval:
                int minutes = package.IntervalMinutes > 0 ? package.IntervalMinutes : 1440; // default 24h
                if (!lastRun.TryGetValue(package.Id, out DateTime last))
                    return true; // never run on this client
                return nowUtc - last >= TimeSpan.FromMinutes(minutes);

            case ExecutionMode.OnChange:
            default:
                return !(installed.TryGetValue(package.Id, out string? have)
                         && VersionMatches(have, currentVersion));
        }
    }

    private static bool VersionMatches(string a, string b)
        => string.Equals(a?.Trim(), b?.Trim(), StringComparison.OrdinalIgnoreCase);
}
