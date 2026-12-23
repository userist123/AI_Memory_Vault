using System.Globalization;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using LogAnalyzer.Dfir.FileSystem;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.RemoteTools;
using static LogAnalyzer.Dfir.Analysis.Wp11Rules;

namespace LogAnalyzer.Dfir.Analysis;

/// <summary>A program or a folder with the number of files that Windows counted for it.</summary>
public sealed record CountedPart(string Name, long Files);

/// <summary>One count that Windows made by itself: so many files deleted in the last <paramref name="Seconds"/> before <paramref name="At"/>. It names programs, never a file and never an account.</summary>
/// <param name="Programs">The programs with the most files; a name is as Windows wrote it, cut at 14 characters.</param>
/// <param name="ProgramCount">All the programs that the record names.</param>
/// <param name="Folders">The known folders of the user, only in the records of Windows 11; empty when the record does not say from where the files were.</param>
public sealed record CountedDeletions(DateTimeOffset? At, long Seconds, long Total, IReadOnlyList<CountedPart> Programs, int ProgramCount, IReadOnlyList<CountedPart> Folders)
{
    /// <summary>The names as written, when the record does not show how many files each of them deleted.</summary>
    public string Names { get; init; } = "";
    /// <summary>„D:” when the files were on another volume than C:, else "".</summary>
    public string Volume { get; init; } = "";
    /// <summary>The computer, only in a case with several.</summary>
    public string Station { get; init; } = "";
    /// <summary>The clock of the station was moved near the interval: its hours are told as approximate.</summary>
    public bool ClockMoved { get; init; }
    /// <summary>How many of these deletions the other sources of the case have; null when what they saw cannot be compared with this count.</summary>
    public long? Elsewhere { get; init; }
    /// <summary>The first record of the count.</summary>
    [JsonIgnore] public TimelineEvent? Event { get; init; }

    /// <summary>An interval of no length or of more than a week is a wrong clock or an invented value.</summary>
    [JsonIgnore] public bool HasInterval => Seconds is > 0 and <= WindowsDeletionCounts.MaxSeconds;
    /// <summary>The record says from which folders of the user the files were.</summary>
    [JsonIgnore] public bool OfFolders => Folders.Count > 0;

    /// <summary>For an answer read back from a file.</summary>
    internal static bool Whole(CountedDeletions? c) => c is { Programs: not null, Folders: not null, Names: not null, Volume: not null, Station: not null, Total: >= 0, Seconds: >= 0, ProgramCount: >= 0, Elsewhere: null or >= 0 }
        && c.Programs.Concat(c.Folders).All(p => p is { Name: not null, Files: >= 0 });
}

/// <summary>What Windows counted by itself. It stays apart from the deleted files and changes no number of theirs.</summary>
/// <param name="Told">The counts that the report tells, by their hour.</param>
/// <param name="More">The other counts of the case.</param>
/// <param name="Unusable">Records whose numbers cannot be real or do not add up.</param>
public sealed record WindowsCounts(IReadOnlyList<CountedDeletions> Told, int More, int Unusable)
{
    public static readonly WindowsCounts None = new([], 0, 0);
}

/// <summary>
/// Event 151 of Microsoft-Windows-Ntfs/Operational: „in the past N seconds M files were deleted”, with the names of the programs. Windows 10 (build 19041) writes one record for each program
/// (ProcessName, CountDeleteFile) and does not say from which folders; Windows 11 (build 22621) writes one record with the names of the programs and a count for each known folder of the user.
/// How that record writes several programs is not described anywhere: the names are split only where the numbers are, and only when there are as many names as numbers.
/// Field names, shapes and what was seen on public images: DLEAPP, windowsNtfsDeletionSummaries, with the Windows manifests it cites. The fields come from evidence: they are limited, cleaned and checked.
/// </summary>
public static class WindowsDeletionCounts
{
    public const string Channel = "Microsoft-Windows-Ntfs/Operational";
    public const int Id = 151;
    internal const long MaxSeconds = 7 * 24 * 3600;
    /// <summary>
    /// From this many files of the user's folders, deleted in one interval by one program that is not Explorer, Office, a browser or an updater, the report asks for that program to be checked.
    /// A chosen limit: no source tells an ordinary number. It is not used for Windows 10, where the count is not known to be of the user's folders and thousands of files in an hour are ordinary.
    /// </summary>
    internal const int Many = 100;
    private const int MaxText = 200_000, MaxName = 64, MaxPrograms = 20, MaxTold = 3;
    private const string OtherFolders = "alte foldere", NoName = "nume nescris", UnknownStation = "necunoscută";

