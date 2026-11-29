using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using SoftwareDeployment.Server.Data;
using SoftwareDeployment.Server.Services;
using SoftwareDeployment.Shared;

namespace SoftwareDeployment.Server.Api;

/// <summary>Form-post endpoints backing the login page. Kept out of Blazor so the
/// cookie is written on a normal HTTP response.</summary>
public static class AccountEndpoints
{
    /// <summary>Custom claim carrying the numeric user id (for group scoping).</summary>
    public const string UserIdClaim = "sd:uid";

    public static void MapAccountEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/account");

        // Note: /account/login is the Blazor page (renders the form), so the POST
        // handler lives on a distinct path to avoid an ambiguous endpoint match.
        group.MapPost("/authenticate", LoginAsync).DisableAntiforgery();
        group.MapPost("/set-initial-password", SetInitialPasswordAsync).DisableAntiforgery();
        group.MapPost("/password", ChangeOwnPasswordAsync).DisableAntiforgery();
        group.MapGet("/logout", LogoutAsync);
        group.MapPost("/logout", LogoutAsync);
    }

    /// <summary>Lets the signed-in user change their own password (verifies the old one).</summary>
    private static async Task<IResult> ChangeOwnPasswordAsync(HttpContext http, UserService users, AuditService audit)
    {
        if (http.User.Identity?.IsAuthenticated != true)
            return Results.Redirect("/account/login");

        if (!int.TryParse(http.User.FindFirst(UserIdClaim)?.Value, out int uid))
            return Results.Redirect("/settings?pw=error");

        IFormCollection form = await http.Request.ReadFormAsync();
        string oldPw = form["old"].ToString();
        string newPw = form["new"].ToString();
        string confirm = form["confirm"].ToString();

        AppUserEntity? me = await users.GetAsync(uid);
        if (me is null) return Results.Redirect("/account/login");

        if (newPw.Length < 10 || newPw != confirm)
            return Results.Redirect("/settings?pw=invalid");

        if (!await users.CheckPasswordAsync(uid, oldPw))
            return Results.Redirect("/settings?pw=wrong");

        await users.SetPasswordAsync(uid, newPw);
        await audit.LogAsync("Eigenes Kennwort geändert", me.Username, null, me.Username);
        return Results.Redirect("/settings?pw=ok");
    }

    private static async Task<IResult> LoginAsync(
        HttpContext http, UserService users, AdLoginService adLogin, AuditService audit)
    {
        string source = http.Connection.RemoteIpAddress?.ToString() ?? "unknown";

        if (LoginThrottle.IsLocked(source, out TimeSpan remaining))
        {
            await audit.LogAsync("Anmeldung gesperrt", null, "Zu viele Fehlversuche, Sperre aktiv", source);
            return Results.Redirect($"/account/login?error=locked&min={Math.Ceiling(remaining.TotalMinutes)}");
        }

        IFormCollection form = await http.Request.ReadFormAsync();
        string username = form["username"].ToString();
        string password = form["password"].ToString();
        string returnUrl = SafeReturnUrl(form["returnUrl"].ToString());

        AppUserEntity? user = await users.FindByNameAsync(username);
        bool ok = false;

        if (user is not null && user.AuthSource == AuthSource.Local)
        {
            // Local account (incl. break-glass admin): local hash only, no AD fallback.
            ok = user.IsActive && await users.CheckPasswordAsync(user.Id, password);
        }
        else
        {
            // Existing AD account, or an unknown user who may be an AD admin: validate
            // against AD, (re-)resolve the role and provision/refresh the shadow account.
            AppUserEntity? adUser = await adLogin.TryLoginAsync(username, password);
            if (adUser is not null && adUser.IsActive)
            {
                user = adUser;
                ok = true;
            }
        }

        if (!ok)
        {
            LoginThrottle.RegisterFailure(source);
            await audit.LogAsync("Anmeldung fehlgeschlagen", UserService.Normalize(username),
                "Falscher Benutzername oder Kennwort, oder nicht berechtigt/deaktiviert", source);
            return Results.Redirect("/account/login?error=1&returnUrl=" + Uri.EscapeDataString(returnUrl));
        }

        LoginThrottle.Reset(source);
        await users.StampLoginAsync(user!.Id);
        await SignInAsync(http, user);
        await audit.LogAsync("Anmeldung erfolgreich", null, user.Role.ToString(), user.Username);
        return Results.Redirect(returnUrl);
    }

    private static async Task<IResult> SetInitialPasswordAsync(HttpContext http, UserService users, AuditService audit)
    {
        // Only valid during first run, before any account exists.
        if (await users.AnyUsersAsync())
            return Results.Redirect("/account/login");

        IFormCollection form = await http.Request.ReadFormAsync();
        string password = form["password"].ToString();
        string confirm = form["confirm"].ToString();

        if (password.Length < 10 || password != confirm)
            return Results.Redirect("/account/login?error=2");

        // The first account is the built-in "admin" SuperAdmin.
        AppUserEntity? admin = await users.CreateAsync(
            UserService.BuiltInAdmin, "Administrator", password, UserRole.SuperAdmin);
        if (admin is null) return Results.Redirect("/account/login");
        await users.MarkBuiltInAsync(admin.Id);

        admin = await users.FindByNameAsync(UserService.BuiltInAdmin) ?? admin;
        await SignInAsync(http, admin);
        await audit.LogAsync("Erstes Administrator-Konto angelegt", admin.Username, null,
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

    private static Task SignInAsync(HttpContext http, AppUserEntity user)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.Name, string.IsNullOrWhiteSpace(user.DisplayName) ? user.Username : user.DisplayName),
            new(ClaimTypes.Role, user.Role.ToString()),
            new(UserIdClaim, user.Id.ToString()),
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
