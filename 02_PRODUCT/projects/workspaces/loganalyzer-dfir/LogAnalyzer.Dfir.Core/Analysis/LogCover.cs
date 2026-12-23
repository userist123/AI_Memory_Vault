using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;

namespace LogAnalyzer.Dfir.Analysis;

/// <summary>One file of one event log: its first and last record by number, and how many numbers are missing between them.</summary>
internal sealed record LogFile(string Source, string Host, int Rows, long FirstId, long LastId, long Missing, DateTimeOffset? From, DateTimeOffset? To);

/// <summary>
/// What one event log of the case can answer for: how many records were read, from when to when, and what keeps it from covering the period of the case
/// (<see cref="Limits"/>: numbers missing between the first and the last record, a file that was not read to its end, a start after a serious finding, an end long
/// before the other logs or a serious finding). „Nothing was found” is a result only over a log that is <see cref="Whole"/>; over any other one nobody can say.
/// </summary>
internal sealed record LogCover(string Name, int Records, DateTimeOffset? From, DateTimeOffset? To, long Missing, IReadOnlyList<string> Limits)
{
    public bool Whole => Records > 0 && Limits.Count == 0;

    /// <summary>„Security are 11 înregistrări (de când – până când), dar 980 de înregistrări lipsesc între prima și ultima”.</summary>
    public string Said => $"{Name} are {RoText.CountFem(Records, "înregistrare", "înregistrări")} ({CaseClock.Span(From, To)})" +
                          (Limits.Count == 0 ? ", fără lipsuri în numerotare" : ", dar " + string.Join("; ", Limits));

    /// <summary>Every event log file of the case. The first and the last record are those by number, so one record written with a wrong clock does not move them.</summary>
    public static List<LogFile> Files(IEnumerable<TimelineEvent> events) =>
        events.Where(e => e.Source.StartsWith("EventLog:", StringComparison.OrdinalIgnoreCase)).GroupBy(e => (e.EvidenceId, Source: e.Source.ToUpperInvariant())).Select(g =>
        {
            var rows = g.ToList();
            var numbered = rows.Select(e => (Id: EvtxCompleteness.RecordId(e), e.Time.Utc)).Where(x => x.Id > 0).DistinctBy(x => x.Id).OrderBy(x => x.Id).ToList();
            var timed = numbered.Where(x => x.Utc is not null).ToList();
            var (from, to) = timed.Count > 0 ? (timed[0].Utc, timed[^1].Utc) : (rows.Min(e => e.Time.Utc), rows.Max(e => e.Time.Utc));
            return numbered.Count == 0
                ? new LogFile(rows[0].Source, rows[0].Host, rows.Count, 0, 0, 0, from, to)
                : new LogFile(rows[0].Source, rows[0].Host, rows.Count, numbered[0].Id, numbered[^1].Id, numbered[^1].Id - numbered[0].Id + 1 - numbered.Count, from, to);
        }).ToList();

    /// <summary>The numbers missing inside each file, and between two files of the same log of the same station when their times follow their numbers.</summary>
    public static long MissingIn(IEnumerable<LogFile> log)
    {
        long missing = 0;
        foreach (var station in log.GroupBy(f => f.Host, StringComparer.OrdinalIgnoreCase))
        {
            LogFile? before = null;
            foreach (var f in station.Where(f => f.FirstId > 0).OrderBy(f => f.FirstId))
            {
                missing += f.Missing;
                if (before is not null && f.FirstId > before.LastId + 1 && f.From >= before.To) missing += f.FirstId - before.LastId - 1;
                if (before is null || f.LastId > before.LastId) before = f;
            }
        }
        return missing;
    }

