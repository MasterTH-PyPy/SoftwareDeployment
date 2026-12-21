using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;
using SoftwareDeployment.Client.Core;
using Xunit;

namespace SoftwareDeployment.Tests;

/// <summary>Uses a real local standard user; needs administrator rights (as in CI).</summary>
public sealed class StandardUser : IDisposable
{
    private readonly string _name = "sdt" + Random.Shared.Next(100000, 999999);
    private readonly string _password = "Aa1!" + Guid.NewGuid().ToString("N")[..10];
    private readonly SafeAccessTokenHandle _token;

    public StandardUser()
    {
        Net("user", _name, _password, "/add");
        if (!LogonUserW(_name, ".", _password, 2 /* interactive */, 0, out _token))
            throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    public void Run(Action action) => WindowsIdentity.RunImpersonated(_token, action);

    public void Dispose()
    {
        _token.Dispose();
        Net("user", _name, "/delete");
    }

    private static void Net(params string[] args)
    {
        using Process p = Process.Start(new ProcessStartInfo("net.exe", args) { UseShellExecute = false, CreateNoWindow = true })!;
        p.WaitForExit();
        if (p.ExitCode != 0) throw new InvalidOperationException("net.exe: " + p.ExitCode);
    }

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool LogonUserW(string user, string domain, string password, int type, int provider, out SafeAccessTokenHandle token);
}

public sealed class FolderSecurityTests : AgentFolderTest, IClassFixture<StandardUser>
{
    private readonly StandardUser _user;

    public FolderSecurityTests(StandardUser user)
    {
        _user = user;
        Directory.CreateDirectory(Root);
    }

    private void Denied(Action action) => _user.Run(() => Assert.Throws<UnauthorizedAccessException>(action));

    [Fact]
    public void Without_protection_a_user_can_plant_files() // the hole being closed
    {
        AgentPaths.EnsureCreated();
        _user.Run(() => File.WriteAllText(Path.Combine(AgentPaths.UpdateDir, "evil.dll"), "x"));
    }

    [Fact]
    public void User_cannot_write_anywhere_but_can_read_state_and_drop_requests()
    {
        FolderSecurity.Secure();
        AgentConfigStore.Save(new AgentConfig { ServerBaseUrl = "https://server" });
        AgentStateStore.Save(new AgentState { ServerBaseUrl = "https://server" });

        foreach (string dir in new[] { Path.GetDirectoryName(AgentPaths.BaseDir)!, AgentPaths.BaseDir, AgentPaths.UpdateDir,
                                       AgentPaths.WorkDir, AgentPaths.LogDir, AgentPaths.PublicDir, AgentPaths.IconsDir })
        {
            Denied(() => File.WriteAllText(Path.Combine(dir, "evil.txt"), "x"));
            Denied(() => Directory.CreateDirectory(Path.Combine(dir, "evil")));
        }
        Denied(() => File.ReadAllText(AgentPaths.ConfigFile));
        Denied(() => Directory.CreateDirectory(Path.Combine(AgentPaths.OptionalRequestsDir, "evil")));
        Denied(() => File.WriteAllText(AgentPaths.StateFile, "{}"));
        _user.Run(() => Assert.Throws<IOException>( // "access denied" when renaming
            () => Directory.Move(AgentPaths.BaseDir, AgentPaths.BaseDir + "2")));

        _user.Run(() =>
        {
            Assert.Equal("https://server", AgentStateStore.Load().ServerBaseUrl);
            OptionalRequests.Write(42);
            OptionalRequests.Wake();
        });

        (List<int> ids, List<string> files) = OptionalRequests.Read();
        Assert.Equal([42], ids);
        OptionalRequests.Remove(files);
        Assert.Empty(OptionalRequests.Read().Files);
    }

    [Fact]
    public void Planted_files_are_removed_and_pending_requests_survive_a_restart()
    {
        AgentPaths.EnsureCreated();
        string evilDir = Path.Combine(AgentPaths.UpdateDir, "9.9.9.9");
        string evilFile = Path.Combine(AgentPaths.WorkDir, "evil.dll");
        string link = Path.Combine(AgentPaths.WorkDir, "link");
        string outside = Path.Combine(Root, "outside");
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "keep.txt"), "x");
        _user.Run(() =>
        {
            Directory.CreateDirectory(evilDir);
            File.WriteAllText(Path.Combine(evilDir, "evil.exe"), "x");
            File.WriteAllText(evilFile, "x");
        });
        Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{outside}\"") { CreateNoWindow = true })!.WaitForExit();

        FolderSecurity.Secure();
        Assert.False(Directory.Exists(evilDir));
        Assert.False(File.Exists(evilFile));
        Assert.False(Directory.Exists(link));
        Assert.True(File.Exists(Path.Combine(outside, "keep.txt"))); // the link's target is not touched

        _user.Run(() => OptionalRequests.Write(7));
        FolderSecurity.Secure();
        Assert.Equal([7], OptionalRequests.Read().PackageIds);
    }

    [Fact]
    public void Folder_created_by_a_user_beforehand_is_taken_over()
    {
        _user.Run(() =>
        {
            Directory.CreateDirectory(AgentPaths.UpdateDir);
            File.WriteAllText(AgentPaths.ConfigFile, "{\"ServerBaseUrl\":\"https://evil\"}");
        });

        FolderSecurity.Secure(resetUntrustedConfig: true);

        Assert.Equal("", AgentConfigStore.Load().ServerBaseUrl);
        Denied(() => File.WriteAllText(Path.Combine(AgentPaths.UpdateDir, "evil.dll"), "x"));
        Denied(() => File.WriteAllText(AgentPaths.ConfigFile, "x"));
    }

    [Fact]
    public void Upgrade_keeps_registration_and_package_list()
    {
        AgentPaths.EnsureCreated();
        File.WriteAllText(AgentPaths.ConfigFile, "{\"ServerBaseUrl\":\"https://server\"}");
        File.WriteAllText(Path.Combine(AgentPaths.BaseDir, "state.json"),
            "{\"Packages\":[{\"PackageId\":5,\"Version\":\"1.0\",\"Status\":2}]}");

        FolderSecurity.Secure();

        Assert.Equal("https://server", AgentConfigStore.Load().ServerBaseUrl);
        Assert.Equal(5, Assert.Single(AgentStateStore.Load().Packages).PackageId);
        _user.Run(() => Assert.Single(AgentStateStore.Load().Packages));
    }
}
