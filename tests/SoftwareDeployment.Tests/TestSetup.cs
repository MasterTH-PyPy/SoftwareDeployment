using SoftwareDeployment.Client.Core;
using Xunit;

// AgentPaths is static, so tests must not run in parallel.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace SoftwareDeployment.Tests;

/// <summary>Points the agent at a throw-away folder (…\&lt;random&gt;\SoftwareDeployment\Agent).</summary>
public abstract class AgentFolderTest : IDisposable
{
    protected string Root { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "sdtest-" + Guid.NewGuid().ToString("N"));

    protected AgentFolderTest() => AgentPaths.BaseDir = Path.Combine(Root, "SoftwareDeployment", "Agent");

    public virtual void Dispose()
    {
        try { Directory.Delete(Root, recursive: true); } catch { /* temp data */ }
        GC.SuppressFinalize(this);
    }
}
