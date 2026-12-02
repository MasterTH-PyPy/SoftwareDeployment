namespace SoftwareDeployment.Shared.Contracts;

/// <summary>
/// Catalog of every package and its versions, used by the elevated agent GUI's
/// "Debug-Lauf" tool: an admin standing at the client machine picks a package
/// version and runs it there and then, step by step, completely independent of
/// whether it is assigned to this client, inside its maintenance window, part
/// of a still-running pilot rollout, or even disabled ("Aktiv" unchecked on the
/// package). See docs/architecture.md, "Debug-Lauf".
/// </summary>
public sealed class DebugCatalogResponse
{
    public List<DebugPackageDto> Packages { get; set; } = new();
}

public sealed class DebugPackageDto
{
    public int PackageId { get; set; }
    public string PackageName { get; set; } = string.Empty;

    /// <summary>Whether the package is enabled for normal rollout. Unchecked
    /// ("Rollout deaktiviert") is exactly the state a debug run is typically
    /// for: test it on one machine before switching it back on for everyone.</summary>
    public bool IsEnabled { get; set; }

    public List<DebugVersionDto> Versions { get; set; } = new();
}

public sealed class DebugVersionDto
{
    public string Version { get; set; } = string.Empty;
    public bool IsCurrent { get; set; }
}