    private static readonly (string Field, string Folder)[] KnownFolders =
    [
        ("CountDeletesInDesktopArray", "Desktop"), ("CountDeletesInDocumentsArray", "Documente"), ("CountDeletesInDownloadsArray", "Descărcări"), ("CountDeletesInMusicArray", "Muzică"),
        ("CountDeletesInPicturesArray", "Imagini"), ("CountDeletesInVideosArray", "Videoclipuri"), ("CountDeletesInOtherArray", OtherFolders),
    ];

    /// <summary>The names by which these programs stand in the record, cut as Windows cuts them.</summary>
    private static readonly HashSet<string> Usual = new(new[]
    {
        "explorer.exe", "winword.exe", "excel.exe", "powerpnt.exe", "outlook.exe", "olk.exe", "onenote.exe", "msaccess.exe", "mspub.exe", "visio.exe", "winproj.exe", "officeclicktorun.exe", "onedrive.exe",
        "chrome.exe", "msedge.exe", "msedgewebview2.exe", "firefox.exe", "brave.exe", "opera.exe", "vivaldi.exe", "iexplore.exe", "microsoftedge.exe", "microsoftedgecp.exe",
        "microsoftedgeupdate.exe", "googleupdate.exe", "googleupdater.exe", "tiworker.exe", "trustedinstaller.exe", "mousocoreworker.exe", "usoclient.exe", "wuauclt.exe", "msiexec.exe",
    }.Select(Cut), StringComparer.OrdinalIgnoreCase);

    private static string Cut(string name) => name.Length > 14 ? name[..14] : name;

    internal static bool Is(TimelineEvent e) => Ev(e, Channel, Id);

    // ---- one record ----

    /// <param name="Total">Of the whole count: on Windows 10 the records of the other programs repeat it.</param>
    /// <param name="AddsUp">False when a number cannot be real or two of them contradict each other.</param>
    private sealed record Reading(long Seconds, long Total, List<CountedPart> Programs, List<CountedPart> Folders, string Names, bool OfOneProgram, bool AddsUp);

    /// <summary>Reads the fields of one record; null when they are not those of this event, as in a timeline read back without its fields.</summary>
    private static Reading? Read(Func<string, string> field)
    {
        if (field("TotalCountDeleteFile").Trim() is not { Length: > 0 } total) return null;
        bool whole = One(total, out long all);
        if (field("TotalCountDeleteFileLogged").Trim() is { Length: > 0 } logged) whole &= One(logged, out long named) && named <= all;
        if (!One(field("SecondsElapsed").Trim(), out long seconds)) seconds = 0;   // told as an interval that is not known
        string process = field("ProcessName"), count = field("CountDeleteFile").Trim();
        if (process.Length > 0 || count.Length > 0)
        {
            whole &= One(count, out long own) && own <= all;
            return new(seconds, all, [new(NameOf(process), own)], [], "", true, whole);
        }

        var lists = new List<(string Folder, List<long> Counts)>();
        string? between = null;
        bool even = true;
        foreach (var (name, folder) in KnownFolders)
        {
            if (field(name).Trim() is not { Length: > 0 } written) continue;
            if (Numbers(written) is not var (counts, gap)) { whole = false; continue; }
            if (counts is [0]) continue;   // nothing from this folder, by any program
            if (counts.Count > 1) { even &= between is null || between == gap; between = gap; }
            lists.Add((folder, counts));
        }
        even &= lists.Count > 0 && lists.TrueForAll(l => l.Counts.Count == lists[0].Counts.Count);
        var folders = lists.Select(l => new CountedPart(l.Folder, l.Counts.Sum())).Where(f => f.Files > 0).ToList();
        whole &= folders.Sum(f => f.Files) <= all;
        var names = Inside(field("ProcessNamesArray"));
        if (names.Length == 0) return new(seconds, all, [], folders, "", false, whole);
        var one = even && names.Length <= MaxText ? Names(names, lists[0].Counts.Count, between ?? "") : [];
        return one.Count == 0 ? new(seconds, all, [], folders, NameOf(names, 160), false, whole)
            : new(seconds, all, [.. one.Select((n, i) => new CountedPart(NameOf(n), lists.Sum(l => l.Counts[i])))], folders, "", false, whole);
    }

