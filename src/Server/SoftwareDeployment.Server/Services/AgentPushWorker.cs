using System.ComponentModel;
using System.Runtime.Versioning;
using Microsoft.EntityFrameworkCore;
using SoftwareDeployment.Server.Data;
using SoftwareDeployment.Shared;

namespace SoftwareDeployment.Server.Services;

/// <summary>
/// Carries out queued agent push jobs in the background: remote installation of the
/// agent on new PCs, and remote uninstallation as the fallback of an undeployment.
/// See <see cref="RemoteSession"/> for the mechanism and target prerequisites.
/// </summary>
public sealed class AgentPushWorker(
    IServiceScopeFactory scopes,
    IDbContextFactory<DeploymentDbContext> dbFactory,
    AgentPushQueue queue,
    PackageStorage storage,
    ServerTlsInfo tls,
    PushEnrollmentTokens tokens,
    ILogger<AgentPushWorker> logger) : BackgroundService
{
    private const int MaxParallel = 4;
    private const string SetupFileName = "agent-setup.exe";
    private static readonly TimeSpan ScriptTimeout = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan StartTimeout = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan PollDelay = TimeSpan.FromSeconds(3);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await RecoverAsync(stoppingToken);

        // Not disposed on purpose: running jobs may still release it during shutdown.
        var gate = new SemaphoreSlim(MaxParallel);
        try
        {
            await foreach (int id in queue.ReadAllAsync(stoppingToken))
            {
                await gate.WaitAsync(stoppingToken);
                _ = Task.Run(async () =>
                {
                    try { await ProcessAsync(id, stoppingToken); }
                    catch (Exception ex) { logger.LogError(ex, "Agent-Verteilung: Auftrag {Id} unerwartet abgebrochen", id); }
                    finally { gate.Release(); }
                }, CancellationToken.None);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // shutting down; open jobs are recovered on the next start
        }
    }

    /// <summary>After a restart: running jobs are marked failed, queued ones re-queued.</summary>
    private async Task RecoverAsync(CancellationToken ct)
    {
        try
        {
            await using DeploymentDbContext db = await dbFactory.CreateDbContextAsync(ct);
            List<AgentPushJobEntity> open = await db.AgentPushJobs
                .Where(j => j.Status == AgentPushStatus.Queued || j.Status == AgentPushStatus.Running)
                .OrderBy(j => j.Id)
                .ToListAsync(ct);

            foreach (AgentPushJobEntity j in open.Where(j => j.Status == AgentPushStatus.Running))
            {
                j.Status = AgentPushStatus.Failed;
                j.Stage = null;
                j.Message = "Abgebrochen: Der Server wurde während des Auftrags neu gestartet.";
                j.FinishedUtc = DateTime.UtcNow;

                if (j.Kind == AgentPushKind.Uninstall && j.ClientId is Guid clientId)
                {
                    ClientEntity? c = await db.Clients.FirstOrDefaultAsync(x => x.Id == clientId, ct);
                    if (c?.AgentRemovalRequestedAtUtc is not null)
                        c.AgentRemovalStatus = "Fernentfernung abgebrochen (Server-Neustart) – bitte erneut starten";
                }
            }
            await db.SaveChangesAsync(ct);

            foreach (AgentPushJobEntity j in open.Where(j => j.Status == AgentPushStatus.Queued))
                queue.Enqueue(j.Id);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Agent-Verteilung: offene Aufträge konnten nicht wiederhergestellt werden");
        }
    }

    private async Task ProcessAsync(int id, CancellationToken ct)
    {
        AgentPushJobEntity? job;
        await using (DeploymentDbContext db = await dbFactory.CreateDbContextAsync(ct))
        {
            job = await db.AgentPushJobs.FirstOrDefaultAsync(j => j.Id == id, ct);
            if (job is null || job.Status != AgentPushStatus.Queued) return;
            job.Status = AgentPushStatus.Running;
            job.StartedUtc = DateTime.UtcNow;
            job.Stage = "Vorbereitung";
            await db.SaveChangesAsync(ct);
        }

        try
        {
            if (!OperatingSystem.IsWindows())
                throw new PushException("Die Agent-Verteilung ist nur auf einem Windows-Server möglich.");

            using IServiceScope scope = scopes.CreateScope();
            SettingsService settings = scope.ServiceProvider.GetRequiredService<SettingsService>();
            (string Username, string Password) cred = await settings.GetPushCredentialAsync(ct)
                ?? throw new PushException("Kein Push-Konto hinterlegt (Agent-Verteilung → Push-Konto).");

            Outcome outcome = job.Kind == AgentPushKind.Install
                ? await InstallAsync(job, settings, cred, ct)
                : await UninstallAsync(job, cred, ct);

            await FinishAsync(id, outcome, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // shutdown: RecoverAsync marks the job on the next start
        }
        catch (Exception ex)
        {
            string message = Describe(ex);
            logger.LogWarning(ex, "Agent-Verteilung ({Kind}) auf {Host} fehlgeschlagen: {Message}",
                job.Kind, job.TargetHost, message);
            await FinishAsync(id, Outcome.Fail(message, null, (ex as PushException)?.Log), CancellationToken.None);
        }
    }

    // ---- install ------------------------------------------------------------

    [SupportedOSPlatform("windows")]
    private async Task<Outcome> InstallAsync(
        AgentPushJobEntity job, SettingsService settings, (string Username, string Password) cred, CancellationToken ct)
    {
        SettingsEntity s = await settings.GetAsync(ct);
        string? serverUrl = s.PublicBaseUrl;
        if (string.IsNullOrWhiteSpace(serverUrl))
            throw new PushException("Öffentliche Server-URL fehlt (Einstellungen → Client-Verbindung & Install-Befehl).");
        if (string.IsNullOrEmpty(s.AgentSetupStoredName) || !storage.Exists(s.AgentSetupStoredName))
            throw new PushException("Kein Agent-Setup hochgeladen (Agent-Verteilung → Agent-Setup).");

        string fingerprint = await tls.GetFingerprintSha256Async(ct) ?? string.Empty;
        if (!AgentPushService.IsBatchSafe(serverUrl) || !AgentPushService.IsBatchSafe(fingerprint))
        {
            throw new PushException(
                "Server-URL oder Fingerprint enthalten Zeichen, die nicht sicher übergeben werden können.");
        }

        // Not the real enrollment key: a one-time token bound to this PC (see
        // PushEnrollmentTokens). It is the only secret in the script, which lives in the
        // staging folder under %SystemRoot%\Temp (not readable for standard users) and is
        // deleted with it after the run.
        string token = tokens.Issue(job.TargetHost);
        bool keepToken = false;
        try
        {
            string fp = fingerprint.Length > 0 ? $" /FINGERPRINT=\"{fingerprint}\"" : string.Empty;
            string script =
                "@echo off\r\n" +
                ">\"%~dp0started.txt\" echo started\r\n" +
                $"\"%~dp0{SetupFileName}\" /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP- /LOG=\"%~dp0setup.log\" " +
                $"/SERVER=\"{serverUrl}\" /KEY=\"{token}\"{fp}\r\n" +
                ">\"%~dp0exitcode.txt\" echo %ERRORLEVEL%\r\n";

            await StageAsync(job.Id, $"Verbinde mit {job.TargetHost}", ct);
            using RemoteSession session = RemoteSession.Open(job.TargetHost, cred.Username, cred.Password);

            ScriptResult result = await RunRemoteScriptAsync(session, job.Id,
                [(storage.GetPath(s.AgentSetupStoredName), SetupFileName)], script, "setup.log", ct);
            if (result.ExitCode != 0)
                return Outcome.Fail(InnoSetupMessage(result.ExitCode), result.ExitCode, result.Log);

            // Installed: keep the token alive until it is consumed or expires, so an agent
            // whose registration was deferred can still finish it on a later poll.
            keepToken = true;
            return await VerifyInstallAsync(job, session, result, ct);
        }
        finally
        {
            if (!keepToken) tokens.Revoke(token);
        }
    }

    [SupportedOSPlatform("windows")]
    private async Task<Outcome> VerifyInstallAsync(
        AgentPushJobEntity job, RemoteSession session, ScriptResult result, CancellationToken ct)
    {
        await StageAsync(job.Id, "Prüfe Agent-Dienst", ct);
        RemoteServiceState state = await WaitForServiceAsync(session, RemoteServiceState.Running, ct);
        if (state != RemoteServiceState.Running)
        {
            string problem = state switch
            {
                RemoteServiceState.NotInstalled => "Setup meldete Erfolg, der Agent-Dienst ist aber nicht vorhanden.",
                RemoteServiceState.Stopped => "Agent installiert, der Dienst läuft aber nicht (Ereignisanzeige des Zielrechners prüfen).",
                _ => "Agent installiert, der Dienststatus konnte nicht geprüft werden.",
            };
            return Outcome.Fail(problem, 0, result.Log);
        }

        // Link the client that registered during setup (matched by machine name).
        Guid? clientId = null;
        string registration = " (Registrierung am Server noch nicht sichtbar).";
        await using (DeploymentDbContext db = await dbFactory.CreateDbContextAsync(ct))
        {
            string shortName = AgentPushService.ShortName(job.TargetHost);
            ClientEntity? client = await db.Clients
                .Where(c => c.MachineName.ToUpper() == shortName)
                .OrderByDescending(c => c.RegisteredAtUtc)
                .FirstOrDefaultAsync(ct);
            if (client is not null)
            {
                clientId = client.Id;
                registration = client.Status switch
                {
                    ClientApprovalStatus.Approved => ", registriert und freigegeben.",
                    ClientApprovalStatus.Pending => ", registriert – wartet auf Freigabe unter Clients.",
                    _ => ", registriert, aber gesperrt.",
                };
            }
        }

        return new Outcome(true, "Agent installiert, Dienst läuft" + registration, 0, result.Log, clientId);
    }

    // ---- uninstall ----------------------------------------------------------

    [SupportedOSPlatform("windows")]
    private async Task<Outcome> UninstallAsync(
        AgentPushJobEntity job, (string Username, string Password) cred, CancellationToken ct)
    {
        // Inno uninstaller of the agent ({autopf}\SoftwareDeployment\Agent). 404 = not found.
        const string script =
            "@echo off\r\n" +
            ">\"%~dp0started.txt\" echo started\r\n" +
            "set \"U=%ProgramFiles%\\SoftwareDeployment\\Agent\\unins000.exe\"\r\n" +
            "if not exist \"%U%\" set \"U=%ProgramFiles(x86)%\\SoftwareDeployment\\Agent\\unins000.exe\"\r\n" +
            "if not exist \"%U%\" (\r\n" +
            "  >\"%~dp0exitcode.txt\" echo 404\r\n" +
            "  exit /b 404\r\n" +
            ")\r\n" +
            "\"%U%\" /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /LOG=\"%~dp0uninstall.log\"\r\n" +
            ">\"%~dp0exitcode.txt\" echo %ERRORLEVEL%\r\n";

        await StageAsync(job.Id, $"Verbinde mit {job.TargetHost}", ct);
        using RemoteSession session = RemoteSession.Open(job.TargetHost, cred.Username, cred.Password);

        ScriptResult result = await RunRemoteScriptAsync(session, job.Id, [], script, "uninstall.log", ct);

        await StageAsync(job.Id, "Prüfe, ob der Agent-Dienst entfernt ist", ct);
        RemoteServiceState state = await WaitForServiceAsync(session, RemoteServiceState.NotInstalled, ct);

        if (result.ExitCode == 404)
        {
            return state == RemoteServiceState.NotInstalled
                ? new Outcome(true, "Kein Agent (mehr) auf dem Rechner.", 404, result.Log, job.ClientId)
                : Outcome.Fail("Agent-Dienst vorhanden, aber kein Deinstallationsprogramm gefunden.", 404, result.Log);
        }
        if (result.ExitCode != 0)
            return Outcome.Fail(UninstallerMessage(result.ExitCode), result.ExitCode, result.Log);
        if (state != RemoteServiceState.NotInstalled)
            return Outcome.Fail("Deinstallation meldete Erfolg, der Agent-Dienst ist aber noch vorhanden.", 0, result.Log);

        return new Outcome(true, "Agent deinstalliert.", 0, result.Log, job.ClientId);
    }

    // ---- remote script execution ---------------------------------------------

    [SupportedOSPlatform("windows")]
    private async Task<ScriptResult> RunRemoteScriptAsync(
        RemoteSession session, int jobId, IReadOnlyList<(string SourcePath, string FileName)> files,
        string script, string logFileName, CancellationToken ct)
    {
        string rid = Guid.NewGuid().ToString("N")[..12];
        bool staged = false; // only clean up what exists (an offline host would just add a timeout)
        try
        {
            await StageAsync(jobId, files.Count > 0
                ? "Kopiere Agent-Setup auf den Zielrechner"
                : "Bereite Zielrechner vor", ct);
            session.Run(() =>
            {
                Directory.CreateDirectory(session.ShareDir(rid));
                staged = true;
                session.PrepareDirectory(rid, files, script);
            });

            await StageAsync(jobId, "Starte auf dem Zielrechner", ct);
            string? note = session.Run(() => session.StartScript(rid));

            await StageAsync(jobId, "Läuft auf dem Zielrechner …", ct);
            DateTime startedUtc = DateTime.UtcNow;
            while (true)
            {
                ct.ThrowIfCancellationRequested();

                int? code = session.Run(() => session.TryReadExitCode(rid));
                if (code is int exitCode)
                    return new ScriptResult(exitCode, session.Run(() => session.ReadLogTail(rid, logFileName)));

                TimeSpan elapsed = DateTime.UtcNow - startedUtc;
                if (elapsed > StartTimeout && !session.Run(() => session.HasStarted(rid, logFileName)))
                {
                    throw new PushException("Das Skript wurde auf dem Zielrechner nicht gestartet."
                                            + (note is null ? string.Empty : " " + note));
                }
                if (elapsed > ScriptTimeout)
                {
                    throw new PushException($"Zeitüberschreitung nach {ScriptTimeout.TotalMinutes:0} Minuten.",
                        session.Run(() => session.ReadLogTail(rid, logFileName)));
                }

                await Task.Delay(PollDelay, ct);
            }
        }
        finally
        {
            if (staged)
            {
                try { session.Run(() => session.Cleanup(rid)); }
                catch (Exception ex) { logger.LogDebug(ex, "Staging-Ordner auf {Host} nicht entfernt", session.Host); }
            }
        }
    }

    [SupportedOSPlatform("windows")]
    private static async Task<RemoteServiceState> WaitForServiceAsync(
        RemoteSession session, RemoteServiceState wanted, CancellationToken ct)
    {
        RemoteServiceState state = RemoteServiceState.Unknown;
        for (int attempt = 0; attempt < 10; attempt++)
        {
            state = session.Run(() => session.QueryService(AgentPushService.AgentServiceName));
            if (state == wanted) return state;
            await Task.Delay(PollDelay, ct);
        }
        return state;
    }

    // ---- bookkeeping --------------------------------------------------------------

    private async Task StageAsync(int id, string stage, CancellationToken ct)
    {
        await using DeploymentDbContext db = await dbFactory.CreateDbContextAsync(ct);
        AgentPushJobEntity? job = await db.AgentPushJobs.FirstOrDefaultAsync(j => j.Id == id, ct);
        if (job is null) return;
        job.Stage = stage;
        await db.SaveChangesAsync(ct);
    }

    private async Task FinishAsync(int id, Outcome outcome, CancellationToken ct)
    {
        await using DeploymentDbContext db = await dbFactory.CreateDbContextAsync(ct);
        AgentPushJobEntity? job = await db.AgentPushJobs.FirstOrDefaultAsync(j => j.Id == id, ct);
        if (job is null) return;

        job.Status = outcome.Success ? AgentPushStatus.Succeeded : AgentPushStatus.Failed;
        job.Stage = null;
        job.Message = outcome.Message;
        job.ExitCode = outcome.ExitCode;
        job.Log = outcome.Log;
        job.FinishedUtc = DateTime.UtcNow;
        if (outcome.ClientId is not null) job.ClientId = outcome.ClientId;
        await db.SaveChangesAsync(ct);

        if (job.Kind == AgentPushKind.Uninstall && job.ClientId is Guid clientId)
        {
            // Undeployment fallback: success removes the client record; a failure is
            // shown at the client so the admin can retry or delete the entry by hand.
            if (outcome.Success)
            {
                string? machine = await ClientRemoval.DeleteAsync(db, clientId, ct);
                if (machine is not null)
                    await AuditAsync("Agent entfernt (Fernentfernung)", machine, job.RequestedBy, outcome.Message);
            }
            else
            {
                ClientEntity? client = await db.Clients.FirstOrDefaultAsync(c => c.Id == clientId, ct);
                if (client?.AgentRemovalRequestedAtUtc is not null)
                {
                    client.AgentRemovalStatus = "Fernentfernung fehlgeschlagen: " + outcome.Message;
                    await db.SaveChangesAsync(ct);
                }
            }
        }
        else if (job.Kind == AgentPushKind.Install)
        {
            await AuditAsync(outcome.Success ? "Agent verteilt" : "Agent-Verteilung fehlgeschlagen",
                job.TargetHost, job.RequestedBy, outcome.Message);
        }
    }

    private async Task AuditAsync(string action, string target, string actor, string? detail)
    {
        using IServiceScope scope = scopes.CreateScope();
        await scope.ServiceProvider.GetRequiredService<AuditService>().LogAsync(action, target, detail, actor);
    }

    // ---- messages ----------------------------------------------------------------

    /// <summary>Turns Win32/SMB errors into an actionable hint for the admin.</summary>
    private static string Describe(Exception ex)
    {
        if (ex is PushException) return ex.Message;

        int code = ex switch
        {
            Win32Exception w => w.NativeErrorCode,
            IOException or UnauthorizedAccessException => ex.HResult & 0xFFFF,
            _ => 0,
        };
        string? hint = code switch
        {
            5 => "Zugriff verweigert – ist das Push-Konto lokaler Administrator auf dem Zielrechner?",
            53 => "Netzwerkpfad nicht gefunden – Rechner offline, Name falsch oder SMB (Port 445) blockiert.",
            67 => "Freigabe ADMIN$ nicht verfügbar (administrative Freigaben deaktiviert?).",
            1219 => "Es besteht bereits eine Verbindung zum Rechner mit anderen Anmeldedaten.",
            1326 => "Anmeldung fehlgeschlagen – Benutzername oder Kennwort des Push-Kontos falsch.",
            1330 or 1907 => "Das Kennwort des Push-Kontos ist abgelaufen.",
            1722 => "RPC-Server nicht verfügbar – auf dem Zielrechner fehlt die Firewall-Regel 'Remotedienstverwaltung'.",
            1909 => "Das Push-Konto ist gesperrt.",
            _ => null,
        };
        return hint is null ? ex.Message : $"{hint} ({ex.Message})";
    }

    private static string InnoSetupMessage(int code) => code switch
    {
        1 => "Setup konnte nicht initialisiert werden (Exit 1).",
        2 => "Setup vor Installationsbeginn abgebrochen (Exit 2).",
        3 => "Schwerer Fehler bei der Vorbereitung (Exit 3).",
        4 => "Schwerer Fehler während der Installation (Exit 4).",
        5 => "Installation abgebrochen (Exit 5).",
        6 => "Setup wurde von außen beendet (Exit 6).",
        7 => "Vorbereitung abgelehnt – Server-URL oder Installations-Key ungültig? (Exit 7)",
        8 => "Vorbereitung abgelehnt, Neustart des Zielrechners erforderlich (Exit 8).",
        _ => $"Setup beendet mit Exit-Code {code}.",
    };

    private static string UninstallerMessage(int code) => code switch
    {
        1 => "Deinstallation konnte nicht initialisiert werden (Exit 1).",
        2 => "Deinstallation abgebrochen (Exit 2).",
        3 => "Schwerer Fehler bei der Deinstallation (Exit 3).",
        _ => $"Deinstallation beendet mit Exit-Code {code}.",
    };

    private sealed record ScriptResult(int ExitCode, string? Log);

    private sealed record Outcome(bool Success, string Message, int? ExitCode = null, string? Log = null, Guid? ClientId = null)
    {
        public static Outcome Fail(string message, int? exitCode = null, string? log = null)
            => new(false, message, exitCode, log);
    }

    /// <summary>An expected failure with an admin-facing message (and optional log tail).</summary>
    private sealed class PushException(string message, string? log = null) : Exception(message)
    {
        public string? Log { get; } = log;
    }
}
