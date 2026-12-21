using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;

namespace SoftwareDeployment.Client.Core;

/// <summary>
/// Locks down the agent's data folder. %ProgramData% lets every user create files and
/// folders by default, and the service (LocalSystem) runs installers and updates from
/// here - without this, a standard user could slip code into the update or work folder
/// and have it executed as SYSTEM.
/// </summary>
[SupportedOSPlatform("windows")]
public static class FolderSecurity
{
    private static readonly SecurityIdentifier LocalSystem = new(WellKnownSidType.LocalSystemSid, null);
    private static readonly SecurityIdentifier Admins = new(WellKnownSidType.BuiltinAdministratorsSid, null);
    private static readonly SecurityIdentifier Users = new(WellKnownSidType.BuiltinUsersSid, null);
    private static readonly SecurityIdentifier TrustedInstaller =
        new("S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464");

    private const InheritanceFlags Inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;

    private const FileSystemRights WriteBits =
        FileSystemRights.WriteData | FileSystemRights.AppendData | FileSystemRights.WriteAttributes
        | FileSystemRights.WriteExtendedAttributes | FileSystemRights.Delete
        | FileSystemRights.DeleteSubdirectoriesAndFiles | FileSystemRights.ChangePermissions
        | FileSystemRights.TakeOwnership
        | (FileSystemRights)0x50000000; // GENERIC_WRITE, GENERIC_ALL

    /// <summary>
    /// Creates the folders, sets owner and rights, removes anything planted by a standard
    /// user and migrates data from older versions. Needs administrator rights; throws if
    /// the folders cannot be secured (the caller must then not run anything from them).
    /// </summary>
    /// <param name="resetUntrustedConfig">Also discard a config.json that was not written by
    /// an administrator (used by the installer, which writes a new one right after).</param>
    public static void Secure(bool resetUntrustedConfig = false)
    {
        string baseDir = AgentPaths.BaseDir;
        string parent = Path.GetDirectoryName(baseDir)!;

        // The parent first: whoever may create or rename there could swap the whole folder.
        RemoveIfLink(parent);
        Directory.CreateDirectory(parent);
        WithOwnershipFallback(parent, () => SecureParent(parent));

        RemoveIfLink(baseDir);
        Directory.CreateDirectory(baseDir);
        WithOwnershipFallback(baseDir, () => Apply(baseDir, UserAccess.Traverse));

        foreach (string dir in new[] { AgentPaths.LogDir, AgentPaths.WorkDir, AgentPaths.UpdateDir,
                                       AgentPaths.PublicDir, AgentPaths.IconsDir, AgentPaths.OptionalRequestsDir })
        {
            RemoveIfLink(dir);
            if (Directory.Exists(dir) && !IsTrustedOwner(dir)) Discard(dir);
        }

        // From here on nobody but SYSTEM/administrators can add anything; clear out what
        // a standard user may have left before.
        RemoveUntrusted(baseDir, resetUntrustedConfig);

        AgentPaths.EnsureCreated();
        Apply(AgentPaths.LogDir, UserAccess.None);
        Apply(AgentPaths.WorkDir, UserAccess.None);
        Apply(AgentPaths.UpdateDir, UserAccess.None);
        Apply(AgentPaths.PublicDir, UserAccess.Read);
        Apply(AgentPaths.IconsDir, UserAccess.Read);
        Apply(AgentPaths.OptionalRequestsDir, UserAccess.DropFiles);

        MigrateLegacy(baseDir, parent);
    }

    private enum UserAccess { None, Traverse, Read, DropFiles }

