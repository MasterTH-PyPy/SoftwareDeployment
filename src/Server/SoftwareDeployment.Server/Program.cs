using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;
using SoftwareDeployment.Server;
using SoftwareDeployment.Server.Api;
using SoftwareDeployment.Server.Components;
using SoftwareDeployment.Server.Data;
using SoftwareDeployment.Server.Services;

var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    // When hosted as a Windows Service the working dir is system32, so pin the
    // content root to the executable's folder.
    ContentRootPath = AppContext.BaseDirectory,
});

// Listen address/ports set in the server console. A separate file, because the
// installer replaces appsettings.json on every update.
builder.Configuration.AddJsonFile(
    Path.Combine(AppContext.BaseDirectory, SoftwareDeployment.Shared.DeploymentConstants.ServerBindingFile), optional: true);

// Run as a Windows Service when there is no console (installed mode).
builder.Host.UseWindowsService(o => o.ServiceName = SoftwareDeployment.Shared.DeploymentConstants.ServerServiceName);

builder.Services.Configure<ServerOptions>(builder.Configuration.GetSection(ServerOptions.SectionName));
var serverOptions = builder.Configuration.GetSection(ServerOptions.SectionName).Get<ServerOptions>()
                    ?? new ServerOptions();

// ---- data access -----------------------------------------------------------
string dbPath = serverOptions.ResolveDatabasePath(builder.Environment.ContentRootPath);
Directory.CreateDirectory(Path.GetDirectoryName(dbPath)!);

builder.Services.AddDbContextFactory<DeploymentDbContext>(o =>
    o.UseSqlite($"Data Source={dbPath};Cache=Shared"));
// A request-scoped context for the API pipeline, created from the same factory.
builder.Services.AddScoped<DeploymentDbContext>(sp =>
    sp.GetRequiredService<IDbContextFactory<DeploymentDbContext>>().CreateDbContext());

// ---- platform-specific services --------------------------------------------
if (OperatingSystem.IsWindows())
{
    builder.Services.AddSingleton<IDirectoryService, WindowsDirectoryService>();
    builder.Services.AddSingleton<ISecretProtector, WindowsSecretProtector>();
}
else
{
    builder.Services.AddSingleton<IDirectoryService, NullDirectoryService>();
    builder.Services.AddSingleton<ISecretProtector, PassthroughSecretProtector>();
}

builder.Services.AddSingleton<PackageStorage>();
builder.Services.AddSingleton<UploadSessionStore>();
builder.Services.Configure<ClientCertificateOptions>(builder.Configuration.GetSection(ClientCertificateOptions.SectionName));
builder.Services.AddSingleton<ClientCertificateValidator>();
var certOptions = builder.Configuration.GetSection(ClientCertificateOptions.SectionName).Get<ClientCertificateOptions>()
                  ?? new ClientCertificateOptions();
builder.Services.AddSingleton<BrandingService>();
builder.Services.AddSingleton<ServerTlsInfo>();
builder.Services.AddScoped<SettingsService>();
builder.Services.AddScoped<DeploymentService>();
builder.Services.AddScoped<AuditService>();
builder.Services.AddScoped<UserService>();
builder.Services.AddScoped<AdLoginService>();
builder.Services.AddScoped<GroupService>();

// Agent push / undeployment (remote install and removal of the agent itself).
builder.Services.AddSingleton<AgentPushQueue>();
builder.Services.AddSingleton<AgentPushService>();
builder.Services.AddSingleton<PushEnrollmentTokens>();
builder.Services.AddHostedService<AgentPushWorker>();
builder.Services.AddHostedService<AgentRemovalMonitor>();

builder.Services.AddSingleton<DatabaseBackup>();
builder.Services.AddHostedService<MaintenanceService>();
builder.Services.AddSingleton<NetworkFilter>();
builder.Services.AddHttpContextAccessor();

