namespace LogAnalyzer.Dfir.IO;

/// <summary>Where a path taken from the station's data points, told from its text and the type of its drive alone.</summary>
public enum PathPlace { ThisStation, Network, Unclear }

/// <summary>
/// „Is this a file of this station?”, asked BEFORE anything is opened, listed, hashed or checked at a path that comes from the station's own data (the target of a
/// Startup shortcut, a Run value, the image of a running program, a redirected folder). Any standard user can write such a path; when it names another computer, the
/// elevated program that opens it makes Windows sign in there with the administrator's account (R18C-2), and the Insula edition promises no network call at all.
/// What is not opened is said with <see cref="WhyNotOpened"/>: it is never „unsigned” and never „missing”.
/// </summary>
public static class StationPath
{
    /// <summary>How every answer of <see cref="WhyNotOpened"/> ends, so that a rule reading a saved snapshot recognises it.</summary>
    public const string NotOpened = "nu a fost deschis, semnătura nu este verificată";

    private const int MaxLinks = 32;

    /// <summary>
    /// How a target written in the names of the system itself begins (\??\GLOBALROOT\Device\Mup\server\share, \RPC Control\x), not in those of a drive. .NET cuts the \??\, and what remains
    /// reads like a folder next to the link, or at the root of its drive, while Windows opens a device or another computer.
    /// </summary>
    private static readonly string[] SystemNames = ["GLOBALROOT", "Global", "GLOBAL??", "DosDevices", "Device", "RPC Control", "Sessions", "BaseNamedObjects"];

    /// <summary>For listing a folder with its subfolders: a junction or symbolic link is not followed, so the listing never leaves the station.</summary>
    public static EnumerationOptions WithoutLinks => new() { RecurseSubdirectories = true, IgnoreInaccessible = false, MatchType = MatchType.Win32, AttributesToSkip = FileAttributes.ReparsePoint };

