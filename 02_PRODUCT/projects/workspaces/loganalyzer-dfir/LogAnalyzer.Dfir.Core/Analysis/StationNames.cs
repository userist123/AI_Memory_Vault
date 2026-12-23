using System.Globalization;
using System.Text.RegularExpressions;

namespace LogAnalyzer.Dfir.Analysis;

/// <summary>
/// Which names of the case are of one computer. The analysis and the verifier both ask here, so that one never takes for two the computer that is one for the other (review R20A, 1).
/// „PC01” and „PC01.lab.local” are one computer; so are a name cut at 15 characters and the whole one. Two names with different domains are two.
/// </summary>
public sealed class StationNames
{
    /// <summary>The short name Windows keeps for a computer is cut at 15 characters.</summary>
    private const int ShortNameLength = 15;
    /// <summary>The number of a record that is met once in its log: „;occurrence=2” is of a log that holds the numbers of two counters.</summary>
    private static readonly Regex RecordNumber = new(@"\AEventRecordID=(\d{1,18})\z", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>Every computer name written in the case, as first written.</summary>
    private readonly Dictionary<string, string> _written = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>The names with a domain by their first part, and those longer than 15 characters by their first 15.</summary>
    private readonly ILookup<string, string> _withDomain, _uncut;
    /// <summary>When the first and the last record that names a computer is from, whatever log or file it is in; no time when one of them has none.</summary>
    private readonly Dictionary<string, (DateTimeOffset First, DateTimeOffset Last)?> _named = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>A name → the later names of the same computer.</summary>
    private readonly Dictionary<string, HashSet<string>> _later = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (HashSet<string> All, HashSet<string> Last)> _followed = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="records">The computer each record names (cleaned, not empty) and its time.</param>
    /// <param name="others">Names written elsewhere than in a record: the station and the scope of the case.</param>
    public StationNames(IEnumerable<(string Name, DateTimeOffset? At)> records, IEnumerable<string>? others = null)
    {
        foreach (var (name, time) in records)
            if (_written.TryAdd(name, name)) _named[name] = time is { } first ? (first, first) : null;
            else if (_named[name] is var (from, to)) _named[name] = time is { } at ? (at < from ? at : from, at > to ? at : to) : null;
        foreach (var name in others ?? []) _written.TryAdd(name, name);
        _withDomain = _written.Values.Where(w => w.Contains('.')).ToLookup(Label, StringComparer.OrdinalIgnoreCase);
        _uncut = _written.Values.Where(w => Label(w).Length > ShortNameLength).ToLookup(w => w[..ShortNameLength], StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>The names the records write, as first written.</summary>
    public IReadOnlyCollection<string> InRecords => _named.Keys;

    /// <summary>The name without what is not of it; "" when it names no computer.</summary>
    public static string Clean(string host)
    {
        var h = host.Trim().Trim('\\').TrimEnd('.');
        return h is "-" || h.Equals("localhost", StringComparison.OrdinalIgnoreCase) ? "" : h;
    }

    public static string Label(string name) => name.Split('.')[0];

    /// <summary>The same name, or one of the two without its domain or cut at 15 characters.</summary>
    public static bool MayBe(string a, string b)
    {
        if (a.Equals(b, StringComparison.OrdinalIgnoreCase)) return true;
        if (a.Contains('.') && b.Contains('.')) return false;
        string x = Label(a), y = Label(b);
        return x.Equals(y, StringComparison.OrdinalIgnoreCase) || x.Length == ShortNameLength && y.StartsWith(x, StringComparison.OrdinalIgnoreCase)
            || y.Length == ShortNameLength && x.StartsWith(y, StringComparison.OrdinalIgnoreCase);
    }

    private IEnumerable<string> LongerForms(string name) =>
        name.Contains('.') ? [] : name.Length == ShortNameLength ? _withDomain[name].Concat(_uncut[name]) : _withDomain[name];

    /// <summary>The whole form of a name, when the case writes only one.</summary>
    public string Whole(string name) => LongerForms(name).Distinct(StringComparer.OrdinalIgnoreCase).ToList() is { Count: 1 } one ? one[0] : name;

    /// <summary>The computer a name stands for: the last name of that computer, with the domain when some record writes it. Null when the name leads to several (the name of an image from which
    /// stations were made, a cut name that fits two whole ones).</summary>
    public string? Of(string name) => Follow(name).Last is { Count: 1 } one ? one.First() : null;

    /// <summary>The two names can be of one computer.</summary>
    public bool CanBeOne(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase) || Follow(a).Last.Overlaps(Follow(b).Last);

    /// <summary>All the names a name leads to, by its longer forms and by the later names, and the last of them.</summary>
    private (HashSet<string> All, HashSet<string> Last) Follow(string name)
    {
        if (_followed.TryGetValue(name, out var known)) return known;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { name };
        var queue = new Queue<string>([name]);
        var last = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (queue.TryDequeue(out var n))
        {
            var next = LongerForms(n).Concat(_later.GetValueOrDefault(n) ?? []).ToList();
            if (next.Count == 0) last.Add(_written.GetValueOrDefault(n, n));
            foreach (var x in next.Where(seen.Add)) queue.Enqueue(x);
        }
        return _followed[name] = (seen, last);
    }

    /// <summary>One computer had the older name first: whatever is written with it, with or without a domain, is of the computer with the newer one.</summary>
    public void Renamed(string older, string newer)
    {
        foreach (var back in _later.Keys.Where(k => Label(k).Equals(Label(newer), StringComparison.OrdinalIgnoreCase)).ToList()) _later.Remove(back);   // a name that is given back
        _followed.Clear();
        string[] labels = [Label(older), Label(Whole(older))];
        foreach (var form in _written.Values.Where(w => labels.Contains(Label(w), StringComparer.OrdinalIgnoreCase)).Append(older).ToList()) Then(form, newer);
    }

    private void Then(string older, string newer)
    {
        if (Follow(newer).All.Contains(older)) return;   // one computer already: the newer name is the older one, cut
        if (!_later.TryGetValue(older, out var later)) _later[older] = later = new(StringComparer.OrdinalIgnoreCase);
        later.Add(newer);
        _followed.Clear();
    }

    /// <summary>
    /// The names that the log of one channel gives to its computer, in the order of its records, when it shows that the computer was renamed; none when it does not. One counter gave the numbers
    /// of its records, and the first record with the new name comes right after the last one with the old. Nothing else in the case may say otherwise: no record, from any source, names the old
    /// computer once the new one has appeared.
    /// </summary>
    /// <param name="unless">Asked last, with the names found: true when something else shows that they are of several computers.</param>
    public IReadOnlyList<string> RenamedIn(IReadOnlyCollection<(string Name, string Locator)> log, Func<IReadOnlyList<string>, bool>? unless = null)
    {
        if (log.Select(x => x.Name).Distinct(StringComparer.OrdinalIgnoreCase).Take(2).Count() < 2) return [];
        var numbers = log.Select(x => RecordNumber.Match(x.Locator)).ToList();
        if (!numbers.All(m => m.Success)) return [];
        var periods = log.Select((x, i) => (x.Name, At: long.Parse(numbers[i].Groups[1].Value, CultureInfo.InvariantCulture)))
            .GroupBy(x => x.Name, StringComparer.OrdinalIgnoreCase).Select(g => (Name: Whole(g.Key), First: g.Min(x => x.At), Last: g.Max(x => x.At)))
            .GroupBy(x => x.Name, StringComparer.OrdinalIgnoreCase).Select(g => (Name: g.Key, First: g.Min(x => x.First), Last: g.Max(x => x.Last))).OrderBy(p => p.First).ToList();
        for (int i = 1; i < periods.Count; i++)
            if (periods[i].First != periods[i - 1].Last + 1 || !Ended(periods[i - 1].Name, before: periods[i].Name)) return [];
        var names = periods.ConvertAll(p => p.Name);
        if (unless?.Invoke(names) == true) return [];
        foreach (var older in names.SkipLast(1)) Then(older, names[^1]);
        return names;
    }

    /// <summary>Everything in the case that can be of the first computer is older than everything that can be of the second.</summary>
    public bool Ended(string old, string before)
    {
        var last = _named.Where(n => MayBe(n.Key, old)).Select(n => n.Value).ToList();
        var first = _named.Where(n => MayBe(n.Key, before)).Select(n => n.Value).ToList();
        return last.Count > 0 && first.Count > 0 && last.All(t => t is not null) && first.All(t => t is not null) && last.Max(t => t!.Value.Last) < first.Min(t => t!.Value.First);
    }
}
