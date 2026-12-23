using System.Globalization;
using System.Text;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Parsing;
using LogAnalyzer.Dfir.RemoteTools;

namespace LogAnalyzer.Dfir.FileSystem;

/// <summary>
/// The text files the Program Compatibility Assistant of Windows 11 (22H2 and later) keeps in <c>%SystemRoot%\appcompat\pca</c>.
/// <c>PcaAppLaunchDic.txt</c>: one line per program started from the Windows shell, „full path|yyyy-MM-dd HH:mm:ss.fff” (the last start, UTC).
/// <c>PcaGeneralDb0.txt</c> / <c>PcaGeneralDb1.txt</c>: one line per note about a program, eight fields: time (UTC), code, path, product, company, version, program id, text.
/// The meaning of the code is not documented and is not interpreted. The files have no account and no signature, and an administrator can change them, so:
/// the encoding is decided by the bytes, line by line where it can differ; a line that does not have the known columns is counted, never guessed; a date outside the
/// calendar, before <see cref="MinYear"/> or in the future is kept as written and never placed on the timeline; size, lines and characters are limited and every limit is said.
/// </summary>
public sealed class PcaLaunchParser : EvidenceParserBase
{
    public const string EventSource = "PCA";
    public const string LaunchSourceType = "pca_launch", GeneralSourceType = "pca_general";
    public const string LaunchFileName = "PcaAppLaunchDic.txt";
    public static readonly string[] FileNames = [LaunchFileName, "PcaGeneralDb0.txt", "PcaGeneralDb1.txt"];

    public const int MaxReadBytes = 8 * 1024 * 1024;
    public const int MaxLines = 50_000;
    /// <summary>Longest line that is read (a Windows path has at most 32 767 characters).</summary>
    public const int MaxLineChars = 33_000;
    private const int MaxPathChars = 1024, MaxTextChars = 256;
    /// <summary>The files appeared with Windows 11 22H2; an earlier year is a wrong clock or a written date, not a start.</summary>
    public const int MinYear = 2021;

    // the code page of this computer; tests give another one
    private readonly Func<Encoding> _ansi;
    private readonly Func<DateTime> _nowUtc;

    public PcaLaunchParser() : this(null, null) { }

    internal PcaLaunchParser(Func<Encoding>? ansi, Func<DateTime>? nowUtc)
    {
        // 0 = the code page of the Windows that runs the analysis; there is none elsewhere
        _ansi = ansi ?? (static () => CodePagesEncodingProvider.Instance.GetEncoding(0) ?? CodePagesEncodingProvider.Instance.GetEncoding(1252)!);
        _nowUtc = nowUtc ?? (static () => DateTime.UtcNow);
    }

