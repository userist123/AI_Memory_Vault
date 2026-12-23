using System.Text.RegularExpressions;
using LogAnalyzer.Dfir.Model;

namespace LogAnalyzer.Dfir.Analysis;

/// <summary>
/// The computer each record of the timeline is from, as far as the records say it (review R16B, 1: a start on another station gave its account to a program of this one). An event names its
/// computer; Prefetch, BAM, Amcache or a browser history do not. While the case has records of one station only, all of them are taken as of that one; with several, a record that names none
/// is of an unknown one. Which names are of one computer is said by <see cref="StationNames"/>, as for the verifier. A name that fits several computers of the case (cut at 15 characters, or
/// without its domain) is of none of them for sure: its records are read as those that name no computer, and what a rule says of them tells it.
/// </summary>
internal sealed class RecordStations
{
    /// <summary>The records of the case name at least two computers.</summary>
    public bool Several => Names.Count > 1;

    /// <summary>The computers that the records name, each once.</summary>
    public IReadOnlyList<string> Names { get; }

    private readonly StationNames _names;

    public RecordStations(IReadOnlyList<TimelineEvent> events)
    {
        _names = new(events.Select(e => (Name: Of(e), At: e.Time.Utc)).Where(x => x.Name.Length > 0));
        if (_names.InRecords.Count > 1)
        {
            // Windows writes the change (System 6011: the older name, the newer one). An older name that still writes later is of another computer, so it stays apart.
            foreach (var e in events.Where(e => e.EventId == "6011" && e.Time.Utc is not null && e.Source.Equals("EventLog:System", StringComparison.OrdinalIgnoreCase)).OrderBy(e => e.Time.Utc))
            {
                string before = StationNames.Label(StationNames.Clean(e.Fields.GetValueOrDefault("Data0") ?? "")), after = StationNames.Label(StationNames.Clean(e.Fields.GetValueOrDefault("Data1") ?? ""));
                if (before.Length == 0 || after.Length == 0 || before.Equals(after, StringComparison.OrdinalIgnoreCase)) continue;
                var old = _names.InRecords.Where(n => StationNames.MayBe(n, before) && !StationNames.MayBe(n, after)).ToHashSet(StringComparer.OrdinalIgnoreCase);
                if (!events.Any(x => x.Time.Utc > e.Time.Utc + TimeSpan.FromMinutes(10) && old.Contains(Of(x)))) _names.Renamed(before, after);
            }
            RenamedByTheirLogs(events);
            InstalledBefore(events);
        }
        // the longest names first, as they are written in the findings
        Names = Computers();
    }

