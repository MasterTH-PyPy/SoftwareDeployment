using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace SoftwareDeployment.Client.Core;

/// <summary>
/// Shows a branded notice to the logged-on (console) user from the LocalSystem
/// service session: it launches the agent GUI in --notice mode inside the active
/// user session via CreateProcessAsUser, so the dialog title can carry the sender
/// (e.g. "EDV Stadt Pfungstadt"). Falls back to msg.exe if the branded launch is
/// not possible. Never throws into the caller and never blocks forever.
/// </summary>
[SupportedOSPlatform("windows")]
public static class UserSessionNotice
{
    // Upper bound when waiting for the user, so a walked-away dialog can never hang
    // a deployment forever (1 hour).
    private const int WaitCapMs = 3_600_000;

    /// <summary>
    /// Shows the notice in the interactive session. When <paramref name="waitForUser"/>
    /// is true, blocks until the user clicks OK (capped at 1 hour); otherwise shows it
    /// and returns immediately. No interactive user → returns immediately.
    /// </summary>
    public static void Show(string? sender, string? message, bool waitForUser = false)
    {
        if (string.IsNullOrWhiteSpace(message)) return;
        string title = string.IsNullOrWhiteSpace(sender) ? "Hinweis" : sender!.Trim();

        try
        {
            if (TryShowBranded(title, message!, waitForUser)) return;
        }
        catch (Exception ex)
        {
            AgentLog.Warn("Benutzer-Hinweis (Dialog) nicht moeglich: " + ex.Message);
        }

        // Fallback: msg.exe cannot brand the title, so prefix the sender into the text.
        try
        {
            string body = string.IsNullOrWhiteSpace(sender) ? message! : $"{sender}:\r\n\r\n{message}";
            TryShowViaMsg(body, waitForUser);
        }
        catch (Exception ex)
        {
            AgentLog.Warn("Benutzer-Hinweis (msg) nicht moeglich: " + ex.Message);
        }
    }

    private static bool TryShowBranded(string title, string message, bool waitForUser)
    {
        uint sessionId = WTSGetActiveConsoleSessionId();
        if (sessionId == 0xFFFFFFFF) return false;            // no active console session
        if (!WTSQueryUserToken(sessionId, out IntPtr userToken)) return false; // nobody logged on

        IntPtr envBlock = IntPtr.Zero;
        IntPtr dupToken = IntPtr.Zero;
        try
        {
            if (!DuplicateTokenEx(userToken, MAXIMUM_ALLOWED, IntPtr.Zero,
                    SECURITY_IMPERSONATION_LEVEL.SecurityImpersonation, TOKEN_TYPE.TokenPrimary, out dupToken))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "DuplicateTokenEx");

            if (!CreateEnvironmentBlock(out envBlock, dupToken, false))
                envBlock = IntPtr.Zero; // non-fatal; launch without a custom env block

            string guiExe = Path.Combine(AppContext.BaseDirectory, "SoftwareDeployment.Agent.Gui.exe");
            if (!File.Exists(guiExe)) return false;

            string cmdLine =
                $"\"{guiExe}\" --notice --title {Encode(title)} --text {Encode(message)}";

            var si = new STARTUPINFO();
            si.cb = Marshal.SizeOf<STARTUPINFO>();
            si.lpDesktop = @"winsta0\default"; // the interactive desktop

            if (!CreateProcessAsUser(dupToken, null, cmdLine, IntPtr.Zero, IntPtr.Zero, false,
                    CREATE_UNICODE_ENVIRONMENT, envBlock, null, ref si, out PROCESS_INFORMATION pi))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "CreateProcessAsUser");

            try
            {
                if (waitForUser)
                    WaitForSingleObject(pi.hProcess, (uint)WaitCapMs);
            }
            finally
            {
                if (pi.hThread != IntPtr.Zero) CloseHandle(pi.hThread);
                if (pi.hProcess != IntPtr.Zero) CloseHandle(pi.hProcess);
            }
            return true;
        }
        finally
        {
            if (envBlock != IntPtr.Zero) DestroyEnvironmentBlock(envBlock);
            if (dupToken != IntPtr.Zero) CloseHandle(dupToken);
            CloseHandle(userToken);
        }
    }

    private static void TryShowViaMsg(string body, bool waitForUser)
    {
        // /w makes msg.exe block until the user acknowledges; without it the message
        // is shown and msg returns at once (/time auto-dismisses it after 120 s).
        string text = body.Replace('"', '\'');
        string args = waitForUser ? $"* /w \"{text}\"" : $"* /time:120 \"{text}\"";
        var psi = new ProcessStartInfo("msg.exe", args)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        using Process? p = Process.Start(psi);
        p?.WaitForExit(waitForUser ? WaitCapMs : 5000);
    }

    /// <summary>Base64, so quotes, backslashes and line breaks survive the command line.</summary>
    private static string Encode(string s) => Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(s));

    // ---------------------------------------------------------------- P/Invoke
    private const uint MAXIMUM_ALLOWED = 0x02000000;
    private const uint CREATE_UNICODE_ENVIRONMENT = 0x00000400;

    private enum SECURITY_IMPERSONATION_LEVEL { SecurityAnonymous, SecurityIdentification, SecurityImpersonation, SecurityDelegation }
    private enum TOKEN_TYPE { TokenPrimary = 1, TokenImpersonation }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_INFORMATION
    {
        public IntPtr hProcess;
        public IntPtr hThread;
        public uint dwProcessId;
        public uint dwThreadId;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct STARTUPINFO
    {
        public int cb;
        public string? lpReserved;
        public string? lpDesktop;
        public string? lpTitle;
        public uint dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2;
        public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
    }

    [DllImport("kernel32.dll")]
    private static extern uint WTSGetActiveConsoleSessionId();

    [DllImport("wtsapi32.dll", SetLastError = true)]
    private static extern bool WTSQueryUserToken(uint sessionId, out IntPtr token);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool DuplicateTokenEx(IntPtr hExistingToken, uint dwDesiredAccess, IntPtr lpTokenAttributes,
        SECURITY_IMPERSONATION_LEVEL impersonationLevel, TOKEN_TYPE tokenType, out IntPtr phNewToken);

    [DllImport("userenv.dll", SetLastError = true)]
    private static extern bool CreateEnvironmentBlock(out IntPtr lpEnvironment, IntPtr hToken, bool bInherit);

    [DllImport("userenv.dll", SetLastError = true)]
    private static extern bool DestroyEnvironmentBlock(IntPtr lpEnvironment);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CreateProcessAsUser(IntPtr hToken, string? lpApplicationName, string lpCommandLine,
        IntPtr lpProcessAttributes, IntPtr lpThreadAttributes, bool bInheritHandles, uint dwCreationFlags,
        IntPtr lpEnvironment, string? lpCurrentDirectory, ref STARTUPINFO lpStartupInfo, out PROCESS_INFORMATION lpProcessInformation);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(IntPtr hHandle, uint dwMilliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);
}
