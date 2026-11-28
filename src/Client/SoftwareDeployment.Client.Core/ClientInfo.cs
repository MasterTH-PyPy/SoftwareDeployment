using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace SoftwareDeployment.Client.Core;

/// <summary>Identity details the agent reports to the server.</summary>
public static class ClientInfo
{
    public static string MachineName => Environment.MachineName;

    public static string Domain => GetDomainOrWorkgroup();

    private enum NetJoinStatus { Unknown = 0, Unjoined = 1, Workgroup = 2, Domain = 3 }

    [SupportedOSPlatform("windows")]
    private static string GetDomainOrWorkgroup()
    {
        try
        {
            if (NetGetJoinInformation(null, out IntPtr buffer, out NetJoinStatus status) == 0)
            {
                try
                {
                    string name = Marshal.PtrToStringUni(buffer) ?? string.Empty;
                    return status switch
                    {
                        NetJoinStatus.Domain => name,
                        NetJoinStatus.Workgroup => string.IsNullOrEmpty(name) ? "Arbeitsgruppe" : $"Arbeitsgruppe ({name})",
                        _ => "—",
                    };
                }
                finally
                {
                    NetApiBufferFree(buffer);
                }
            }
        }
        catch { /* fall back */ }
        return Environment.UserDomainName;
    }

    [DllImport("Netapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int NetGetJoinInformation(string? server, out IntPtr name, out NetJoinStatus status);

    [DllImport("Netapi32.dll")]
    private static extern int NetApiBufferFree(IntPtr buffer);

    public static string OsVersion => BuildOsVersion();

    [SupportedOSPlatform("windows")]
    private static string BuildOsVersion()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
                @"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            if (key is not null)
            {
                string product = key.GetValue("ProductName") as string ?? "Windows";
                string? display = key.GetValue("DisplayVersion") as string;       // e.g. 24H2
                string build = key.GetValue("CurrentBuildNumber") as string ?? "";
                string ubr = key.GetValue("UBR") is int u ? u.ToString() : "";

                Version v = Environment.OSVersion.Version;
                // ProductName still says "Windows 10" on Windows 11 builds (>= 22000).
                if (v.Build >= 22000 && product.Contains("Windows 10"))
                    product = product.Replace("Windows 10", "Windows 11");

                string full = string.IsNullOrEmpty(ubr)
                    ? $"{v.Major}.{v.Minor}.{build}"
                    : $"{v.Major}.{v.Minor}.{build}.{ubr}";

                string displayPart = string.IsNullOrEmpty(display) ? "" : " " + display;
                return $"{product}{displayPart} ({full})".Trim();
            }
        }
        catch { /* fall back below */ }
        return RuntimeInformation.OSDescription;
    }

    public static string AgentVersion =>
        Assembly.GetEntryAssembly()?.GetName().Version?.ToString()
        ?? Assembly.GetExecutingAssembly().GetName().Version?.ToString()
        ?? "0.0.0";

    /// <summary>
    /// SAM account name of the user on the active console session (for user/group
    /// assignments). The service runs in session 0, so we query WTS. Null if nobody
    /// is logged on or it cannot be determined.
    /// </summary>
    [SupportedOSPlatform("windows")]
    public static string? GetConsoleUser()
    {
        try
        {
            uint sessionId = WTSGetActiveConsoleSessionId();
            if (sessionId == 0xFFFFFFFF) return null;

            string? user = QuerySession(sessionId, WtsInfoClass.WTSUserName);
            if (string.IsNullOrEmpty(user)) return null;
            return user;
        }
        catch
        {
            return null;
        }
    }

    [SupportedOSPlatform("windows")]
    private static string? QuerySession(uint sessionId, WtsInfoClass info)
    {
        if (!WTSQuerySessionInformation(IntPtr.Zero, sessionId, info, out IntPtr buffer, out _))
            return null;
        try
        {
            string? value = Marshal.PtrToStringUni(buffer);
            return string.IsNullOrWhiteSpace(value) ? null : value;
        }
        finally
        {
            WTSFreeMemory(buffer);
        }
    }

    private enum WtsInfoClass
    {
        WTSUserName = 5,
        WTSDomainName = 7,
    }

    [DllImport("kernel32.dll")]
    private static extern uint WTSGetActiveConsoleSessionId();

    [DllImport("wtsapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool WTSQuerySessionInformation(
        IntPtr server, uint sessionId, WtsInfoClass infoClass, out IntPtr buffer, out int bytesReturned);

    [DllImport("wtsapi32.dll")]
    private static extern void WTSFreeMemory(IntPtr memory);
}
