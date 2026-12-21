using System.Net;
using System.Net.Http.Json;
using SoftwareDeployment.Shared;
using SoftwareDeployment.Shared.Contracts;

namespace SoftwareDeployment.Client.Core;

/// <summary>
/// HTTPS client for the deployment server API. TLS is validated by the OS trust
/// store (no unencrypted transport, no certificate bypass).
/// </summary>
public sealed class DeploymentApiClient : IDisposable
{
    private readonly HttpClient _http;

    public DeploymentApiClient(string baseUrl, Guid? clientId = null, string? apiKey = null, string? pinnedSha256 = null)
    {
        // Present the computer certificate if the server asks for one (mTLS).
        // Without mTLS on the server it is never sent.
        var handler = new HttpClientHandler { ClientCertificateOptions = ClientCertificateOption.Manual };
        if (MachineCertificate.Find() is { } cert)
            handler.ClientCertificates.Add(cert);

        // Optional certificate pinning: a normally-trusted chain is always accepted;
        // additionally the one certificate whose SHA-256 fingerprint matches the pin
        // is accepted even if the chain would otherwise fail (internal/self-signed
        // cert). Without a pin, validation stays strict (OS trust store only).
        string? pin = CertPinning.Normalize(pinnedSha256);
        if (pin is not null)
        {
            handler.ServerCertificateCustomValidationCallback = (_, serverCert, _, errors) =>
            {
                if (errors == System.Net.Security.SslPolicyErrors.None) return true;
                return serverCert is not null
                    && string.Equals(CertPinning.Sha256(serverCert), pin, StringComparison.OrdinalIgnoreCase);
            };
        }

        _http = new HttpClient(handler, disposeHandler: true)
        {
            BaseAddress = new Uri(baseUrl.TrimEnd('/') + "/"),
            Timeout = TimeSpan.FromMinutes(30), // large payload downloads
        };
        if (clientId is not null)
            _http.DefaultRequestHeaders.Add(ApiRoutes.ClientIdHeader, clientId.Value.ToString());
        if (!string.IsNullOrEmpty(apiKey))
            _http.DefaultRequestHeaders.Add(ApiRoutes.ApiKeyHeader, apiKey);
    }

    public async Task<ClientRegistrationResponse> RegisterAsync(
        ClientRegistrationRequest request, CancellationToken ct = default)
    {
        using HttpResponseMessage resp = await _http.PostAsJsonAsync(ApiRoutes.Register, request, ct);

        if (resp.StatusCode == HttpStatusCode.Forbidden)
        {
            string detail = await resp.Content.ReadAsStringAsync(ct);
            throw new InvalidOperationException(detail.Contains("Zertifikat", StringComparison.OrdinalIgnoreCase)
                ? "Registrierung abgelehnt – " + detail.Trim('"')
                : "Registrierung abgelehnt – Enrollment-Key ungültig.");
        }
        resp.EnsureSuccessStatusCode();

        return await resp.Content.ReadFromJsonAsync<ClientRegistrationResponse>(ct)
               ?? throw new InvalidOperationException("Leere Antwort auf die Registrierung.");
    }

    public async Task<PollResponse> PollAsync(PollRequest request, CancellationToken ct = default)
    {
        using HttpResponseMessage resp = await _http.PostAsJsonAsync(ApiRoutes.Poll, request, ct);
        if (resp.StatusCode == HttpStatusCode.Unauthorized)
            throw new InvalidOperationException(
                "Nicht autorisiert – Registrierung oder Maschinenzertifikat ungültig (ggf. neu registrieren).");
        resp.EnsureSuccessStatusCode();

        return await resp.Content.ReadFromJsonAsync<PollResponse>(ct)
               ?? new PollResponse();
    }

    public async Task ReportAsync(InstallReportRequest request, CancellationToken ct = default)
    {
        using HttpResponseMessage resp = await _http.PostAsJsonAsync(ApiRoutes.Report, request, ct);
        resp.EnsureSuccessStatusCode();
    }

    /// <summary>
    /// Confirms to the server that the agent is about to uninstall itself. Throws unless
    /// the server accepts it, i.e. an admin really requested the removal — the agent
    /// must never uninstall on the poll flag alone.
    /// </summary>
    public async Task AcknowledgeRemovalAsync(CancellationToken ct = default)
    {
        using HttpResponseMessage resp = await _http.PostAsync(ApiRoutes.AgentRemoving, content: null, ct);
        resp.EnsureSuccessStatusCode();
    }

    public async Task DownloadAsync(int packageId, string version, string destPath, CancellationToken ct = default)
    {
        string url = ApiRoutes.Download(packageId, version);
        using HttpResponseMessage resp = await _http.GetAsync(
            url, HttpCompletionOption.ResponseHeadersRead, ct);
        resp.EnsureSuccessStatusCode();

        await using Stream src = await resp.Content.ReadAsStreamAsync(ct);
        await using var dst = new FileStream(
            destPath, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20, useAsync: true);
        await src.CopyToAsync(dst, ct);
    }

