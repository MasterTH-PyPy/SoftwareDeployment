using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace SoftwareDeployment.Server.Services;

/// <summary>State of a service on a remote PC, as seen through its Service Control Manager.</summary>
public enum RemoteServiceState
{
    Unknown,
    NotInstalled,
    Running,
    Stopped,
}

/// <summary>
/// Remote execution on a Windows PC the way SCCM client push and PsExec do it: files
/// go to the target's ADMIN$ share, and a temporary service created through the
/// remote Service Control Manager runs a batch script there as LocalSystem.
///
/// One session holds one logon token for the whole job (LOGON32_LOGON_NEW_CREDENTIALS:
/// the push account is used for outbound network access only, the server's local
/// identity is unchanged). Reusing the token keeps a single SMB session / Kerberos
/// ticket set instead of a fresh DC round trip on every status check.
///
/// Target prerequisites: push account in the local Administrators group, SMB (TCP 445)
/// reachable, firewall rules "File and Printer Sharing (SMB-In)" and "Remote Service
/// Management (NP-In)" enabled (domain profile).
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class RemoteSession : IDisposable
{
    /// <summary>Folder below the target's %SystemRoot%\Temp used for staging.</summary>
    private const string StagingFolder = "SDAgentPush";

    private readonly SafeAccessTokenHandle _token;

    public string Host { get; }

    private RemoteSession(string host, SafeAccessTokenHandle token)
    {
        Host = host;
        _token = token;
    }

    /// <summary>Creates the logon token for <paramref name="account"/> (DOMAIN\user or user@domain).</summary>
    public static RemoteSession Open(string host, string account, string password)
    {
        if (!AgentPushService.IsValidHost(host))
            throw new ArgumentException($"Ungültiger Rechnername: {host}", nameof(host));

        (string user, string? domain) = SplitAccount(account);
        if (!LogonUserW(user, domain, password, LOGON32_LOGON_NEW_CREDENTIALS, LOGON32_PROVIDER_WINNT50,
                out SafeAccessTokenHandle token))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(),
                "Anmeldung mit dem Push-Konto fehlgeschlagen");
        }
        return new RemoteSession(host, token);
    }

    /// <summary>Runs <paramref name="action"/> with the push account's network identity.</summary>
    public T Run<T>(Func<T> action) => WindowsIdentity.RunImpersonated(_token, action);

    /// <summary>Runs <paramref name="action"/> with the push account's network identity.</summary>
    public void Run(Action action) => WindowsIdentity.RunImpersonated(_token, action);

    public void Dispose() => _token.Dispose();

    // ---- staging via ADMIN$ ----------------------------------------------

    /// <summary>UNC path of a job's staging folder on the target.</summary>
    public string ShareDir(string id) => $@"\\{Host}\ADMIN$\Temp\{StagingFolder}\{id}";

    /// <summary>Copies the files and writes <c>run.cmd</c> into the staging folder.
    /// Call inside <see cref="Run(Action)"/>.</summary>
    public void PrepareDirectory(string id, IReadOnlyList<(string SourcePath, string FileName)> files, string script)
    {
        string dir = ShareDir(id);
        Directory.CreateDirectory(dir);
        foreach ((string source, string name) in files)
            File.Copy(source, Path.Combine(dir, name), overwrite: true);

        // The script is pure ASCII (all values are validated), so UTF-8 without BOM is
        // byte-identical to the OEM code page cmd.exe expects.
        File.WriteAllText(Path.Combine(dir, "run.cmd"), script, new UTF8Encoding(false));
    }

    /// <summary>
    /// Starts <c>run.cmd</c> as LocalSystem through a temporary remote service, which is
    /// deleted again right away. cmd.exe is not a real service, so StartService reports
    /// a start error although the (detached) script is already running — that is
    /// expected; whether the script really ran is judged by its marker files.
    /// Returns a diagnostic note for unexpected StartService errors, else null.
    /// Call inside <see cref="Run{T}(Func{T})"/>.
    /// </summary>
    public string? StartScript(string id)
    {
        // Paths as the target sees them (ADMIN$ is the target's %SystemRoot%). The
        // service command expands %SystemRoot% on the target (ImagePath is REG_EXPAND_SZ).
        // "start" detaches the script so it keeps running after the service process ends.
        string script = $@"%SystemRoot%\Temp\{StagingFolder}\{id}\run.cmd";
        string binPath =
            $@"%SystemRoot%\System32\cmd.exe /c start ""SDAgentPush"" /min %SystemRoot%\System32\cmd.exe /c ""{script}""";
        string serviceName = "SDAgentPush_" + id;

        IntPtr scm = OpenSCManagerW(@"\\" + Host, null, SC_MANAGER_CONNECT | SC_MANAGER_CREATE_SERVICE);
        if (scm == IntPtr.Zero)
            throw new Win32Exception(Marshal.GetLastWin32Error(),
                "Dienststeuerung des Zielrechners nicht erreichbar");
        try
        {
            IntPtr svc = CreateServiceW(scm, serviceName, "Software Deployment Agent-Verteilung",
                SERVICE_START | SERVICE_QUERY_STATUS | DELETE,
                SERVICE_WIN32_OWN_PROCESS, SERVICE_DEMAND_START, SERVICE_ERROR_IGNORE,
                binPath, null, IntPtr.Zero, null, null, null);
            if (svc == IntPtr.Zero)
                throw new Win32Exception(Marshal.GetLastWin32Error(),
                    "Temporärer Dienst auf dem Zielrechner konnte nicht angelegt werden");
            try
            {
                if (StartServiceW(svc, 0, IntPtr.Zero))
                    return null;

                int err = Marshal.GetLastWin32Error();
                // 1053: did not respond in time; 1067: process ended — both normal here.
                return err is ERROR_SERVICE_REQUEST_TIMEOUT or ERROR_PROCESS_ABORTED
                    ? null
                    : $"StartService meldete Fehler {err} ({new Win32Exception(err).Message})";
            }
            finally
            {
                DeleteService(svc);
                CloseServiceHandle(svc);
            }
        }
        finally
        {
            CloseServiceHandle(scm);
        }
    }

    /// <summary>True once the script has started (marker or log file exists).</summary>
    public bool HasStarted(string id, string logFileName)
    {
        string dir = ShareDir(id);
        return File.Exists(Path.Combine(dir, "started.txt")) || File.Exists(Path.Combine(dir, logFileName));
    }

    /// <summary>The script's exit code once written, else null (also while half-written).</summary>
    public int? TryReadExitCode(string id)
    {
        string file = Path.Combine(ShareDir(id), "exitcode.txt");
        if (!File.Exists(file)) return null;
        try
        {
            return int.TryParse(File.ReadAllText(file).Trim(), out int code) ? code : null;
        }
        catch (IOException)
        {
            return null; // still being written
        }
    }

    /// <summary>The last <paramref name="maxChars"/> characters of a log in the staging folder.</summary>
    public string? ReadLogTail(string id, string logFileName, int maxChars = 6000)
    {
        string file = Path.Combine(ShareDir(id), logFileName);
        if (!File.Exists(file)) return null;
        try
        {
            string text = File.ReadAllText(file);
            return text.Length <= maxChars ? text : "…" + text[^maxChars..];
        }
        catch (IOException)
        {
            return null;
        }
    }

    /// <summary>Removes the staging folder (best effort; retried briefly while files are in use).</summary>
    public void Cleanup(string id)
    {
        string dir = ShareDir(id);
        for (int attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
                return;
            }
            catch (IOException) { Thread.Sleep(2000); }
            catch (UnauthorizedAccessException) { Thread.Sleep(2000); }
        }
    }

    // ---- service state ----------------------------------------------------

    /// <summary>State of <paramref name="serviceName"/> on the target. Call inside Run.</summary>
    public RemoteServiceState QueryService(string serviceName)
    {
        IntPtr scm = OpenSCManagerW(@"\\" + Host, null, SC_MANAGER_CONNECT);
        if (scm == IntPtr.Zero) return RemoteServiceState.Unknown;
        try
        {
            IntPtr svc = OpenServiceW(scm, serviceName, SERVICE_QUERY_STATUS);
            if (svc == IntPtr.Zero)
            {
                return Marshal.GetLastWin32Error() == ERROR_SERVICE_DOES_NOT_EXIST
                    ? RemoteServiceState.NotInstalled
                    : RemoteServiceState.Unknown;
            }
            try
            {
                if (!QueryServiceStatus(svc, out SERVICE_STATUS status)) return RemoteServiceState.Unknown;
                return status.dwCurrentState == SERVICE_RUNNING
                    ? RemoteServiceState.Running
                    : RemoteServiceState.Stopped;
            }
            finally
            {
                CloseServiceHandle(svc);
            }
        }
        finally
        {
            CloseServiceHandle(scm);
        }
    }

    // ---- helpers ------------------------------------------------------------

    /// <summary>"DOMAIN\user" → (user, DOMAIN); "user@domain" → (UPN, null).</summary>
    private static (string User, string? Domain) SplitAccount(string account)
    {
        string a = account.Trim();
        int slash = a.IndexOf('\\');
        return slash > 0 ? (a[(slash + 1)..], a[..slash]) : (a, null);
    }

    // ---- Win32 ---------------------------------------------------------------

    private const int LOGON32_LOGON_NEW_CREDENTIALS = 9;
    private const int LOGON32_PROVIDER_WINNT50 = 3;

    private const uint SC_MANAGER_CONNECT = 0x0001;
    private const uint SC_MANAGER_CREATE_SERVICE = 0x0002;
    private const uint SERVICE_QUERY_STATUS = 0x0004;
    private const uint SERVICE_START = 0x0010;
    private const uint DELETE = 0x00010000;
    private const uint SERVICE_WIN32_OWN_PROCESS = 0x00000010;
    private const uint SERVICE_DEMAND_START = 0x00000003;
    private const uint SERVICE_ERROR_IGNORE = 0x00000000;
    private const uint SERVICE_RUNNING = 0x00000004;

    private const int ERROR_PROCESS_ABORTED = 1067;
    private const int ERROR_SERVICE_REQUEST_TIMEOUT = 1053;
    private const int ERROR_SERVICE_DOES_NOT_EXIST = 1060;

    [StructLayout(LayoutKind.Sequential)]
    private struct SERVICE_STATUS
    {
        public uint dwServiceType;
        public uint dwCurrentState;
        public uint dwControlsAccepted;
        public uint dwWin32ExitCode;
        public uint dwServiceSpecificExitCode;
        public uint dwCheckPoint;
        public uint dwWaitHint;
    }

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool LogonUserW(
        string lpszUsername, string? lpszDomain, string lpszPassword,
        int dwLogonType, int dwLogonProvider, out SafeAccessTokenHandle phToken);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr OpenSCManagerW(string? lpMachineName, string? lpDatabaseName, uint dwDesiredAccess);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateServiceW(
        IntPtr hSCManager, string lpServiceName, string? lpDisplayName, uint dwDesiredAccess,
        uint dwServiceType, uint dwStartType, uint dwErrorControl, string lpBinaryPathName,
        string? lpLoadOrderGroup, IntPtr lpdwTagId, string? lpDependencies,
        string? lpServiceStartName, string? lpPassword);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr OpenServiceW(IntPtr hSCManager, string lpServiceName, uint dwDesiredAccess);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool StartServiceW(IntPtr hService, uint dwNumServiceArgs, IntPtr lpServiceArgVectors);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool DeleteService(IntPtr hService);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool QueryServiceStatus(IntPtr hService, out SERVICE_STATUS lpServiceStatus);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool CloseServiceHandle(IntPtr hSCObject);
}
