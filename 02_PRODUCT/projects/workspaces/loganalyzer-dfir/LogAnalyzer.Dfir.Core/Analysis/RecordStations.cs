using LogAnalyzer.Dfir.Model;

namespace LogAnalyzer.Dfir.Analysis;

/// <summary>
/// The computer each record of the timeline is from, as far as the records say it (review R16B, 1: a start on another station gave its account to a program of this one). An event names its
/// computer; Prefetch, BAM, Amcache or a browser history do not. While the case has records of one station only, all of them are taken as of that one; with several, a record that names none
/// is of an unknown one.
/// </summary>
internal sealed class RecordStations
{
    /// <summary>The records of the case name at least two computers.</summary>
    public bool Several => Names.Count > 1;

    /// <summary>The computers that the records name, each once.</summary>
    public IReadOnlyList<string> Names { get; }

    /// <summary>The newer name of a renamed computer, by its older one (without the domain): what it wrote before the change is still its own.</summary>
    private readonly Dictionary<string, string> _renamed = new(StringComparer.OrdinalIgnoreCase);

    public RecordStations(IReadOnlyList<TimelineEvent> events)
    {
        // Windows writes the change (System 6011: the older name, the newer one). An older name that still writes later is of another computer, so it stays apart.
        foreach (var e in events.Where(e => e.EventId == "6011" && e.Time.Utc is not null && e.Source.Equals("EventLog:System", StringComparison.OrdinalIgnoreCase)).OrderBy(e => e.Time.Utc))
        {
            string before = Label(e.Fields.GetValueOrDefault("Data0") ?? ""), after = Label(e.Fields.GetValueOrDefault("Data1") ?? "");
            if (before.Length > 0 && after.Length > 0 && !before.Equals(after, StringComparison.OrdinalIgnoreCase)
                && !events.Any(x => x.Time.Utc > e.Time.Utc + TimeSpan.FromMinutes(10) && Label(Of(x)).Equals(before, StringComparison.OrdinalIgnoreCase))) _renamed[before] = after;
        }
        // the longest names first: „PC1.lab.local” and „PC1.alt.local” are two computers, „PC1” may be either
        var names = new List<string>();
        foreach (var n in events.Select(e => Now(Of(e))).Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).OrderByDescending(n => n.Contains('.')).ThenBy(n => n, StringComparer.OrdinalIgnoreCase))
            if (!names.Exists(k => One(k, n))) names.Add(n);
        Names = names;
    }

    private readonly Dictionary<string, string> _keys = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>One text for all the records of a computer, to group by; "" in a case with one computer and for a record that does not name its own.</summary>
    public string Key(TimelineEvent e) => Key(Of(e));

    /// <summary>The same text for the name of a computer.</summary>
    public string Key(string host)
    {
        if (!Several || Now(host) is not { Length: > 0 } of) return "";
        if (!_keys.TryGetValue(of, out var key)) _keys[of] = key = (Names.FirstOrDefault(n => One(n, of)) ?? of).ToLowerInvariant();
        return key;
    }

    /// <summary>The records of one thing, apart for each computer; those that do not name theirs go with the only one that is named.</summary>
    public IEnumerable<List<TRow>> Split<TRow>(IEnumerable<TRow> rows, Func<TRow, TimelineEvent> of)
    {
        var all = rows.ToList();
        return Several && all.Select(r => Key(of(r))).Where(k => k.Length > 0).Distinct().Count() > 1 ? all.GroupBy(r => Key(of(r))).Select(g => g.ToList()) : [all];
    }

    /// <summary>Known to be of the same station.</summary>
    public bool Same(string a, string b) => !Several || One(Now(a), Now(b));

    /// <summary>Known to be of two different stations.</summary>
    public bool Apart(string a, string b) => Several && Clean(a).Length > 0 && Clean(b).Length > 0 && !One(Now(a), Now(b));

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
            return hosts.All(h => One(Now(hosts[0]), Now(h))) ? f.WithHost(hosts.MaxBy(h => h.Length)!) : f;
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
    public static string Of(TimelineEvent e) => e.Source == "JumpList" ? "" : Clean(e.Host);

    private static string Clean(string host)
    {
        var h = host.Trim().Trim('\\').TrimEnd('.');
        return h == "-" || h.Equals("localhost", StringComparison.OrdinalIgnoreCase) ? "" : h;
    }

    private static string Label(string host) => Clean(host).Split('.')[0];

    /// <summary>The name that the computer has now; as many steps as there are changes, because a name can be given back.</summary>
    private string Now(string host)
    {
        var name = Clean(host);
        for (var i = 0; i < _renamed.Count && _renamed.TryGetValue(Label(name), out var newer); i++) name = newer;
        return name;
    }

    /// <summary>„PC01” and „PC01.lab.local” are one computer; two names with different domains are two.</summary>
    private static bool One(string a, string b)
    {
        a = Clean(a); b = Clean(b);
        return a.Length > 0 && b.Length > 0 && (a.Equals(b, StringComparison.OrdinalIgnoreCase)
            || a.Contains('.') != b.Contains('.') && a.Split('.')[0].Equals(b.Split('.')[0], StringComparison.OrdinalIgnoreCase));
    }
}