    /// <summary>A count: digits only, not over 2^31.</summary>
    private static bool One(string text, out long n)
    {
        bool read = int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int small);
        n = small;
        return read;
    }

    private static string Inside(string text) => text.Trim().Trim('[', ']', '{', '}', '(', ')').Trim();

    /// <summary>„3, 0, 2” → the numbers and what stands between them; null when one is not a count or two of them are kept apart in another way.</summary>
    private static (List<long> Counts, string Between)? Numbers(string written)
    {
        var t = Inside(written);
        if (t.Length is 0 or > MaxText) return null;
        var counts = new List<long>();
        string? between = null;
        for (int i = 0; ;)
        {
            int from = i;
            while (i < t.Length && char.IsAsciiDigit(t[i])) i++;
            if (!One(t[from..i], out long n)) return null;
            counts.Add(n);
            if (i == t.Length) return (counts, between ?? "");
            from = i;
            while (i < t.Length && !char.IsAsciiDigit(t[i])) i++;
            var gap = t[from..i];
            if (gap.Contains('-') || between is not null && gap != between) return null;
            between = gap;
        }
    }

    /// <summary>As many names as numbers, else none. With one number the whole text is one name, whatever stands in it.</summary>
    private static List<string> Names(string written, int count, string between)
    {
        if (count == 1) return [written];
        var mark = between.Trim();
        var names = written.Split(mark.Length > 0 ? mark : between, StringSplitOptions.TrimEntries).ToList();
        return names.Count == count ? names : [];
    }

    private static string NameOf(string written, int max = MaxName) => RemoteToolLogText.Sane(written, max) is { Length: > 0 } name ? name : NoName;

    /// <summary>The volume, when it is not C:; "" for a text that is not a drive letter.</summary>
    private static string VolumeOf(string written) => written.Trim() is { Length: 2 } v && char.IsAsciiLetter(v[0]) && v[1] == ':' && char.ToUpperInvariant(v[0]) != 'C' ? v.ToUpperInvariant() : "";

    // ---- the counts of a case ----

    /// <summary>
    /// All the counts, the newest first, and how many records could not be used. The records that Windows 10 writes for the programs of one count become one count; a record imported twice is read once;
    /// the records of two computers are never put together.
    /// </summary>
    internal static (List<CountedDeletions> Counts, int Unusable) Counts(IReadOnlyList<TimelineEvent> records, RecordStations stations)
    {
        int unusable = 0;
        var rows = new List<(TimelineEvent Event, Reading Reading, string Volume, string Host)>();
        foreach (var e in records.DistinctBy(e => (e.Host.ToUpperInvariant(), e.Locator, e.Time.Utc, F(e, "ProcessName"), F(e, "ProcessNamesArray"), F(e, "CountDeleteFile"), F(e, "TotalCountDeleteFile"))))
        {
            if (Read(k => F(e, k)) is not { } r) continue;
            if (!r.AddsUp) unusable++;
            else if (r.Total > 0) rows.Add((e, r, VolumeOf(F(e, "VolumeName")), stations.Several ? stations.Name(RecordStations.Of(e)) is { Length: > 0 } name ? name : UnknownStation : ""));
        }

        var counts = new List<CountedDeletions>();
        void Add((TimelineEvent Event, Reading Reading, string Volume, string Host) of, IEnumerable<CountedPart> programs)
        {
            var all = programs.GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase).Select(g => new CountedPart(g.Key, g.Sum(p => p.Files))).OrderByDescending(p => p.Files).ToList();
            counts.Add(new(T(of.Event), of.Reading.Seconds, of.Reading.Total, [.. all.Take(MaxPrograms)], all.Count, of.Reading.Folders) { Names = of.Reading.Names, Volume = of.Volume, Station = of.Host, Event = of.Event });
        }
        foreach (var row in rows.Where(r => !r.Reading.OfOneProgram)) Add(row, row.Reading.Programs);
        foreach (var same in rows.Where(r => r.Reading.OfOneProgram).GroupBy(r => (r.Host, r.Volume, r.Reading.Seconds, r.Reading.Total)))
        {
            // the records of one count are written in the same second
            foreach (var run in same.OrderBy(r => T(r.Event) ?? DateTimeOffset.MaxValue).Aggregate(new List<List<(TimelineEvent Event, Reading Reading, string Volume, string Host)>>(), (runs, r) =>
            {
                if (runs.Count > 0 && (T(r.Event) == T(runs[^1][^1].Event) || T(r.Event) - T(runs[^1][^1].Event) <= TimeSpan.FromSeconds(5))) runs[^1].Add(r); else runs.Add([r]);
                return runs;
            }))
                if (run.Sum(r => r.Reading.Programs[0].Files) > run[0].Reading.Total) unusable += run.Count;
                else Add(run[0], run.Select(r => r.Reading.Programs[0]));
        }
        return ([.. counts.OrderByDescending(c => c.At ?? DateTimeOffset.MinValue)], unusable);
    }

    /// <summary>First the counts that ask for a check, then those of the user's folders, then the largest.</summary>
    private static IEnumerable<CountedDeletions> ByWeight(IEnumerable<CountedDeletions> counts) => counts.OrderByDescending(c => Unusual(c) is not null).ThenByDescending(c => c.OfFolders).ThenByDescending(c => c.Total);

    public static WindowsCounts Of(IReadOnlyList<TimelineEvent> timeline)
    {
        var records = timeline.Where(Is).ToList();
        if (records.Count == 0) return WindowsCounts.None;
        var stations = new RecordStations(timeline);
        var (counts, unusable) = Counts(records, stations);
        var clock = ClockChanges(timeline);
        var told = ByWeight(counts).Take(MaxTold).OrderBy(c => c.At ?? DateTimeOffset.MaxValue).Select(c =>
        {
            if (c.At is not { } end || !c.HasInterval) return c;
            var start = Shift(end, -TimeSpan.FromSeconds(c.Seconds));
            bool moved = clock.Exists(x => x.From <= end && x.To >= start && !stations.Apart(x.Host, RecordStations.Of(c.Event!)));
            return c with { ClockMoved = moved, Elsewhere = moved || stations.Several ? null : SeenElsewhere(c, start, end, timeline) };
        }).ToList();
        return new(told, counts.Count - told.Count, unusable);
    }

    private static DateTimeOffset Shift(DateTimeOffset t, TimeSpan by) =>
        by < TimeSpan.Zero ? t - DateTimeOffset.MinValue < -by ? DateTimeOffset.MinValue : t + by : DateTimeOffset.MaxValue - t < by ? DateTimeOffset.MaxValue : t + by;

    /// <summary>The changes of the clock by at least a minute, and those that somebody made and whose size is not written, each with five minutes around it.</summary>
    private static List<(DateTimeOffset From, DateTimeOffset To, StationName Host)> ClockChanges(IReadOnlyList<TimelineEvent> timeline)
    {
        static DateTimeOffset? Parse(string s) => DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var t) ? t : null;
        var o = new List<(DateTimeOffset, DateTimeOffset, StationName)>();
        foreach (var e in timeline)
        {
            bool security = Ev(e, "Security", 4616);
            if (T(e) is not { } at || !security && !(Ev(e, "System", 1) && e.Provider.Equals("Microsoft-Windows-Kernel-General", StringComparison.OrdinalIgnoreCase))) continue;
            DateTimeOffset? before = Parse(F(e, security ? "PreviousTime" : "OldTime")), after = Parse(F(e, "NewTime"));
            if (before is { } b && after is { } a ? (a - b).Duration() < TimeSpan.FromMinutes(1) : !TimeReliability.IsClockChange(e)) continue;
            DateTimeOffset[] all = [at, before ?? at, after ?? at];
            o.Add((Shift(all.Min(), -TimeSpan.FromMinutes(5)), Shift(all.Max(), TimeSpan.FromMinutes(5)), RecordStations.Of(e)));
        }
        return o;
    }

    /// <summary>A file in a known folder of a user. The change journal seldom has the root of the disk: its path begins with „…”.</summary>
    private static readonly Regex InKnownFolder = new(@"^(?:[A-Z]:|…)\\Users\\[^\\]+\\(?:OneDrive[^\\]*\\)?(?:Desktop|Documents|Downloads|Music|Pictures|Videos)\\.", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexDefaults.RuleMatchTimeout);
    /// <summary>A path from the root of the disk: any other place on it.</summary>
    private static readonly Regex FromRoot = new(@"^(?:[A-Z]:\\|…\\(?:Users|Windows|Program Files|Program Files \(x86\)|ProgramData|\$Extend|\$Recycle\.Bin|System Volume Information)\\)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexDefaults.RuleMatchTimeout);

    /// <summary>
    /// The deletions that the change journal and Sysmon have in the interval, of files in the known folders of the same volume. Null when they are not of the same kind as the count: it has files without a
    /// known folder, a record does not say the folder of its file, a file was sent to the Recycle Bin (whether Windows counts it is not known), the audit of files has deletions (it sees only the
    /// folders it was set on), or the others have more than the count.
    /// </summary>
    private static long? SeenElsewhere(CountedDeletions c, DateTimeOffset start, DateTimeOffset end, IReadOnlyList<TimelineEvent> timeline)
    {
        if (!c.OfFolders || c.Folders.Any(f => f.Name == OtherFolders) || c.Folders.Sum(f => f.Files) != c.Total) return null;
        var volume = c.Volume.Length > 0 ? c.Volume : "C:";
        var seen = new List<(string Path, DateTimeOffset At)>();
        foreach (var e in timeline)
        {
            if (T(e) is not { } at || at < start || at > end) continue;
            string path;
            if (e.Source == "RecycleBin" || Ev(e, "Security", 4660, 4663)) return null;
            if (e.Source == "USN")
            {
                var reason = Deletions.Reason(e);
                if (Deletions.Says(reason, "Rename: new name", "RENAME_NEW_NAME") && UsnJournalParser.IsInBin(WinPath.GetFileName(e.Path))) return null;
                if (!Deletions.Says(reason, "File delete", "FILE_DELETE")) continue;
                path = e.Path;
            }
            else if (Ev(e, Sysmon, 23, 26)) path = F(e, "TargetFilename");
            else continue;
            if (InKnownFolder.IsMatch(path)) { if (path[0] == '…' || path.StartsWith(volume, StringComparison.OrdinalIgnoreCase)) seen.Add((path[path.IndexOf('\\')..], at)); }
            else if (!FromRoot.IsMatch(path)) return null;
        }
        // one deletion told by two sources is one
        long n = 0;
        foreach (var of in seen.GroupBy(s => s.Path, StringComparer.OrdinalIgnoreCase))
        {
            DateTimeOffset? last = null;
            foreach (var at in of.Select(s => s.At).Order())
            {
                if (last is null || at - last > TimeSpan.FromSeconds(5)) n++;
                last = at;
            }
        }
        return n <= c.Total ? n : null;
    }

    // ---- the sentences ----

    private static string Files(long n) => RoText.CountMasc(n, "fișier", "fișiere");
    private static string List(IReadOnlyList<string> parts) => parts.Count < 2 ? string.Concat(parts) : $"{string.Join(", ", parts.SkipLast(1))} și {parts[^1]}";

    /// <summary>„cele 60 de minute dinainte”; the hours and the days are rounded and said so.</summary>
    private static string Before(CountedDeletions c) => c.Seconds switch
    {
        1 => "secunda",
        < 120 => "cele " + RoText.Count(c.Seconds, "secundă", "secunde"),
        < 3 * 3600 => (c.ClockMoved ? "aproximativ " : "cele ") + RoText.Count((long)Math.Round(c.Seconds / 60.0), "minut", "minute"),
        < 48 * 3600 => (c.ClockMoved ? "" : "cele ") + "aproximativ " + RoText.Count((long)Math.Round(c.Seconds / 3600.0), "oră", "ore"),
        _ => (c.ClockMoved ? "" : "cele ") + "aproximativ " + RoText.Count((long)Math.Round(c.Seconds / 86400.0), "zi", "zile"),
    } + " dinainte";

    /// <summary>„în cele 60 de minute dinainte de …”; an interval that cannot be real is said, never turned into hours.</summary>
    private static string Interval(CountedDeletions c, TimeZoneInfo? zone)
    {
        var at = c.At is null ? "o oră care nu este înregistrată" : CaseClock.At(c.At, zone);
        if (!c.HasInterval) return $"până la {at} ({(c.Seconds == 0 ? "înregistrarea nu spune de când" : $"intervalul scris, de {RoText.Count(c.Seconds, "secundă", "secunde")}, este prea lung ca să fie folosit")})";
        return $"în {Before(c)} de {(c.ClockMoved ? "aproximativ " : "")}{at}{(c.ClockMoved ? " (ceasul stației a fost schimbat în jurul acestui interval)" : "")}";
    }

    private static string From(CountedDeletions c)
    {
        if (!c.OfFolders) return "";
        long rest = c.Total - c.Folders.Sum(f => f.Files);
        return " din " + (c.Folders.Count == 1 && rest == 0 ? c.Folders[0].Name : List([.. c.Folders.Select(f => $"{f.Name} ({RoText.Number(f.Files)})"), .. rest > 0 ? new[] { $"foldere nescrise ({RoText.Number(rest)})" } : []]));
    }

    private static string By(CountedDeletions c, int max)
    {
        if (c.Names.Length > 0) return $" de programele scrise astfel: „{c.Names}” (câte fișiere a șters fiecare nu se poate spune)";
        if (c.Programs.Count == 0) return "; programul nu este scris";
        long rest = c.Total - c.Programs.Sum(p => p.Files);
        if (c.ProgramCount == 1 && rest == 0) return $" de programul „{c.Programs[0].Name}”";
        return $" de {(c.ProgramCount == 1 ? "programul" : RoText.Count(c.ProgramCount, "program", "programe") + ":")} {List([.. c.Programs.Take(max).Select(p => $"„{p.Name}” ({RoText.Number(p.Files)})"), .. c.ProgramCount > max ? new[] { "altele" } : []])}"
            + (rest > 0 && c.ProgramCount == c.Programs.Count ? $"; pentru {Files(rest)} programul nu este scris" : "");
    }

    private static string Counted(CountedDeletions c, string interval, int max) =>
        $"{c.Station switch { "" => "Windows", UnknownStation => "Pe o stație necunoscută Windows", _ => $"Pe stația „{c.Station}” Windows" }} a numărat singur: {interval}, {Files(c.Total)} {(c.Total == 1 ? "a fost șters" : "au fost șterse")}{(c.Volume.Length > 0 ? $" de pe unitatea {c.Volume}" : "")}{From(c)}{By(c, max)}.";

    private static string NotSaid(CountedDeletions c) => c.OfFolders ? "Înregistrarea nu spune ce fișiere și nici ce cont" : "Înregistrarea nu spune ce fișiere, din ce foldere și nici ce cont; pot fi și fișiere temporare ale Windows sau ale programelor";

    /// <summary>The program that deleted many files of the user and is not one with which people and Windows delete every day; the name is what Windows wrote, it does not prove what the program is.</summary>
    private static CountedPart? Unusual(CountedDeletions c) => c.OfFolders ? c.Programs.Where(p => p.Files >= Many && !Usual.Contains(Cut(p.Name))).MaxBy(p => p.Files) : null;

    /// <summary>The paragraph of the report; the short one tells only a count of the user's folders.</summary>
    /// <param name="others">The report names deleted files too, and these can be the same.</param>
    internal static List<string> Lines(WindowsCounts w, TimeZoneInfo? zone, bool others, bool brief)
    {
        var o = new List<string>();
        foreach (var c in brief ? ByWeight(w.Told.Where(c => c.OfFolders)).Take(1) : w.Told)
        {
            var text = Counted(c, Interval(c, zone), brief ? 2 : 5) + (o.Count == 0 && c.ProgramCount + c.Names.Length > 0 ? " Windows scrie numele programelor scurtat la 14 litere." : "")
                + $" {NotSaid(c)}{(brief || c.Event is not { EvidenceId.Length: > 0 } e ? "" : $" (jurnalul Ntfs, evenimentul {Id}, {e.EvidenceId})")}.";
            if (Unusual(c) is { } p) text += $" Programul „{p.Name}” a șters astfel {Files(p.Files)} din folderele utilizatorului: verificați ce program este și cine l-a pornit.";
            if (!brief)
                text += c.Elsewhere is not { } seen ? others ? " Numărul nu se adună la ștergerile spuse mai sus: pot fi aceleași fișiere." : ""
                    : seen == 0 ? " Celelalte surse ale cazului nu arată nicio ștergere din aceste foldere în același interval."
                    : $" Celelalte surse ale cazului arată în același interval {(seen == c.Total ? "tot " : "")}{RoText.CountFem(seen, "ștergere", "ștergeri")} din aceste foldere"
                        + (seen == c.Total ? "." : $"; {(c.Total - seen == 1 ? "încă una nu apare" : $"alte {RoText.Number(c.Total - seen)} nu apar")} în nicio altă sursă.");
            o.Add(text);
        }
        if (!brief && w.More > 0) o.Add($"{(w.More == 1 ? "Încă o numărătoare făcută de Windows este" : $"Încă {RoText.Count(w.More, "numărătoare făcută", "numărători făcute")} de Windows sunt")} în cronologia cazului.");
        if (!brief && w.Unusable > 0) o.Add(w.Unusable == 1
            ? $"O înregistrare în care Windows numără fișierele șterse (Ntfs {Id}) are numere care nu pot fi reale sau nu se potrivesc între ele: nu este folosită aici, dar este în cronologia cazului."
            : $"{RoText.Count(w.Unusable, "înregistrare", "înregistrări")} în care Windows numără fișierele șterse (Ntfs {Id}) au numere care nu pot fi reale sau nu se potrivesc între ele: nu sunt folosite aici, dar sunt în cronologia cazului.");
        return o;
    }

    /// <summary>One clause for the page of the case, about the largest count of files from the user's folders; "" when there is none.</summary>
    internal static string Clause(WindowsCounts w) => w.Told.Where(c => c.OfFolders).MaxBy(c => c.Total) is { } c
        ? $"{Files(c.Total)} {(c.Total == 1 ? "numărat" : "numărate")} de Windows {Interval(c, null)}, fără {(c.Total == 1 ? "numele lui" : "numele lor")} și fără cont" : "";

    /// <summary>The words of one record, for its row in the timeline and for its details; null when it is not this event or it has no fields.</summary>
    public static string? Row(string provider, int id, Func<string, string?> field)
    {
        if (id != Id || !provider.Equals("Microsoft-Windows-Ntfs", StringComparison.OrdinalIgnoreCase) || Read(k => field(k) ?? "") is not { } r) return null;
        if (!r.AddsUp) return "Windows a numărat fișiere șterse, dar numerele din înregistrare nu pot fi reale sau nu se potrivesc între ele.";
        var c = new CountedDeletions(null, r.Seconds, r.Total, [.. r.Programs.OrderByDescending(p => p.Files).Take(MaxPrograms)], r.Programs.Count, r.Folders) { Names = r.Names, Volume = VolumeOf(field("VolumeName") ?? "") };
        var interval = c.HasInterval ? $"în {Before(c)}" : "într-un interval pe care înregistrarea nu îl spune corect";
        return r.OfOneProgram
            ? $"Windows a numărat singur: {interval}, programul „{r.Programs[0].Name}” a șters {Files(r.Programs[0].Files)}{(c.Volume.Length > 0 ? $" de pe unitatea {c.Volume}" : "")}, din {RoText.Number(r.Total)} în total. {NotSaid(c)}."
            : $"{Counted(c, interval, 3)} {NotSaid(c)}.";
    }

    // ---- beside a command that deletes ----

    /// <summary>For each command: the count of the same computer whose interval holds its hour and which names the program that ran it, in a sentence; "" when there is none or the hour is not known.</summary>
    internal static Func<DateTimeOffset?, IEnumerable<string>, StationName, string> Beside(IReadOnlyList<TimelineEvent> timeline, RecordStations stations)
    {
        var counts = Counts([.. timeline.Where(Is)], stations).Counts.Where(c => c is { At: not null, HasInterval: true }).Take(1_000).ToList();
        return (at, programs, host) =>
        {
            if (at is not { } t) return "";
            var names = programs.Select(Cut).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var c in counts)
                if (t <= c.At && t >= Shift(c.At!.Value, -TimeSpan.FromSeconds(c.Seconds)) && stations.Same(RecordStations.Of(c.Event!), host) && c.Programs.FirstOrDefault(p => names.Contains(p.Name)) is { } p)
                    return $"Windows a numărat singur {Files(p.Files)} {(p.Files == 1 ? "șters" : "șterse")} de programul „{p.Name}” {Interval(c, null)}, interval în care s-a dat și comanda; nu spune ce fișiere ({c.Event!.EvidenceId}). ";
            return "";
        };
    }
}
