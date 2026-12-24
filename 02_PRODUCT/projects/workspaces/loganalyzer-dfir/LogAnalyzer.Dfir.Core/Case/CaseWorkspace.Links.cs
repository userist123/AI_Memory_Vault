using System.IO.Enumeration;
using LogAnalyzer.Dfir.Language;

namespace LogAnalyzer.Dfir.Case;

/// <summary>
/// R18C-3: a case folder can be prepared by somebody else, and the program that opens it runs as administrator. A link in it (junction, symbolic link) would make the program read and
/// write files outside the case; the audit line of the opening alone is enough to spoil a sealed log. A case that holds a link is refused before anything is written to it, and a path is
/// looked at again each time it is used, for a link made after the opening.
/// </summary>
public sealed partial class CaseWorkspace
{
    /// <summary>
    /// Refuses a case folder that is a link or holds one, at any level, with an <see cref="IOException"/> that names the path. The links ABOVE the case folder are not looked at: where the
    /// cases are kept (another disk, a mapped drive) is the choice of whoever uses the station, not of whoever prepared the case. No link is followed. A folder that cannot be listed stops
    /// the opening as well, with the system's own reason: what it holds cannot be told.
    /// </summary>
    public static void RefuseLinks(string root, CancellationToken ct = default)
    {
        var folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        if (IsLink(folder)) throw LinkRefused(folder);
        static bool Link(ref FileSystemEntry e) => e.Attributes.HasFlag(FileAttributes.ReparsePoint) && IsLink(e.ToFullPath());
        var links = new FileSystemEnumerable<string>(folder, (ref FileSystemEntry e) => e.ToFullPath(),
            new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0, IgnoreInaccessible = false })
        {
            ShouldIncludePredicate = (ref FileSystemEntry e) => { ct.ThrowIfCancellationRequested(); return Link(ref e); },
            ShouldRecursePredicate = (ref FileSystemEntry e) => !Link(ref e),
        };
        if (links.FirstOrDefault() is { } link) throw LinkRefused(link);
    }

    private static IOException LinkRefused(string link) => new(
        $"„{RoText.ReadablePath(link)}” este o legătură spre alt loc (joncțiune sau legătură simbolică): prin ea aplicația ar citi și ar scrie în afara folderului cazului. " +
        "Puneți în locul ei folderul sau fișierul propriu-zis și deschideți din nou cazul.");

    /// <summary>The path itself, never its target. What the account may not even look at is taken for a link; a disk that no longer answers is not: the read or the write that follows says so itself.</summary>
    private static bool IsLink(string path)
    {
        var entry = new FileInfo(path);
        FileAttributes attributes;
        try { attributes = entry.Attributes; }
        catch (UnauthorizedAccessException) { return true; }
        catch (IOException) { return false; }
        return LeadsElsewhere(attributes, () => entry.ResolveLinkTarget(returnFinalTarget: false) is not null);
    }

    /// <summary>
    /// A reparse point that has a target, or one whose target cannot be read. The other reparse points (a OneDrive file that is still in the cloud, a file Windows deduplicated) are plain
    /// files to whoever opens them and stay allowed.
    /// </summary>
    internal static bool LeadsElsewhere(FileAttributes attributes, Func<bool> hasTarget)
    {
        if ((int)attributes == -1 || !attributes.HasFlag(FileAttributes.ReparsePoint)) return false;   // -1: nothing exists at this path
        try { return hasTarget(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return true; }
    }

    /// <summary>The first link from the case folder down to <paramref name="full"/>, a path inside it; null when there is none.</summary>
    private string? LinkOnTheWay(string full)
    {
        if (IsLink(Path.TrimEndingDirectorySeparator(Root))) return Root;
        for (int at = Root.Length; ;)
        {
            at = full.IndexOf(Path.DirectorySeparatorChar, at + 1);
            var part = at < 0 ? full : full[..at];
            if (IsLink(part)) return part;
            if (at < 0) return null;
        }
    }

    /// <summary><paramref name="full"/>, a file or a folder of the case that is about to be written: refused when a link made after the opening would take the write outside the case.</summary>
    private string Own(string full) => LinkOnTheWay(full) is { } link ? throw LinkRefused(link) : full;
}
