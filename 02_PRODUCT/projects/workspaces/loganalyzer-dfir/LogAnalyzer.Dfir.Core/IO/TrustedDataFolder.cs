using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using LogAnalyzer.Dfir.Auth;

namespace LogAnalyzer.Dfir.IO;

/// <summary>The owner and the allow-ACEs (SID, rights mask) of one folder.</summary>
public sealed record FolderAclFacts(string OwnerSid, IReadOnlyList<(string Sid, int Rights)> AllowAces);

/// <summary>
/// Whether a folder of the application data may be trusted by the elevated application: a standard user must not have been able to write into it,
/// to own it or anything in it, to replace it (through the data folder above it) or to make it a link. When this holds, no standard user can change
/// the folder between the check and the use. The owner / ACL rule itself is <see cref="AuthStoreProtection"/>'s; nothing is repaired here.
/// </summary>
public static class TrustedDataFolder
{
    /// <summary>Delete, DeleteSubdirectoriesAndFiles, ChangePermissions, TakeOwnership, GENERIC_ALL: what lets a holder replace a folder below.</summary>
    private const int ReplaceMask = 0x10000 | 0x40 | 0x40000 | 0x80000 | 0x10000000;

    /// <summary>
    /// "" when the folder may be used, otherwise the reason (never throws). <paramref name="contents"/> checks the folder and everything in it,
    /// <paramref name="parent"/> reads the data folder above it (tests pass both; in the application they are null and Windows is asked).
    /// A folder that does not exist yet is judged by its parent only.
    /// </summary>
    public static string Problem(string dir, Func<string, StoreAclResult>? contents = null, Func<string, FolderAclFacts>? parent = null)
    {
        if (!OperatingSystem.IsWindows() && (contents is null || parent is null)) return "";
        try
        {
            var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dir));
            var above = Path.GetDirectoryName(full);
            if (above is not null && Directory.Exists(above))
            {
                if (IsLink(above)) return $"{above} este o legătură (junction), nu un folder.";
                var facts = parent is not null ? parent(above) : OperatingSystem.IsWindows() ? Read(above) : null;
                if (facts is null) return "drepturile folderului de date nu pot fi verificate.";
                var problems = AuthStoreProtection.Evaluate(above, facts.OwnerSid, facts.AllowAces.Where(a => (a.Rights & ReplaceMask) != 0));
                if (problems.Count > 0) return string.Join("; ", problems);
            }
            if (!Directory.Exists(full)) return "";
            if (IsLink(full)) return $"{full} este o legătură (junction), nu un folder.";
            // links are looked for before the recursive rights check, which would follow them; the walk itself does not
            var options = new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false };
            var pending = new Stack<string>([full]);
            while (pending.Count > 0)
                foreach (var entry in Directory.EnumerateFileSystemEntries(pending.Pop(), "*", options))
                {
                    if (IsLink(entry)) return $"{entry} este o legătură.";
                    if (Directory.Exists(entry)) pending.Push(entry);
                }
            var result = contents is not null ? contents(full) : OperatingSystem.IsWindows() ? AuthStoreProtection.CheckDirectory(full) : null;
            if (result is null) return "drepturile folderului nu pot fi verificate.";
            return result.Protected ? "" : string.Join("; ", result.Problems.Take(4));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return $"drepturile folderului nu pot fi verificate ({ex.GetType().Name}: {ex.Message}).";
        }
    }

    private static bool IsLink(string path) => File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint);

    [SupportedOSPlatform("windows")]
    private static FolderAclFacts Read(string dir)
    {
        var sec = new DirectoryInfo(dir).GetAccessControl();
        var aces = sec.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>()
            // an inherit-only entry applies to the children, not to this folder
            .Where(r => r.AccessControlType == AccessControlType.Allow && !r.PropagationFlags.HasFlag(PropagationFlags.InheritOnly))
            .Select(r => (((SecurityIdentifier)r.IdentityReference).Value, (int)r.FileSystemRights))
            .ToList();
        return new FolderAclFacts(sec.GetOwner(typeof(SecurityIdentifier))?.Value ?? "", aces);
    }
}
