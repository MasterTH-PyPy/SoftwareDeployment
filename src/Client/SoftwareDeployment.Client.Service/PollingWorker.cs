using Microsoft.Extensions.Hosting;
using SoftwareDeployment.Client.Core;
using SoftwareDeployment.Shared;
using SoftwareDeployment.Shared.Contracts;

namespace SoftwareDeployment.Client.Service;

/// <summary>
/// The agent loop: every interval, ask the server for due packages, install them
/// (EXE/BAT/PS in parallel, MSI serialized), report results, and persist state for
/// the GUI.
/// </summary>
public sealed class PollingWorker : BackgroundService
{
    private const int MaxParallel = 4;
    private const int RetryAfterFailureSeconds = 30;

    // Shortest gap between manual ("run now") wakes that are actually honored, so a
    // caller cannot force a tight poll loop.
    private const int ManualMinIntervalSeconds = 10;

    // Wake signal so a network change can trigger an immediate poll (catch up after
    // a reboot without WLAN / VPN that only comes up a while later).
    private readonly SemaphoreSlim _wake = new(0, 1);
    private FileSystemWatcher? _optionalWatcher;

    private static DateTime _lastPollStartUtc = DateTime.MinValue;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        AgentLog.Info($"Agent-Dienst {ClientInfo.AgentVersion} gestartet.");
        if (!await SecureFoldersAsync(stoppingToken)) return;
        UpdateApplier.RemoveBackups(AppContext.BaseDirectory);

