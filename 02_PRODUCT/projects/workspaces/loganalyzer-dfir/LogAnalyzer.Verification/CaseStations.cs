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
    private static readonly Regex RecordNumber = new(@"EventRecordID=(\d{1,18})", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private readonly string _caseHost;
    private readonly IReadOnlyDictionary<string, EvidenceItem> _evidence;
    /// <summary>Every computer name written in the case, as first written.</summary>
    private readonly Dictionary<string, string> _written = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>The names with a domain by their first part, and those longer than 15 characters by their first 15; the scope of the case is read too.</summary>
    private readonly ILookup<string, string> _withDomain, _uncut;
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
            foreach (var (name, _) in named) _written.TryAdd(name, name);
            logs.Add((log.Key, named));
        }
        if (collectedHere && _caseHost.Length > 0) _written.TryAdd(_caseHost, _caseHost);
        _broughtFilesNameNone = collectedHere && !broughtNamed;
        var forms = _written.Values.Concat(scope).ToList();
        _withDomain = forms.Where(w => w.Contains('.')).ToLookup(Label, StringComparer.OrdinalIgnoreCase);
        _uncut = forms.Where(w => Label(w).Length > ShortNameLength).ToLookup(w => w[..ShortNameLength], StringComparer.OrdinalIgnoreCase);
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
    /// One log is written by one computer: when its records name first one computer and then only another, the computer was renamed. Names that come back in turns are those of several
    /// computers whose records were gathered in one log, and stay apart.
    /// </summary>
    private void Renamed(string evidenceId, List<(string Name, TimelineRow Row)> named)
    {
        if (named.Select(x => x.Name).Distinct(StringComparer.OrdinalIgnoreCase).Take(2).Count() < 2) return;
        var numbers = named.Select(x => RecordNumber.Match(x.Row.Locator)).ToList();
        bool numbered = numbers.All(m => m.Success);
        if (!numbered && named.Any(x => x.Row.Time is null)) return;
        var periods = named.Select((x, i) => (Name: WholeName(x.Name), At: numbered ? long.Parse(numbers[i].Groups[1].Value, CultureInfo.InvariantCulture) : x.Row.Time!.Value.UtcTicks))
            .GroupBy(x => x.Name, StringComparer.OrdinalIgnoreCase).Select(g => (Name: g.Key, First: g.Min(x => x.At), Last: g.Max(x => x.At))).OrderBy(p => p.First).ToList();
        for (int i = 1; i < periods.Count; i++)
            if (periods[i].First <= periods[i - 1].Last) return;
        foreach (var p in periods.Take(periods.Count - 1))
        {
            if (!_later.TryGetValue(p.Name, out var later)) _later[p.Name] = later = new(StringComparer.OrdinalIgnoreCase);
            later.Add(periods[^1].Name);
            _lastInLog[(evidenceId, p.Name.ToUpperInvariant())] = periods[^1].Name;
        }
    }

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