    private static void Apply(string dir, UserAccess users)
    {
        var acl = new DirectorySecurity();
        acl.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        acl.SetOwner(Admins);
        acl.AddAccessRule(new(LocalSystem, FileSystemRights.FullControl, Inherit, PropagationFlags.None, AccessControlType.Allow));
        acl.AddAccessRule(new(Admins, FileSystemRights.FullControl, Inherit, PropagationFlags.None, AccessControlType.Allow));

        switch (users)
        {
            case UserAccess.Traverse: // this folder only, nothing inherited
                acl.AddAccessRule(new(Users, FileSystemRights.ReadAndExecute, AccessControlType.Allow));
                break;
            case UserAccess.Read:
                acl.AddAccessRule(new(Users, FileSystemRights.ReadAndExecute, Inherit, PropagationFlags.None, AccessControlType.Allow));
                break;
            case UserAccess.DropFiles: // create files; no listing, no access to the files afterwards
                acl.AddAccessRule(new(Users,
                    FileSystemRights.CreateFiles | FileSystemRights.Traverse | FileSystemRights.ReadAttributes
                    | FileSystemRights.ReadPermissions | FileSystemRights.Synchronize, AccessControlType.Allow));
                break;
        }
        new DirectoryInfo(dir).SetAccessControl(acl);
    }

