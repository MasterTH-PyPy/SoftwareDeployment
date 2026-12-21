namespace SoftwareDeployment.Shared;

/// <summary>Shared identifiers so server, console and client agree.</summary>
public static class DeploymentConstants
{
    /// <summary>Windows service name of the server.</summary>
    public const string ServerServiceName = "SoftwareDeploymentServer";
    public const string ServerServiceDisplayName = "Software Deployment Server";

    /// <summary>Windows service name of the client agent.</summary>
    public const string ClientServiceName = "SoftwareDeploymentAgent";
    public const string ClientServiceDisplayName = "Software Deployment Agent";

    /// <summary>Listen address/ports written by the server console, next to the server exe.</summary>
    public const string ServerBindingFile = "server-binding.json";

    public const int DefaultHttpsPort = 8443;
    public const int DefaultPollIntervalSeconds = 300;

    /// <summary>
    /// Named Windows event the GUI signals to make the agent service poll immediately
    /// ("run now"), instead of waiting for the next interval. Created by the service
    /// (SYSTEM) in the Global namespace; its default DACL grants only SYSTEM and
    /// Administrators, so only an elevated caller can signal it.
    /// </summary>
    public const string RunNowEventName = @"Global\SoftwareDeploymentAgent.RunNow";
}