        System.Net.NetworkInformation.NetworkChange.NetworkAddressChanged += OnNetworkChanged;
        System.Net.NetworkInformation.NetworkChange.NetworkAvailabilityChanged += OnNetworkAvailability;
        StartRunNowWaiter(stoppingToken);
        StartOptionalRequestWatcher();
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                int delaySeconds;
                try
                {
                    delaySeconds = await PollOnceAsync(stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    // Likely offline (no WLAN yet). Retry soon instead of waiting the full interval.
                    AgentLog.Error("Poll fehlgeschlagen: " + ex.Message);
                    SaveError(ex.Message);
                    delaySeconds = RetryAfterFailureSeconds;
                }

                try
                {
                    // Wait for the delay OR an early wake (network became available).
                    await _wake.WaitAsync(
                        TimeSpan.FromSeconds(Math.Clamp(delaySeconds, 15, 86_400)), stoppingToken);

                    // Any user can trigger a wake, so never poll in a tight loop.
                    TimeSpan sinceLast = DateTime.UtcNow - _lastPollStartUtc;
                    if (sinceLast < TimeSpan.FromSeconds(ManualMinIntervalSeconds))
                        await Task.Delay(TimeSpan.FromSeconds(ManualMinIntervalSeconds) - sinceLast, stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }
        finally
        {
            System.Net.NetworkInformation.NetworkChange.NetworkAddressChanged -= OnNetworkChanged;
            System.Net.NetworkInformation.NetworkChange.NetworkAvailabilityChanged -= OnNetworkAvailability;
            _optionalWatcher?.Dispose();
        }

        AgentLog.Info("Agent-Dienst gestoppt.");
    }

    /// <summary>
    /// The service executes files from its data folder as SYSTEM, so it must not start
    /// working before that folder is protected against standard users.
    /// </summary>
    private static async Task<bool> SecureFoldersAsync(CancellationToken ct)
    {
        while (true)
        {
            try
            {
                FolderSecurity.Secure();
                return true;
            }
            catch (Exception ex)
            {
                AgentLog.Error("Agent-Ordner konnte nicht abgesichert werden - es wird nichts ausgeführt, neuer Versuch in 5 Minuten: " + ex.Message);
            }
            try { await Task.Delay(TimeSpan.FromMinutes(5), ct); }
            catch (OperationCanceledException) { return false; }
        }
    }

    /// <summary>
    /// Watches the optional-requests folder: when the (user-context) GUI drops a
    /// request or a "sync now" marker there, wake the poll loop immediately so the
    /// optional install / refresh happens within seconds instead of at the next poll.
    /// </summary>
    private void StartOptionalRequestWatcher()
    {
        try
        {
            var w = new FileSystemWatcher(AgentPaths.OptionalRequestsDir)
            {
                NotifyFilter = NotifyFilters.FileName,
                IncludeSubdirectories = false,
                EnableRaisingEvents = true,
            };
            w.Created += (_, _) => Wake();
            _optionalWatcher = w;
        }
        catch (Exception ex)
        {
            AgentLog.Warn("Optional-Anforderungs-Watcher nicht verfügbar: " + ex.Message);
        }
    }

    /// <summary>
    /// Create the "run now" event (Global namespace, SYSTEM-created so its default DACL
    /// allows only SYSTEM + Administrators to signal it) and wake the poll loop whenever
    /// it is signalled, subject to a short debounce. Degrades silently if unavailable.
    /// </summary>
    private void StartRunNowWaiter(CancellationToken stoppingToken)
    {
        EventWaitHandle runNow;
        try
        {
            runNow = new EventWaitHandle(false, EventResetMode.AutoReset, DeploymentConstants.RunNowEventName, out _);
        }
        catch (Exception ex)
        {
            AgentLog.Warn("'Jetzt ausführen'-Signal nicht verfügbar: " + ex.Message);
            return;
        }

        _ = Task.Run(() =>
        {
            using (runNow)
            {
                WaitHandle[] handles = { runNow, stoppingToken.WaitHandle };
                while (!stoppingToken.IsCancellationRequested)
                {
                    int idx;
                    try { idx = WaitHandle.WaitAny(handles); }
                    catch { break; }
                    if (idx == 1) break; // cancellation

                    if ((DateTime.UtcNow - _lastPollStartUtc) >= TimeSpan.FromSeconds(ManualMinIntervalSeconds))
                    {
                        AgentLog.Info("'Jetzt ausführen' empfangen – Poll wird sofort ausgelöst.");
                        Wake();
                    }
                    else
                    {
                        AgentLog.Info("'Jetzt ausführen' ignoriert (zu kurz nach dem letzten Poll).");
                    }
                }
            }
        }, stoppingToken);
    }

    private void OnNetworkChanged(object? sender, EventArgs e) => Wake();
    private void OnNetworkAvailability(object? sender, System.Net.NetworkInformation.NetworkAvailabilityEventArgs e)
    {
        if (e.IsAvailable) Wake();
    }

    private void Wake()
    {
        // Release at most once so pending signals don't cause a tight loop.
        try { if (_wake.CurrentCount == 0) _wake.Release(); }
        catch (SemaphoreFullException) { /* already signalled */ }
    }

    /// <summary>
    /// Ensures the optional package's icon is in the local cache and returns its path.
    /// The icon is downloaded (once) only when it is missing or its version token
    /// changed since last time — never on every poll. <paramref name="cached"/> maps
    /// package id -> (version, path) from the previous poll state.
    /// </summary>
    private static async Task<string?> EnsureOptionalIconAsync(
        DeploymentApiClient api,
        OptionalPackageDto o,
        IReadOnlyDictionary<int, (string? Version, string? Path)> cached,
        CancellationToken ct)
    {
        if (string.IsNullOrEmpty(o.IconVersion)) return null;

        // Reuse the already-cached file when the version token is unchanged.
        if (cached.TryGetValue(o.PackageId, out var prev)
            && string.Equals(prev.Version, o.IconVersion, StringComparison.Ordinal)
            && !string.IsNullOrEmpty(prev.Path) && File.Exists(prev.Path))
        {
            return prev.Path;
        }

        try
        {
            string ext = string.IsNullOrEmpty(o.IconExtension) ? ".png" : o.IconExtension!;
            if (!ext.StartsWith('.')) ext = "." + ext;

            // Version-stamped file name so a replaced icon lands in a new file (the GUI
            // rebuilds its tiles when the path changes) and never serves a stale image.
            string safeVer = new string(o.IconVersion!.Where(char.IsLetterOrDigit).ToArray());
            if (safeVer.Length == 0) safeVer = "v";
            string path = Path.Combine(AgentPaths.IconsDir, $"{o.PackageId}_{safeVer}{ext}");

            if (!File.Exists(path))
            {
                await api.DownloadPackageIconAsync(o.PackageId, path, ct);
                // Drop any older cached icons for this package to avoid pile-up.
                foreach (string stale in Directory.EnumerateFiles(AgentPaths.IconsDir, $"{o.PackageId}_*"))
                    if (!string.Equals(stale, path, StringComparison.OrdinalIgnoreCase))
                        try { File.Delete(stale); } catch { /* best effort */ }
            }
            return path;
        }
        catch
        {
            return null;
        }
    }

    private static async Task<int> PollOnceAsync(CancellationToken ct)
    {
        _lastPollStartUtc = DateTime.UtcNow;
        AgentConfig cfg = AgentConfigStore.Load();

        // Unattended enrollment: if the installer stored a server URL + enrollment key
        // but registration never completed (server unreachable at install time, no
        // network at boot), finish it here. Retried on every poll until it succeeds.
        if (!cfg.IsRegistered && cfg.HasPendingEnrollment)
        {
            string? pendingKey = AgentConfigStore.GetPendingKey(cfg);
            if (!string.IsNullOrEmpty(pendingKey))
            {
                AgentLog.Info("Ausstehende Registrierung wird nachgeholt ...");
                (bool ok, string? error) = await AgentEnrollment.TryRegisterAsync(
                    cfg.ServerBaseUrl, pendingKey, cfg.PinnedServerCertSha256);
                if (ok)
                {
                    AgentLog.Info("Registrierung erfolgreich nachgeholt.");
                    cfg = AgentConfigStore.Load();
                }
                else
                {
                    AgentLog.Warn("Registrierung noch nicht moeglich: " + error);
                }
            }
        }

        if (!cfg.IsRegistered)
        {
            bool pending = cfg.HasPendingEnrollment;
            AgentLog.Warn(pending
                ? "Noch nicht registriert – warte auf Erreichbarkeit des Servers, Registrierung wird automatisch nachgeholt."
                : "Nicht registriert – in der Agent-GUI Server-URL und Enrollment-Key eingeben.");
            AgentState notReg = AgentStateStore.Load();
            notReg.Status = ClientApprovalStatus.Pending;
            notReg.IsRegistered = false;
            notReg.ServerBaseUrl = cfg.ServerBaseUrl;
            notReg.ClientId = null;
            notReg.LastError = pending ? "Registrierung ausstehend (Server nicht erreichbar)." : "Nicht registriert.";
            notReg.LastPollUtc = DateTime.UtcNow;
            AgentStateStore.Save(notReg);
            return DeploymentConstants.DefaultPollIntervalSeconds;
        }

        string apiKey = AgentConfigStore.GetApiKey(cfg)!;
        using var api = new DeploymentApiClient(cfg.ServerBaseUrl, cfg.ClientId, apiKey, cfg.PinnedServerCertSha256);

        // Deliver results from earlier runs first: polling with results outstanding would
        // make the server hand out the same work again.
        await ResultOutbox.FlushAsync(api.ReportAsync, ct);

        AgentState state = AgentStateStore.Load();
        state.IsRegistered = true;
        state.ServerBaseUrl = cfg.ServerBaseUrl;
        state.ClientId = cfg.ClientId;
        state.RunningTasks.Clear(); // leftovers of an interrupted run

        // Optional packages the user asked for: stay requested until they are installed.
        (List<int> clicked, List<string> requestFiles) = OptionalRequests.Read();
        state.RequestedOptionalIds = state.RequestedOptionalIds.Union(clicked)
            .Where(id => !IsCurrentInstalled(state, id))
            .ToList();

        var pollRequest = new PollRequest
        {
            CurrentUser = ClientInfo.GetConsoleUser(),
            AgentVersion = ClientInfo.AgentVersion,
            InstalledPackages = state.Packages
                .Where(p => p.Status == InstallResultStatus.Success)
                .Select(p => new InstalledPackageDto { PackageId = p.PackageId, Version = p.Version })
                .ToList(),
            RequestedOptionalPackageIds = state.RequestedOptionalIds.ToList(),
        };

        PollResponse resp = await api.PollAsync(pollRequest, ct);
        AgentStateStore.Save(state);
        OptionalRequests.Remove(requestFiles); // from now on remembered in the state

        state.Status = resp.Status;
        state.PollIntervalSeconds = resp.PollIntervalSeconds;
        state.LastPollUtc = DateTime.UtcNow;
        state.LastError = null;

        // Undeployment: an admin asked to remove this agent. Uninstall only after the
        // server has accepted our confirmation (never on the poll flag alone).
        if (resp.RemoveAgent)
        {
            AgentLog.Warn("Server fordert die Entfernung des Agents an.");
            if (AgentUninstaller.ShouldAttempt())
            {
                try
                {
                    await api.AcknowledgeRemovalAsync(ct);
                    if (AgentUninstaller.TryLaunch())
                        state.LastError = "Agent wird deinstalliert (vom Server angefordert).";
                }
                catch (Exception ex)
                {
                    AgentLog.Warn("Entfernung vom Server nicht bestätigt: " + ex.Message);
                }
            }
            AgentStateStore.Save(state);
            return resp.PollIntervalSeconds;
        }

        // Catalog of optional packages for the GUI (self-service tab); cache icons
        // locally so the user-context GUI can show them without server access. Icons
        // are fetched on demand — only when missing or changed — not inside the poll.
        var cachedIcons = state.OptionalPackages
            .GroupBy(p => p.PackageId)
            .ToDictionary(g => g.Key, g => (g.First().IconVersion, g.First().IconPath));
        var optional = new List<AgentOptionalPackage>(resp.OptionalPackages.Count);
        foreach (OptionalPackageDto o in resp.OptionalPackages)
        {
            optional.Add(new AgentOptionalPackage
            {
                PackageId = o.PackageId,
                Name = o.Name,
                Description = o.Description,
                Version = o.Version,
                IconVersion = o.IconVersion,
                IconPath = await EnsureOptionalIconAsync(api, o, cachedIcons, ct),
            });
        }
        state.OptionalPackages = optional;
        state.RequestedOptionalIds.RemoveAll(id => optional.All(o => o.PackageId != id)); // no longer offered

        if (resp.Status != ClientApprovalStatus.Approved)
        {
            AgentLog.Info($"Status vom Server: {resp.Status} – keine Aufgaben.");
            AgentStateStore.Save(state);
            return resp.PollIntervalSeconds;
        }

        if (resp.Tasks.Count > 0)
        {
            AgentLog.Info($"{resp.Tasks.Count} Aufgabe(n) erhalten.");
            state.RunningTasks = resp.Tasks.Select(t => new AgentRunningTask
            {
                PackageId = t.PackageId,
                Name = t.PackageName,
                Version = t.Version,
                Uninstall = t.Operation == DeploymentOperation.Uninstall,
            }).ToList();
            AgentStateStore.Save(state); // the GUI shows what is running

            var runner = new InstallRunner(api);
            IReadOnlyList<InstallResultDto> results = await RunTasksAsync(runner, resp.Tasks, ct);

            // Persist everything locally before talking to the server again.
            ResultOutbox.Add(results);
            var names = resp.Tasks.ToDictionary(t => t.PackageId, t => t.PackageName);
            bool newlyInstalled = results.Any(r => r.Status == InstallResultStatus.Success
                && !state.Packages.Any(p => p.PackageId == r.PackageId
                    && p.Status == InstallResultStatus.Success && p.Version == r.Version));
            foreach (InstallResultDto r in results)
            {
                UpsertPackageState(state, r, names.GetValueOrDefault(r.PackageId, $"#{r.PackageId}"));
                if (r.Status != InstallResultStatus.Deferred) state.RequestedOptionalIds.Remove(r.PackageId);
            }
            state.RunningTasks.Clear();
            AgentStateStore.Save(state);

            try
            {
                await ResultOutbox.FlushAsync(api.ReportAsync, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                AgentLog.Warn("Report an Server fehlgeschlagen, wird nachgereicht: " + ex.Message);
                return RetryAfterFailureSeconds;
            }

            // A requested package may have been waiting for a dependency that is there now.
            if (newlyInstalled && state.RequestedOptionalIds.Count > 0) return ManualMinIntervalSeconds;
        }

        // Agent self-update: if the server offers a newer build, update ourselves.
        if (resp.AgentUpdate is not null && AgentUpdater.IsNewer(resp.AgentUpdate.Version))
        {
            if (await AgentUpdater.TryApplyAsync(api, resp.AgentUpdate, ct))
            {
                AgentStateStore.Save(state);
                return resp.PollIntervalSeconds; // the updater will stop/restart the service
            }
        }

        AgentStateStore.Save(state);
        return resp.PollIntervalSeconds;
    }

    /// <summary>EXE/BAT/PS run concurrently (bounded); MSI runs strictly one at a
    /// time because Windows Installer only allows one install machine-wide.</summary>
    private static async Task<IReadOnlyList<InstallResultDto>> RunTasksAsync(
        InstallRunner runner, IReadOnlyList<DeploymentTaskDto> tasks, CancellationToken ct)
    {
        using var concurrency = new SemaphoreSlim(MaxParallel, MaxParallel);
        using var msiGate = new SemaphoreSlim(1, 1);

        async Task<InstallResultDto> RunOne(DeploymentTaskDto t)
        {
            bool isMsi = t.InstallerType == InstallerType.Msi;
            // Acquire the MSI gate first so a waiting MSI does not hold a parallel slot.
            if (isMsi) await msiGate.WaitAsync(ct);
            try
            {
                await concurrency.WaitAsync(ct);
                try
                {
                    return await runner.RunAsync(t, ct);
                }
                finally
                {
                    concurrency.Release();
                }
            }
            finally
            {
                if (isMsi) msiGate.Release();
            }
        }

        return await Task.WhenAll(tasks.Select(RunOne));
    }

    private static bool IsCurrentInstalled(AgentState state, int packageId)
    {
        string? offered = state.OptionalPackages.FirstOrDefault(o => o.PackageId == packageId)?.Version;
        return offered is not null && state.Packages.Any(p => p.PackageId == packageId
            && p.Status == InstallResultStatus.Success
            && string.Equals(p.Version, offered, StringComparison.OrdinalIgnoreCase));
    }

    private static void UpsertPackageState(AgentState state, InstallResultDto r, string name)
    {
        if (r.Operation == DeploymentOperation.Uninstall)
        {
            if (r.Status == InstallResultStatus.Success)
            {
                // Removed from the machine: drop it from the local list too.
                state.Packages.RemoveAll(p => p.PackageId == r.PackageId);
            }
            else
            {
                AgentPackageState? f = state.Packages.FirstOrDefault(p => p.PackageId == r.PackageId);
                if (f is not null)
                {
                    f.Status = r.Status;
                    f.Message = r.Message;
                    f.UpdatedUtc = DateTime.UtcNow;
                }
            }
            return;
        }

        AgentPackageState? ps = state.Packages.FirstOrDefault(p => p.PackageId == r.PackageId);
        if (ps is null)
        {
            ps = new AgentPackageState { PackageId = r.PackageId };
            state.Packages.Add(ps);
        }
        ps.Name = name;
        ps.Status = r.Status;
        ps.Message = r.Message;
        ps.UpdatedUtc = DateTime.UtcNow;
        if (r.Status is InstallResultStatus.Success or InstallResultStatus.Skipped)
            ps.Version = r.Version;
    }

    private static void SaveError(string message)
    {
        try
        {
            AgentState s = AgentStateStore.Load();
            s.LastError = message;
            s.LastPollUtc = DateTime.UtcNow;
            AgentStateStore.Save(s);
        }
        catch { /* ignore */ }
    }
}