    /// <summary>Downloads a single step's own payload (OwnPayload/InlineScript source).</summary>
    public async Task DownloadStepAsync(int stepId, string destPath, CancellationToken ct = default)
    {
        string url = ApiRoutes.StepPayload(stepId);
        using HttpResponseMessage resp = await _http.GetAsync(
            url, HttpCompletionOption.ResponseHeadersRead, ct);
        resp.EnsureSuccessStatusCode();

        await using Stream src = await resp.Content.ReadAsStreamAsync(ct);
        await using var dst = new FileStream(
            destPath, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20, useAsync: true);
        await src.CopyToAsync(dst, ct);
    }

    /// <summary>Downloads an optional package's app icon (on demand, not in the poll).</summary>
    public async Task DownloadPackageIconAsync(int packageId, string destPath, CancellationToken ct = default)
    {
        string url = ApiRoutes.PackageIcon(packageId);
        using HttpResponseMessage resp = await _http.GetAsync(
            url, HttpCompletionOption.ResponseHeadersRead, ct);
        resp.EnsureSuccessStatusCode();

        await using Stream src = await resp.Content.ReadAsStreamAsync(ct);
        await using var dst = new FileStream(
            destPath, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20, useAsync: true);
        await src.CopyToAsync(dst, ct);
    }

    public async Task DownloadAgentUpdateAsync(string destPath, CancellationToken ct = default)
    {
        using HttpResponseMessage resp = await _http.GetAsync(
            ApiRoutes.AgentUpdate, HttpCompletionOption.ResponseHeadersRead, ct);
        resp.EnsureSuccessStatusCode();

        await using Stream src = await resp.Content.ReadAsStreamAsync(ct);
        await using var dst = new FileStream(
            destPath, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20, useAsync: true);
        await src.CopyToAsync(dst, ct);
    }

    public void Dispose() => _http.Dispose();

    // ---- Debug-Lauf (see docs/architecture.md) ----------------------------

    /// <summary>Every package and its versions, for the "Debug-Lauf" picker.</summary>
    public async Task<DebugCatalogResponse> GetDebugCatalogAsync(CancellationToken ct = default)
    {
        using HttpResponseMessage resp = await _http.GetAsync(ApiRoutes.DebugCatalog, ct);
        if (resp.StatusCode == HttpStatusCode.Forbidden)
            throw new InvalidOperationException(
                "Debug-Lauf ist für diesen PC nicht freigeschaltet. Im Web-Interface unter Clients → dieser PC → „Debug-Lauf freischalten“.");
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadFromJsonAsync<DebugCatalogResponse>(ct) ?? new DebugCatalogResponse();
    }

    /// <summary>The deployment task for one specific package version, bypassing
    /// IsEnabled/assignment/window/rollout (Debug-Lauf).</summary>
    public async Task<DeploymentTaskDto> GetDebugTaskAsync(int packageId, string version, CancellationToken ct = default)
    {
        using HttpResponseMessage resp = await _http.GetAsync(ApiRoutes.DebugTask(packageId, version), ct);
        if (resp.StatusCode == HttpStatusCode.NotFound)
            throw new InvalidOperationException("Paket/Version nicht gefunden.");
        resp.EnsureSuccessStatusCode();

        return await resp.Content.ReadFromJsonAsync<DeploymentTaskDto>(ct)
               ?? throw new InvalidOperationException("Leere Antwort auf die Debug-Lauf-Anfrage.");
    }

    /// <summary>Downloads a package payload for a debug run (no assignment check).</summary>
    public async Task DownloadDebugAsync(int packageId, string version, string destPath, CancellationToken ct = default)
    {
        string url = ApiRoutes.DebugPayload(packageId, version);
        using HttpResponseMessage resp = await _http.GetAsync(
            url, HttpCompletionOption.ResponseHeadersRead, ct);
        resp.EnsureSuccessStatusCode();

        await using Stream src = await resp.Content.ReadAsStreamAsync(ct);
        await using var dst = new FileStream(
            destPath, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20, useAsync: true);
        await src.CopyToAsync(dst, ct);
    }

    /// <summary>Downloads a single step's own payload for a debug run (no assignment check).</summary>
    public async Task DownloadStepDebugAsync(int stepId, string destPath, CancellationToken ct = default)
    {
        string url = ApiRoutes.DebugStepPayload(stepId);
        using HttpResponseMessage resp = await _http.GetAsync(
            url, HttpCompletionOption.ResponseHeadersRead, ct);
        resp.EnsureSuccessStatusCode();

        await using Stream src = await resp.Content.ReadAsStreamAsync(ct);
        await using var dst = new FileStream(
            destPath, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20, useAsync: true);
        await src.CopyToAsync(dst, ct);
    }
}
