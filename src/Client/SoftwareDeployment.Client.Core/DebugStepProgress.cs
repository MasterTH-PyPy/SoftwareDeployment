namespace SoftwareDeployment.Client.Core;

/// <summary>
/// Live progress of one step of a "Debug-Lauf" (see docs/architecture.md),
/// reported by <see cref="InstallRunner"/> while it runs so the agent GUI can
/// show exactly what is happening step by step, instead of only the final
/// aggregate result. Purely a local UI concern — never sent to the server.
/// </summary>
public sealed class DebugStepProgress
{
    /// <summary>1-based index of this step within the task.</summary>
    public int StepIndex { get; set; }

    /// <summary>Total number of steps in the task (1 for a flat, step-less package).</summary>
    public int StepCount { get; set; }

    public string StepName { get; set; } = string.Empty;

    /// <summary>
    /// "Lädt Payload herunter" / "Wird ausgeführt" / "Wartet auf Abschluss-Check" /
    /// "OK" / "Timeout" / "Fehlgeschlagen" — a short, already German, display label.
    /// </summary>
    public string Phase { get; set; } = string.Empty;

    public int? ExitCode { get; set; }
    public string? Message { get; set; }

    public DateTime AtUtc { get; set; } = DateTime.UtcNow;
}
