using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SoftwareDeployment.Server;
using SoftwareDeployment.Server.Api;
using SoftwareDeployment.Server.Data;
using SoftwareDeployment.Server.Services;
using SoftwareDeployment.Shared;
using SoftwareDeployment.Shared.Contracts;
using Xunit;

namespace SoftwareDeployment.Tests;

/// <summary>The agent API over HTTP against a real SQLite database.</summary>
public sealed class ClientApiTests : IAsyncLifetime
{
    private sealed class FakeDirectory : IDirectoryService
    {
        public string[]? Sids { get; set; } = [];
        public bool IsAvailable => true;
        public DomainInfo GetDomainInfo() => new(true, "test", null, null);
        public IReadOnlyList<DirectoryPrincipal> Search(AssignmentTargetType kind, string? filter, int max) => [];
        public IReadOnlyList<DirectoryComputer> ListComputers(string? filter, int max) => [];
        public bool ValidateCredentials(string username, string password) => false;
        public bool IsUserInGroup(string username, string group) => false;
        public IReadOnlyCollection<string>? GetEffectiveSids(string machine, string? user) => Sids;
    }

    private readonly string _dir = Directory.CreateTempSubdirectory("sdserver").FullName;
    private readonly FakeDirectory _ad = new();
    private WebApplication _app = null!;
    private HttpClient _http = null!;
    private Guid _clientId;

