using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Server;

namespace SoftwareDeployment.Server.Services;

/// <summary>
/// Supplies the authentication state to interactive Blazor Server circuits from the
/// login cookie captured at circuit start. Revalidation is a no-op (the cookie is
/// authoritative); its only effect is to end the circuit if the cookie is dropped.
/// </summary>
public sealed class ServerAuthStateProvider(ILoggerFactory loggerFactory)
    : RevalidatingServerAuthenticationStateProvider(loggerFactory)
{
    protected override TimeSpan RevalidationInterval => TimeSpan.FromMinutes(30);

    protected override Task<bool> ValidateAuthenticationStateAsync(
        AuthenticationState authenticationState, CancellationToken cancellationToken)
        => Task.FromResult(true);
}
