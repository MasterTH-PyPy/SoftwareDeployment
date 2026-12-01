using System.Net;
using System.Security.Claims;
using Microsoft.AspNetCore.Antiforgery;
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
        // The forms are read manually, so the antiforgery token is validated
        // explicitly in each handler (see ValidateAntiforgeryAsync).
        group.MapPost("/authenticate", LoginAsync).DisableAntiforgery();
        group.MapPost("/set-initial-password", SetInitialPasswordAsync).DisableAntiforgery();
        group.MapPost("/password", ChangeOwnPasswordAsync).DisableAntiforgery();
        group.MapGet("/logout", LogoutAsync);
        group.MapPost("/logout", LogoutAsync);
    }

    /// <summary>Lets the signed-in user change their own password (verifies the old one).</summary>
    private static async Task<IResult> ChangeOwnPasswordAsync(
        HttpContext http, UserService users, AuditService audit, IAntiforgery antiforgery)
    {
        if (http.User.Identity?.IsAuthenticated != true)
            return Results.Redirect("/account/login");

        if (!await ValidateAntiforgeryAsync(http, antiforgery))
            return Results.Redirect("/settings?pw=error");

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

        await users.SetPasswordAsync(uid, newPw); // rotates the security stamp

        // The stamp change ends all other sessions; re-issue the cookie for this one.
        AppUserEntity? updated = await users.GetAsync(uid);
        if (updated is not null) await SignInAsync(http, updated);
        await audit.LogAsync("Eigenes Kennwort geändert", me.Username, "Andere Sitzungen beendet", me.Username);
        return Results.Redirect("/settings?pw=ok");
    }

    private static async Task<IResult> LoginAsync(
        HttpContext http, UserService users, AdLoginService adLogin, AuditService audit, IAntiforgery antiforgery)
    {
        string source = http.Connection.RemoteIpAddress?.ToString() ?? "unknown";

        if (!await ValidateAntiforgeryAsync(http, antiforgery))
            return Results.Redirect("/account/login?error=csrf");

        IFormCollection form = await http.Request.ReadFormAsync();
        string username = form["username"].ToString();
        string password = form["password"].ToString();
        string returnUrl = SafeReturnUrl(form["returnUrl"].ToString());
        string userKey = UserService.Normalize(username);

        // Checked before AD is contacted, so brute force cannot lock the AD account.
        if (LoginThrottle.IsLocked(source, userKey, out TimeSpan remaining))
        {
            await audit.LogAsync("Anmeldung gesperrt", userKey, "Zu viele Fehlversuche, Sperre aktiv", source);
            return Results.Redirect($"/account/login?error=locked&min={Math.Ceiling(remaining.TotalMinutes)}");
        }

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
            LoginThrottle.RegisterFailure(source, userKey);
            await audit.LogAsync("Anmeldung fehlgeschlagen", UserService.Normalize(username),
                "Falscher Benutzername oder Kennwort, oder nicht berechtigt/deaktiviert", source);
            return Results.Redirect("/account/login?error=1&returnUrl=" + Uri.EscapeDataString(returnUrl));
        }

        LoginThrottle.Reset(source, userKey);
        await users.StampLoginAsync(user!.Id);
        await SignInAsync(http, user);
        await audit.LogAsync("Anmeldung erfolgreich", null, user.Role.ToString(), user.Username);
        return Results.Redirect(returnUrl);
    }

    private static async Task<IResult> SetInitialPasswordAsync(
        HttpContext http, UserService users, AuditService audit, IAntiforgery antiforgery)
    {
        // Only valid during first run, before any account exists.
        if (await users.AnyUsersAsync())
            return Results.Redirect("/account/login");

        // Only from the server itself: otherwise anyone who reaches the port before
        // the admin does could claim the SuperAdmin account. Remote setups use the
        // server console instead.
        if (!IsLocalRequest(http))
        {
            await audit.LogAsync("Ersteinrichtung abgelehnt", null, "Nicht lokal aufgerufen",
                http.Connection.RemoteIpAddress?.ToString() ?? "unknown");
            return Results.Redirect("/account/login");
        }

        if (!await ValidateAntiforgeryAsync(http, antiforgery))
            return Results.Redirect("/account/login?error=2");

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
        if (http.User.Identity?.IsAuthenticated == true)
        {
            AuditService audit = http.RequestServices.GetRequiredService<AuditService>();
            await audit.LogAsync("Abmeldung", null, null, http.User.Identity.Name ?? "?");
        }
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
            new(SessionValidator.SecurityStampClaim, user.SecurityStamp ?? string.Empty),
        };
        var identity = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);
        return http.SignInAsync(
            CookieAuthenticationDefaults.AuthenticationScheme,
            new ClaimsPrincipal(identity),
            new AuthenticationProperties { IsPersistent = true });
    }

    /// <summary>True if the request comes from the server machine itself (loopback).</summary>
    public static bool IsLocalRequest(HttpContext http)
    {
        IPAddress? remote = http.Connection.RemoteIpAddress;
        return remote is not null && IPAddress.IsLoopback(remote);
    }

    private static async Task<bool> ValidateAntiforgeryAsync(HttpContext http, IAntiforgery antiforgery)
    {
        try
        {
            await antiforgery.ValidateRequestAsync(http);
            return true;
        }
        catch (AntiforgeryValidationException)
        {
            return false;
        }
    }

    /// <summary>Prevent open redirects: only allow local, single-slash paths.</summary>
    private static string SafeReturnUrl(string? returnUrl)
    {
        if (string.IsNullOrWhiteSpace(returnUrl)) return "/";
        if (!returnUrl.StartsWith('/') || returnUrl.StartsWith("//")) return "/";
        return returnUrl;
    }
}