    /// <param name="files">All event log files of the case (<see cref="Files"/>).</param>
    /// <param name="journal">The first and the last time of the disk's journal, when it was read.</param>
    /// <param name="serious">Times of the serious findings; one older than every journal of the case is left out, because none could reach it.</param>
    public static LogCover Of(string source, IReadOnlyList<LogFile> files, IReadOnlyList<EvidenceGap> gaps, (DateTimeOffset? From, DateTimeOffset? To) journal, IReadOnlyList<DateTimeOffset> serious, WindowsRefresh? windows = null)
    {
        var name = source["EventLog:".Length..];
        var mine = files.Where(f => f.Source.Equals(source, StringComparison.OrdinalIgnoreCase)).ToList();
        DateTimeOffset? from = mine.Min(f => f.From), to = mine.Max(f => f.To);
        long missing = MissingIn(mine);
        var limits = new List<string>();
        if (mine.Count > 0 && mine.All(f => f.FirstId == 0)) limits.Add("numerele înregistrărilor nu sunt în probe, deci nu se știe dacă lipsesc unele");
        if (missing > 0) limits.Add($"{RoText.CountFem(missing, "înregistrare lipsește", "înregistrări lipsesc")} între prima și ultima");
        limits.AddRange(NotReadWhole(gaps).Where(file => IsAbout(file, name)).Select(file => $"fișierul „{file}” nu a fost citit întreg"));
        if (Older(serious, files, journal, from) is { } old) limits.Add($"începe după o constatare gravă, din {CaseClock.At(old)}{(windows is not null && windows.Explains(old) && windows.Begins(from) && mine.Min(f => f.FirstId) <= 1 ? $" (Windows a fost {windows.Done} pe {CaseClock.At(windows.At)}, iar atunci jurnalele încep din nou: lipsa de dinainte nu arată o curățare)" : "")}");
        DateTimeOffset? lastFinding = serious.Count > 0 ? serious.Max() : null, others = Later(files.Max(f => f.To), journal.To);
        if (to is { } end)
        {
            if (lastFinding is { } l && l - end > EvtxCompleteness.TailTolerance) limits.Add($"se oprește înaintea unei constatări grave, din {CaseClock.At(l)}");
            else if (others is { } o && o - end > EvtxCompleteness.TailTolerance) limits.Add($"se oprește cu peste o zi înaintea altor jurnale din caz, care ajung până la {CaseClock.At(o)}");
        }
        return new LogCover(name, mine.Sum(f => f.Rows), from, to, missing, limits);
    }

    /// <summary>The oldest serious finding that a source starting at <paramref name="from"/> does not reach, although another journal of the case does.</summary>
    public static DateTimeOffset? Older(IReadOnlyList<DateTimeOffset> serious, IReadOnlyList<LogFile> files, (DateTimeOffset? From, DateTimeOffset? To) journal, DateTimeOffset? from)
    {
        var start = Earlier(files.Min(f => f.From), journal.From);
        var before = serious.Where(t => t >= start && t < from).ToList();
        return before.Count > 0 ? before.Min() : null;
    }

    /// <summary>The event log files that a parser could not read to their end, or at all; repeated numbers and missing checksums are not such a case: every record was read.</summary>
    public static List<string> NotReadWhole(IEnumerable<EvidenceGap> gaps) =>
        gaps.Where(g => g.Status is EvidenceStatus.Partial or EvidenceStatus.Failed && g.Artifact.EndsWith(".evtx", StringComparison.OrdinalIgnoreCase)
                        && !g.Reason.Contains(AntiForensics.NoChecksumsMarker, StringComparison.Ordinal) && !g.Reason.Contains(AntiForensics.RecordIdReuseMarker, StringComparison.Ordinal))
            .Select(g => g.Artifact).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>True when the file name names this log, or names no log at all (then it can be this one).</summary>
    private static bool IsAbout(string file, string log)
    {
        bool Has(string word) => file.Contains(word, StringComparison.OrdinalIgnoreCase);
        const string modern = "Microsoft-Windows-";
        if (log.StartsWith(modern, StringComparison.OrdinalIgnoreCase)) return Has(log[modern.Length..].Split('/')[0]) || !Has(modern) && !Classic.Any(Has);
        return Has(log) && !Has(modern) || !Has(modern) && !Classic.Any(Has);
    }

    private static readonly string[] Classic = ["Security", "System", "Application", "Setup", "PowerShell"];

    private static DateTimeOffset? Later(DateTimeOffset? a, DateTimeOffset? b) => a is null || b > a ? b ?? a : a;
    private static DateTimeOffset? Earlier(DateTimeOffset? a, DateTimeOffset? b) => a is null || b < a ? b ?? a : a;
}
