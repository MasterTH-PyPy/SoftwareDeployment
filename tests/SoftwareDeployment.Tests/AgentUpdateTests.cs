using System.Diagnostics;
using System.Net;
using SoftwareDeployment.Client.Core;
using SoftwareDeployment.Shared.Contracts;
using Xunit;

namespace SoftwareDeployment.Tests;

public sealed class UpdateApplierTests : IDisposable
{
    private sealed class FakeService(bool healthy) : IAgentServiceControl
    {
        public int Starts;
        public bool Running = true;
        public void Stop() => Running = false;
        public void Start() { Starts++; Running = true; }
        public bool IsRunning() => healthy && Running;
    }

    private readonly string _dir = Directory.CreateTempSubdirectory("sdupdate").FullName;
    private string Install => Path.Combine(_dir, "install");
    private string New => Path.Combine(_dir, "new");

    public UpdateApplierTests()
    {
        Directory.CreateDirectory(Path.Combine(Install, "sub"));
        Directory.CreateDirectory(Path.Combine(New, "sub"));
        foreach (string f in new[] { "a.dll", @"sub\b.dll" })
        {
            File.WriteAllText(Path.Combine(Install, f), "old");
            File.WriteAllText(Path.Combine(New, f), "new");
        }
        File.WriteAllText(Path.Combine(Install, "unins000.exe"), "keep");
        File.WriteAllText(Path.Combine(New, "added.dll"), "new");
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { /* temp data */ }
    }

    private string Read(string f) => File.ReadAllText(Path.Combine(Install, f));

    [Fact]
    public void Replaces_all_files()
    {
        var svc = new FakeService(healthy: true);
        Assert.Null(UpdateApplier.Apply(New, Install, svc, TimeSpan.Zero, _ => { }));
        Assert.Equal(("new", "new", "new", "keep"), (Read("a.dll"), Read(@"sub\b.dll"), Read("added.dll"), Read("unins000.exe")));
        Assert.True(svc.Running);
        Assert.Empty(Directory.GetDirectories(Install, UpdateApplier.BackupPrefix + "*"));
    }

    [Fact]
    public void Restores_the_old_version_if_the_new_service_does_not_stay_up()
    {
        var svc = new FakeService(healthy: false);
        Assert.NotNull(UpdateApplier.Apply(New, Install, svc, TimeSpan.Zero, _ => { }));
        Assert.Equal(("old", "old"), (Read("a.dll"), Read(@"sub\b.dll")));
        Assert.False(File.Exists(Path.Combine(Install, "added.dll")));
        Assert.Equal(2, svc.Starts); // new, then old again
    }

    [Fact]
    public void Restores_the_old_version_if_copying_fails()
    {
        using (new FileStream(Path.Combine(New, @"sub\b.dll"), FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.NotNull(UpdateApplier.Apply(New, Install, new FakeService(true), TimeSpan.Zero, _ => { }));
        Assert.Equal(("old", "old"), (Read("a.dll"), Read(@"sub\b.dll")));
    }

    [Fact]
    public void Works_while_a_program_from_the_folder_is_running() // e.g. the open agent GUI
    {
        string exe = Path.Combine(Install, "running.exe");
        File.Copy(Path.Combine(Environment.SystemDirectory, "PING.EXE"), exe);
        File.WriteAllText(Path.Combine(New, "running.exe"), "new");
        using Process p = Process.Start(new ProcessStartInfo(exe, "-n 60 127.0.0.1") { CreateNoWindow = true })!;
        try
        {
            Assert.ThrowsAny<Exception>(() => File.WriteAllText(exe, "x")); // overwriting is impossible
            Assert.Null(UpdateApplier.Apply(New, Install, new FakeService(true), TimeSpan.Zero, _ => { }));
            Assert.Equal("new", Read("running.exe"));
            Assert.False(p.HasExited);
        }
        finally
        {
            p.Kill();
            p.WaitForExit();
        }
    }
}

public sealed class ResultOutboxTests : AgentFolderTest
{
    private static InstallResultDto Result(int id) => new() { PackageId = id, Version = "1" };

    [Fact]
    public async Task Results_survive_an_outage_and_are_sent_once()
    {
        ResultOutbox.Add([Result(1), Result(2)]);
        await Assert.ThrowsAsync<HttpRequestException>(() =>
            ResultOutbox.FlushAsync((_, _) => throw new HttpRequestException("offline"), default));
        Assert.Equal(2, ResultOutbox.Count);

        var sent = new List<int>();
        Task Send(InstallReportRequest r, CancellationToken _) { sent.AddRange(r.Results.Select(x => x.PackageId)); return Task.CompletedTask; }
        await ResultOutbox.FlushAsync(Send, default);
        await ResultOutbox.FlushAsync(Send, default);
        Assert.Equal([1, 2], sent);
    }

    [Fact]
    public async Task A_permanent_error_does_not_block_forever()
    {
        ResultOutbox.Add([Result(1)]);
        Task Fail(InstallReportRequest r, CancellationToken _) => throw new HttpRequestException("500", null, HttpStatusCode.InternalServerError);
        for (int i = 0; i < 4; i++)
            await Assert.ThrowsAsync<HttpRequestException>(() => ResultOutbox.FlushAsync(Fail, default));
        await ResultOutbox.FlushAsync(Fail, default); // gives way
        Assert.Equal(1, ResultOutbox.Count);

        await ResultOutbox.FlushAsync((_, _) => throw new HttpRequestException("403", null, HttpStatusCode.Forbidden), default);
        Assert.Equal(0, ResultOutbox.Count); // rejected for good
    }
}
