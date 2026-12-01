using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Server;

namespace SoftwareDeployment.Server.Services;

/// <summary>
/// Supplies the authentication state to interactive Blazor Server circuits from the
/// login cookie captured at circuit start, and re-checks it against the database
/// every minute: a deactivated, re-roled or password-reset user loses an open
/// circuit, not only their next HTTP request.
/// </summary>
public sealed class ServerAuthStateProvider(ILoggerFactory loggerFactory, IServiceScopeFactory scopeFactory)
    : RevalidatingServerAuthenticationStateProvider(loggerFactory)
{
    protected override TimeSpan RevalidationInterval => TimeSpan.FromMinutes(1);

    protected override async Task<bool> ValidateAuthenticationStateAsync(
        AuthenticationState authenticationState, CancellationToken cancellationToken)
    {
        await using AsyncServiceScope scope = scopeFactory.CreateAsyncScope();
        UserService users = scope.ServiceProvider.GetRequiredService<UserService>();
        return await SessionValidator.IsValidAsync(authenticationState.User, users, cancellationToken);
    }
}
