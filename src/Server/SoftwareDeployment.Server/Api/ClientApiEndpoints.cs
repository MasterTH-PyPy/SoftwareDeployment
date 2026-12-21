using Microsoft.EntityFrameworkCore;
using SoftwareDeployment.Server.Data;
using SoftwareDeployment.Server.Services;
using SoftwareDeployment.Shared;
using SoftwareDeployment.Shared.Contracts;
using SoftwareDeployment.Shared.Security;

namespace SoftwareDeployment.Server.Api;

/// <summary>Minimal-API endpoints consumed by the client agent.</summary>
public static class ClientApiEndpoints
{
    private const int MaxMessageLength = 8000;
    private const int MaxResultsPerReport = 200;

    public static void MapClientApi(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup(ApiRoutes.ApiBase).WithTags("Client Agent");

        group.MapPost("/clients/register", RegisterAsync).AllowAnonymous();
        group.MapPost("/clients/poll", PollAsync);
        group.MapPost("/clients/report", ReportAsync);
        group.MapGet("/packages/{packageId:int}/versions/{version}/payload", DownloadAsync);
        group.MapGet("/steps/{stepId:int}/payload", DownloadStepAsync);
        group.MapGet("/packages/{packageId:int}/icon", DownloadIconAsync);
        group.MapGet("/agent/update", AgentUpdateAsync);
        group.MapPost("/agent/removing", AgentRemovingAsync);

        // Debug-Lauf (see docs/architecture.md): bypasses IsEnabled/assignment/
        // window/rollout entirely, for an admin testing directly on a client.
        group.MapGet("/packages/debug-catalog", DebugCatalogAsync);
        group.MapGet("/packages/{packageId:int}/debug-task", DebugTaskAsync);
        group.MapGet("/packages/{packageId:int}/versions/{version}/debug-payload", DownloadDebugAsync);
        group.MapGet("/steps/{stepId:int}/debug-payload", DownloadStepDebugAsync);
    }

    private static async Task<IResult> AgentUpdateAsync(
        HttpContext http, DeploymentDbContext db, SettingsService settings, PackageStorage storage, CancellationToken ct)
    {
        (ClientEntity? client, IResult? failure) = await AuthenticateAsync(http, db, ct);
        if (failure is not null) return failure;
        if (client!.Status != ClientApprovalStatus.Approved)
            return Results.StatusCode(StatusCodes.Status403Forbidden);

        SettingsEntity s = await settings.GetAsync(ct);
        if (!s.AgentUpdateEnabled || string.IsNullOrEmpty(s.AgentUpdatePayloadName)
            || !storage.Exists(s.AgentUpdatePayloadName))
            return Results.NotFound();

        Stream stream = storage.OpenRead(s.AgentUpdatePayloadName);
        return Results.File(stream, "application/zip", $"agent-{s.AgentUpdateVersion}.zip", enableRangeProcessing: true);
    }

    // ---- registration ----------------------------------------------------

    private static async Task<IResult> RegisterAsync(
        HttpContext http,
        ClientRegistrationRequest req,
        DeploymentDbContext db,
        SettingsService settings,
        AuditService audit,
        ClientCertificateValidator certs,
        PushEnrollmentTokens pushTokens,
        ILoggerFactory loggerFactory,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(req.MachineName))
            return Results.BadRequest("MachineName is required.");

        // Gate 1: a valid enrollment key must be supplied at install time — either the
        // real key, or a one-time token the server issued for this PC during an agent
        // push (the real key never leaves the server in that case).
        bool viaPushToken = pushTokens.IsValid(req.EnrollmentKey, req.MachineName);
        if (!viaPushToken && !await settings.VerifyEnrollmentKeyAsync(req.EnrollmentKey, ct))
        {
            loggerFactory.CreateLogger("Enrollment").LogWarning(
                "Rejected registration from {Machine}: invalid enrollment key.", req.MachineName);
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }

