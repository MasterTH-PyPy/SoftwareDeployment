using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using SoftwareDeployment.Shared;
using SoftwareDeployment.Shared.Contracts;

namespace SoftwareDeployment.Client.Core;

/// <summary>
/// Executes a single deployment task on the client: download payload to a work
/// folder, verify its SHA-256, extract if it is an archive, run it according to
/// its installer type, then delete the work folder so the local disk does not
/// fill up (the core reason for moving away from the old GPO copy-and-run script).
/// </summary>
public sealed class InstallRunner(DeploymentApiClient api)
{
    /// <param name="onProgress">Optional, called after every step (and once for a
    /// flat, step-less task) so a caller — the agent GUI's "Debug-Lauf" — can show
    /// live, per-step progress instead of only the final aggregate result. Never
    /// used by the normal (polled) install path.</param>
    public async Task<InstallResultDto> RunAsync(
        DeploymentTaskDto task, CancellationToken ct, Action<DebugStepProgress>? onProgress = null)
    {
        if (task.Operation == DeploymentOperation.Uninstall)
            return await RunUninstallAsync(task, ct);

        var result = new InstallResultDto
        {
            PackageId = task.PackageId,
            Version = task.Version,
            Status = InstallResultStatus.Running,
            StartedAtUtc = DateTimeOffset.UtcNow,
            IsDebugRun = task.IsDebugRun,
        };

        // Blocking application open? Defer normally; on Force, terminate it (and
        // restart it after a successful install).
        List<string> restartPaths = new();
        string? blocker = FindRunningBlocker(task.BlockingProcesses);
        if (blocker is not null)
        {
            if (!task.Force)
            {
                result.Status = InstallResultStatus.Deferred;
                result.Message = $"Verschoben: Anwendung '{blocker}' ist geöffnet.";
                result.FinishedAtUtc = DateTimeOffset.UtcNow;
                AgentLog.Info($"{task.PackageName} {task.Version}: verschoben – '{blocker}' läuft.");
                return result;
            }

            restartPaths = KillBlockers(task.BlockingProcesses);
            AgentLog.Info($"{task.PackageName} {task.Version}: Force – '{blocker}' beendet, wird nach der Installation neu gestartet.");
        }

        string workDir = Path.Combine(AgentPaths.WorkDir, $"{task.PackageId}_{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(workDir);

            string payloadPath = Path.Combine(workDir, SafeName(task.PayloadFileName, $"package-{task.PackageId}.bin"));
            if (task.IsDebugRun)
                await api.DownloadDebugAsync(task.PackageId, task.Version, payloadPath, ct);
            else
                await api.DownloadAsync(task.PackageId, task.Version, payloadPath, ct);

            if (!string.IsNullOrEmpty(task.PayloadSha256))
            {
                string actual = await Sha256HexAsync(payloadPath, ct);
                if (!actual.Equals(task.PayloadSha256, StringComparison.OrdinalIgnoreCase))
                    return Fail(result, "SHA-256 stimmt nicht überein – Download beschädigt.");
            }

            // Snapshot the registry's uninstall entries so we can discover the real
            // uninstall command of whatever this installer registers.
            HashSet<string> uninstallBefore = UninstallDiscovery.Snapshot();

            if (task.Steps.Count > 0)
            {
                // Gestaffelte Installation: run the step chain instead of the flat
                // CommandFileName/Arguments/SuccessExitCodes above, which are
                // ignored here (docs/architecture.md, "Gestaffelte Installation").
                string? mainExtractDir = null;
                if (task.PayloadIsArchive)
                {
                    mainExtractDir = Path.Combine(workDir, "extracted");
                    ZipFile.ExtractToDirectory(payloadPath, mainExtractDir, overwriteFiles: true);
                }

                (InstallResultStatus status, int? exitCode, string? message) =
                    await RunStepsAsync(task, workDir, mainExtractDir, onProgress, ct);
                result.Status = status;
                result.ExitCode = exitCode;
                result.Message = message;
            }
            else
            {
                onProgress?.Invoke(new DebugStepProgress
                {
                    StepIndex = 1, StepCount = 1, StepName = task.PackageName, Phase = "Wird ausgeführt",
                });

                string commandPath;
                if (task.PayloadIsArchive)
                {
                    string extractDir = Path.Combine(workDir, "extracted");
                    ZipFile.ExtractToDirectory(payloadPath, extractDir, overwriteFiles: true);
                    commandPath = Path.Combine(extractDir, task.CommandFileName);
                    if (!File.Exists(commandPath))
                        return Fail(result, $"Auszuführende Datei '{task.CommandFileName}' nicht im Archiv gefunden.");
                }
                else
                {
                    commandPath = payloadPath;
                }

                (int exitCode, string output) = await ExecuteAsync(task.InstallerType, commandPath, task.Arguments, ct);
                result.ExitCode = exitCode;
                result.Message = Trim(output);
                result.Status = IsSuccess(task.SuccessExitCodes, exitCode)
                    ? InstallResultStatus.Success
                    : InstallResultStatus.Failed;

                onProgress?.Invoke(new DebugStepProgress
                {
                    StepIndex = 1, StepCount = 1, StepName = task.PackageName,
                    Phase = result.Status == InstallResultStatus.Success ? "OK" : "Fehlgeschlagen",
                    ExitCode = exitCode, Message = result.Message,
                });
            }

            if (result.Status == InstallResultStatus.Success)
            {
                string? discovered = UninstallDiscovery.FindNew(uninstallBefore, task.PackageName)
                    ?? UninstallDiscovery.FindByDisplayName(task.PackageName);
                if (discovered is not null)
                {
                    result.DiscoveredUninstall = discovered;
                    AgentLog.Info($"{task.PackageName}: Deinstallationsbefehl erkannt: {discovered}");
                }
            }

            AgentLog.Write(result.Status == InstallResultStatus.Success ? "INFO" : "ERROR",
                $"{task.PackageName} {task.Version}: Exitcode {result.ExitCode} -> {result.Status}");

            // Restart apps we terminated for a forced install, in the user's session.
            if (result.Status == InstallResultStatus.Success && restartPaths.Count > 0)
            {
                foreach (string exe in restartPaths)
                {
                    if (ProcessLauncher.StartInActiveSession(exe))
                        AgentLog.Info($"Neu gestartet: {exe}");
                    else
                        AgentLog.Warn($"Konnte nicht neu starten: {exe}");
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Fail(result, ex.Message);
            AgentLog.Error($"{task.PackageName} {task.Version}: {ex.Message}");
        }
        finally
        {
            result.FinishedAtUtc = DateTimeOffset.UtcNow;
            TryCleanup(workDir);
        }

        return result;
    }

    /// <summary>
    /// Uninstall: run the version's uninstall command directly (no download/extract).
    /// CommandFileName is the executable (e.g. "msiexec") and Arguments the switches
    /// (e.g. "/x {ProductCode} /qn"). Blocking apps are closed but not restarted.
    /// </summary>
    private async Task<InstallResultDto> RunUninstallAsync(DeploymentTaskDto task, CancellationToken ct)
    {
        var result = new InstallResultDto
        {
            PackageId = task.PackageId,
            Version = task.Version,
            Operation = DeploymentOperation.Uninstall,
            Status = InstallResultStatus.Running,
            StartedAtUtc = DateTimeOffset.UtcNow,
        };

        bool useRaw = !string.IsNullOrWhiteSpace(task.UninstallString);
        if (!useRaw && string.IsNullOrWhiteSpace(task.CommandFileName))
        {
            Fail(result, "Kein Deinstallationsbefehl hinterlegt.");
            result.FinishedAtUtc = DateTimeOffset.UtcNow;
            return result;
        }

        try
        {
            if (FindRunningBlocker(task.BlockingProcesses) is not null)
                KillBlockers(task.BlockingProcesses); // close, but do not restart after removal

            var psi = new ProcessStartInfo
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WorkingDirectory = AgentPaths.WorkDir,
            };

            if (useRaw)
            {
                // Per-client string discovered in the registry — a full command line.
                psi.FileName = "cmd.exe";
                psi.Arguments = $"/c {task.UninstallString}";
            }
            else
            {
                psi.FileName = task.CommandFileName;
                psi.Arguments = task.Arguments ?? string.Empty;
            }

            using var process = new Process { StartInfo = psi };
            var output = new StringBuilder();
            void Capture(string? line)
            {
                if (line is null) return;
                lock (output) { if (output.Length < 16_000) output.AppendLine(line); }
            }
            process.OutputDataReceived += (_, e) => Capture(e.Data);
            process.ErrorDataReceived += (_, e) => Capture(e.Data);

            process.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            await process.WaitForExitAsync(ct);

            result.ExitCode = process.ExitCode;
            result.Message = Trim(output.ToString());
            result.Status = IsSuccess(task.SuccessExitCodes, process.ExitCode)
                ? InstallResultStatus.Success
                : InstallResultStatus.Failed;

            AgentLog.Write(result.Status == InstallResultStatus.Success ? "INFO" : "ERROR",
                $"{task.PackageName} {task.Version}: Deinstallation Exitcode {process.ExitCode} -> {result.Status}");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Fail(result, ex.Message);
            AgentLog.Error($"{task.PackageName} {task.Version}: Deinstallation fehlgeschlagen – {ex.Message}");
        }
        finally
        {
            result.FinishedAtUtc = DateTimeOffset.UtcNow;
        }
        return result;
    }

    /// <summary>
    /// Runs a package version's staggered installation (docs/architecture.md,
    /// "Gestaffelte Installation"): steps in order, each either from the shared
    /// archive already extracted for the whole task, or from its own payload
    /// downloaded just for that step. A step whose exit code is not in its own
    /// SuccessExitCodes fails the whole task immediately; otherwise an optional
    /// completion check is polled until it succeeds or TimeoutSeconds elapses
    /// (timeout = proceed anyway, noted as a warning). <paramref name="onProgress"/>
    /// is called before/after every step so a "Debug-Lauf" can show live progress.
    /// </summary>
    private async Task<(InstallResultStatus Status, int? ExitCode, string? Message)> RunStepsAsync(
        DeploymentTaskDto task, string workDir, string? mainExtractDir,
        Action<DebugStepProgress>? onProgress, CancellationToken ct)
    {
        var log = new StringBuilder();
        int? lastExitCode = null;

        List<DeploymentStepDto> orderedSteps = task.Steps.OrderBy(s => s.StepOrder).ToList();
        int stepCount = orderedSteps.Count;

        for (int i = 0; i < stepCount; i++)
        {
            DeploymentStepDto step = orderedSteps[i];
            int stepIndex = i + 1;

            void Report(string phase, int? exitCode = null, string? message = null) => onProgress?.Invoke(
                new DebugStepProgress
                {
                    StepIndex = stepIndex, StepCount = stepCount, StepName = step.Name,
                    Phase = phase, ExitCode = exitCode, Message = message,
                });

            // Optional user notice shown before the step (e.g. a window they have to
            // click "Zulassen" on). The "after" variant runs once the step succeeded.
            if (!step.UserNoticeAfter) ShowStepNotice(task, step);

            string commandPath;
            string stepWorkDir = workDir;

            if (step.SourceType == StepSourceType.ArchiveFile)
            {
                Report("Wird ausgeführt");
                string baseDir = mainExtractDir ?? workDir;
                commandPath = Path.Combine(baseDir, step.CommandFileName);
                if (!File.Exists(commandPath))
                {
                    string msg = $"Datei '{step.CommandFileName}' nicht im Archiv gefunden.";
                    log.AppendLine($"Step {step.StepOrder} '{step.Name}': {msg}");
                    Report("Fehlgeschlagen", message: msg);
                    return (InstallResultStatus.Failed, lastExitCode, Trim(log.ToString()));
                }
            }
            else
            {
                // OwnPayload / InlineScript: this step has its own payload,
                // downloaded separately (an InlineScript's "payload" is simply
                // the Batch/PowerShell file the server generated from the typed
                // source — downloading and running it needs no special casing).
                Report("Lädt Payload herunter");
                stepWorkDir = Path.Combine(workDir, $"step_{step.StepOrder}_{step.Id}");
                Directory.CreateDirectory(stepWorkDir);
                string stepPayloadPath = Path.Combine(stepWorkDir, SafeName(step.PayloadFileName, $"step-{step.Id}.bin"));

                try
                {
                    if (task.IsDebugRun)
                        await api.DownloadStepDebugAsync(step.Id, stepPayloadPath, ct);
                    else
                        await api.DownloadStepAsync(step.Id, stepPayloadPath, ct);
                }
                catch (Exception ex)
                {
                    string msg = $"Download fehlgeschlagen – {ex.Message}";
                    log.AppendLine($"Step {step.StepOrder} '{step.Name}': {msg}");
                    Report("Fehlgeschlagen", message: msg);
                    return (InstallResultStatus.Failed, lastExitCode, Trim(log.ToString()));
                }

                if (!string.IsNullOrEmpty(step.PayloadSha256))
                {
                    string actual = await Sha256HexAsync(stepPayloadPath, ct);
                    if (!actual.Equals(step.PayloadSha256, StringComparison.OrdinalIgnoreCase))
                    {
                        const string msg = "SHA-256 stimmt nicht überein – Download beschädigt.";
                        log.AppendLine($"Step {step.StepOrder} '{step.Name}': {msg}");
                        Report("Fehlgeschlagen", message: msg);
                        return (InstallResultStatus.Failed, lastExitCode, Trim(log.ToString()));
                    }
                }

                if (step.PayloadIsArchive)
                {
                    string stepExtractDir = Path.Combine(stepWorkDir, "extracted");
                    ZipFile.ExtractToDirectory(stepPayloadPath, stepExtractDir, overwriteFiles: true);
                    commandPath = Path.Combine(stepExtractDir, step.CommandFileName);
                    if (!File.Exists(commandPath))
                    {
                        string msg = $"Datei '{step.CommandFileName}' nicht im Step-Archiv gefunden.";
                        log.AppendLine($"Step {step.StepOrder} '{step.Name}': {msg}");
                        Report("Fehlgeschlagen", message: msg);
                        return (InstallResultStatus.Failed, lastExitCode, Trim(log.ToString()));
                    }
                }
                else
                {
                    commandPath = stepPayloadPath;
                }

                Report("Wird ausgeführt");
            }

            (int exitCode, string output) = await ExecuteAsync(step.InstallerType, commandPath, step.Arguments, ct);
            lastExitCode = exitCode;
            bool ok = IsSuccess(step.SuccessExitCodes, exitCode);
            log.AppendLine($"Step {step.StepOrder} '{step.Name}': Exitcode {exitCode} -> {(ok ? "OK" : "fehlgeschlagen")}");
            if (!string.IsNullOrWhiteSpace(output)) log.AppendLine(Trim(output));

            if (!ok)
            {
                AgentLog.Write("ERROR",
                    $"{task.PackageName} {task.Version}: Step {step.StepOrder} '{step.Name}' fehlgeschlagen (Exitcode {exitCode}).");
                Report("Fehlgeschlagen", exitCode, Trim(output));
                return (InstallResultStatus.Failed, exitCode, Trim(log.ToString()));
            }

            string? checkNote = null;
            if (!string.IsNullOrWhiteSpace(step.CompletionCheckCommand))
            {
                Report("Wartet auf Abschluss-Check", exitCode);
                bool confirmed = await WaitForCompletionCheckAsync(step, ct);
                checkNote = confirmed
                    ? "Abschluss-Check bestätigt."
                    : $"Abschluss-Check – Timeout nach {step.TimeoutSeconds}s, mache trotzdem weiter.";
                log.AppendLine($"Step {step.StepOrder}: {checkNote}");
            }

            Report(checkNote is not null && checkNote.StartsWith("Abschluss-Check – Timeout", StringComparison.Ordinal)
                ? "Timeout – weiter" : "OK", exitCode, checkNote ?? Trim(output));

            AgentLog.Info($"{task.PackageName} {task.Version}: Step {step.StepOrder} '{step.Name}' abgeschlossen.");

            // Optional user notice shown after the step completed.
            if (step.UserNoticeAfter) ShowStepNotice(task, step);
        }

        return (InstallResultStatus.Success, lastExitCode, Trim(log.ToString()));
    }

    /// <summary>
    /// Shows a step's optional user notice in the interactive session, branded with the
    /// step's own title or (if empty) the task's notice sender. Never throws.
    /// </summary>
    private static void ShowStepNotice(DeploymentTaskDto task, DeploymentStepDto step)
    {
        if (string.IsNullOrWhiteSpace(step.UserNotice)) return;
        string title = string.IsNullOrWhiteSpace(step.UserNoticeTitle)
            ? task.NoticeSender ?? ""
            : step.UserNoticeTitle!;
        AgentLog.Info($"Benutzer-Hinweis ({(step.UserNoticeAfter ? "nach" : "vor")}) Step {step.StepOrder} '{step.Name}'.");
        try { UserSessionNotice.Show(title, step.UserNotice, step.UserNoticeWait); }
        catch (Exception ex) { AgentLog.Warn("Benutzer-Hinweis fehlgeschlagen: " + ex.Message); }
    }

    /// <summary>
    /// Repeats a step's completion check (a freely defined command/script, run
    /// through the shell so the admin can point at any .exe/.cmd/.ps1) every
    /// CompletionCheckPollIntervalSeconds until its exit code is in
    /// CompletionCheckSuccessExitCodes or TimeoutSeconds elapses.
    /// </summary>
    private static async Task<bool> WaitForCompletionCheckAsync(DeploymentStepDto step, CancellationToken ct)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(Math.Max(1, step.TimeoutSeconds));
        int pollSeconds = Math.Max(1, step.CompletionCheckPollIntervalSeconds);

        while (true)
        {
            int exitCode;
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = "cmd.exe",
                    Arguments = $"/c \"{step.CompletionCheckCommand} {step.CompletionCheckArguments}\"".TrimEnd(),
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    WorkingDirectory = AgentPaths.WorkDir,
                };
                using var process = new Process { StartInfo = psi };
                process.Start();
                await process.WaitForExitAsync(ct);
                exitCode = process.ExitCode;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                exitCode = -1; // check command itself could not run: treat as "not yet"
            }

