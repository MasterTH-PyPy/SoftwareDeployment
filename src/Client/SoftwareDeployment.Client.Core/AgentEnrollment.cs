using System.Runtime.Versioning;
using SoftwareDeployment.Shared.Contracts;

namespace SoftwareDeployment.Client.Core;

/// <summary>
/// Shared enrollment logic used both by the installer's one-shot "register" command and
/// by the service's automatic retry. On success the DPAPI-protected credentials are
/// stored and any pending enrollment is cleared.
/// </summary>
[SupportedOSPlatform("windows")]
public static class AgentEnrollment
{
    public static async Task<(bool Ok, string? Error)> TryRegisterAsync(
        string? server, string? enrollmentKey, string? pinnedSha256 = null)
    {
        if (string.IsNullOrWhiteSpace(server) || !server.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            return (false, "Die Server-URL muss mit https:// beginnen.");
        if (string.IsNullOrWhiteSpace(enrollmentKey))
            return (false, "Es wurde kein Enrollment-Key angegeben.");

        try
        {
            var request = new ClientRegistrationRequest
            {
                MachineName = ClientInfo.MachineName,
                Domain = ClientInfo.Domain,
                OsVersion = ClientInfo.OsVersion,
                AgentVersion = ClientInfo.AgentVersion,
                EnrollmentKey = enrollmentKey,
            };

            using var api = new DeploymentApiClient(server, pinnedSha256: pinnedSha256);
            ClientRegistrationResponse resp = await api.RegisterAsync(request);

            AgentConfigStore.SaveRegistration(server, resp.ClientId, resp.ApiKey);
            AgentLog.Info($"Registriert bei {server} (Status {resp.Status}).");
            return (true, null);
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }
}
