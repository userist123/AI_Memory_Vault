using System.Globalization;
using System.Text.RegularExpressions;

namespace LogAnalyzer.Dfir.Analysis;

/// <summary>The name of a computer, whole unless said otherwise.</summary>
/// <param name="MayBeCut">Windows writes its whole name in the event logs; what asks it for the short one (a PowerShell transcript, the state collected by the application) gets it cut at 15 characters.</param>
public readonly record struct StationName(string Text, bool MayBeCut = false)
{
    public int Length => Text.Length;
    public static implicit operator StationName(string text) => new(text);
    public override string ToString() => Text;
}

/// <summary>
/// Which names of the case are of one computer. The analysis and the verifier both ask here, so that one never takes for two the computer that is one for the other (review R20A, 1).
/// „PC01” and „PC01.lab.local” are one computer; so are a name cut at 15 characters and the whole one. Two names with different domains are two, and so are a name of 15 characters and a longer
/// one that begins with it when the event logs write both (review R21B, 3).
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
    /// <summary>The names of exactly 15 characters that the event logs write beside a longer one that begins with them: each is whole there, and in other records it can be either of the two.</summary>
    private readonly HashSet<string> _alsoWhole;
    /// <summary>When the first and the last record that names a computer is from, whatever log or file it is in; no time when one of them has none. Apart, the records whose name can be of either.</summary>
    private readonly Dictionary<string, (DateTimeOffset First, DateTimeOffset Last)?> _named = new(StringComparer.OrdinalIgnoreCase), _ofEither = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>A name → the later names of the same computer.</summary>
    private readonly Dictionary<string, HashSet<string>> _later = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (HashSet<string> All, HashSet<string> Last)> _followed = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="records">The computer each record names (cleaned, not empty) and its time.</param>
    /// <param name="others">Names written elsewhere than in a record: the station and the scope of the case.</param>
    public StationNames(IEnumerable<(StationName Name, DateTimeOffset? At)> records, IEnumerable<string>? others = null)
    {
        var all = records.ToList();
        var logged = all.Where(r => !r.Name.MayBeCut).Select(r => r.Name.Text).ToHashSet(StringComparer.OrdinalIgnoreCase);
        _alsoWhole = logged.Where(w => Label(w).Length > ShortNameLength).Select(w => w[..ShortNameLength]).Where(logged.Contains).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, time) in all)
        {
            var (text, times) = (name.Text, OfEither(name) ? _ofEither : _named);
            _written.TryAdd(text, text);
            if (times.TryAdd(text, time is { } first ? (first, first) : null)) continue;
            if (times[text] is var (from, to)) times[text] = time is { } at ? (at < from ? at : from, at > to ? at : to) : null;
        }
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

    /// <summary>The name can be of the computer with this whole name and of one with a longer name.</summary>
    public bool OfEither(StationName name) => name.MayBeCut && _alsoWhole.Contains(name.Text);

    /// <summary>The same name, or one of the two without its domain or cut at 15 characters, unless the event logs show that the short one is whole.</summary>
    public bool MayBe(string a, string b) =>
        Fits(a, b) && (Label(a).Equals(Label(b), StringComparison.OrdinalIgnoreCase) || !_alsoWhole.Contains(Label(a)) && !_alsoWhole.Contains(Label(b)));

    /// <summary>The same name, or one of the two without its domain or cut at 15 characters. A name with a domain is never cut.</summary>
    public static bool Fits(string a, string b)
    {
        if (a.Equals(b, StringComparison.OrdinalIgnoreCase)) return true;
        if (a.Contains('.') && b.Contains('.')) return false;
        string x = Label(a), y = Label(b);
        return x.Equals(y, StringComparison.OrdinalIgnoreCase) || a.Length == ShortNameLength && y.StartsWith(a, StringComparison.OrdinalIgnoreCase)
            || b.Length == ShortNameLength && x.StartsWith(b, StringComparison.OrdinalIgnoreCase);
    }

    private IEnumerable<string> LongerForms(string name) =>
        name.Contains('.') ? [] : name.Length == ShortNameLength && !_alsoWhole.Contains(name) ? _withDomain[name].Concat(_uncut[name]) : _withDomain[name];

    /// <summary>The whole form of a name, when the case writes only one.</summary>
    public string Whole(string name) => LongerForms(name).Distinct(StringComparer.OrdinalIgnoreCase).ToList() is { Count: 1 } one ? one[0] : name;

    /// <summary>The computer a name stands for: the last name of that computer, with the domain when some record writes it. Null when the name leads to several (the name of an image from which
    /// stations were made, a cut name that fits two whole ones).</summary>
    public string? Of(StationName name) => LastOf(name) is { Count: 1 } one ? one.First() : null;

    /// <summary>The two names can be of one computer.</summary>
    public bool CanBeOne(StationName a, StationName b) => a.Text.Equals(b.Text, StringComparison.OrdinalIgnoreCase) || LastOf(a).Overlaps(LastOf(b));

    /// <summary>The computers a name can be of, each by its last name.</summary>
    private HashSet<string> LastOf(StationName name) =>
        !OfEither(name) ? Follow(name.Text).Last : _uncut[name.Text].Append(name.Text).SelectMany(n => Follow(n).Last).ToHashSet(StringComparer.OrdinalIgnoreCase);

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

    /// <summary>
    /// Windows writes the change of its name itself (System 6011: the older name, the newer one). An older name that still writes later is of another computer, so it stays apart. Two names of at
    /// most 15 characters may both be cut there: one that is of a computer of the case, or the beginning of the name of another, is the one the record itself is from, or not known.
    /// </summary>
    public void RenamedAt(DateTimeOffset at, string before, string after, string recordOf, IEnumerable<(StationName Name, DateTimeOffset? At)> records)
    {
        (before, after) = (Label(Clean(before)), Label(Clean(after)));
        if (before.Length == 0 || after.Length == 0 || before.Equals(after, StringComparison.OrdinalIgnoreCase)) return;
        if (before.Length <= ShortNameLength && after.Length <= ShortNameLength)
        {
            if (_alsoWhole.Contains(before) && !Fits(before, recordOf) || _alsoWhole.Contains(after) && !Fits(after, recordOf)) return;
            (before, after) = (_alsoWhole.Contains(before) ? Label(recordOf) : before, _alsoWhole.Contains(after) ? Label(recordOf) : after);
        }
        var old = InRecords.Where(n => MayBe(n, before) && !MayBe(n, after)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // the older name in a record that may have the newer one cut does not say that the older computer still writes
        if (!records.Any(r => r.At > at + TimeSpan.FromMinutes(10) && old.Contains(r.Name.Text) && !(r.Name.MayBeCut && Fits(r.Name.Text, after)))) Renamed(before, after);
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

    /// <summary>Everything in the case that can be of the first computer is older than everything that can be of the second; what can be of either of these two does not tell.</summary>
    public bool Ended(string old, string before)
    {
        List<(DateTimeOffset First, DateTimeOffset Last)?> Times(string of, string other) =>
            [.. _named.Where(n => MayBe(n.Key, of)).Concat(_ofEither.Where(n => Fits(n.Key, of) && !Fits(n.Key, other))).Select(n => n.Value)];
        var (last, first) = (Times(old, before), Times(before, old));
        return last.Count > 0 && first.Count > 0 && last.All(t => t is not null) && first.All(t => t is not null) && last.Max(t => t!.Value.Last) < first.Min(t => t!.Value.First);
    }
}