    /// <summary>
    /// %ProgramData%\SoftwareDeployment may also hold other components' data, so existing
    /// rules are kept - only the right of non-administrators to create, rename or delete
    /// directly in this folder is removed. What subfolders inherit stays the same.
    /// </summary>
    private static void SecureParent(string dir)
    {
        var info = new DirectoryInfo(dir);
        DirectorySecurity acl = info.GetAccessControl(AccessControlSections.Access | AccessControlSections.Owner);
        bool ownerOk = IsTrusted(acl.GetOwner(typeof(SecurityIdentifier)));

        var rules = acl.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier))
            .Cast<FileSystemAccessRule>().ToList();
        bool writable = rules.Any(r => GrantsUserWriteHere(r));
        if (ownerOk && !writable) return;

        var fresh = new DirectorySecurity();
        fresh.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        fresh.SetOwner(Admins);
        fresh.AddAccessRule(new(LocalSystem, FileSystemRights.FullControl, Inherit, PropagationFlags.None, AccessControlType.Allow));
        fresh.AddAccessRule(new(Admins, FileSystemRights.FullControl, Inherit, PropagationFlags.None, AccessControlType.Allow));
        foreach (FileSystemAccessRule r in rules)
        {
            // An untrusted owner may have added arbitrary rules: start from scratch then.
            if (!ownerOk && !r.IsInherited) continue;
            if (!GrantsUserWriteHere(r))
            {
                Copy(r, r.PropagationFlags);
                continue;
            }
            if (r.InheritanceFlags != InheritanceFlags.None)
                Copy(r, r.PropagationFlags | PropagationFlags.InheritOnly);
            fresh.AddAccessRule(new(r.IdentityReference, FileSystemRights.ReadAndExecute, AccessControlType.Allow));
        }
        info.SetAccessControl(fresh);

        // Through the factory: %ProgramData% uses generic rights (CREATOR OWNER), which the
        // FileSystemAccessRule constructor rejects.
        void Copy(FileSystemAccessRule r, PropagationFlags propagation)
            => fresh.AddAccessRule((FileSystemAccessRule)fresh.AccessRuleFactory(
                r.IdentityReference, (int)r.FileSystemRights, isInherited: false,
                r.InheritanceFlags, propagation, r.AccessControlType));
    }

    /// <summary>True for broad groups or a planted owner; dedicated accounts (e.g. a server
    /// service account granted here on purpose) are left alone.</summary>
    private static bool GrantsUserWriteHere(FileSystemAccessRule r)
        => r.AccessControlType == AccessControlType.Allow
           && !r.PropagationFlags.HasFlag(PropagationFlags.InheritOnly)
           && (r.FileSystemRights & WriteBits) != 0
           && r.IdentityReference is SecurityIdentifier sid
           && (sid == Users
               || sid.IsWellKnown(WellKnownSidType.AuthenticatedUserSid)
               || sid.IsWellKnown(WellKnownSidType.WorldSid)
               || sid.IsWellKnown(WellKnownSidType.InteractiveSid)
               || sid.IsWellKnown(WellKnownSidType.AccountDomainUsersSid));

    // ---- cleaning up ------------------------------------------------------

    private static bool IsTrusted(IdentityReference? owner)
        => owner is SecurityIdentifier sid && (sid == LocalSystem || sid == Admins || sid == TrustedInstaller);

    private static bool IsTrustedOwner(string path)
    {
        try
        {
            FileSystemSecurity acl = Directory.Exists(path)
                ? new DirectoryInfo(path).GetAccessControl(AccessControlSections.Owner)
                : new FileInfo(path).GetAccessControl(AccessControlSections.Owner);
            return IsTrusted(acl.GetOwner(typeof(SecurityIdentifier)));
        }
        catch
        {
            return false; // unreadable for an administrator: not ours
        }
    }

    private static void RemoveUntrusted(string dir, bool resetUntrustedConfig)
    {
        foreach (string entry in Directory.GetFileSystemEntries(dir))
        {
            // Requests belong to users by design, and only their file names are ever used.
            if (entry.Equals(AgentPaths.OptionalRequestsDir, StringComparison.OrdinalIgnoreCase)) continue;

            FileAttributes attr = File.GetAttributes(entry);
            bool isLink = attr.HasFlag(FileAttributes.ReparsePoint);
            if (!isLink && IsTrustedOwner(entry))
            {
                if (attr.HasFlag(FileAttributes.Directory)) RemoveUntrusted(entry, resetUntrustedConfig);
                continue;
            }

            // Registration and package list: losing them would unregister the PC or
            // reinstall everything, so keep the content and only take them over.
            bool keep = !isLink
                        && ((entry.Equals(AgentPaths.ConfigFile, StringComparison.OrdinalIgnoreCase) && !resetUntrustedConfig)
                            || entry.Equals(AgentPaths.LegacyStateFile, StringComparison.OrdinalIgnoreCase)
                            || entry.Equals(AgentPaths.StateFile, StringComparison.OrdinalIgnoreCase));
            if (keep) Rewrite(entry);
            else Discard(entry);
        }
    }

    /// <summary>Re-creates a file so that owner and rights come from the secured folder.</summary>
    private static void Rewrite(string file)
    {
        byte[] content = File.ReadAllBytes(file);
        File.Delete(file);
        File.WriteAllBytes(file, content);
    }

    private static void Discard(string path)
    {
        try
        {
            bool isDir = File.GetAttributes(path).HasFlag(FileAttributes.Directory);
            if (isDir) Directory.Delete(path, recursive: !IsLink(path)); // never follows links
            else File.Delete(path);
        }
        catch when (Directory.Exists(path))
        {
            // Contents denied to us: get it out of the way, under a name nothing uses.
            Directory.Move(path, Path.Combine(AgentPaths.BaseDir, "discarded-" + Guid.NewGuid().ToString("N")));
        }
    }

    private static bool IsLink(string path)
        => (File.Exists(path) || Directory.Exists(path)) && File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint);

    private static void RemoveIfLink(string dir)
    {
        if (IsLink(dir)) Directory.Delete(dir);
    }

    /// <summary>A user who created the folder beforehand may have denied us access.</summary>
    private static void WithOwnershipFallback(string dir, Action action)
    {
        try
        {
            action();
        }
        catch (UnauthorizedAccessException)
        {
            Run("takeown.exe", "/f", dir, "/a");
            Run("icacls.exe", dir, "/grant", "*S-1-5-32-544:F");
            action();
        }
    }

    private static void Run(string exe, params string[] args)
    {
        var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, exe))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (string a in args) psi.ArgumentList.Add(a);
        using Process? p = Process.Start(psi);
        p?.WaitForExit(30_000);
    }

    private static void MigrateLegacy(string baseDir, string parent)
    {
        // Copy, not move: a moved file would keep its old access rights.
        if (File.Exists(AgentPaths.LegacyStateFile))
        {
            if (!File.Exists(AgentPaths.StateFile))
                File.Copy(AgentPaths.LegacyStateFile, AgentPaths.StateFile);
            File.Delete(AgentPaths.LegacyStateFile);
        }
        foreach (string obsolete in new[] { Path.Combine(baseDir, "icons"), Path.Combine(parent, "AgentGui") })
        {
            try { if (Directory.Exists(obsolete)) Directory.Delete(obsolete, recursive: !IsLink(obsolete)); }
            catch { /* a GUI of the old version is still running from it; next start */ }
        }
    }
}