    /// <summary>
    /// The place of a path; the path itself is never touched. A share in any spelling (\\server\share, //server/share, \\?\UNC\, \\.\UNC\, \??\UNC\, \\server@SSL\) and a letter
    /// mapped to one are <see cref="PathPlace.Network"/>. Anything that is not a whole, ordinary path on a drive of this station (relative, device namespace, a variable
    /// that did not expand, a letter without a drive here: the letters mapped by the user are not seen by an elevated program) is <see cref="PathPlace.Unclear"/>.
    /// </summary>
    public static PathPlace PlaceOf(string? path, Func<string, DriveType>? driveType = null)
    {
        var p = path ?? "";
        // only these two exact spellings keep the rest of the path as it is written; in //?/ and \\.\ Windows still works out „..”, which can climb to UNC\
        bool extended = p.StartsWith(@"\\?\", StringComparison.Ordinal) || p.StartsWith(@"\??\", StringComparison.Ordinal);
        p = p.Replace('/', '\\');
        if (p.StartsWith(@"\\?\", StringComparison.Ordinal) || p.StartsWith(@"\\.\", StringComparison.Ordinal) || p.StartsWith(@"\??\", StringComparison.Ordinal))
        {
            p = p[4..];
            if (p.StartsWith(@"UNC\", StringComparison.OrdinalIgnoreCase)) return PathPlace.Network;
            if (!extended || p.Split('\\').Any(s => s is "." or "..")) return PathPlace.Unclear;
        }
        else if (p.StartsWith(@"\\", StringComparison.Ordinal)) return PathPlace.Network;
        if (p.Length < 3 || !char.IsAsciiLetter(p[0]) || p[1] != ':' || p[2] != '\\') return PathPlace.Unclear;
        // a stream name, or a part ending in a space or a dot, is opened by Windows under another name than the one that is checked
        if (p.IndexOf(':', 2) >= 0 || p.Split('\\').Any(s => s.Length > 0 && s is not ("." or "..") && s[^1] is ' ' or '.')) return PathPlace.Unclear;
        return (driveType ?? DriveTypeOf)(p[..3]) switch
        {
            DriveType.Network => PathPlace.Network,
            DriveType.Fixed or DriveType.Removable or DriveType.CDRom or DriveType.Ram => PathPlace.ThisStation,
            _ => PathPlace.Unclear,
        };
    }

    /// <summary>True when the text alone names another computer: for a rule that reads a saved snapshot, where the drives are those of another station.</summary>
    public static bool NamesAnotherComputer(string? path) => PlaceOf(path, _ => DriveType.Fixed) == PathPlace.Network;

    /// <summary>„” when the file may be opened, else the words that stand in place of its signature: „pe rețea: nu a fost deschis, semnătura nu este verificată”.</summary>
    public static string WhyNotOpened(string? path, Func<string, DriveType>? driveType = null, Func<string, string?>? linkTarget = null) =>
        OffStation(path, driveType, linkTarget) is { Length: > 0 } why ? $"{why}: {NotOpened}" : "";

    /// <summary>
    /// „” when the path and every link on its way stay on this station, else why it is not opened. A standard user can turn a folder of his into a junction to a stick that
    /// carries a symbolic link to a share, so each part is looked at from the root down, by its own attributes, and nothing is asked behind a link that leaves the station.
    /// <paramref name="linkTarget"/>: null = not a link, „” = a link that cannot be read (refused), else the text of its target.
    /// </summary>
    public static string OffStation(string? path, Func<string, DriveType>? driveType = null, Func<string, string?>? linkTarget = null)
    {
        var p = path ?? "";
        // development and tests on another system: /tmp/… is an ordinary path there
        if (!OperatingSystem.IsWindows() && driveType is null && p.StartsWith('/') && PlaceOf(p) != PathPlace.Network) return "";
        linkTarget ??= LinkTargetOf;
        for (int links = 0; links <= MaxLinks; links++)
        {
            var place = PlaceOf(p, driveType);
            if (place == PathPlace.Network) return links == 0 ? "pe rețea" : "o legătură din cale duce pe alt calculator";
            if (place == PathPlace.Unclear)
                return links > 0 ? "o legătură din cale nu duce la un disc cu literă al acestei stații"
                    : PlaceOf(p, _ => DriveType.Fixed) == PathPlace.ThisStation
                        ? "discul nu se vede de aici (poate fi o unitate de rețea a utilizatorului sau un suport scos)"
                        : "calea nu este una obișnuită, de pe un disc al acestei stații";
            p = p.Replace('/', '\\');
            if (p[0] == '\\') p = p[4..];   // \\?\C:\… and \??\C:\… are the same file as C:\…
            var real = p[..2];
            var parts = Parts(p[3..]);
            string? next = null;
            for (int i = 0; i < parts.Count && next is null; i++)
            {
                var parent = real;
                real += "\\" + parts[i];
                if (linkTarget(real) is not { } target) continue;
                if (target.Length == 0) return "o legătură din cale nu a putut fi citită";
                target = target.Replace('/', '\\');
                if (!target.StartsWith(@"\\", StringComparison.Ordinal) && SystemNames.Contains(target.TrimStart('\\').Split('\\')[0], StringComparer.OrdinalIgnoreCase)) target = @"\??\" + target;
                // a volume mounted in a folder has no letter; its target is written with or without \\?\ and would otherwise read like a relative one
                if (target.StartsWith("Volume{", StringComparison.OrdinalIgnoreCase)) target = @"\\?\" + target;
                else if (target.StartsWith(@"UNC\", StringComparison.OrdinalIgnoreCase)) target = @"\\" + target[4..];
                else if (target[0] == '\\' && !target.StartsWith(@"\\", StringComparison.Ordinal) && !target.StartsWith(@"\??\", StringComparison.Ordinal)) target = parent[..2] + target;
                else if (target[0] != '\\' && (target.Length < 2 || target[1] != ':')) target = parent + "\\" + target;
                next = target.TrimEnd('\\') + "\\" + string.Join('\\', parts.Skip(i + 1));
            }
            if (next is null) return "";
            p = next;
        }
        return "calea trece prin prea multe legături";
    }

    /// <summary>The parts of the path with „.” and „..” worked out from the text, as Windows does before it opens anything.</summary>
    private static List<string> Parts(string relative)
    {
        var parts = new List<string>();
        foreach (var s in relative.Split('\\', StringSplitOptions.RemoveEmptyEntries))
        {
            if (s == ".") continue;
            if (s != "..") parts.Add(s);
            else if (parts.Count > 0) parts.RemoveAt(parts.Count - 1);
        }
        return parts;
    }

    /// <summary>GetDriveType: read on this station, no share is contacted.</summary>
    private static DriveType DriveTypeOf(string root)
    {
        try { return new DriveInfo(root).DriveType; }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException) { return DriveType.Unknown; }
    }

    /// <summary>The target begins with a drive, a share or a volume, so it reads one way only.</summary>
    private static bool NamesItsPlace(string target) => target.Replace('/', '\\') is var t && (t.StartsWith(@"\\", StringComparison.Ordinal) || t.StartsWith(@"\??\", StringComparison.Ordinal)
        || (t.Length >= 2 && t[1] == ':') || t.StartsWith(@"UNC\", StringComparison.OrdinalIgnoreCase) || t.StartsWith("Volume{", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// A target without a drive, told apart by what .NET gives for the whole path: a relative one is joined to the folder of the link, an absolute one is left as it is.
    /// The relative one is returned in a form that reads one way only; the absolute one with its \??\ back, which <see cref="PlaceOf"/> refuses; „” when there is no answer.
    /// </summary>
    internal static string RelativeOrRefused(string link, string target, string? whole) =>
        whole is null ? "" : whole == target ? @"\??\" + target : target[0] is '\\' or '/' ? link[..2] + target : @".\" + target;

    private static string? LinkTargetOf(string path)
    {
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0) return null;
            if (new FileInfo(path).LinkTarget is { Length: > 0 } target)
            {
                if (NamesItsPlace(target)) return target;
                // with a ~ the question below would make .NET look up the short names along the target itself, wherever it leads: it is not asked, and the link stays unread
                return path.Contains('~') || target.Contains('~') ? "" : RelativeOrRefused(path, target, File.ResolveLinkTarget(path, returnFinalTarget: false)?.ToString());
            }
            // the other kinds (a file kept in the cloud, an alias of a Store program) are not links to a path: null; a link that cannot be read throws
            return File.ResolveLinkTarget(path, returnFinalTarget: false) is null ? null : "";
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return ""; }
    }
}