        string machine = req.MachineName.Trim();
        string domain = (req.Domain ?? string.Empty).Trim();

        // Machine certificate (mTLS): proves the machine name, independently of the
        // enrollment key. Required mode refuses registrations without one.
        CertificateCheck cert = await certs.CheckAsync(http, machine, ct);
        if (certs.Options.Mode == ClientCertificateMode.Required && !cert.Valid)
            return Results.Json(cert.Error ?? "Maschinenzertifikat erforderlich.", statusCode: StatusCodes.Status403Forbidden);
        if (cert.Present && !cert.Valid)
            return Results.Json(cert.Error ?? "Maschinenzertifikat ungültig.", statusCode: StatusCodes.Status403Forbidden);

        string apiKey = ApiKeys.Generate();
        string apiKeyHash = ApiKeys.Hash(apiKey);

        ClientEntity? existing = await db.Clients
            .FirstOrDefaultAsync(c => c.MachineName == machine && c.Domain == domain, ct);

        SettingsEntity cfg = await settings.GetAsync(ct);

        ClientEntity client;
        if (existing is not null)
        {
            // Re-registration (agent reinstall). The machine name is supplied by the
            // caller and not proven, so anyone holding the enrollment key could claim
            // an existing, approved identity. Approval is therefore only kept when the
            // caller proves possession of the current credentials (X-Client-Id /
            // X-Api-Key headers of that client); otherwise the client drops back to
            // pending and must be approved again.
            // A valid certificate issued for this very machine name is proof as well.
            bool proven = HasValidCredentials(http, existing) || cert.Valid;
            ClientApprovalStatus before = existing.Status;

            client = existing;
            client.ApiKeyHash = apiKeyHash;
            client.OsVersion = req.OsVersion ?? string.Empty;
            client.AgentVersion = req.AgentVersion ?? string.Empty;
            client.LastSeenUtc = DateTime.UtcNow;
            if (client.Status == ClientApprovalStatus.Rejected)
                client.Status = ClientApprovalStatus.Pending;
            else if (!proven && client.Status == ClientApprovalStatus.Approved && !cfg.AutoApproveClients)
                client.Status = ClientApprovalStatus.Pending;

            if (client.Status != before)
            {
                await audit.LogAsync("Client neu registriert – Freigabe zurückgesetzt", $"{domain}\\{machine}",
                    proven ? null : "Neuregistrierung ohne Nachweis der bisherigen Zugangsdaten",
                    "System");
            }
        }
        else
        {
            client = new ClientEntity
            {
                Id = Guid.NewGuid(),
                MachineName = machine,
                Domain = domain,
                OsVersion = req.OsVersion ?? string.Empty,
                AgentVersion = req.AgentVersion ?? string.Empty,
                ApiKeyHash = apiKeyHash,
                Status = cfg.AutoApproveClients
                    ? ClientApprovalStatus.Approved
                    : ClientApprovalStatus.Pending,
                RegisteredAtUtc = DateTime.UtcNow,
                LastSeenUtc = DateTime.UtcNow,
            };
            db.Clients.Add(client);
        }

        if (certs.Enforce(client, cert, out bool certChanged) is null && certChanged)
            await audit.LogAsync("Maschinenzertifikat gebunden", $"{domain}\\{machine}",
                $"{cert.Subject} ({cert.Thumbprint})", "System");

        await db.SaveChangesAsync(ct);

        // Single use: only consumed once the registration has actually succeeded, so an
        // agent whose first attempt was refused (e.g. no machine certificate yet) can retry.
        if (viaPushToken) pushTokens.Consume(req.EnrollmentKey);