// ---- authentication (admin web interface) ----------------------------------
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(o =>
    {
        o.Cookie.Name = "SoftwareDeploy.Admin";
        o.Cookie.HttpOnly = true;
        o.Cookie.SecurePolicy = CookieSecurePolicy.Always; // TLS only
        o.Cookie.SameSite = SameSiteMode.Strict;
        o.LoginPath = "/account/login";
        o.LogoutPath = "/account/logout";
        o.ExpireTimeSpan = TimeSpan.FromHours(8);
        o.SlidingExpiration = true;

        // Re-check every cookie against the database: a deactivated user, a role
        // change or a password reset ends existing sessions immediately.
        o.Events.OnValidatePrincipal = async ctx =>
        {
            UserService users = ctx.HttpContext.RequestServices.GetRequiredService<UserService>();
            if (!await SessionValidator.IsValidAsync(ctx.Principal, users, ctx.HttpContext.RequestAborted))
            {
                ctx.RejectPrincipal();
                await ctx.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            }
        };
    });
builder.Services.AddAuthorization();

// ---- Blazor + API ----------------------------------------------------------
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents()
    // File uploads use the chunked HTTP endpoint (/admin-api/uploads), so the
    // circuit only needs room for normal UI messages (e.g. large custom CSS).
    .AddHubOptions(o => o.MaximumReceiveMessageSize = 1L * 1024 * 1024);

// Flow the login cookie's identity (and role) into interactive Blazor circuits so
// pages can scope what a user sees. Enables <AuthorizeView> and the cascading
// Task<AuthenticationState>.
builder.Services.AddCascadingAuthenticationState();
builder.Services.AddScoped<AuthenticationStateProvider, ServerAuthStateProvider>();

builder.WebHost.ConfigureKestrel(k =>
{
    k.Limits.MaxRequestBodySize = serverOptions.MaxUploadMegabytes * 1024 * 1024;

    // mTLS: which endpoint asks for a client certificate is set per endpoint in
    // appsettings ("ClientCertificateMode": "AllowCertificate", see docs). Kestrel
    // accepts any certificate at the handshake; ClientCertificateValidator decides
    // per request (chain, purpose, machine name, binding to the client).
    if (certOptions.Mode != ClientCertificateMode.Off)
        k.ConfigureHttpsDefaults(h => h.AllowAnyClientCertificate());
});

// Honour X-Forwarded-For/-Proto only from trusted proxies. By default that is
// loopback only; add a reverse proxy via "ForwardedHeaders:KnownProxies" (list of IPs).
builder.Services.Configure<ForwardedHeadersOptions>(o =>
{
    o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    foreach (string ip in builder.Configuration.GetSection("ForwardedHeaders:KnownProxies").Get<string[]>() ?? [])
        if (System.Net.IPAddress.TryParse(ip, out System.Net.IPAddress? addr))
            o.KnownProxies.Add(addr);
});

builder.Services.AddHsts(o =>
{
    o.MaxAge = TimeSpan.FromDays(365);
    o.IncludeSubDomains = true;
});

var app = builder.Build();

await DbInitializer.InitializeAsync(app);

if (certOptions.Mode != ClientCertificateMode.Off)
{
    bool anyEndpointAsks = builder.Configuration.GetSection("Kestrel:Endpoints").GetChildren()
        .Any(e => !string.IsNullOrEmpty(e["ClientCertificateMode"])
                  && !string.Equals(e["ClientCertificateMode"], "NoCertificate", StringComparison.OrdinalIgnoreCase));
    if (!anyEndpointAsks)
        app.Logger.LogWarning(
            "ClientCertificates:Mode ist {Mode}, aber kein Kestrel-Endpunkt fordert Client-Zertifikate an " +
            "(\"ClientCertificateMode\": \"AllowCertificate\"). Agents können so kein Zertifikat vorlegen.",
            certOptions.Mode);
}

