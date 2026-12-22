using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using LogAnalyzer.Dfir.Auth;
using Microsoft.Win32.SafeHandles;

namespace LogAnalyzer.Dfir.IO;

/// <summary>
/// Windows part of <see cref="DataRootGuard"/>. Everything is read and changed through a handle opened on the item itself: a link is never followed, and what is copied, restricted or
/// deleted must be where its path says (an account that still owns an old folder can turn it into a link at any moment).
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsDataRootSystem : IDataRootSystem
{
    private const uint ReadControl = 0x20000, WriteDac = 0x40000, WriteOwner = 0x80000, ReadData = 0x1, ReadAttributes = 0x80;
    private const uint WriteAttributes = 0x100, DeleteItem = 0x10000, GenericWrite = 0x40000000;
    private const uint ShareRead = 1, ShareWrite = 2, ShareDelete = 4, ShareAll = ShareRead | ShareWrite | ShareDelete, CreateNew = 1, OpenExisting = 3;
    private const uint BackupSemantics = 0x02000000, OpenReparsePoint = 0x00200000;
    private const uint OwnerInfo = 1, DaclInfo = 4, ProtectedDacl = 0x80000000, UnprotectedDacl = 0x20000000;
    private const int FileNotFound = 2, PathNotFound = 3, AccessDenied = 5, SharingViolation = 32, LockViolation = 33, NotEmpty = 145;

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

    /// <summary>What is above the data folder may be reached through a junction or a short name; the data folder itself may not, so only the folder above it is followed.</summary>
    public string Resolve(string fullPath)
    {
        var parent = Path.GetDirectoryName(fullPath) ?? throw new IOException("folderul de date nu poate fi o unitate de disc");
        using var handle = Open(parent, ReadAttributes, ShareAll, BackupSemantics);
        return Path.Combine(Final(handle), Path.GetFileName(fullPath));
    }

    public EntryFacts Read(string fullPath)
    {
        using var handle = Open(fullPath, ReadControl | ReadAttributes, ShareAll);
        var info = Information(handle);
        var sd = Descriptor(handle);
        var aces = new List<(string, int)>();
        if (sd.DiscretionaryAcl is null) aces.Add(("S-1-1-0", 0x10000000));   // no DACL: everyone may do everything
        else
            foreach (var ace in sd.DiscretionaryAcl.OfType<CommonAce>().Where(a => a.AceQualifier == AceQualifier.AccessAllowed))
                aces.Add((ace.SecurityIdentifier.Value, ace.AccessMask));
        return new EntryFacts(sd.Owner?.Value ?? "", aces, (int)info.NumberOfLinks, (long)info.FileSizeHigh << 32 | info.FileSizeLow);
    }

    public void CreateFolder(string fullPath, DataRootRights rights)
    {
        if (DataRootTakeOver.Exists(fullPath)) throw new IOException("numele este deja folosit");
        if (rights == DataRootRights.AdministratorsOnly) { AuthStoreProtection.CreateForAdministrators(fullPath); return; }
        if (rights == DataRootRights.Inherited)
        {
            Directory.CreateDirectory(fullPath);
            using var handle = Open(fullPath, WriteOwner | ReadAttributes, ShareAll);
            Set(handle, OwnerInfo, Admins, null);
            return;
        }
        var sec = new DirectorySecurity();
        sec.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        const InheritanceFlags all = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
        sec.AddAccessRule(new FileSystemAccessRule(System_, FileSystemRights.FullControl, all, PropagationFlags.None, AccessControlType.Allow));
        sec.AddAccessRule(new FileSystemAccessRule(Admins, FileSystemRights.FullControl, all, PropagationFlags.None, AccessControlType.Allow));
        sec.AddAccessRule(rights == DataRootRights.Monitor
            ? new FileSystemAccessRule(Authenticated, FileSystemRights.ReadAndExecute, InheritanceFlags.None, PropagationFlags.None, AccessControlType.Allow)
            : new FileSystemAccessRule(Users, FileSystemRights.ReadAndExecute, all, PropagationFlags.None, AccessControlType.Allow));
        sec.SetOwner(Admins);
        new DirectoryInfo(fullPath).Create(sec);     // does nothing when someone made it meanwhile: the scan that follows judges it
    }

    public FileStream OpenRead(string fullPath)
    {
        var handle = Open(fullPath, ReadData | ReadAttributes, ShareAll);
        try
        {
            Check(handle, fullPath);
            return new FileStream(handle, FileAccess.Read, bufferSize: 0);
        }
        catch { handle.Dispose(); throw; }
    }

    public FileStream CreateFile(string fullPath, DataRootRights rights)
    {
        SafeFileHandle handle = null!;
        Patiently(() =>
        {
            handle = CreateFileW(Long(fullPath), GenericWrite | WriteOwner | WriteDac | ReadAttributes, 0, IntPtr.Zero, CreateNew, BackupSemantics | OpenReparsePoint, IntPtr.Zero);
            return handle.IsInvalid ? Marshal.GetLastWin32Error() : 0;
        });
        try
        {
            Set(handle, OwnerInfo, Admins, null);
            if (rights == DataRootRights.AdministratorsOnly)
            {
                var acl = new RawAcl(GenericAcl.AclRevision, 2);
                foreach (var sid in new[] { System_, Admins })
                    acl.InsertAce(acl.Count, new CommonAce(AceFlags.None, AceQualifier.AccessAllowed, (int)FileSystemRights.FullControl, sid, false, null));
                Set(handle, DaclInfo | ProtectedDacl, null, acl);
            }
            return new FileStream(handle, FileAccess.Write, bufferSize: 0);
        }
        catch { handle.Dispose(); throw; }
    }

    public void Rename(string from, string to) => Patiently(() => MoveFileExW(Long(from), Long(to), 0) ? 0 : Marshal.GetLastWin32Error());

    public void Delete(string fullPath) => Patiently(() =>
    {
        using var handle = CreateFileW(Long(fullPath), DeleteItem | ReadAttributes | WriteAttributes, ShareAll, IntPtr.Zero, OpenExisting, BackupSemantics | OpenReparsePoint, IntPtr.Zero);
        if (handle.IsInvalid) return Marshal.GetLastWin32Error();
        InPlace(handle, fullPath);
        var attributes = (FileAttributes)Information(handle).FileAttributes;
        if (attributes.HasFlag(FileAttributes.ReadOnly))
        {
            attributes &= ~FileAttributes.ReadOnly;
            var basic = new BasicInformation { FileAttributes = (uint)(attributes == 0 ? FileAttributes.Normal : attributes) };      // the times are 0 = unchanged
            if (!SetFileInformationByHandle(handle, 0 /* FileBasicInfo */, ref basic, (uint)Marshal.SizeOf<BasicInformation>())) return Marshal.GetLastWin32Error();
        }
        byte delete = 1;
        return SetFileInformationByHandle(handle, 4 /* FileDispositionInfo */, ref delete, sizeof(byte)) ? 0 : Marshal.GetLastWin32Error();
    });

    /// <summary>
    /// A virus scanner holds a new file for a moment, and a deleted file keeps its name (it cannot be made again, and its folder is not empty) until the last handle on it is closed.
    /// What does not pass by itself is said as Windows says it: a folder in which something is open gives „access denied”, not „in use”.
    /// </summary>
    private static void Patiently(Func<int> call)
    {
        for (int attempt = 0; ; attempt++)
        {
            var error = call();
            if (error == 0) return;
            if (error is not (AccessDenied or SharingViolation or LockViolation or NotEmpty)) throw Failure(error);
            if (attempt == 20)
            {
                var why = error is SharingViolation or LockViolation ? "este ținut deschis de un program" : "Windows refuză operația, de obicei pentru că un program ține deschis ceva din el";
                throw new IOException(why + " (de exemplu o fereastră Explorer); închideți programul sau reporniți calculatorul");
            }
            Thread.Sleep(100);
        }
    }

    public void Apply(string root, DataRootChange change)
    {
        var full = change.Path.Length == 0 ? root : Path.Combine(root, change.Path.Replace('/', Path.DirectorySeparatorChar));
        using var handle = OpenForRights(full);
        Check(handle, full);
        var sd = Descriptor(handle);
        var rights = DataRootGuard.RightsOf(change.Path);
        bool auth = DataRootGuard.Under(change.Path, DataRootGuard.Auth);
        bool protect = rights != DataRootRights.Inherited || !change.Inherit && sd.ControlFlags.HasFlag(ControlFlags.DiscretionaryAclProtected);

        var acl = new RawAcl(GenericAcl.AclRevision, 8);
        void Add(SecurityIdentifier sid, int mask, AceFlags flags) =>
            acl.InsertAce(acl.Count, new CommonAce(flags & ~AceFlags.Inherited, AceQualifier.AccessAllowed, mask, sid, false, null));
        var inherit = change.IsDirectory ? AceFlags.ContainerInherit | AceFlags.ObjectInherit : AceFlags.None;
        if (protect)
        {
            Add(System_, (int)FileSystemRights.FullControl, inherit);
            Add(Admins, (int)FileSystemRights.FullControl, inherit);
        }
        if (rights == DataRootRights.Root) Add(Users, (int)FileSystemRights.ReadAndExecute | (int)FileSystemRights.Synchronize, inherit);
        if (rights == DataRootRights.Monitor)      // the journal's folder: list and traverse only
            Add(Authenticated, (int)FileSystemRights.ReadAndExecute | (int)FileSystemRights.Synchronize, AceFlags.None);
        else if (rights != DataRootRights.AdministratorsOnly && !change.Inherit && sd.DiscretionaryAcl is not null)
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
                var kept = trusted ? ace.AccessMask : auth ? 0 : DataRootGuard.ReadOnlyRights(ace.AccessMask);
                if (kept != 0) Add(sid, kept, ace.AceFlags);
            }
        Set(handle, DaclInfo | (protect ? ProtectedDacl : UnprotectedDacl), null, acl);
        // Windows adds the entries of the folder above to an unprotected list. If it did not, nobody could open the item any more: the administrators then get an entry of their own.
        if (protect || Descriptor(handle).DiscretionaryAcl is not { } now) return;
        if (now.OfType<CommonAce>().Any(a => a.AceQualifier == AceQualifier.AccessAllowed && a.SecurityIdentifier == Admins)) return;
        Add(System_, (int)FileSystemRights.FullControl, inherit);
        Add(Admins, (int)FileSystemRights.FullControl, inherit);
        Set(handle, DaclInfo | UnprotectedDacl, null, acl);
    }

    /// <summary>An account that may read a file may also hold it open without sharing. That keeps others from its content, not from its rights.</summary>
    private static SafeFileHandle OpenForRights(string path)
    {
        const uint access = ReadControl | WriteDac | ReadAttributes;
        var handle = CreateFileW(Long(path), access | ReadData, ShareAll, IntPtr.Zero, OpenExisting, BackupSemantics | OpenReparsePoint, IntPtr.Zero);
        if (!handle.IsInvalid) return handle;
        handle.Dispose();
        return Open(path, access, ShareAll);
    }

    private static void Check(SafeFileHandle handle, string path)
    {
        var info = Information(handle);
        var attributes = (FileAttributes)info.FileAttributes;
        if (attributes.HasFlag(FileAttributes.ReparsePoint)) throw new IOException("a devenit o legătură");
        if (!attributes.HasFlag(FileAttributes.Directory) && info.NumberOfLinks > 1) throw new IOException("are mai multe legături fizice (hard link)");
        InPlace(handle, path);
    }

    private static void InPlace(SafeFileHandle handle, string path)
    {
        if (!Final(handle).Equals(Long(path), StringComparison.OrdinalIgnoreCase)) throw new IOException("nu mai este la locul lui (un folder de deasupra a devenit o legătură)");
    }

    /// <summary>The form of a path that has no length limit and is taken as it is written (a name may end in a dot or a space). Windows does not accept „/” in this form.</summary>
    private static string Long(string path)
    {
        path = path.Replace('/', '\\');      // never part of a name
        return path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path : path.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + path[2..] : @"\\?\" + path;
    }

    private static SafeFileHandle Open(string path, uint access, uint share, uint flags = BackupSemantics | OpenReparsePoint)
    {
        var handle = CreateFileW(Long(path), access, share, IntPtr.Zero, OpenExisting, flags, IntPtr.Zero);
        if (!handle.IsInvalid) return handle;
        var error = Marshal.GetLastWin32Error();
        handle.Dispose();
        throw Failure(error);
    }

    /// <summary>The reason only: the caller names the item.</summary>
    private static Exception Failure(int error) => error switch
    {
        FileNotFound or PathNotFound => new FileNotFoundException(new Win32Exception(error).Message),
        AccessDenied => new UnauthorizedAccessException(new Win32Exception(error).Message),
        SharingViolation or LockViolation => new IOException("este ținut deschis de un program"),
        _ => new IOException(new Win32Exception(error).Message),
    };

    /// <summary>The real path of what the handle opened, in the form of <see cref="Long"/>.</summary>
    private static string Final(SafeFileHandle handle)
    {
        var text = new char[512];
        var length = GetFinalPathNameByHandleW(handle, text, (uint)text.Length, 0);
        if (length >= text.Length)
        {
            text = new char[length + 1];
            length = GetFinalPathNameByHandleW(handle, text, (uint)text.Length, 0);
        }
        if (length == 0 || length >= text.Length) throw Failure(Marshal.GetLastWin32Error());
        return new string(text, 0, (int)length);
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

    /// <summary>FILE_BASIC_INFO: four 64-bit times (0 = leave as it is), the attributes, 4 bytes of padding.</summary>
    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    private struct BasicInformation { public long CreationTime, LastAccessTime, LastWriteTime, ChangeTime; public uint FileAttributes; }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct TokenPrivileges { public uint Count; public long Luid; public uint Attributes; }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out FileInformation info);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle handle, [Out] char[] path, uint size, uint flags);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool MoveFileExW(string from, string to, uint flags);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle handle, int kind, ref BasicInformation info, uint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle handle, int kind, ref byte delete, uint size);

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