        return Results.Ok(new ClientRegistrationResponse
        {
            ClientId = client.Id,
            ApiKey = apiKey, // only time the plaintext key leaves the server
            Status = client.Status,
        });
    }

    // ---- poll ------------------------------------------------------------

    private static async Task<IResult> PollAsync(
        HttpContext http,
        PollRequest req,
        DeploymentDbContext db,
        DeploymentService deployment,
        CancellationToken ct)
    {
        (ClientEntity? client, IResult? failure) = await AuthenticateAsync(http, db, ct);
        if (failure is not null) return failure;

        PollResponse response = await deployment.BuildPollResponseAsync(client!, req, ct);

        // Undeployment requested: the agent removes itself (after confirming via
        // AgentRemoving); hand out nothing else in the meantime.
        if (client!.AgentRemovalRequestedAtUtc is not null)
        {
            response.RemoveAgent = true;
            response.Tasks.Clear();
            response.AgentUpdate = null;
        }

        return Results.Ok(response);
    }

    // ---- agent undeployment ------------------------------------------------

    /// <summary>
    /// The agent confirms it is about to uninstall itself. Accepted only when an admin
    /// actually requested the removal; the agent uninstalls only after a 200 here.
    /// Also open to Pending/Rejected clients, so those can be removed as well.
    /// </summary>
    private static async Task<IResult> AgentRemovingAsync(
        HttpContext http,
        DeploymentDbContext db,
        CancellationToken ct)
    {
        (ClientEntity? client, IResult? failure) = await AuthenticateAsync(http, db, ct);
        if (failure is not null) return failure;

        if (client!.AgentRemovalRequestedAtUtc is null)
            return Results.Conflict();

        client.AgentRemovalAckAtUtc = DateTime.UtcNow;
        client.AgentRemovalStatus = "Agent deinstalliert sich selbst …";
        await db.SaveChangesAsync(ct);
        return Results.Ok();
    }

    // ---- report ----------------------------------------------------------

    private static async Task<IResult> ReportAsync(
        HttpContext http,
        InstallReportRequest req,
        DeploymentDbContext db,
        CancellationToken ct)
    {
        (ClientEntity? client, IResult? failure) = await AuthenticateAsync(http, db, ct);
        if (failure is not null) return failure;

        // Only approved clients may write history/state.
        if (client!.Status != ClientApprovalStatus.Approved)
            return Results.StatusCode(StatusCodes.Status403Forbidden);

        if (req.Results is null || req.Results.Count == 0)
        {
            client.LastSeenUtc = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
            return Results.Ok();
        }

        if (req.Results.Count > MaxResultsPerReport)
            return Results.BadRequest($"At most {MaxResultsPerReport} results per report.");

        DateTime now = DateTime.UtcNow;

        // Load everything needed up front instead of 3 queries per result line.
        List<int> packageIds = req.Results.Select(r => r.PackageId).Distinct().ToList();

        Dictionary<int, string> packageNames = await db.Packages
            .Where(p => packageIds.Contains(p.Id))
            .ToDictionaryAsync(p => p.Id, p => p.Name, ct);

        List<PackageVersionEntity> versions = await db.PackageVersions
            .Where(v => packageIds.Contains(v.PackageId))
            .ToListAsync(ct);

        Dictionary<int, ClientPackageStateEntity> states = await db.ClientPackageStates
            .Where(s => s.ClientId == client.Id && packageIds.Contains(s.PackageId))
            .ToDictionaryAsync(s => s.PackageId, ct);

        // A client may only report on packages that concern it: assigned to it
        // (directly or via its known SIDs), a dependency of those, or already
        // tracked/forced for it.
        List<string> knownSids = await db.ClientSids
            .Where(x => x.ClientId == client.Id).Select(x => x.Sid).ToListAsync(ct);
        HashSet<int> assigned = await AllowedPackageIdsAsync(
            db, client, new ClientSids(knownSids, FromDirectory: false, Unknown: false), ct);

        foreach (InstallResultDto r in req.Results)
        {
            if (!packageNames.TryGetValue(r.PackageId, out string? packageName))
                continue; // unknown package: ignore

            if (r.IsDebugRun)
            {
                // Debug-Lauf (admin-triggered test run directly on the client,
                // see docs/architecture.md): logged for traceability, but never
                // touches ClientPackageStates — a test run is not a real rollout
                // and must not look like one on the client's overview, and it
                // needs no assignment ("not this client's business" below does
                // not apply to it).
                string? debugMessage = r.Message is { Length: > MaxMessageLength }
                    ? r.Message[..MaxMessageLength]
                    : r.Message;

                db.InstallLogs.Add(new InstallLogEntity
                {
                    ClientId = client.Id,
                    PackageId = r.PackageId,
                    PackageName = packageName,
                    Version = r.Version,
                    Status = r.Status,
                    ExitCode = r.ExitCode,
                    Message = debugMessage,
                    IsDebugRun = true,
                    StartedAtUtc = r.StartedAtUtc.UtcDateTime,
                    FinishedAtUtc = r.FinishedAtUtc.UtcDateTime,
                    ReportedAtUtc = now,
                });
                continue;
            }

            states.TryGetValue(r.PackageId, out ClientPackageStateEntity? state);
            if (state is null && !assigned.Contains(r.PackageId))
                continue; // not this client's business

            string? message = r.Message is { Length: > MaxMessageLength }
                ? r.Message[..MaxMessageLength]
                : r.Message;

            // Reconstruct the executed command from the reported version, if present.
            PackageVersionEntity? pv = versions
                .FirstOrDefault(v => v.PackageId == r.PackageId && v.Version == r.Version);
            string? command = pv is null
                ? null
                : (r.Operation == DeploymentOperation.Uninstall
                    ? $"{pv.UninstallCommand} {pv.UninstallArguments}".Trim()
                    : BuildCommand(pv));

            db.InstallLogs.Add(new InstallLogEntity
            {
                ClientId = client.Id,
                PackageId = r.PackageId,
                PackageName = packageName,
                Version = r.Version,
                Status = r.Status,
                ExitCode = r.ExitCode,
                Message = message,
                Command = command,
                StartedAtUtc = r.StartedAtUtc.UtcDateTime,
                FinishedAtUtc = r.FinishedAtUtc.UtcDateTime,
                ReportedAtUtc = now,
            });

            if (r.Operation == DeploymentOperation.Uninstall)
            {
                // On a successful uninstall the package is gone: drop the state row.
                // On failure keep the row but clear the request so it doesn't loop.
                if (state is not null)
                {
                    if (r.Status == InstallResultStatus.Success)
                    {
                        db.ClientPackageStates.Remove(state);
                        states.Remove(r.PackageId);
                    }
                    else
                    {
                        state.Status = r.Status;
                        state.UpdatedAtUtc = now;
                        state.UninstallRequestedAtUtc = null;
                    }
                }
                continue;
            }

            // ---- install (upsert current state) ----
            if (state is null)
            {
                state = new ClientPackageStateEntity
                {
                    ClientId = client.Id,
                    PackageId = r.PackageId,
                };
                db.ClientPackageStates.Add(state);
                states[r.PackageId] = state;
            }

            // Only advance the recorded installed version on success (not deferred/failed).
            if (r.Status == InstallResultStatus.Success)
            {
                state.InstalledVersion = r.Version;
                // Remember the per-client uninstall command the agent found in the registry.
                if (!string.IsNullOrWhiteSpace(r.DiscoveredUninstall))
                    state.UninstallString = r.DiscoveredUninstall;
            }

            state.Status = r.Status;
            state.UpdatedAtUtc = now;
            state.ForceRequestedAtUtc = null; // force consumed once the client reports back
        }

        client.LastSeenUtc = now;
        await db.SaveChangesAsync(ct);
        return Results.Ok();
    }

    /// <summary>
    /// Packages that concern the client: assigned (directly or via one of the given
    /// SIDs) and not excluded, optional (self-service), forced (always wins, even over an exclusion), and —
    /// transitively — their dependencies (which the server hands out even without
    /// an assignment of their own; a hard dependency is not blocked by an exclusion
    /// on the dependency itself).
    /// </summary>
    private static async Task<HashSet<int>> AllowedPackageIdsAsync(
        DeploymentDbContext db, ClientEntity client, ClientSids resolved, CancellationToken ct)
    {
        string clientIdKey = client.Id.ToString();
        List<string> sids = resolved.Sids;
        List<(int PackageId, bool IsExclusion)> matches = await db.Assignments
                .Where(a => (a.TargetType == AssignmentTargetType.Client && a.TargetSid == clientIdKey)
                            || (a.TargetType != AssignmentTargetType.Client && sids.Contains(a.TargetSid)))
                .Select(a => new ValueTuple<int, bool>(a.PackageId, a.IsExclusion))
                .ToListAsync(ct);

        var result = matches.Where(m => !m.IsExclusion).Select(m => m.PackageId).ToHashSet();
        result.ExceptWith(matches.Where(m => m.IsExclusion).Select(m => m.PackageId));
        if (resolved.Unknown)
            result.ExceptWith(await EffectiveSids.PackagesWithDirectoryExclusionAsync(db, ct));

        // Self-service packages are offered to every client (same rule as in the poll).
        result.UnionWith(await db.Packages
            .Where(p => p.IsOptional && p.IsEnabled && p.ApprovalStatus == PackageApprovalStatus.Approved)
            .Select(p => p.Id)
            .ToListAsync(ct));

        result.UnionWith(await db.ClientPackageStates
            .Where(s => s.ClientId == client.Id && s.ForceRequestedAtUtc != null)
            .Select(s => s.PackageId)
            .ToListAsync(ct));

        Dictionary<int, List<int>> deps = (await db.Packages
                .Where(p => p.DependsOnPackageIds != null)
                .Select(p => new { p.Id, p.DependsOnPackageIds })
                .ToListAsync(ct))
            .ToDictionary(p => p.Id, p => RolloutRules.ParseIds(p.DependsOnPackageIds));

        var queue = new Queue<int>(result);
        while (queue.Count > 0)
            if (deps.TryGetValue(queue.Dequeue(), out List<int>? next))
                foreach (int d in next)
                    if (result.Add(d)) queue.Enqueue(d);

        return result;
    }

    /// <summary>Human-readable form of the command the client runs for a version.</summary>
    private static string BuildCommand(PackageVersionEntity v)
    {
        string file = v.CommandFileName;
        string args = v.Arguments ?? string.Empty;
        return v.InstallerType switch
        {
            InstallerType.Msi => $"msiexec /i \"{file}\" {args}".Trim(),
            InstallerType.Bat => $"cmd /c \"{file}\" {args}".Trim(),
            InstallerType.PowerShell => $"powershell -ExecutionPolicy Bypass -NoProfile -File \"{file}\" {args}".Trim(),
            _ => $"\"{file}\" {args}".Trim(),
        };
    }

    // ---- download --------------------------------------------------------

    private static async Task<IResult> DownloadAsync(
        int packageId,
        string version,
        HttpContext http,
        DeploymentDbContext db,
        IDirectoryService directory,
        PackageStorage storage,
        CancellationToken ct)
    {
        (ClientEntity? client, IResult? failure) = await AuthenticateAsync(http, db, ct);
        if (failure is not null) return failure;

        if (client!.Status != ClientApprovalStatus.Approved)
            return Results.StatusCode(StatusCodes.Status403Forbidden);

        PackageVersionEntity? pv = await db.PackageVersions
            .FirstOrDefaultAsync(v => v.PackageId == packageId && v.Version == version, ct);

        if (pv is null || !storage.Exists(pv.PayloadStoredName))
            return Results.NotFound();

        // Confirm the package concerns this client before serving it: assigned
        // (AD-based or direct), forced, or a dependency of one of those.
        ClientSids sids = await EffectiveSids.ResolveAsync(db, directory, client, client.LastKnownUser, ct);

        HashSet<int> allowed = await AllowedPackageIdsAsync(db, client, sids, ct);
        if (!allowed.Contains(packageId))
            return Results.StatusCode(StatusCodes.Status403Forbidden);

        Stream stream = storage.OpenRead(pv.PayloadStoredName);
        string fileName = string.IsNullOrWhiteSpace(pv.PayloadFileName)
            ? $"package-{packageId}-{version}.bin"
            : pv.PayloadFileName;

        return Results.File(stream, "application/octet-stream", fileName, enableRangeProcessing: true);
    }

    /// <summary>Download of a single step's own payload (OwnPayload/InlineScript
    /// source only — ArchiveFile steps run inside the package version's shared
    /// payload and have no download of their own).</summary>
    private static async Task<IResult> DownloadStepAsync(
        int stepId,
        HttpContext http,
        DeploymentDbContext db,
        IDirectoryService directory,
        PackageStorage storage,
        CancellationToken ct)
    {
        (ClientEntity? client, IResult? failure) = await AuthenticateAsync(http, db, ct);
        if (failure is not null) return failure;

        if (client!.Status != ClientApprovalStatus.Approved)
            return Results.StatusCode(StatusCodes.Status403Forbidden);

        PackageStepEntity? step = await db.PackageSteps
            .Include(s => s.PackageVersion)
            .FirstOrDefaultAsync(s => s.Id == stepId, ct);

        if (step is null || string.IsNullOrEmpty(step.PayloadStoredName) || !storage.Exists(step.PayloadStoredName))
            return Results.NotFound();

        int packageId = step.PackageVersion.PackageId;

        ClientSids sids = await EffectiveSids.ResolveAsync(db, directory, client, client.LastKnownUser, ct);

        HashSet<int> allowed = await AllowedPackageIdsAsync(db, client, sids, ct);
        if (!allowed.Contains(packageId))
            return Results.StatusCode(StatusCodes.Status403Forbidden);

        Stream stream = storage.OpenRead(step.PayloadStoredName);
        string fileName = string.IsNullOrWhiteSpace(step.PayloadFileName)
            ? $"step-{stepId}.bin"
            : step.PayloadFileName;

        return Results.File(stream, "application/octet-stream", fileName, enableRangeProcessing: true);
    }

    /// <summary>
    /// Serves an optional package's app icon on demand. Only optional (self-service)
    /// packages are offered to every client, so no per-client assignment check is
    /// needed; non-optional package icons are never exposed here.
    /// </summary>
    private static async Task<IResult> DownloadIconAsync(
        int packageId,
        HttpContext http,
        DeploymentDbContext db,
        PackageStorage storage,
        CancellationToken ct)
    {
        (ClientEntity? client, IResult? failure) = await AuthenticateAsync(http, db, ct);
        if (failure is not null) return failure;

        if (client!.Status != ClientApprovalStatus.Approved)
            return Results.StatusCode(StatusCodes.Status403Forbidden);

        PackageEntity? pkg = await db.Packages.FirstOrDefaultAsync(
            p => p.Id == packageId && p.IsOptional && p.IsEnabled
                 && p.ApprovalStatus == PackageApprovalStatus.Approved, ct);

        if (pkg is null || string.IsNullOrEmpty(pkg.IconStoredName) || !storage.Exists(pkg.IconStoredName))
            return Results.NotFound();

        string ext = Path.GetExtension(pkg.IconFileName ?? pkg.IconStoredName);
        Stream stream = storage.OpenRead(pkg.IconStoredName);
        return Results.File(stream, IconContentType(ext), enableRangeProcessing: false);
    }

    private static string IconContentType(string? ext) => ext?.ToLowerInvariant() switch
    {
        ".png" => "image/png",
        ".ico" => "image/x-icon",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".gif" => "image/gif",
        ".bmp" => "image/bmp",
        _ => "application/octet-stream",
    };

    // ---- Debug-Lauf (see docs/architecture.md) ----------------------------

    /// <summary>
    /// Debug runs may fetch ANY package, so an admin has to unlock them per PC for a
    /// limited time - otherwise every approved PC could read all packages, including
    /// licence keys in packages that are not meant for it.
    /// </summary>
    private static bool DebugAllowed(ClientEntity client)
        => client.Status == ClientApprovalStatus.Approved && client.DebugAllowedUntilUtc > DateTime.UtcNow;

    private static async Task<IResult> DebugCatalogAsync(
        HttpContext http, DeploymentDbContext db, DeploymentService deployment, CancellationToken ct)
    {
        (ClientEntity? client, IResult? failure) = await AuthenticateAsync(http, db, ct);
        if (failure is not null) return failure;
        if (!DebugAllowed(client!))
            return Results.StatusCode(StatusCodes.Status403Forbidden);

        List<DebugPackageDto> packages = await deployment.GetDebugCatalogAsync(ct);
        return Results.Ok(new DebugCatalogResponse { Packages = packages });
    }

    /// <summary>Returns the deployment task for one package version, ignoring
    /// IsEnabled/assignment/window/rollout — see <see cref="DeploymentService.BuildDebugTaskAsync"/>.</summary>
    private static async Task<IResult> DebugTaskAsync(
        int packageId,
        string? version,
        HttpContext http,
        DeploymentDbContext db,
        DeploymentService deployment,
        AuditService audit,
        CancellationToken ct)
    {
        (ClientEntity? client, IResult? failure) = await AuthenticateAsync(http, db, ct);
        if (failure is not null) return failure;
        if (!DebugAllowed(client!))
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        if (string.IsNullOrWhiteSpace(version))
            return Results.BadRequest("version ist erforderlich.");

        DeploymentTaskDto? task = await deployment.BuildDebugTaskAsync(packageId, version, ct);
        if (task is null) return Results.NotFound();

        await audit.LogAsync("Debug-Lauf angefordert", $"{client!.Domain}\\{client.MachineName}",
            $"{task.PackageName} {task.Version}", "System");

        return Results.Ok(task);
    }

    /// <summary>Same payload as <see cref="DownloadAsync"/> but without the
    /// assignment check — deliberate for a Debug-Lauf: an approved, locally
    /// elevated client may test ANY package version directly, including ones
    /// not assigned to it or currently disabled ("Rollout deaktiviert").</summary>
    private static async Task<IResult> DownloadDebugAsync(
        int packageId,
        string version,
        HttpContext http,
        DeploymentDbContext db,
        PackageStorage storage,
        CancellationToken ct)
    {
        (ClientEntity? client, IResult? failure) = await AuthenticateAsync(http, db, ct);
        if (failure is not null) return failure;
        if (!DebugAllowed(client!))
            return Results.StatusCode(StatusCodes.Status403Forbidden);

        PackageVersionEntity? pv = await db.PackageVersions
            .FirstOrDefaultAsync(v => v.PackageId == packageId && v.Version == version, ct);
        if (pv is null || !storage.Exists(pv.PayloadStoredName))
            return Results.NotFound();

        Stream stream = storage.OpenRead(pv.PayloadStoredName);
        string fileName = string.IsNullOrWhiteSpace(pv.PayloadFileName)
            ? $"package-{packageId}-{version}.bin"
            : pv.PayloadFileName;

        return Results.File(stream, "application/octet-stream", fileName, enableRangeProcessing: true);
    }

    /// <summary>Same payload as <see cref="DownloadStepAsync"/> but without the
    /// assignment check (Debug-Lauf, see <see cref="DownloadDebugAsync"/>).</summary>
    private static async Task<IResult> DownloadStepDebugAsync(
        int stepId,
        HttpContext http,
        DeploymentDbContext db,
        PackageStorage storage,
        CancellationToken ct)
    {
        (ClientEntity? client, IResult? failure) = await AuthenticateAsync(http, db, ct);
        if (failure is not null) return failure;
        if (!DebugAllowed(client!))
            return Results.StatusCode(StatusCodes.Status403Forbidden);

        PackageStepEntity? step = await db.PackageSteps.FirstOrDefaultAsync(s => s.Id == stepId, ct);
        if (step is null || string.IsNullOrEmpty(step.PayloadStoredName) || !storage.Exists(step.PayloadStoredName))
            return Results.NotFound();

        Stream stream = storage.OpenRead(step.PayloadStoredName);
        string fileName = string.IsNullOrWhiteSpace(step.PayloadFileName)
            ? $"step-{stepId}.bin"
            : step.PayloadFileName;

        return Results.File(stream, "application/octet-stream", fileName, enableRangeProcessing: true);
    }

    // ---- shared auth -----------------------------------------------------

    private static async Task<(ClientEntity? client, IResult? failure)> AuthenticateAsync(
        HttpContext http, DeploymentDbContext db, CancellationToken ct)
    {
        string? idRaw = http.Request.Headers[ApiRoutes.ClientIdHeader];
        string? apiKey = http.Request.Headers[ApiRoutes.ApiKeyHeader];

        if (string.IsNullOrWhiteSpace(idRaw) || string.IsNullOrWhiteSpace(apiKey)
            || !Guid.TryParse(idRaw, out Guid id))
        {
            return (null, Results.StatusCode(StatusCodes.Status401Unauthorized));
        }

        ClientEntity? client = await db.Clients.FirstOrDefaultAsync(c => c.Id == id, ct);
        if (client is null || !ApiKeys.Verify(apiKey, client.ApiKeyHash, out bool needsUpgrade))
            return (null, Results.StatusCode(StatusCodes.Status401Unauthorized));

        bool dirty = false;
        if (needsUpgrade)
        {
            // Legacy PBKDF2 hash: replace with the cheap SHA-256 form once.
            client.ApiKeyHash = ApiKeys.Hash(apiKey);
            dirty = true;
        }

        // Machine certificate (mTLS), when enabled on the server.
        ClientCertificateValidator certs = http.RequestServices.GetRequiredService<ClientCertificateValidator>();
        if (certs.Enabled)
        {
            string? oldThumb = client.CertificateThumbprint;
            CertificateCheck cert = await certs.CheckAsync(http, client.MachineName, ct);
            string? certError = certs.Enforce(client, cert, out bool changed);
            if (certError is not null)
            {
                http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("ClientAuth")
                    .LogWarning("Client {Machine} abgewiesen: {Error}", client.MachineName, certError);
                return (null, Results.StatusCode(StatusCodes.Status401Unauthorized));
            }
            if (changed)
            {
                await http.RequestServices.GetRequiredService<AuditService>().LogAsync(
                    oldThumb is null ? "Maschinenzertifikat gebunden" : "Maschinenzertifikat erneuert",
                    $"{client.Domain}\\{client.MachineName}", $"{cert.Subject} ({cert.Thumbprint})", "System");
            }
            dirty = true; // subject / expiry refreshed
        }

        if (dirty) await db.SaveChangesAsync(ct);
        return (client, null);
    }

    /// <summary>True if the request carries this client's own, currently valid credentials.</summary>
    private static bool HasValidCredentials(HttpContext http, ClientEntity client)
    {
        string? idRaw = http.Request.Headers[ApiRoutes.ClientIdHeader];
        string? apiKey = http.Request.Headers[ApiRoutes.ApiKeyHeader];
        return Guid.TryParse(idRaw, out Guid id) && id == client.Id
            && !string.IsNullOrEmpty(apiKey)
            && ApiKeys.Verify(apiKey, client.ApiKeyHash, out _);
    }
}
