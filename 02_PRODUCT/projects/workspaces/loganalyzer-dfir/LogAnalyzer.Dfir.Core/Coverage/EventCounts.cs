using LogAnalyzer.Dfir.FileSystem;
using LogAnalyzer.Dfir.Identity;
using LogAnalyzer.Dfir.IO;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;

namespace LogAnalyzer.Dfir.Coverage;

/// <summary>One kind of event: a log, the program that writes, and the number it gives the event (the same number means something else at another program).</summary>
/// <param name="Log">The name of the log for the reader; „altele” for the kinds over the cap.</param>
public sealed record EventCount(string Log, string Channel, string Provider, string EventId, long Count, DateTimeOffset? FirstUtc, DateTimeOffset? LastUtc)
{
    public string CountText => RoText.Number(Count);
    /// <summary>The number as a number, so the column sorts 7 before 4624.</summary>
    public int Number => int.TryParse(EventId, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n) ? n : int.MaxValue;
}

/// <summary>
/// What the Windows logs of a case hold: how many events of each kind, over every record of the timeline (it has no cap), with the first and the last. A record that two files of the case
/// both hold counts once, by the key of <see cref="IdentityReconstruction"/>. The names in a log can be invented, so at most <see cref="MaxKinds"/> kinds are kept; the rest is one row.
/// </summary>
public sealed class EventCounts
{
    public const int MaxRows = 500, MaxKinds = 10_000;
    public const string Others = "altele";
    private const string Prefix = "EventLog:";
    private const int MaxName = 160;

    /// <summary>The kinds, the most frequent first; what did not fit in <see cref="MaxKinds"/> is the last one.</summary>
    public IReadOnlyList<EventCount> Rows { get; private init; } = [];
    public long Total { get; private init; }
    public long Duplicates { get; private init; }
    /// <summary>The sentences above the table: how many events were counted, what could not be read, and what the numbers leave out.</summary>
    public string Line { get; private init; } = "";

    private sealed class Seen
    {
        public long Count;
        public DateTimeOffset? First, Last;
    }