    // this application's own programs: the start of the one that makes the analysis is in the list of the station
    private static readonly HashSet<string> OwnPrograms = new(new[] { "Standalone", "Retea", "Internet", "AirGapped", "Network", "LicenseManager", "KeyGen" }.Select(n => $"LogAnalyzer.{n}.exe"), StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// A row the rules may count as a program started: a line of the list of starts (never a note), and never this application. That is the program in the folder it runs from now: a file with its
    /// name in any other place can be anything, and its start is a start.
    /// </summary>
    public static bool IsStart(TimelineEvent e) => IsStart(e, AppContext.BaseDirectory);

    internal static bool IsStart(TimelineEvent e, string ownFolder) => e.Source == EventSource && e.EventId == "Launch" && !IsOwn(e.Path, ownFolder);

    private static bool IsOwn(string path, string ownFolder)
    {
        var name = WinPath.GetFileName(path);
        return OwnPrograms.Contains(name) && path[..^name.Length].TrimEnd('\\', '/').Equals(ownFolder.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The evidence type of a file with exactly this name; null for any other name.</summary>
    public static string? SourceTypeOf(string fileName) =>
        fileName.Equals(LaunchFileName, StringComparison.OrdinalIgnoreCase) ? LaunchSourceType
        : FileNames.Contains(fileName, StringComparer.OrdinalIgnoreCase) ? GeneralSourceType : null;

    public override ParserDescriptor Descriptor { get; } = new()
    {
        ParserId = "PcaLaunchParser", Version = "1.0", Artifact = "Asistentul de compatibilitate Windows (PCA): PcaAppLaunchDic.txt, PcaGeneralDb0.txt și PcaGeneralDb1.txt",
        SourceTypes = [LaunchSourceType, GeneralSourceType], FileNames = FileNames,
        // plain text without a signature; the other names are what one hostile first line can make the text look like, and an empty file is an empty list
        Fingerprints = ["unknown", "json", "empty", "task_xml", "auditpol_csv", "usn_fsutil", "setupapi_dev", "pfirewall"],
        SupportedOs = "Windows 11 22H2 și mai nou (text, citit în cod gestionat)",
        FormatVersions = ["PcaAppLaunchDic.txt: cale|ora ultimei porniri (UTC), un program pe rând", "PcaGeneralDb0.txt / PcaGeneralDb1.txt: opt câmpuri pe rând (oră UTC, cod, cale, produs, producător, versiune, identificator, text)"],
        Limitations =
        [
            "PcaAppLaunchDic.txt păstrează un singur rând pe program, cu ultima pornire din interfața Windows (Explorer, desktop, meniul Start); pornirile din linia de comandă, din servicii și din activități planificate nu apar.",
            "Fișierele nu spun ce cont a pornit programul și nici de câte ori.",
            "Sunt fișiere text simple: un administrator le poate modifica sau șterge fără urmă în ele.",
            "PcaGeneralDb0.txt și PcaGeneralDb1.txt: textul este cel scris de Windows (în engleză), iar sensul codului numeric nu este documentat și nu este interpretat.",
            $"Se citesc cel mult {MaxReadBytes / (1024 * 1024)} MB și {MaxLines} de rânduri din fiecare fișier; restul, rândurile necitite și orele imposibile sunt raportate ca lacune.",
        ],
        Status = ParserMaturity.Tested,
        Validation = "PcaLaunchParserTests: fișiere sintetice în toate codările, rânduri ostile și limite; citire de control pe un eșantion public din Windows 11 (55 + 176 de rânduri, niciunul necitit)",
    };

    protected override void ParseCore(EvidenceItem item, string fullPath, IEventSink sink, ParseResult result, CancellationToken ct)
    {
        var file = RemoteToolLogText.Sane(WinPath.GetFileName(item.OriginalName.Length > 0 ? item.OriginalName : fullPath), 128);
        bool launch = item.SourceType == LaunchSourceType || item.SourceType != GeneralSourceType && SourceTypeOf(Path.GetFileName(fullPath)) != GeneralSourceType;
        byte[] data;
        long size;
        using (var fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            size = fs.Length;
            data = new byte[(int)Math.Min(size, MaxReadBytes)];
            fs.ReadExactly(data);
        }

        var limit = _nowUtc() + RemoteToolLogText.FutureTolerance;
        int lineNo = 0, unreadable = 0, badTimes = 0, ansiLines = 0;
        bool tooMany = false;
        foreach (var (text, isAnsi) in Lines(data, size > data.Length))
        {
            if ((++lineNo & 0xFFF) == 0) ct.ThrowIfCancellationRequested();
            if (lineNo > MaxLines) { tooMany = true; break; }
            if (text is null) { unreadable++; continue; }         // longer than any path
            if (string.IsNullOrWhiteSpace(text)) continue;
            // more columns than the known ones is another format: nothing is guessed from it
            var f = text.Split('|', launch ? 3 : 8);
            if (f.Length != (launch ? 2 : 8) || !f[launch ? 0 : 2].Any(char.IsLetterOrDigit)) { unreadable++; continue; }
            if (isAnsi) ansiLines++;
            var written = f[launch ? 1 : 0].Trim();
            var time = TimeOf(written, limit);
            if (!time.IsKnown) badTimes++;
            sink.Add(launch ? LaunchEvent(item, file, lineNo, text, f, written, time) : GeneralEvent(item, file, lineNo, text, f, written, time));
            result.Records++;
        }

        result.MalformedRecords += unreadable;
        const string Alternative = "Fișierul original din caz; Prefetch, BAM, UserAssist, Amcache pentru aceleași programe";
        if (unreadable > 0)
            result.Gaps.Add(new EvidenceGap(file, EvidenceStatus.Partial, $"{RoText.Count(unreadable, "rând nu are", "rânduri nu au")} forma cunoscută și nu {(unreadable == 1 ? "a fost citit" : "au fost citite")}",
                "Programele de pe acele rânduri lipsesc din cronologie", Alternative, "Posibil"));
        if (badTimes > 0)
            result.Gaps.Add(new EvidenceGap(file, EvidenceStatus.Partial, $"{RoText.Count(badTimes, "rând are", "rânduri au")} o oră care nu poate fi reală (dată inexistentă, dinaintea anului {MinYear} sau din viitor)",
                "Programele sunt în listă, fără loc pe cronologie; ora scrisă în fișier este păstrată", Alternative, "Nu"));
        if (ansiLines > 0)
            result.Gaps.Add(new EvidenceGap(file, EvidenceStatus.Partial, $"{RoText.Count(ansiLines, "rând nu este", "rânduri nu sunt")} în UTF-8 sau UTF-16 și {(ansiLines == 1 ? "a fost citit" : "au fost citite")} cu pagina de cod Windows {_ansi().CodePage}",
                "Literele cu diacritice din acele căi pot fi greșite dacă stația folosea altă pagină de cod", Alternative, "Posibil"));
        // the unread rest counts as something not read: the file is „partial”, never „complete” or „empty”
        if (size > data.Length || tooMany) result.MalformedRecords++;
        if (size > data.Length || tooMany)
            result.Gaps.Add(new EvidenceGap(file, EvidenceStatus.Partial, tooMany ? $"peste {RoText.Number(MaxLines)} de rânduri; restul nu au fost citite" : $"peste {MaxReadBytes / (1024 * 1024)} MB; restul fișierului nu a fost citit",
                "Programele de după limită lipsesc din cronologie; listele scrise de Windows sunt mult mai mici", Alternative, "Posibil"));
    }

    private static TimelineEvent LaunchEvent(EvidenceItem item, string file, int lineNo, string line, string[] f, string written, Timestamp time)
    {
        var path = RemoteToolLogText.Sane(f[0].Trim(), MaxPathChars);
        var name = NameOf(f[0].Trim(), path);
        return new TimelineEvent
        {
            Time = time, TimeSemantics = "ultima pornire din interfața Windows, notată de asistentul de compatibilitate (PCA)",
            Source = EventSource, EvidenceId = item.EvidenceId, Provider = "PCA", EventId = "Launch", Path = path, Process = name,
            Summary = $"PCA: {name} a fost pornit din interfața Windows (ultima pornire notată{Unplaced(written, time)}): {path}",
            TemporalType = TemporalType.Historical, Classification = Classification.Direct, Confidence = Confidence.Medium,
            Locator = $"line={lineNo}", Fields = CommonFields(file, lineNo, line, written),
        };
    }

    private static TimelineEvent GeneralEvent(EvidenceItem item, string file, int lineNo, string line, string[] f, string written, Timestamp time)
    {
        var path = RemoteToolLogText.Sane(f[2].Trim(), MaxPathChars);
        var name = NameOf(f[2].Trim(), path);
        var note = RemoteToolLogText.Sane(f[7].Trim(), MaxTextChars);
        var fields = CommonFields(file, lineNo, line, written);
        fields["Code"] = RemoteToolLogText.Sane(f[1].Trim(), 32);
        fields["Product"] = RemoteToolLogText.Sane(f[3].Trim(), MaxTextChars);
        fields["Company"] = RemoteToolLogText.Sane(f[4].Trim(), MaxTextChars);
        fields["FileVersion"] = RemoteToolLogText.Sane(f[5].Trim(), MaxTextChars);
        fields["ProgramId"] = RemoteToolLogText.Sane(f[6].Trim(), 64);
        fields["Note"] = note;
        bool abnormal = note.StartsWith("Abnormal process exit", StringComparison.OrdinalIgnoreCase);
        return new TimelineEvent
        {
            Time = time, TimeSemantics = "ora notei scrise de asistentul de compatibilitate (PCA)",
            Source = EventSource, EvidenceId = item.EvidenceId, Provider = "PCA", EventId = "Note", Path = path, Process = name,
            Summary = $"PCA: Windows a notat {(abnormal ? $"că {name} s-a închis anormal" : $"despre {name}")}{(note.Length > 0 ? $" („{note}”)" : "")}{(time.IsKnown ? "" : $", ora scrisă: {RemoteToolLogText.Sane(written, 40)}")}: {path}",
            TemporalType = TemporalType.Historical, Classification = Classification.Direct, Confidence = Confidence.Medium,
            Locator = $"line={lineNo}", Fields = fields,
        };
    }

    private static Dictionary<string, string> CommonFields(string file, int lineNo, string line, string written) => new(StringComparer.OrdinalIgnoreCase)
    {
        ["Artifact"] = "PCA", ["RawLine"] = line, ["Line"] = lineNo.ToString(CultureInfo.InvariantCulture), ["Source File"] = file, ["WrittenTimeUtc"] = RemoteToolLogText.Sane(written, 64),
    };

    /// <summary>The file name is taken from the path as written: the cleaned path may end with the note about the characters that were removed.</summary>
    private static string NameOf(string written, string path) => RemoteToolLogText.Sane(WinPath.GetFileName(written), MaxTextChars) is { Length: > 0 } n ? n : path;

    /// <summary>The time as the file has it, said only when the row has no place on the timeline.</summary>
    private static string Unplaced(string written, Timestamp time) => time.IsKnown ? "" : $", cu o oră imposibilă: „{RemoteToolLogText.Sane(written, 40)}”";

    private static Timestamp TimeOf(string written, DateTime limit) =>
        DateTime.TryParseExact(written, ["yyyy-MM-dd HH:mm:ss.fff", "yyyy-MM-dd HH:mm:ss"], CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var utc)
        && utc.Year >= MinYear && utc <= limit
            ? Timestamp.FromUtc(utc, written, "ora UTC scrisă în fișierul PCA") : Timestamp.Unknown(RemoteToolLogText.Sane(written, 64));

    // ---- lines and encoding ----

    /// <summary>The physical lines. Text is null for a line over <see cref="MaxLineChars"/>. A cut file loses its last, incomplete line.</summary>
    private IEnumerable<(string? Text, bool Ansi)> Lines(byte[] data, bool cut)
    {
        var (wide, start) = Shape(data);
        Encoding? ansi = null;
        if (wide is not null)
        {
            var text = wide.GetString(data, start, (data.Length - start) & ~1);
            for (int at = 0; at < text.Length;)
            {
                int end = text.IndexOf('\n', at);
                if (end < 0) { if (cut) yield break; end = text.Length; }
                yield return (end - at > MaxLineChars ? null : text[at..end].TrimEnd('\r'), false);
                at = end + 1;
            }
            yield break;
        }
        for (int at = start; at < data.Length;)
        {
            int end = Array.IndexOf(data, (byte)'\n', at);
            if (end < 0) { if (cut) yield break; end = data.Length; }
            int length = end - at;
            if (length > MaxLineChars) yield return (null, false);
            // line by line: one damaged line does not change how the others are read
            else if (System.Text.Unicode.Utf8.IsValid(data.AsSpan(at, length))) yield return (Encoding.UTF8.GetString(data, at, length).TrimEnd('\r'), false);
            else yield return ((ansi ??= _ansi()).GetString(data, at, length).TrimEnd('\r'), true);
            at = end + 1;
        }
    }

    /// <summary>UTF-16 by its mark or by its zero bytes (the published samples have no mark), with the place where the text starts; no encoding for a file of single bytes.</summary>
    private static (Encoding? Wide, int Start) Shape(byte[] d)
    {
        if (d.Length >= 2 && d[0] == 0xFF && d[1] == 0xFE) return (new UnicodeEncoding(false, false), 2);
        if (d.Length >= 2 && d[0] == 0xFE && d[1] == 0xFF) return (new UnicodeEncoding(true, false), 2);
        if (d.Length >= 3 && d[0] == 0xEF && d[1] == 0xBB && d[2] == 0xBF) return (null, 3);
        // the letters, digits and separators of a line have a zero byte in UTF-16; a few stray zero bytes in a file of single bytes do not make it UTF-16
        int probe = Math.Min(d.Length, 4096) & ~1, first = 0, second = 0;
        for (int i = 0; i < probe; i += 2) { if (d[i] == 0) first++; if (d[i + 1] == 0) second++; }
        int enough = probe / 2 / 4;
        if (second > first && second > enough) return (new UnicodeEncoding(false, false), 0);
        return first > second && first > enough ? (new UnicodeEncoding(true, false), 0) : (null, 0);
    }
}
