using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using LogAnalyzer.Dfir.Auth;
using Microsoft.Win32.SafeHandles;

namespace LogAnalyzer.Dfir.IO;

/// <summary>Windows part of <see cref="DataRootGuard"/>. Everything is read and changed through a handle opened on the item itself (a link is never followed).</summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsDataRootSystem : IDataRootSystem
{
    private const uint ReadControl = 0x20000, WriteDac = 0x40000, WriteOwner = 0x80000, ReadData = 0x1, ReadAttributes = 0x80;
    private const uint ShareRead = 1, ShareWrite = 2, ShareDelete = 4, OpenExisting = 3;
    private const uint BackupSemantics = 0x02000000, OpenReparsePoint = 0x00200000;
    private const uint OwnerInfo = 1, DaclInfo = 4, ProtectedDacl = 0x80000000, UnprotectedDacl = 0x20000000;

    private static readonly SecurityIdentifier System_ = new(WellKnownSidType.LocalSystemSid, null);
    private static readonly SecurityIdentifier Admins = new(WellKnownSidType.BuiltinAdministratorsSid, null);
    private static readonly SecurityIdentifier Users = new(WellKnownSidType.BuiltinUsersSid, null);
    private static readonly SecurityIdentifier Authenticated = new(WellKnownSidType.AuthenticatedUserSid, null);

    /// <summary>
    /// Backup, restore and take-ownership rights let the elevated administrator read and take back an item whose owner removed every right of the administrators.
    /// Only this thread has them, only during the call. The process never gets them: the rest of the application must keep reporting a folder it may not read as unread.
    /// Not granted (not elevated) = the calls inside fail and say so.
    /// </summary>
    public void Privileged(Action work)
    {
        using var token = PrivilegedToken();
        WindowsIdentity.RunImpersonated(token, work);
    }

    public EntryFacts Read(string fullPath)
    {
        using var handle = Open(fullPath, ReadControl | ReadAttributes, ShareRead | ShareWrite | ShareDelete);
        var info = Information(handle);
        var sd = Descriptor(handle);
        var aces = new List<(string, int)>();
        if (sd.DiscretionaryAcl is null) aces.Add(("S-1-1-0", 0x10000000));   // no DACL: everyone may do everything
        else
            foreach (var ace in sd.DiscretionaryAcl.OfType<CommonAce>().Where(a => a.AceQualifier == AceQualifier.AccessAllowed))
                aces.Add((ace.SecurityIdentifier.Value, ace.AccessMask));
        return new EntryFacts(sd.Owner?.Value ?? "", aces, (int)info.NumberOfLinks);
    }

    public void CreateRoot(string fullPath)
    {
        var sec = new DirectorySecurity();
        sec.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        const InheritanceFlags all = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
        sec.AddAccessRule(new FileSystemAccessRule(System_, FileSystemRights.FullControl, all, PropagationFlags.None, AccessControlType.Allow));
        sec.AddAccessRule(new FileSystemAccessRule(Admins, FileSystemRights.FullControl, all, PropagationFlags.None, AccessControlType.Allow));
        sec.AddAccessRule(new FileSystemAccessRule(Users, FileSystemRights.ReadAndExecute, all, PropagationFlags.None, AccessControlType.Allow));
        sec.SetOwner(Admins);
        new DirectoryInfo(fullPath).Create(sec);     // does nothing when someone made it meanwhile: the scan that follows judges it
    }

    public void Apply(string root, DataRootChange change)
    {
        var full = change.Path.Length == 0 ? root : Path.Combine(root, change.Path.Replace('/', Path.DirectorySeparatorChar));
        // taking over: nobody else may hold it open for writing or deleting
        var share = change.TakeOwnership ? ShareRead : ShareRead | ShareWrite | ShareDelete;
        if (change.TakeOwnership)
        {
            using var ownerHandle = Open(full, WriteOwner | ReadData | ReadAttributes, share);
            Refuse(ownerHandle, full);
            Set(ownerHandle, OwnerInfo, Admins, null);
        }
        using var handle = Open(full, ReadControl | WriteDac | ReadData | ReadAttributes, share);
        Refuse(handle, full);
        var sd = Descriptor(handle);
        bool isRoot = change.Path.Length == 0;
        bool monitor = change.Path.Equals("device_monitor", StringComparison.OrdinalIgnoreCase);
        bool protect = isRoot || monitor || !change.TakeOwnership && sd.ControlFlags.HasFlag(ControlFlags.DiscretionaryAclProtected);

        var acl = new RawAcl(GenericAcl.AclRevision, 8);
        void Add(SecurityIdentifier sid, int rights, AceFlags flags) =>
            acl.InsertAce(acl.Count, new CommonAce(flags & ~AceFlags.Inherited, AceQualifier.AccessAllowed, rights, sid, false, null));
        var inherit = change.IsDirectory ? AceFlags.ContainerInherit | AceFlags.ObjectInherit : AceFlags.None;
        if (protect)
        {
            Add(System_, (int)FileSystemRights.FullControl, inherit);
            Add(Admins, (int)FileSystemRights.FullControl, inherit);
        }
        if (isRoot) Add(Users, (int)FileSystemRights.ReadAndExecute | (int)FileSystemRights.Synchronize, inherit);
        if (monitor) Add(Authenticated, (int)FileSystemRights.ReadAndExecute | (int)FileSystemRights.Synchronize, AceFlags.None);   // the journal's folder: list and traverse only
        else if (sd.DiscretionaryAcl is not null && !change.TakeOwnership)
            foreach (var ace in sd.DiscretionaryAcl.OfType<CommonAce>())
            {
                // a protected list keeps its inherited entries as its own; an unprotected one gets them again from the parent
                if (!protect && ace.AceFlags.HasFlag(AceFlags.Inherited)) continue;
                var sid = ace.SecurityIdentifier;
                if (sid.IsWellKnown(WellKnownSidType.CreatorOwnerSid)) continue;
                bool trusted = AuthStoreProtection.IsTrusted(sid.Value);
                if (trusted && protect && (sid == System_ || sid == Admins)) continue;
                if (ace.AceQualifier != AceQualifier.AccessAllowed)
                {
                    acl.InsertAce(0, new CommonAce(ace.AceFlags & ~AceFlags.Inherited, ace.AceQualifier, ace.AccessMask, sid, false, null));
                    continue;
                }
                var rights = trusted ? ace.AccessMask : DataRootGuard.ReadOnlyRights(ace.AccessMask);
                if (rights != 0) Add(sid, rights, ace.AceFlags);
            }
        Set(handle, DaclInfo | (protect ? ProtectedDacl : UnprotectedDacl), null, acl);
    }

    private static void Refuse(SafeFileHandle handle, string path)
    {
        var info = Information(handle);
        var attributes = (FileAttributes)info.FileAttributes;
        if (attributes.HasFlag(FileAttributes.ReparsePoint)) throw new IOException(path + " a devenit o legătură.");
        if (!attributes.HasFlag(FileAttributes.Directory) && info.NumberOfLinks > 1) throw new IOException(path + " are mai multe legături fizice (hard link).");
    }

    private static SafeFileHandle Open(string path, uint access, uint share)
    {
        var handle = CreateFileW(path, access, share, IntPtr.Zero, OpenExisting, BackupSemantics | OpenReparsePoint, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            var error = Marshal.GetLastWin32Error();
            handle.Dispose();
            throw new IOException(path + ": " + new Win32Exception(error).Message);
        }
        return handle;
    }

    private static FileInformation Information(SafeFileHandle handle) =>
        GetFileInformationByHandle(handle, out var info) ? info : throw new IOException(new Win32Exception(Marshal.GetLastWin32Error()).Message);

    private static RawSecurityDescriptor Descriptor(SafeFileHandle handle)
    {
        var error = GetSecurityInfo(handle, 1 /* SE_FILE_OBJECT */, OwnerInfo | DaclInfo, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, out var descriptor);
        if (error != 0) throw new IOException(new Win32Exception((int)error).Message);
        try
        {
            var bytes = new byte[GetSecurityDescriptorLength(descriptor)];
            Marshal.Copy(descriptor, bytes, 0, bytes.Length);
            return new RawSecurityDescriptor(bytes, 0);
        }
        finally { LocalFree(descriptor); }
    }

    private static void Set(SafeFileHandle handle, uint information, SecurityIdentifier? owner, RawAcl? dacl)
    {
        byte[]? ownerBytes = null, daclBytes = null;
        if (owner is not null) { ownerBytes = new byte[owner.BinaryLength]; owner.GetBinaryForm(ownerBytes, 0); }
        if (dacl is not null) { daclBytes = new byte[dacl.BinaryLength]; dacl.GetBinaryForm(daclBytes, 0); }
        var error = SetSecurityInfo(handle, 1, information, ownerBytes, IntPtr.Zero, daclBytes, IntPtr.Zero);
        if (error != 0) throw new IOException("drepturile nu au putut fi schimbate: " + new Win32Exception((int)error).Message);
    }

    /// <summary>A copy of the process token with the three privileges on, for one thread.</summary>
    private static SafeAccessTokenHandle PrivilegedToken()
    {
        using var identity = WindowsIdentity.GetCurrent(TokenAccessLevels.Duplicate | TokenAccessLevels.Query);
        const TokenAccessLevels access = TokenAccessLevels.Query | TokenAccessLevels.Duplicate | TokenAccessLevels.Impersonate | TokenAccessLevels.AdjustPrivileges;
        if (!DuplicateTokenEx(identity.AccessToken, (uint)access, IntPtr.Zero, 2 /* SecurityImpersonation */, 2 /* TokenImpersonation */, out var token))
            throw new IOException(new Win32Exception(Marshal.GetLastWin32Error()).Message);
        foreach (var name in new[] { "SeBackupPrivilege", "SeRestorePrivilege", "SeTakeOwnershipPrivilege" })
        {
            if (!LookupPrivilegeValueW(null, name, out var luid)) continue;
            var state = new TokenPrivileges { Count = 1, Luid = luid, Attributes = 2 /* SE_PRIVILEGE_ENABLED */ };
            AdjustTokenPrivileges(token, false, ref state, 0, IntPtr.Zero, IntPtr.Zero);
        }
        return token;
    }

    /// <summary>BY_HANDLE_FILE_INFORMATION. The times are pairs of 32-bit values there, so nothing is aligned to 8 bytes: without Pack every field after the first is read
    /// 4 bytes too far, and an ordinary file looks like one with thousands of hard links.</summary>
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct FileInformation
    {
        public uint FileAttributes;
        public long CreationTime, LastAccessTime, LastWriteTime;
        public uint VolumeSerialNumber, FileSizeHigh, FileSizeLow, NumberOfLinks, FileIndexHigh, FileIndexLow;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct TokenPrivileges { public uint Count; public long Luid; public uint Attributes; }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out FileInformation info);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr memory);

    [DllImport("advapi32.dll")]
    private static extern uint GetSecurityInfo(SafeFileHandle handle, int type, uint information, IntPtr owner, IntPtr group, IntPtr dacl, IntPtr sacl, out IntPtr descriptor);

    [DllImport("advapi32.dll")]
    private static extern uint SetSecurityInfo(SafeFileHandle handle, int type, uint information, byte[]? owner, IntPtr group, byte[]? dacl, IntPtr sacl);

    [DllImport("advapi32.dll")]
    private static extern uint GetSecurityDescriptorLength(IntPtr descriptor);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool LookupPrivilegeValueW(string? system, string name, out long luid);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool DuplicateTokenEx(SafeAccessTokenHandle token, uint access, IntPtr attributes, int impersonationLevel, int tokenType, out SafeAccessTokenHandle copy);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool AdjustTokenPrivileges(SafeAccessTokenHandle token, bool disableAll, ref TokenPrivileges state, int length, IntPtr previous, IntPtr returnLength);
}