            if (IsSuccess(step.CompletionCheckSuccessExitCodes, exitCode))
                return true;

            if (DateTime.UtcNow >= deadline)
                return false;

            await Task.Delay(TimeSpan.FromSeconds(pollSeconds), ct);
        }
    }

    private static async Task<(int exitCode, string output)> ExecuteAsync(
        InstallerType type, string commandPath, string arguments, CancellationToken ct)
    {
        var psi = new ProcessStartInfo
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = Path.GetDirectoryName(commandPath) ?? AgentPaths.WorkDir,
        };

        string args = arguments ?? string.Empty;
        switch (type)
        {
            case InstallerType.Msi:
                psi.FileName = "msiexec.exe";
                psi.Arguments = $"/i \"{commandPath}\" {args}".Trim();
                break;
            case InstallerType.Bat:
                psi.FileName = "cmd.exe";
                psi.Arguments = $"/c \"\"{commandPath}\" {args}\"";
                break;
            case InstallerType.PowerShell:
                psi.FileName = "powershell.exe";
                psi.Arguments = $"-ExecutionPolicy Bypass -NoProfile -File \"{commandPath}\" {args}".Trim();
                break;
            case InstallerType.Exe:
            default:
                psi.FileName = commandPath;
                psi.Arguments = args;
                break;
        }

        using var process = new Process { StartInfo = psi };
        var output = new StringBuilder();
        void Capture(string? line)
        {
            if (line is null) return;
            lock (output)
            {
                if (output.Length < 16_000) output.AppendLine(line);
            }
        }
        process.OutputDataReceived += (_, e) => Capture(e.Data);
        process.ErrorDataReceived += (_, e) => Capture(e.Data);

        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        await process.WaitForExitAsync(ct);

        return (process.ExitCode, output.ToString());
    }

    /// <summary>Returns the name of the first blocking process that is running, or null.</summary>
    private static string? FindRunningBlocker(string? blockingProcesses)
    {
        if (string.IsNullOrWhiteSpace(blockingProcesses)) return null;

        foreach (string raw in blockingProcesses.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string name = raw.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? raw[..^4] : raw;
            try
            {
                if (System.Diagnostics.Process.GetProcessesByName(name).Length > 0)
                    return name;
            }
            catch { /* ignore and continue */ }
        }
        return null;
    }

    /// <summary>Terminate blocking processes; returns the executable paths (to restart later).</summary>
    private static List<string> KillBlockers(string? blockingProcesses)
    {
        var paths = new List<string>();
        if (string.IsNullOrWhiteSpace(blockingProcesses)) return paths;

        foreach (string raw in blockingProcesses.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string name = raw.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? raw[..^4] : raw;
            foreach (System.Diagnostics.Process p in System.Diagnostics.Process.GetProcessesByName(name))
            {
                try
                {
                    try
                    {
                        string? file = p.MainModule?.FileName;
                        if (!string.IsNullOrEmpty(file) && !paths.Contains(file)) paths.Add(file);
                    }
                    catch { /* MainModule may be inaccessible */ }

                    p.Kill(entireProcessTree: true);
                    p.WaitForExit(10_000);
                }
                catch (Exception ex)
                {
                    AgentLog.Warn($"Beenden von {name} fehlgeschlagen: {ex.Message}");
                }
                finally
                {
                    p.Dispose();
                }
            }
        }
        return paths;
    }

    private static bool IsSuccess(string successExitCodes, int exitCode)
    {
        foreach (string part in (successExitCodes ?? "0")
                     .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (int.TryParse(part, out int code) && code == exitCode) return true;
        }
        return false;
    }

    private static async Task<string> Sha256HexAsync(string path, CancellationToken ct)
    {
        await using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, useAsync: true);
        byte[] hash = await SHA256.HashDataAsync(fs, ct);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static string SafeName(string name, string fallback)
    {
        if (string.IsNullOrWhiteSpace(name)) return fallback;
        string clean = Path.GetFileName(name.Replace('\\', '/'));
        return string.IsNullOrWhiteSpace(clean) ? fallback : clean;
    }

    private static string? Trim(string s)
        => string.IsNullOrEmpty(s) ? null : (s.Length <= 8000 ? s : s[^8000..]);

    private static InstallResultDto Fail(InstallResultDto r, string message)
    {
        r.Status = InstallResultStatus.Failed;
        r.Message = message;
        return r;
    }

    private static void TryCleanup(string dir)
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); }
        catch (Exception ex) { AgentLog.Warn($"Arbeitsverzeichnis konnte nicht gelöscht werden: {ex.Message}"); }
    }
}
