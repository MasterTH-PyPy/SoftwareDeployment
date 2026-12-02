using System.Runtime.Versioning;
using System.Text.Json;

namespace SoftwareDeployment.Client.Core;

/// <summary>Persisted agent configuration. The API key is stored DPAPI-protected.</summary>
public sealed class AgentConfig
{
    public string ServerBaseUrl { get; set; } = string.Empty;
    public Guid? ClientId { get; set; }

    /// <summary>DPAPI-protected API key (never the plaintext).</summary>
    public string? ApiKeyProtected { get; set; }

    /// <summary>
    /// DPAPI-protected enrollment key kept only until registration succeeds, so the
    /// service can finish enrolling itself even if the server was unreachable at
    /// install time (unattended mass rollout). Cleared once registered.
    /// </summary>
    public string? PendingEnrollmentKeyProtected { get; set; }

    public bool IsRegistered => ClientId is not null && !string.IsNullOrEmpty(ApiKeyProtected);

    /// <summary>A server URL and enrollment key are stored but registration is not done yet.</summary>
    public bool HasPendingEnrollment =>
        ClientId is null
        && !string.IsNullOrEmpty(ServerBaseUrl)
        && !string.IsNullOrEmpty(PendingEnrollmentKeyProtected);
}

[SupportedOSPlatform("windows")]
public static class AgentConfigStore
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static AgentConfig Load()
    {
        try
        {
            if (File.Exists(AgentPaths.ConfigFile))
                return JsonSerializer.Deserialize<AgentConfig>(File.ReadAllText(AgentPaths.ConfigFile))
                       ?? new AgentConfig();
        }
        catch { /* fall through to empty */ }
        return new AgentConfig();
    }

    public static void Save(AgentConfig config)
    {
        AgentPaths.EnsureCreated();
        File.WriteAllText(AgentPaths.ConfigFile, JsonSerializer.Serialize(config, Json));
    }

    /// <summary>Store server URL + credentials after a successful registration.</summary>
    public static void SaveRegistration(string serverBaseUrl, Guid clientId, string apiKeyPlain)
    {
        var cfg = Load();
        cfg.ServerBaseUrl = serverBaseUrl.TrimEnd('/');
        cfg.ClientId = clientId;
        cfg.ApiKeyProtected = Dpapi.Protect(apiKeyPlain);
        cfg.PendingEnrollmentKeyProtected = null; // no longer needed once registered
        Save(cfg);
    }

    /// <summary>
    /// Store server URL + enrollment key (DPAPI-protected) so the service can finish
    /// enrolling later if the server was unreachable at install time.
    /// </summary>
    public static void SavePendingEnrollment(string serverBaseUrl, string enrollmentKeyPlain)
    {
        var cfg = Load();
        cfg.ServerBaseUrl = serverBaseUrl.TrimEnd('/');
        cfg.PendingEnrollmentKeyProtected = Dpapi.Protect(enrollmentKeyPlain);
        Save(cfg);
    }

    public static string? GetPendingKey(AgentConfig cfg)
        => string.IsNullOrEmpty(cfg.PendingEnrollmentKeyProtected) ? null : Dpapi.Unprotect(cfg.PendingEnrollmentKeyProtected);

    public static string? GetApiKey(AgentConfig cfg)
        => string.IsNullOrEmpty(cfg.ApiKeyProtected) ? null : Dpapi.Unprotect(cfg.ApiKeyProtected);
}
