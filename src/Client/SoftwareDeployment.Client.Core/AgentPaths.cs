namespace SoftwareDeployment.Client.Core;

/// <summary>
/// Fixed file-system locations for the agent, shared by the service (writer) and
/// the GUI (reader). Everything lives under %ProgramData%\SoftwareDeployment\Agent so
/// both the service account and an elevated GUI can reach it.
/// </summary>
public static class AgentPaths
{
    public static string BaseDir { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        "SoftwareDeployment", "Agent");

    public static string ConfigFile => Path.Combine(BaseDir, "config.json");
    public static string StateFile => Path.Combine(BaseDir, "state.json");
    public static string LogDir => Path.Combine(BaseDir, "logs");
    public static string LogFile => Path.Combine(LogDir, "agent.log");
    public static string WorkDir => Path.Combine(BaseDir, "work");

    /// <summary>
    /// Drop folder where the (user-context) GUI writes optional-install requests that
    /// the (LocalSystem) service picks up on its next poll. Under ProgramData so a
    /// standard user can create files here while the service can read and delete them.
    /// </summary>
    public static string OptionalRequestsDir => Path.Combine(BaseDir, "optional-requests");

    /// <summary>Cache folder for optional-package icons the service writes and the GUI reads.</summary>
    public static string IconsDir => Path.Combine(BaseDir, "icons");

    public static void EnsureCreated()
    {
        Directory.CreateDirectory(BaseDir);
        Directory.CreateDirectory(LogDir);
        Directory.CreateDirectory(WorkDir);
        Directory.CreateDirectory(OptionalRequestsDir);
        Directory.CreateDirectory(IconsDir);
    }
}
