using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using SoftwareDeployment.Server.Services;

namespace SoftwareDeployment.Server.Api;

/// <summary>Form-post endpoints backing the login page. Kept out of Blazor so the
/// cookie is written on a normal HTTP response.</summary>
public static class AccountEndpoints
{
    public const string AdminRole = "Administrator";

    public static void MapAccountEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/account");

        // Note: /account/login is the Blazor page (renders the form), so the POST
        // handler lives on a distinct path to avoid an ambiguous endpoint match.
        group.MapPost("/authenticate", LoginAsync).DisableAntiforgery();
        group.MapPost("/set-initial-password", SetInitialPasswordAsync).DisableAntiforgery();
        group.MapGet("/logout", LogoutAsync);
        group.MapPost("/logout", LogoutAsync);
    }

    private static async Task<IResult> LoginAsync(HttpContext http, SettingsService settings, AuditService audit)
    {
        string source = http.Connection.RemoteIpAddress?.ToString() ?? "unknown";

        if (LoginThrottle.IsLocked(source, out TimeSpan remaining))
        {
            await audit.LogAsync("Anmeldung gesperrt", null, $"Zu viele Fehlversuche, Sperre aktiv", source);
            return Results.Redirect($"/account/login?error=locked&min={Math.Ceiling(remaining.TotalMinutes)}");
        }

        IFormCollection form = await http.Request.ReadFormAsync();
        string password = form["password"].ToString();
        string returnUrl = SafeReturnUrl(form["returnUrl"].ToString());

        if (!await settings.VerifyAdminPasswordAsync(password))
        {
            LoginThrottle.RegisterFailure(source);
            await audit.LogAsync("Anmeldung fehlgeschlagen", null, "Falsches Kennwort", source);
            return Results.Redirect("/account/login?error=1&returnUrl=" + Uri.EscapeDataString(returnUrl));
        }

        LoginThrottle.Reset(source);
        await SignInAsync(http);
        await audit.LogAsync("Anmeldung erfolgreich", null, null, source);
        return Results.Redirect(returnUrl);
    }

    private static async Task<IResult> SetInitialPasswordAsync(HttpContext http, SettingsService settings, AuditService audit)
    {
        // Only valid during first run, before any password exists.
        if (await settings.HasAdminPasswordAsync())
            return Results.Redirect("/account/login");

        IFormCollection form = await http.Request.ReadFormAsync();
        string password = form["password"].ToString();
        string confirm = form["confirm"].ToString();

        if (password.Length < 10 || password != confirm)
            return Results.Redirect("/account/login?error=2");

        await settings.SetAdminPasswordAsync(password);
        await SignInAsync(http);
        await audit.LogAsync("Admin-Kennwort initial gesetzt", null, null,
            http.Connection.RemoteIpAddress?.ToString() ?? "unknown");
        return Results.Redirect("/");
    }

    // Takes only HttpContext, so it binds as a RequestDelegate (the return value
    // would be discarded). Write the redirect directly instead of returning IResult.
    private static async Task LogoutAsync(HttpContext http)
    {
        await http.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        http.Response.Redirect("/account/login");
    }

    private static Task SignInAsync(HttpContext http)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.Name, "Administrator"),
            new(ClaimTypes.Role, AdminRole),
        };
        var identity = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);
        return http.SignInAsync(
            CookieAuthenticationDefaults.AuthenticationScheme,
            new ClaimsPrincipal(identity),
            new AuthenticationProperties { IsPersistent = true });
    }

    /// <summary>Prevent open redirects: only allow local, single-slash paths.</summary>
    private static string SafeReturnUrl(string? returnUrl)
    {
        if (string.IsNullOrWhiteSpace(returnUrl)) return "/";
        if (!returnUrl.StartsWith('/') || returnUrl.StartsWith("//")) return "/";
        return returnUrl;
    }
}