    private List<string> Computers() => _names.InRecords.Select(_names.Of).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase)
        .OrderByDescending(n => n.Contains('.')).ThenBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>Without the event of the change, the numbers of the records of one log say it (<see cref="StationNames.RenamedIn"/>), as for the verifier.</summary>
    private void RenamedByTheirLogs(IReadOnlyList<TimelineEvent> events)
    {
        var first = new Dictionary<string, string>(StringComparer.Ordinal);
        var mixed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var e in events.Where(IsLogged))
            if (Of(e) is { Length: > 0 } name && !first.TryAdd(e.EvidenceId, name) && !first[e.EvidenceId].Equals(name, StringComparison.OrdinalIgnoreCase)) mixed.Add(e.EvidenceId);
        if (mixed.Count == 0) return;
        foreach (var log in events.Where(e => mixed.Contains(e.EvidenceId) && Of(e).Length > 0).GroupBy(e => e.EvidenceId, StringComparer.Ordinal).Select(g => g.ToList()))
            if (IsLogged(log[0]) && log.TrueForAll(e => e.Source.Equals(log[0].Source, StringComparison.OrdinalIgnoreCase)) && !log[0].Source.Contains("Forwarded", StringComparison.OrdinalIgnoreCase))
                _names.RenamedIn(log.ConvertAll(e => (Of(e), e.Locator)), unless: names => HaveLogsOfTheirOwn(names, events));
    }

    /// <summary>The name Windows gives by itself to a computer that it was just installed on, by its kind: WIN-, DESKTOP-, LAPTOP- or MININT- and random letters and digits.</summary>
    private static readonly Regex InstalledName = new(@"\A(?:WIN-(?=[0-9A-Z]{11}\z)|DESKTOP-(?=[0-9A-Z]{7}\z)|LAPTOP-(?=[0-9A-Z]{8}\z)|MININT-(?=[0-9A-Z]{7}\z))", RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    /// <summary>
    /// The name of the installation, left in an old log after the event of the change is gone, is of the one computer of the case (review R20A, 1: it cost the findings about its sticks): all its
    /// records are older than the first of the other name, and no channel has a log for each of the two. Two names of one kind, or a third computer, and all stay apart. Only the analysis takes
    /// this for one computer; two sources confirm each other only by what the verifier asks.
    /// </summary>
    private void InstalledBefore(IReadOnlyList<TimelineEvent> events)
    {
        static string Kind(string name) => InstalledName.Match(StationNames.Label(name)).Value.ToUpperInvariant();
        var names = Computers();
        if (names.Count is < 2 or > 5 || names.Count(n => Kind(n).Length == 0) > 1) return;
        // each older than the next; the computer has the last of them, which alone may be a name somebody gave
        names = [.. names.OrderBy(n => names.Count(other => other != n && _names.Ended(other, before: n)))];
        for (int i = 1; i < names.Count; i++)
            if (!_names.Ended(names[i - 1], before: names[i]) || Kind(names[i - 1]).Length == 0) return;
        if (names.Select(Kind).Distinct().Count() < names.Count || HaveLogsOfTheirOwn(names, events)) return;
        foreach (var older in names.SkipLast(1)) _names.Renamed(older, names[^1]);
    }

    private static bool IsLogged(TimelineEvent e) => e.Source.StartsWith("EventLog:", StringComparison.OrdinalIgnoreCase);

    /// <summary>Two of the names have each its own log of one channel: a computer keeps only one.</summary>
    private static bool HaveLogsOfTheirOwn(IReadOnlyList<string> names, IReadOnlyList<TimelineEvent> events)
    {
        var logs = events.Where(IsLogged).GroupBy(e => (Channel: e.Source.ToLowerInvariant(), e.EvidenceId), Of)
            .ToLookup(g => g.Key.Channel, g => { var written = g.Distinct(StringComparer.OrdinalIgnoreCase).ToList(); return names.Where(n => written.Exists(w => StationNames.MayBe(w, n))).ToList(); });
        return logs.Any(channel => names.Any(a => names.Any(b => a != b && channel.Any(l => l.Contains(a) && !l.Contains(b)) && channel.Any(l => l.Contains(b) && !l.Contains(a)))));
    }

    private readonly Dictionary<string, string> _keys = new(StringComparer.Ordinal);

    /// <summary>One text for all the records of a computer, to group by; "" in a case with one computer, for a record that does not name its own and for a name that fits several.</summary>
    public string Key(TimelineEvent e) => Key(Of(e));

    /// <summary>The same text for the name of a computer.</summary>
    public string Key(string host)
    {
        if (!Several) return "";
        if (!_keys.TryGetValue(host, out var key)) _keys[host] = key = Name(host).ToLowerInvariant();
        return key;
    }

    /// <summary>The computer a name stands for, by the name it has now, written whole; "" when nothing is named or the name fits several computers of the case.</summary>
    public string Name(string host) => StationNames.Clean(host) is { Length: > 0 } name ? _names.Of(name) ?? "" : "";

    /// <summary>Why the computer of a record is not known although the record names one; "" when it names none.</summary>
    public string FitsSeveral(string host) => Several && StationNames.Clean(host) is { Length: > 0 } name && Key(host).Length == 0 ? $" (numele „{name}” se potrivește cu mai multe calculatoare din caz)" : "";

    /// <summary>The records of one thing, apart for each computer; those that do not name theirs go with the only one that is named.</summary>
    public IEnumerable<List<TRow>> Split<TRow>(IEnumerable<TRow> rows, Func<TRow, TimelineEvent> of)
    {
        var all = rows.ToList();
        return Several && all.Select(r => Key(of(r))).Where(k => k.Length > 0).Distinct().Count() > 1 ? all.GroupBy(r => Key(of(r))).Select(g => g.ToList()) : [all];
    }

    /// <summary>Known to be of the same station.</summary>
    public bool Same(string a, string b) => !Several || Key(a) is { Length: > 0 } of && of == Key(b);

    /// <summary>Known to be of two different stations.</summary>
    public bool Apart(string a, string b) => Several && StationNames.Clean(a) is { Length: > 0 } x && StationNames.Clean(b) is { Length: > 0 } y && !_names.CanBeOne(x, y);

    /// <summary>
    /// In a case with several stations, each finding whose cited records are all of one says which; the others stay as they are. In a case with one station nothing changes.
    /// </summary>
    public List<Finding> Place(IReadOnlyList<Finding> findings, IReadOnlyList<TimelineEvent> events)
    {
        if (!Several) return [.. findings];
        var of = HostOf(findings.Where(f => f.Host.Length == 0), events);
        return findings.Select(f =>
        {
            if (f.Host.Length > 0 || f.SupportingEvidence.Count == 0) return f;
            var hosts = f.SupportingEvidence.Select(r => of.GetValueOrDefault((r.EvidenceId, r.Locator)) ?? "").Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            return hosts.All(h => Same(hosts[0], h)) ? f.WithHost(Name(hosts[0])) : f;
        }).ToList();
    }

    /// <summary>The computer named by each cited record; one locator with two computers names none.</summary>
    private static Dictionary<(string, string), string> HostOf(IEnumerable<Finding> findings, IReadOnlyList<TimelineEvent> events)
    {
        var cited = findings.SelectMany(f => f.SupportingEvidence).Select(r => (r.EvidenceId, r.Locator)).ToHashSet();
        var of = new Dictionary<(string, string), string>();
        foreach (var e in events)
        {
            var key = (e.EvidenceId, e.Locator);
            if (!cited.Contains(key)) continue;
            var name = Of(e);
            if (!of.TryAdd(key, name) && !of[key].Equals(name, StringComparison.OrdinalIgnoreCase)) of[key] = "";
        }
        return of;
    }

    /// <summary>The computer the record is from, or "" when it does not say it. A Jump List writes the computer on which the opened file was, which is another thing.</summary>
    public static string Of(TimelineEvent e) => e.Source == "JumpList" ? "" : StationNames.Clean(e.Host);
}