    public async Task InitializeAsync()
    {
        WebApplicationBuilder b = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = _dir });
        b.WebHost.UseTestServer();
        b.Services.Configure<ServerOptions>(o => o.DataDirectory = _dir);
        string cs = $"Data Source={Path.Combine(_dir, "deployment.db")};Pooling=False";
        b.Services.AddDbContextFactory<DeploymentDbContext>(o => o.UseSqlite(cs));
        b.Services.AddScoped(sp => sp.GetRequiredService<IDbContextFactory<DeploymentDbContext>>().CreateDbContext());
        b.Services.AddSingleton<IDirectoryService>(_ad);
        b.Services.AddSingleton<ISecretProtector, PassthroughSecretProtector>();
        b.Services.AddSingleton<PackageStorage>();
        b.Services.AddSingleton<BrandingService>();
        b.Services.AddSingleton<ClientCertificateValidator>();
        b.Services.AddSingleton<PushEnrollmentTokens>();
        b.Services.AddSingleton<DatabaseBackup>();
        b.Services.AddSingleton<NetworkFilter>();
        b.Services.AddSingleton<MaintenanceService>();
        b.Services.AddScoped<SettingsService>();
        b.Services.AddScoped<DeploymentService>();
        b.Services.AddScoped<AuditService>();
        _app = b.Build();
        _app.MapClientApi();

        string key;
        using (IServiceScope scope = _app.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<DeploymentDbContext>().Database.EnsureCreatedAsync();
            key = await scope.ServiceProvider.GetRequiredService<SettingsService>().GetEnrollmentKeyAsync();
        }
        await _app.StartAsync();

        _http = _app.GetTestClient();
        HttpResponseMessage resp = await _http.PostAsJsonAsync(ApiRoutes.Register,
            new ClientRegistrationRequest { MachineName = "PC1", Domain = "TEST", EnrollmentKey = key });
        resp.EnsureSuccessStatusCode();
        ClientRegistrationResponse reg = (await resp.Content.ReadFromJsonAsync<ClientRegistrationResponse>())!;
        _clientId = reg.ClientId;
        _http.DefaultRequestHeaders.Add(ApiRoutes.ClientIdHeader, reg.ClientId.ToString());
        _http.DefaultRequestHeaders.Add(ApiRoutes.ApiKeyHeader, reg.ApiKey);
        await WithDb(async db => (await db.Clients.SingleAsync()).Status = ClientApprovalStatus.Approved);
    }

    public async Task DisposeAsync()
    {
        await _app.DisposeAsync();
        try { Directory.Delete(_dir, recursive: true); } catch { /* temp data */ }
    }

    private async Task WithDb(Func<DeploymentDbContext, Task> action)
    {
        await using DeploymentDbContext db = await _app.Services
            .GetRequiredService<IDbContextFactory<DeploymentDbContext>>().CreateDbContextAsync();
        await action(db);
        await db.SaveChangesAsync();
    }

    private async Task<int> AddPackage(string name, bool optional)
    {
        StoredPayload stored = await _app.Services.GetRequiredService<PackageStorage>().SaveTextAsync("echo " + name);
        var p = new PackageEntity
        {
            Name = name, IsEnabled = true, IsOptional = optional, ApprovalStatus = PackageApprovalStatus.Approved,
            Versions =
            {
                new PackageVersionEntity
                {
                    Version = "1.0", IsCurrent = true, InstallerType = InstallerType.Bat, CommandFileName = "setup.cmd",
                    PayloadFileName = "setup.cmd", PayloadStoredName = stored.StoredName,
                    PayloadSha256 = stored.Sha256, PayloadSize = stored.Size,
                },
            },
        };
        await WithDb(db => { db.Packages.Add(p); return Task.CompletedTask; });
        return p.Id;
    }

    private Task Assign(int packageId, AssignmentTargetType type, string sid, bool exclude = false)
        => WithDb(db =>
        {
            db.Assignments.Add(new AssignmentEntity
            { PackageId = packageId, TargetType = type, TargetSid = sid, TargetName = sid, IsExclusion = exclude });
            return Task.CompletedTask;
        });

    private async Task<PollResponse> Poll(params int[] requested)
    {
        HttpResponseMessage r = await _http.PostAsJsonAsync(ApiRoutes.Poll,
            new PollRequest { AgentVersion = "0.4.1.0", RequestedOptionalPackageIds = requested.ToList() });
        r.EnsureSuccessStatusCode();
        return (await r.Content.ReadFromJsonAsync<PollResponse>())!;
    }

    [Fact]
    public async Task Optional_package_can_be_requested_downloaded_and_reported()
    {
        int id = await AddPackage("App", optional: true);

        PollResponse offered = await Poll();
        Assert.Contains(offered.OptionalPackages, o => o.PackageId == id);
        Assert.Empty(offered.Tasks); // offered, not pushed

        PollResponse requested = await Poll(id);
        Assert.Equal(id, Assert.Single(requested.Tasks).PackageId);

        Assert.Equal("echo App", await _http.GetStringAsync(ApiRoutes.Download(id, "1.0")));

        (await _http.PostAsJsonAsync(ApiRoutes.Report, new InstallReportRequest
        {
            Results = [new InstallResultDto { PackageId = id, Version = "1.0", Status = InstallResultStatus.Success }],
        })).EnsureSuccessStatusCode();
        await WithDb(async db => Assert.Equal("1.0", (await db.ClientPackageStates.SingleAsync()).InstalledVersion));
    }

    [Fact]
    public async Task Unassigned_package_stays_forbidden()
    {
        int id = await AddPackage("Geheim", optional: false);
        Assert.Equal(HttpStatusCode.Forbidden, (await _http.GetAsync(ApiRoutes.Download(id, "1.0"))).StatusCode);
    }

    [Fact]
    public async Task Debug_access_needs_an_unlocked_client()
    {
        int id = await AddPackage("Geheim", optional: false);
        string[] urls = [ApiRoutes.DebugCatalog, ApiRoutes.DebugTask(id, "1.0"), ApiRoutes.DebugPayload(id, "1.0")];

        foreach (string url in urls)
            Assert.Equal(HttpStatusCode.Forbidden, (await _http.GetAsync(url)).StatusCode);

        await WithDb(async db => (await db.Clients.SingleAsync()).DebugAllowedUntilUtc = DateTime.UtcNow.AddHours(1));
        foreach (string url in urls)
            Assert.Equal(HttpStatusCode.OK, (await _http.GetAsync(url)).StatusCode);

        await WithDb(async db => (await db.Clients.SingleAsync()).DebugAllowedUntilUtc = DateTime.UtcNow.AddSeconds(-1));
        Assert.Equal(HttpStatusCode.Forbidden, (await _http.GetAsync(urls[0])).StatusCode);
    }

    [Fact]
    public async Task Group_exclusion_holds_while_AD_is_down()
    {
        int id = await AddPackage("App", optional: false);
        await Assign(id, AssignmentTargetType.Client, _clientId.ToString());
        await Assign(id, AssignmentTargetType.Group, "S-1-5-21-1", exclude: true);

        // AD never reachable so far: membership unknown, so nothing is delivered.
        _ad.Sids = null;
        Assert.Empty((await Poll()).Tasks);
        Assert.Equal(HttpStatusCode.Forbidden, (await _http.GetAsync(ApiRoutes.Download(id, "1.0"))).StatusCode);

        // Known member, then AD fails: the last known groups still count.
        _ad.Sids = ["S-1-5-21-1"];
        Assert.Empty((await Poll()).Tasks);
        _ad.Sids = null;
        Assert.Empty((await Poll()).Tasks);

        // Really no longer a member.
        _ad.Sids = [];
        Assert.Single((await Poll()).Tasks);
    }

    [Fact]
    public async Task Maintenance_backs_up_and_removes_old_logs()
    {
        await WithDb(db =>
        {
            foreach (int days in new[] { 1, 179, 181, 400 })
                db.InstallLogs.Add(new InstallLogEntity
                { ClientId = _clientId, PackageName = "p", Version = "1", ReportedAtUtc = DateTime.UtcNow.AddDays(-days) });
            return Task.CompletedTask;
        });

        await _app.Services.GetRequiredService<MaintenanceService>().RunAsync(DateTime.UtcNow, default);

        await WithDb(async db => Assert.Equal(2, await db.InstallLogs.CountAsync()));
        BackupFile backup = Assert.Single(_app.Services.GetRequiredService<DatabaseBackup>().List());
        var options = new DbContextOptionsBuilder<DeploymentDbContext>().UseSqlite($"Data Source={backup.Path};Pooling=False").Options;
        await using var copy = new DeploymentDbContext(options);
        Assert.Equal(4, await copy.InstallLogs.CountAsync()); // taken before deleting
    }

    [Fact]
    public async Task Ip_filter_uses_separate_lists_and_never_blocks_the_server_itself()
    {
        var filter = _app.Services.GetRequiredService<NetworkFilter>();
        IPAddress office = IPAddress.Parse("10.1.2.3"), other = IPAddress.Parse("192.168.0.9"), server = IPAddress.Parse("10.9.9.9");
        Assert.True(await filter.IsAllowedAsync(other, server, clientApi: false));

        await WithDb(async db => (await db.Settings.SingleAsync()).AllowedAdminNetworks = "10.1.0.0/16");
        filter.Invalidate();
        Assert.True(await filter.IsAllowedAsync(office, server, clientApi: false));
        Assert.True(await filter.IsAllowedAsync(office.MapToIPv6(), server, clientApi: false));
        Assert.False(await filter.IsAllowedAsync(other, server, clientApi: false));
        Assert.True(await filter.IsAllowedAsync(other, server, clientApi: true));
        Assert.True(await filter.IsAllowedAsync(IPAddress.Loopback, server, clientApi: false));
        Assert.True(await filter.IsAllowedAsync(server, server, clientApi: false));
    }

    [Theory]
    [InlineData("10.0.0.0/8", "10.255.1.1", true)]
    [InlineData("10.0.0.0/8", "11.0.0.1", false)]
    [InlineData("172.16.0.0/12", "172.31.255.255", true)]
    [InlineData("172.16.0.0/12", "172.32.0.1", false)]
    [InlineData("10.1.2.3", "10.1.2.3", true)]
    [InlineData("10.1.2.3", "10.1.2.4", false)]
    [InlineData("0.0.0.0/0", "8.8.8.8", true)]
    [InlineData("fd00::/8", "fd12::1", true)]
    [InlineData("fd00::/8", "10.0.0.1", false)]
    public void Ip_ranges(string range, string address, bool expected)
    {
        Assert.True(IpRange.TryParse(range, out IpRange? r));
        Assert.Equal(expected, r!.Contains(IPAddress.Parse(address)));
    }

    [Theory]
    [InlineData("10.1")]
    [InlineData("10.0.0.0/33")]
    [InlineData("10.0.0.0/-1")]
    [InlineData("pc01")]
    public void Invalid_ip_ranges(string text) => Assert.False(IpRange.TryParse(text, out _));
}
