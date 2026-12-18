namespace SoftwareDeployment.Shared;

/// <summary>
/// Canonical route templates for the client-facing REST API. Kept in the
/// shared project so server and client agent never drift apart.
/// </summary>
public static class ApiRoutes
{
    public const string ApiBase = "/api/v1";

    /// <summary>POST — a client registers itself; returns id + api key, state Pending.</summary>
    public const string Register = ApiBase + "/clients/register";

    /// <summary>POST — the recurring poll; client sends its state, server returns due tasks.</summary>
    public const string Poll = ApiBase + "/clients/poll";

    /// <summary>POST — client reports install results.</summary>
    public const string Report = ApiBase + "/clients/report";

    /// <summary>GET — download a package payload. Placeholders: {packageId}/{version}.</summary>
    public const string DownloadTemplate = ApiBase + "/packages/{packageId}/versions/{version}/payload";

    public static string Download(int packageId, string version)
        => $"{ApiBase}/packages/{packageId}/versions/{Uri.EscapeDataString(version)}/payload";

    /// <summary>GET — download a step's own payload (OwnPayload/InlineScript steps
    /// only). Placeholder: {stepId}.</summary>
    public const string StepPayloadTemplate = ApiBase + "/steps/{stepId}/payload";

    public static string StepPayload(int stepId) => $"{ApiBase}/steps/{stepId}/payload";

    /// <summary>GET — download an optional package's app icon on demand (so icon
    /// bytes never ride along in the poll). Placeholder: {packageId}.</summary>
    public const string PackageIconTemplate = ApiBase + "/packages/{packageId}/icon";

    public static string PackageIcon(int packageId) => $"{ApiBase}/packages/{packageId}/icon";

    /// <summary>GET — download the current agent self-update payload (a .zip of the agent files).</summary>
    public const string AgentUpdate = ApiBase + "/agent/update";

    /// <summary>POST — the agent confirms it is about to uninstall itself (undeployment).
    /// Accepted only if an admin actually requested the removal for this client.</summary>
    public const string AgentRemoving = ApiBase + "/agent/removing";

    // ---- Debug-Lauf (see docs/architecture.md) ----

    /// <summary>GET — every package and its versions, for the agent GUI's debug-run picker.</summary>
    public const string DebugCatalog = ApiBase + "/packages/debug-catalog";

    /// <summary>GET — the deployment task for one specific package version, bypassing
    /// IsEnabled/assignment/window/rollout. Placeholder: {packageId}; query: version.</summary>
    public const string DebugTaskTemplate = ApiBase + "/packages/{packageId}/debug-task";

    public static string DebugTask(int packageId, string version)
        => $"{ApiBase}/packages/{packageId}/debug-task?version={Uri.EscapeDataString(version)}";

    /// <summary>GET — download a package payload for a debug run (no assignment check).
    /// Placeholders: {packageId}/{version}.</summary>
    public const string DebugPayloadTemplate = ApiBase + "/packages/{packageId}/versions/{version}/debug-payload";

    public static string DebugPayload(int packageId, string version)
        => $"{ApiBase}/packages/{packageId}/versions/{Uri.EscapeDataString(version)}/debug-payload";

    /// <summary>GET — download a step's own payload for a debug run (no assignment check).
    /// Placeholder: {stepId}.</summary>
    public const string DebugStepPayloadTemplate = ApiBase + "/steps/{stepId}/debug-payload";

    public static string DebugStepPayload(int stepId) => $"{ApiBase}/steps/{stepId}/debug-payload";

    /// <summary>Header carrying the per-client api key on every authenticated call.</summary>
    public const string ClientIdHeader = "X-Client-Id";
    public const string ApiKeyHeader = "X-Api-Key";
}
