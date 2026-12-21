namespace SoftwareDeployment.Client.Core;

/// <summary>
/// Fixed file-system locations for the agent under %ProgramData%\SoftwareDeployment\Agent.
/// Access rights are set by <see cref="FolderSecurity"/>: only SYSTEM and administrators
/// may write here. Standard users can read <see cref="PublicDir"/> (what the GUI shows)
/// and drop request files into <see cref="OptionalRequestsDir"/>, nothing else.
/// </summary>
public static class AgentPaths
{
    /// <summary>Settable for tests only.</summary>
    public static string BaseDir { get; internal set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        "SoftwareDeployment", "Agent");

    public static string ConfigFile => Path.Combine(BaseDir, "config.json");
    public static string LogDir => Path.Combine(BaseDir, "logs");
    public static string LogFile => Path.Combine(LogDir, "agent.log");
    public static string WorkDir => Path.Combine(BaseDir, "work");
    public static string UpdateDir => Path.Combine(BaseDir, "update");

    /// <summary>Install results the server has not confirmed yet.</summary>
    public static string OutboxFile => Path.Combine(BaseDir, "outbox.json");

    /// <summary>Readable by every user of the PC: state and icons for the GUI.</summary>
    public static string PublicDir => Path.Combine(BaseDir, "public");
    public static string StateFile => Path.Combine(PublicDir, "state.json");
    public static string IconsDir => Path.Combine(PublicDir, "icons");

    /// <summary>Location of the state file up to 0.4.0.</summary>
    internal static string LegacyStateFile => Path.Combine(BaseDir, "state.json");

    /// <summary>
    /// Drop folder where the (user-context) GUI leaves requests that the service picks
    /// up. Users may create files here, but not list, read or change them.
    /// </summary>
    public static string OptionalRequestsDir => Path.Combine(BaseDir, "optional-requests");

    public static void EnsureCreated()
    {
        foreach (string dir in new[] { BaseDir, LogDir, WorkDir, UpdateDir, PublicDir, IconsDir, OptionalRequestsDir })
            Directory.CreateDirectory(dir);
    }
}
