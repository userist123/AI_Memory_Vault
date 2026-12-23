using System.Globalization;
using System.Text.RegularExpressions;
using LogAnalyzer.Dfir.Model;

namespace LogAnalyzer.Verification;

/// <summary>
/// The computer each record of the case is about (review 2026-12-23, H2): two sources confirm each other only when they are from the same one. A record says it itself (an event, a
/// transcript), or its file was collected on the station of the case. A file brought from elsewhere that names no computer is of the only station of the case, and of an unknown one
/// as soon as the case holds several or was opened for several: then it proves nothing together with another source.
/// </summary>
public sealed class CaseStations
{
    /// <summary>The short name Windows keeps for a computer is cut at 15 characters.</summary>
    private const int ShortNameLength = 15;
    /// <summary>The number of a record that is met once in its log: „;occurrence=2” is of a log that holds the numbers of two counters.</summary>
    private static readonly Regex RecordNumber = new(@"\AEventRecordID=(\d{1,18})\z", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private readonly string _caseHost;
    private readonly IReadOnlyDictionary<string, EvidenceItem> _evidence;
    /// <summary>Every computer name written in the case, as first written.</summary>
    private readonly Dictionary<string, string> _written = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>The names with a domain by their first part, and those longer than 15 characters by their first 15; the scope of the case is read too.</summary>
    private readonly ILookup<string, string> _withDomain, _uncut;
    /// <summary>When the first and the last record that names a computer is from, whatever log or file it is in; no time when one of them has none.</summary>
    private readonly Dictionary<string, (DateTimeOffset First, DateTimeOffset Last)?> _named = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>A name → the last names the same computer had, by the order of the records of its logs.</summary>
    private readonly Dictionary<string, HashSet<string>> _later = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>The last name a log gives to its computer, for each earlier one it holds.</summary>
    private readonly Dictionary<(string EvidenceId, string Name), string> _lastInLog = [];
    /// <summary>The case holds files collected on its own station, and nothing that was brought into it names a computer.</summary>
    private readonly bool _broughtFilesNameNone;

    /// <summary>The stations the case holds records of, one name each.</summary>
    public IReadOnlyList<string> Names { get; }

    /// <summary>The systems the case was opened for (its scope). With several, a brought file that names no computer may be of any of them, also when the records name only one.</summary>
    public IReadOnlyList<string> InScope { get; }

    public CaseStations(CaseInfo info, IReadOnlyDictionary<string, EvidenceItem> evidence, IEnumerable<TimelineRow> rows)
    {
        _caseHost = Clean(info.Host); _evidence = evidence;
        var scope = info.Scope.SystemsInScope.Select(Clean).Where(s => s.Length > 0).ToList();
        // a snapshot of the station has no rows of its own
        bool collectedHere = evidence.Values.Any(e => e.SourceType is "live_snapshot" or "airgap_facts" && CollectedHere(e)), broughtNamed = false;
        var logs = new List<(string EvidenceId, List<(string Name, TimelineRow Row)> Named)>();
        foreach (var log in rows.GroupBy(r => r.EvidenceId, StringComparer.Ordinal))
        {
            bool here = CollectedHere(evidence.GetValueOrDefault(log.Key));
            collectedHere |= here;
            var named = log.Select(r => (Name: NameIn(r), Row: r)).Where(x => x.Name.Length > 0).ToList();
            if (named.Count == 0) continue;
            broughtNamed |= !here;
            foreach (var (name, row) in named)
            {
                if (_written.TryAdd(name, name)) _named[name] = row.Time is { } first ? (first, first) : null;
                else if (_named[name] is var (from, to)) _named[name] = row.Time is { } at ? (at < from ? at : from, at > to ? at : to) : null;
            }
            logs.Add((log.Key, named));
        }
        if (collectedHere && _caseHost.Length > 0) _written.TryAdd(_caseHost, _caseHost);
        _broughtFilesNameNone = collectedHere && !broughtNamed;
        var forms = _written.Values.Concat(scope).ToList();
        _withDomain = forms.Where(w => w.Contains('.')).ToLookup(Label, StringComparer.OrdinalIgnoreCase);
        _uncut = forms.Where(w => Label(w).Length > ShortNameLength).ToLookup(w => w[..ShortNameLength], StringComparer.OrdinalIgnoreCase);
        if (!HoldsTwoRegistries())
            foreach (var (evidenceId, named) in logs) Renamed(evidenceId, named);
        Names = _written.Values.Select(Station).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();
        InScope = scope.Select(s => Station(s) ?? s).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>The station a cited record is from: "" = the only station of the case, which nothing names; null = not known.</summary>
    public string? Of(ResolvedRef r)
    {
        var named = r.Rows.Select(row => (row.EvidenceId, Name: NameIn(row))).Where(x => x.Name.Length > 0)
            .Select(x => Station(_lastInLog.GetValueOrDefault((x.EvidenceId, WholeName(x.Name).ToUpperInvariant()), x.Name))).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (named.Count > 0) return named.Count == 1 ? named[0] : null;
        if (CollectedHere(r.Item) && _caseHost.Length > 0) return Station(_caseHost);
        if (InScope.Count > 1) return null;
        return Names.Count == 0 ? "" : Names.Count == 1 && !_broughtFilesNameNone ? Names[0] : null;
    }

    /// <summary>Collected by the application on the station of the case (the pipeline's own test); a derived file is from where its parent is.</summary>
    private bool CollectedHere(EvidenceItem? e)
    {
        for (int depth = 0; e is not null && depth < 8; depth++)
        {
            if (e.AcquisitionMethod.Equals("derived", StringComparison.OrdinalIgnoreCase)) { e = _evidence.GetValueOrDefault(e.ParentEvidenceId ?? ""); continue; }
            return e.Collector.Length > 0 && e.Collector != "Import" && !e.Collector.Contains("remote package", StringComparison.OrdinalIgnoreCase)
                && !e.AcquisitionMethod.Equals("imported", StringComparison.OrdinalIgnoreCase);
        }
        return false;
    }

    /// <summary>The computer a record is about. A Jump List writes the computer on which the opened file was, which is another thing.</summary>
    private static string NameIn(TimelineRow r) => r.Source == "JumpList" ? "" : Clean(r.Host);

    private static string Clean(string host)
    {
        var h = host.Trim().Trim('\\').TrimEnd('.');
        return h is "-" || h.Equals("localhost", StringComparison.OrdinalIgnoreCase) ? "" : h;
    }

    private static string Label(string name) => name.Split('.')[0];

    /// <summary>„PC01” and „PC01.lab.local” are one computer; so are a name cut at 15 characters and the whole one. Two names with different domains are two.</summary>
    private IEnumerable<string> LongerForms(string name) =>
        name.Contains('.') ? [] : name.Length == ShortNameLength ? _withDomain[name].Concat(_uncut[name]) : _withDomain[name];

    private string WholeName(string name) => LongerForms(name).Distinct(StringComparer.OrdinalIgnoreCase).ToList() is { Count: 1 } one ? one[0] : name;

    /// <summary>
    /// A station was renamed when its own log shows it: the file is the log of one channel, one counter gave the numbers of its records, and the first record with the new name comes right after
    /// the last one with the old. Nothing else in the case may say otherwise: no record, from any source, names the old computer once the new one has appeared. Records gathered from several
    /// computers (forwarded events, a merged table) show no rename, whatever the order of the names. The doubt keeps the names apart: one station taken for two loses a confirmation, two taken
    /// for one would give a false one.
    /// </summary>
    private void Renamed(string evidenceId, List<(string Name, TimelineRow Row)> named)
    {
        if (named.Select(x => x.Name).Distinct(StringComparer.OrdinalIgnoreCase).Take(2).Count() < 2) return;
        if (!IsLogOfOneChannel(_evidence.GetValueOrDefault(evidenceId), named)) return;
        var numbers = named.Select(x => RecordNumber.Match(x.Row.Locator)).ToList();
        if (!numbers.All(m => m.Success)) return;
        var periods = named.Select((x, i) => (Name: WholeName(x.Name), At: long.Parse(numbers[i].Groups[1].Value, CultureInfo.InvariantCulture)))
            .GroupBy(x => x.Name, StringComparer.OrdinalIgnoreCase).Select(g => (Name: g.Key, First: g.Min(x => x.At), Last: g.Max(x => x.At))).OrderBy(p => p.First).ToList();
        for (int i = 1; i < periods.Count; i++)
            if (periods[i].First != periods[i - 1].Last + 1 || !Ended(periods[i - 1].Name, before: periods[i].Name)) return;
        foreach (var p in periods.Take(periods.Count - 1))
        {
            if (!_later.TryGetValue(p.Name, out var later)) _later[p.Name] = later = new(StringComparer.OrdinalIgnoreCase);
            later.Add(periods[^1].Name);
            _lastInLog[(evidenceId, p.Name.ToUpperInvariant())] = periods[^1].Name;
        }
    }

    /// <summary>
    /// The log Windows itself keeps for one channel: the name of the file (or the collector) says the channel, and its records say the same one. The records of a log of forwarded events keep the
    /// channel they were first written in.
    /// </summary>
    private static bool IsLogOfOneChannel(EvidenceItem? e, List<(string Name, TimelineRow Row)> named)
    {
        const string log = "EventLog:";
        var channel = named[0].Row.Source;
        if (e is null || !channel.StartsWith(log, StringComparison.OrdinalIgnoreCase) || named.Any(x => !x.Row.Source.Equals(channel, StringComparison.OrdinalIgnoreCase))) return false;
        if (new[] { e.SourceType, e.OriginalName, e.StoredPath, channel }.Any(n => n.Contains("Forwarded", StringComparison.OrdinalIgnoreCase))) return false;
        return e.SourceType.Equals(channel, StringComparison.OrdinalIgnoreCase) || e.SourceType == "evtx";   // the type of the logs a remote package takes from its station
    }

    /// <summary>Everything in the case that can be of the first computer is older than everything that can be of the second.</summary>
    private bool Ended(string old, string before)
    {
        var last = _named.Where(n => MayBe(n.Key, old)).Select(n => n.Value).ToList();
        var first = _named.Where(n => MayBe(n.Key, before)).Select(n => n.Value).ToList();
        return last.All(t => t is not null) && first.All(t => t is not null) && last.Max(t => t!.Value.Last) < first.Min(t => t!.Value.First);
    }

    /// <summary>The same name, or one of the two without its domain or cut at 15 characters.</summary>
    private static bool MayBe(string a, string b)
    {
        if (a.Equals(b, StringComparison.OrdinalIgnoreCase)) return true;
        if (a.Contains('.') && b.Contains('.')) return false;
        string x = Label(a), y = Label(b);
        return x.Equals(y, StringComparison.OrdinalIgnoreCase) || x.Length == ShortNameLength && y.StartsWith(x, StringComparison.OrdinalIgnoreCase)
            || y.Length == ShortNameLength && x.StartsWith(y, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// A computer has one SYSTEM and one SOFTWARE hive, with its name and its product identifier: with two in the case, two names are two computers. The hives of the station of the case, taken more
    /// than once, and the older copies Windows keeps (backup, shadow copy, Windows.old) are of one.
    /// </summary>
    private bool HoldsTwoRegistries() => new[] { "system_hive", "software_hive" }.Any(type =>
        _evidence.Values.Where(e => e.SourceType == type && !e.Notes.Contains("Sursă istorică", StringComparison.Ordinal))
            .Select(e => CollectedHere(e) ? "" : e.Sha256).Distinct(StringComparer.OrdinalIgnoreCase).Take(2).Count() > 1);

    /// <summary>The station a name stands for: the last name of that computer, with the domain when some record writes it. Null when the name leads to several (the name of an image from which stations were made).</summary>
    private string? Station(string name)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { name };
        var queue = new Queue<string>([name]);
        var last = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (queue.TryDequeue(out var n))
        {
            var next = LongerForms(n).Concat(_later.GetValueOrDefault(n) ?? []).ToList();
            if (next.Count == 0) last.Add(n);
            foreach (var x in next.Where(seen.Add)) queue.Enqueue(x);
        }
        return last.Count == 1 ? _written.GetValueOrDefault(last.First(), last.First()) : null;
    }
}