// ---- middleware pipeline ----------------------------------------------------
app.UseForwardedHeaders();

// IP restriction (Einstellungen -> Zugriff). Directly after the forwarded headers, so it
// sees the real client address and nothing else runs for a blocked one.
app.Use(async (ctx, next) =>
{
    var filter = ctx.RequestServices.GetRequiredService<NetworkFilter>();
    if (!await filter.IsAllowedAsync(ctx.Connection.RemoteIpAddress, ctx.Connection.LocalIpAddress,
            clientApi: ctx.Request.Path.StartsWithSegments("/api"), ctx.RequestAborted))
    {
        app.Logger.LogWarning("Zugriff von {Ip} auf {Path} durch die IP-Beschränkung abgewiesen.",
            ctx.Connection.RemoteIpAddress, ctx.Request.Path);
        ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
        ctx.Response.ContentType = "text/plain; charset=utf-8";
        await ctx.Response.WriteAsync("Zugriff von dieser IP-Adresse ist nicht erlaubt.");
        return;
    }
    await next();
});

// Baseline security headers. The CSP forbids inline/external scripts (Blazor needs
// only 'self'), external images/fonts/styles (which also blocks data exfiltration
// via url() in custom CSS) and framing by other sites. Inline styles stay allowed
// for style attributes and the admin's custom CSS block.
app.Use(async (ctx, next) =>
{
    IHeaderDictionary h = ctx.Response.Headers;
    h["X-Content-Type-Options"] = "nosniff";
    h["X-Frame-Options"] = "SAMEORIGIN";
    h["Referrer-Policy"] = "same-origin";
    h["Permissions-Policy"] = "camera=(), microphone=(), geolocation=()";
    if (!app.Environment.IsDevelopment()) // dev tooling (browser refresh) injects inline script
    {
        h["Content-Security-Policy"] =
            "default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; " +
            "img-src 'self' data:; font-src 'self' data:; connect-src 'self'; frame-src 'self'; " +
            "frame-ancestors 'self'; form-action 'self'; base-uri 'self'; object-src 'none'";
    }
    await next();
});

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/error", createScopeForErrors: true);
    app.UseHsts();
}

app.UseHttpsRedirection();
app.UseStaticFiles();
app.UseRouting();
app.UseAuthentication();
app.UseAuthorization();

// Gate the admin web interface: anything that is not the client API, the login
// endpoints, the Blazor framework scripts or a static asset requires a logged-in
// admin. The client API authenticates itself with its own header credentials.
// The SignalR circuit endpoint (/_blazor) is NOT public: the login page is static
// SSR and needs no circuit, so anonymous users cannot open circuits (and push
// large hub messages) at all.
app.Use(async (ctx, next) =>
{
    PathString p = ctx.Request.Path;
    bool isPublic =
        p.StartsWithSegments("/api") ||
        p.StartsWithSegments("/account") ||
        p.StartsWithSegments("/_framework") ||
        p.StartsWithSegments("/_content") ||
        p.StartsWithSegments("/css") ||
        p.StartsWithSegments("/js") ||
        p.StartsWithSegments("/img") ||
        p == "/favicon.ico" ||
        p == "/error";

    if (!isPublic && ctx.User.Identity?.IsAuthenticated != true)
    {
        string returnUrl = Uri.EscapeDataString(p + ctx.Request.QueryString);
        ctx.Response.Redirect($"/account/login?returnUrl={returnUrl}");
        return;
    }

    // Authenticated users (SuperAdmin and GroupAdmin) are let through; per-page
    // [Authorize] attributes and per-record scoping decide what each role may see.
    await next();
});

app.UseAntiforgery();

app.MapClientApi();          // /api/v1/* — header-authenticated clients
app.MapAccountEndpoints();   // /account/login (POST), /account/logout
app.MapUploadEndpoints();    // /admin-api/uploads — chunked, resumable payload uploads
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.Run();
