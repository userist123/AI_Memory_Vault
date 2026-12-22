namespace LogAnalyzer.Dfir.Language;

/// <summary>
/// The names the case's events give each account SID, over time. A SID that carried two names is one renamed account only when that can be shown: a rename
/// event (4781) or the built-in administrator (…-500, renamed at installation), and in both cases the names follow one another without mixing. Otherwise
/// (cloned computers sharing a machine SID) it has no name here: the sentence says the account is known only by its identifier, never the wrong person.
/// </summary>
public sealed class AccountNames
{
    internal sealed record Seen(string Sid, string Name, string Host, DateTimeOffset? Utc);

    private readonly Dictionary<string, List<Seen>> _bySid;
    private readonly HashSet<string> _renamed;
    private readonly List<(string Name, string Domain, string Host)> _domains;

    internal AccountNames(IEnumerable<Seen> seen, HashSet<string> renamed, List<(string Name, string Domain, string Host)> domains)
    {
        _bySid = seen.GroupBy(s => s.Sid, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.OrderBy(s => s.Utc ?? DateTimeOffset.MinValue).ToList(), StringComparer.OrdinalIgnoreCase);
        _renamed = renamed;
        _domains = domains;
    }

    /// <summary>The present name of the account, or null.</summary>
    public string? Resolve(string sid) => History(sid) is { } h ? h[^1].Name : null;

    /// <summary>The name the account had at <paramref name="utc"/> and the one it has now; null when the SID has no name.</summary>
    public (string Then, string Now)? At(string sid, DateTimeOffset? utc)
    {
        if (History(sid) is not { } h) return null;
        var then = utc is { } t ? (h.LastOrDefault(s => s.Utc is { } u && u <= t) ?? h[0]).Name : h[^1].Name;
        return (then, h[^1].Name);
    }

    /// <summary>The SID a written account name stands for: exactly one SID ever carried it, else null.</summary>
    public string? SidOf(string name)
    {
        var n = Short(name);
        var sids = _bySid.Where(kv => kv.Value.Any(s => s.Name.Equals(n, StringComparison.OrdinalIgnoreCase))).Select(kv => kv.Key).Take(2).ToList();
        return sids.Count == 1 && History(sids[0]) is not null ? sids[0] : null;
    }

    /// <summary>True when the account was seen under more than one name.</summary>
    public bool WasRenamed(string sid) => History(sid) is { } h && h.Select(s => s.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1;

    /// <summary>The domains the events write beside this short name (on <paramref name="host"/>, or anywhere when the host is not given).</summary>
    public IReadOnlyCollection<string> DomainsOf(string name, string host = "") =>
        _domains.Where(d => d.Name.Equals(Short(name), StringComparison.OrdinalIgnoreCase) && (host.Length == 0 || d.Host.Length == 0 || d.Host.Equals(host, StringComparison.OrdinalIgnoreCase)))
            .Select(d => d.Domain.ToUpperInvariant()).Distinct().ToList();

    private static string Short(string account) => account.Trim() is var a && a.Contains('\\') ? a[(a.LastIndexOf('\\') + 1)..] : a;

    private List<Seen>? History(string sid)
    {
        var key = (sid ?? "").Trim();
        if (!AccountResolver.IsAccountSid(key) || !_bySid.TryGetValue(key, out var h)) return null;
        var blocks = new List<string>();
        foreach (var s in h)
            if (blocks.Count == 0 || !blocks[^1].Equals(s.Name, StringComparison.OrdinalIgnoreCase)) blocks.Add(s.Name);
        if (blocks.Count == 1) return h;
        if (!_renamed.Contains(key) && !key.EndsWith("-500", StringComparison.Ordinal)) return null;
        // the names follow one another: a name that comes back, or two at the same instant, means two different accounts
        if (blocks.Distinct(StringComparer.OrdinalIgnoreCase).Count() != blocks.Count) return null;
        return h.Where(s => s.Utc is not null).GroupBy(s => s.Utc).Any(g => g.Select(s => s.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1) ? null : h;
    }
}
