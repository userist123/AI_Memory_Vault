using System.Text.RegularExpressions;

namespace LogAnalyzer.Verification;

/// <summary>
/// The whole path of a file as an artifact writes it, split into its volume and the rest, so that two spellings of one file can be compared:
/// "C:\x\a.exe" (4688, Sysmon), "\Device\HarddiskVolume3\x\a.exe" (BAM, SRUM), "\VOLUME{…}\X\A.EXE" (Prefetch). The file name alone is never an object:
/// "System32\svchost.exe" and "AppData\svchost.exe" have the same last segment and are two programs.
/// </summary>
internal readonly record struct ObjectPath(string VolumeKind, string Volume, string Rest)
{
    private static readonly Regex VolumeRx = new(@"^(?:(?<letter>[A-Z]:)|\\(?<guid>VOLUME\{[^}\\]*\})|\\DEVICE\\(?<device>[^\\]+))(?=\\)",
        RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));

    /// <summary>The path, or null when the text is not a whole path (empty, a bare name, a relative path, an unresolved variable, a URL).</summary>
    public static ObjectPath? Of(string text)
    {
        var p = text.Trim().Trim('"').Replace('/', '\\').TrimEnd('\\').ToUpperInvariant();
        foreach (var prefix in new[] { @"\\?\UNC\", @"\??\UNC\" })
            if (p.StartsWith(prefix, StringComparison.Ordinal)) p = @"\\" + p[prefix.Length..];
        foreach (var prefix in new[] { @"\\?\", @"\??\", @"\\.\" })
            if (p.StartsWith(prefix, StringComparison.Ordinal)) p = p[prefix.Length..] is var rest && rest.StartsWith("VOLUME{", StringComparison.Ordinal) ? @"\" + rest : rest;
        if (VolumeRx.Match(p) is { Success: true } m)
        {
            var kind = m.Groups["letter"].Success ? "letter" : m.Groups["guid"].Success ? "guid" : "device";
            return new ObjectPath(kind, m.Groups[kind].Value, p[m.Length..]);
        }
        return p.Length > 1 && p[0] == '\\' && !p.StartsWith(@"\DEVICE\", StringComparison.Ordinal) && !p.StartsWith(@"\VOLUME{", StringComparison.Ordinal) ? new ObjectPath("", "", p) : null;
    }

    /// <summary>
    /// The same whole path. Volumes are compared only when both are written the same way (C: and D: are two files); a letter and a device or volume name cannot be
    /// compared from the timeline alone, so the rest of the path decides.
    /// </summary>
    public bool SameAs(ObjectPath other) =>
        Rest == other.Rest && (VolumeKind.Length == 0 || VolumeKind != other.VolumeKind || Volume == other.Volume);
}