    /// <param name="parsing">What the readers of the case said about their files, for the records that could not be read.</param>
    public static EventCounts Build(IReadOnlyList<TimelineEvent> timeline, IReadOnlyList<ParseResult>? parsing = null)
    {
        var twice = LogsOfTwoFiles(timeline);
        var met = new HashSet<string>(StringComparer.Ordinal);
        var kinds = new Dictionary<(string Source, string Provider, string EventId), Seen>();
        var hosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var host = "";
        long total = 0, duplicates = 0, elsewhere = 0, untimed = 0, over = 0;
        foreach (var e in timeline)
        {
            if (!e.Source.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)) { elsewhere++; continue; }
            if (twice.Contains(e.Source) && !met.Add(IdentityReconstruction.DedupKey(e))) { duplicates++; continue; }
            total++;
            if (e.Host != host && hosts.Count < MaxKinds) hosts.Add(host = e.Host);
            var at = LogonTally.Usable(e.Time.Utc);
            if (at is null) untimed++;
            var key = (e.Source, e.Provider, e.EventId);
            if (!kinds.TryGetValue(key, out var seen))
            {
                if (kinds.Count >= MaxKinds) { over++; continue; }
                kinds[key] = seen = new Seen();
            }
            seen.Count++;
            if (at is null) continue;
            if (seen.First is null || at < seen.First) seen.First = at;
            if (seen.Last is null || at > seen.Last) seen.Last = at;
        }
        var rows = kinds.OrderByDescending(k => k.Value.Count).ThenBy(k => k.Key.Source, StringComparer.OrdinalIgnoreCase).ThenBy(k => k.Key.EventId, StringComparer.Ordinal).Select(k => new EventCount(
            TimelineSourceNames.Title(Shown(k.Key.Source)), Shown(k.Key.Source)[Prefix.Length..], Shown(k.Key.Provider), Shown(k.Key.EventId), k.Value.Count, k.Value.First, k.Value.Last)).ToList();
        if (over > 0) rows.Add(new EventCount(Others, "", "", "", over, null, null));
        return new EventCounts
        {
            Rows = rows, Total = total, Duplicates = duplicates,
            Line = string.Join(" ", Sentences(kinds, hosts, total, duplicates, elsewhere, untimed, over, parsing ?? [])),
        };
    }

    /// <summary>The table as a file, all the kinds, with the sentences of the page under them; the hours are in UTC.</summary>
    /// <param name="meaning">What an event means, in one sentence; empty when the program has none.</param>
    public void WriteCsv(string path, Func<EventCount, string> meaning)
    {
        using var w = new CsvWriter(path, ["Jurnal", "Numele jurnalului în Windows", "Cine scrie", "Cod eveniment", "Câte", "Ce înseamnă", "Prima (UTC)", "Ultima (UTC)"]);
        foreach (var r in Rows) w.WriteRow(new object?[] { r.Log, r.Channel, r.Provider, r.EventId, r.Count, meaning(r), LogonSummary.CsvTime(r.FirstUtc), LogonSummary.CsvTime(r.LastUtc) });
        w.WriteRow(new object?[] { "Notă: " + Line, "", "", "", "", "", "", "" });
    }

    private static string Shown(string s) => MftParser.SafeText(LogonTally.Short(s, MaxName));

    /// <summary>The logs that more than one file of the case holds: only there can one record come twice, so only there the records are compared.</summary>
    private static HashSet<string> LogsOfTwoFiles(IReadOnlyList<TimelineEvent> timeline)
    {
        var first = new Dictionary<string, string>(StringComparer.Ordinal);
        var twice = new HashSet<string>(StringComparer.Ordinal);
        foreach (var e in timeline)
            if (!first.TryAdd(e.Source, e.EvidenceId) && first[e.Source] != e.EvidenceId) twice.Add(e.Source);
        return twice;
    }

    private static IEnumerable<string> Sentences(Dictionary<(string Source, string Provider, string EventId), Seen> kinds, HashSet<string> hosts, long total, long duplicates, long elsewhere, long untimed, long over,
        IReadOnlyList<ParseResult> parsing)
    {
        static string Events(long n) => RoText.Count(n, "eveniment", "evenimente");
        // a damaged piece of a log is one in this number, whatever it held: „at least”
        long unread = parsing.Where(OfLogs).Sum(p => (long)p.MalformedRecords);
        int files = parsing.Count(p => OfLogs(p) && p.Status == EvidenceStatus.Failed);
        int logs = kinds.Keys.Select(k => k.Source).Distinct(StringComparer.OrdinalIgnoreCase).Count();

        yield return total == 0 ? "Cazul nu are niciun eveniment citit din jurnalele Windows."
            : $"{Events(total)} {(logs == 1 ? "dintr-un singur jurnal Windows" : $"din {RoText.Count(logs, "jurnal Windows", "jurnale Windows")}")}, de {(kinds.Count == 1 ? "un singur fel" : RoText.Count(kinds.Count, "fel", "feluri"))}{(over > 0 ? " și încă altele" : "")}.";
        if (LogonSummary.Stations(hosts, hosts.Count >= MaxKinds, "numerele sunt ale tuturor la un loc") is { Length: > 0 } stations) yield return stations.TrimStart();
        if (unread > 0) yield return $"Alte înregistrări, cel puțin {RoText.Number(unread)}, nu au putut fi citite și nu sunt numărate.";
        if (files > 0) yield return $"{RoText.Capitalize(RoText.CountMasc(files, "fișier de jurnal", "fișiere de jurnal"))} nu {(files == 1 ? "a putut fi citit" : "au putut fi citite")} deloc (vedeți „Surse lipsă sau incomplete”).";
        if (duplicates > 0) yield return $"{Events(duplicates)} se află de două ori în fișierele cazului și {(duplicates == 1 ? "este numărat" : "sunt numărate")} o singură dată.";
        if (untimed > 0) yield return $"{Events(untimed)} nu {(untimed == 1 ? "are" : "au")} o oră care poate fi folosită: {(untimed == 1 ? "este numărat" : "sunt numărate")}, dar nu schimbă „Prima” și „Ultima”.";
        if (kinds.Count > MaxRows) yield return $"Tabelul arată primele {RoText.Count(MaxRows, "fel", "feluri")}, în ordinea numărului; alte {RoText.Count(kinds.Count - MaxRows, "fel", "feluri")}, cu {Events(kinds.Values.OrderByDescending(s => s.Count).Skip(MaxRows).Sum(s => s.Count))}, sunt numai în fișierul CSV.";
        if (over > 0) yield return $"„{Others}”: {Events(over)} de feluri care nu au mai încăput în cele {RoText.Number(MaxKinds)} păstrate.";
        if (elsewhere > 0 && total > 0) yield return $"Celelalte rânduri ale cronologiei ({RoText.Number(elsewhere)}) vin din alte surse, nu din jurnalele Windows.";
    }

    private static bool OfLogs(ParseResult p) => p.Parser.Contains("EvtxParser", StringComparison.Ordinal);
}
