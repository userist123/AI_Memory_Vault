using System.Text.RegularExpressions;
using LogAnalyzer.Dfir.Model;

namespace LogAnalyzer.Verification;

/// <summary>
/// What independent sources that all show a run of the same program do NOT confirm (review 2026-12-23, H2): the time, when a run is shown by one of them only, and the account, when
/// they name different ones. Then only „the program was run on this station” is corroborated: the reason says so, and a finding whose own title or description tells the time or the
/// account stays „susținută”.
/// </summary>
internal static class RunAgreement
{
    public const string OnlyTheRun = "coroborat este că programul a fost rulat pe stație";

    /// <summary>A day or an hour written in a sentence. A version (10.0.19041) and an address (192.168.1.20) are neither.</summary>
    private static readonly Regex DayOrHour = new(
        @"(?<!\d)20\d{2}-(?:0[1-9]|1[0-2])-\d{2}(?!\d)" +
        @"|(?<![\d.])\d{1,2}\.(?:0?[1-9]|1[0-2])\.20\d{2}(?!\.?\d)" +
        @"|(?<![\d.:])(?:[01]?\d|2[0-3]):[0-5]\d(?!\d)" +
        @"|(?<!\d)\d{1,2}\s+(?:ianuarie|februarie|martie|aprilie|mai|iunie|iulie|august|septembrie|octombrie|noiembrie|decembrie)\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    /// <summary>A path in a sentence: the name of a profile folder says where the file is, not who ran it.</summary>
    private static readonly Regex PathInText = new(@"(?:\b[A-Za-z]:|%\w+%|\\\\[^\s\\]+)\\[^\s""„”<>|]*", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <returns><c>Blocks</c>: why the finding as it is written is not corroborated; else <c>Note</c>: what exactly is. Both empty when the sources agree.</returns>
    public static (string Blocks, string Note) Of(Finding f, IReadOnlyList<(List<string> Families, List<ResolvedRef> Refs)> ran, TimeSpan clockTolerance)
    {
        var times = ran.Select(g => (Label: CaseVerifier.SourceLabel(g.Families),
                                     Times: g.Refs.SelectMany(r => r.Rows).Select(x => x.Time).OfType<DateTimeOffset>().Distinct().Order().ToList())).Where(g => g.Times.Count > 0).ToList();
        bool time = times.Count > 1 && times.Where((g, i) => g.Times.Any(t => !times.Where((h, j) => j != i && h.Times.Any(u => (u - t).Duration() <= clockTolerance)).Any())).Any();
        var accounts = Different(ran.SelectMany(g => g.Refs).SelectMany(r => r.Rows).Select(x => x.User)
            .Concat(f.User.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries)));
        bool account = accounts.Count > 1;
        if (!time && !account) return ("", "");

        var hours = string.Join("; ", times.Select(g => $"{g.Label}: {string.Join(", ", g.Times.TakeLast(2).Select(ContradictionRules.Time))}{(g.Times.Count > 2 ? $" și încă {g.Times.Count - 2}" : "")}"));
        var who = string.Join(", ", accounts.Take(4).Select(a => a.Shown)) + (accounts.Count > 4 ? $" și încă {accounts.Count - 4}" : "");
        var text = f.Title + "\n" + f.Description;
        bool tellsTime = time && DayOrHour.IsMatch(text), tellsAccount = account && accounts.Any(a => Names(text, a));
        if (tellsTime || tellsAccount)
        {
            var told = tellsTime && tellsAccount ? "ora și contul" : tellsTime ? "ora" : "contul";
            var shown = (tellsTime ? $"ore diferite ({hours})" : "") + (tellsTime && tellsAccount ? " și " : "") + (tellsAccount ? $"conturi diferite ({who})" : "");
            return ($"constatarea spune {told}, iar sursele arată {shown}; {OnlyTheRun}, nu și {told}", "");
        }
        return ("", $"{OnlyTheRun}; " + (time && account ? $"orele ({hours}) și conturile ({who}) diferă, deci ora și contul nu sunt coroborate"
            : time ? $"orele ({hours}) diferă, deci ora nu este coroborată"
            : $"conturile ({who}) diferă, deci contul nu este coroborat"));
    }

    private sealed record Account(string Domain, string Name, bool IsSid)
    {
        public string Shown { get; init; } = Name;

        /// <summary>„LAB\ana”, „lab.local\ana”, „ana@lab.local” and „ana” are one account; „PC01\Administrator” and „CORP\Administrator” are two.</summary>
        public bool Same(Account o) => Name.Equals(o.Name, StringComparison.OrdinalIgnoreCase)
            && (Domain.Length == 0 || o.Domain.Length == 0 || Domain.Equals(o.Domain, StringComparison.OrdinalIgnoreCase)
                || Domain.Split('.')[0].Equals(o.Domain.Split('.')[0], StringComparison.OrdinalIgnoreCase) && Domain.Contains('.') != o.Domain.Contains('.'));
    }

    private static Account? Read(string written)
    {
        var s = written.Trim();
        if (s.Length == 0 || s == "-") return null;
        if (LogAnalyzer.Dfir.Language.AccountResolver.IsSid(s)) return new Account("", s, true);
        int slash = s.LastIndexOf('\\'), at = s.IndexOf('@');
        var (domain, name) = slash >= 0 ? (s[..slash], s[(slash + 1)..]) : at > 0 ? (s[(at + 1)..], s[..at]) : ("", s);
        if (name.Length == 0) return null;
        // Security writes the system's own programs under the account of the computer („PC01$”), other sources under SYSTEM
        return name.EndsWith('$') || name.Equals("SYSTEM", StringComparison.OrdinalIgnoreCase) || name.Equals("SISTEM", StringComparison.OrdinalIgnoreCase) ? new Account("", "SYSTEM", false) : new Account(domain, name, false);
    }

    /// <summary>The accounts, when at least two are surely different. A name and an identifier (SID) cannot be compared, so together they show no difference.</summary>
    private static List<Account> Different(IEnumerable<string> written)
    {
        var found = new List<Account>();
        foreach (var a in written.Select(Read).OfType<Account>().OrderByDescending(a => a.Domain.Length > 0))
            if (!found.Any(a.Same)) found.Add(a);
        var kind = found.Count(a => !a.IsSid) > 1 ? found.Where(a => !a.IsSid).ToList() : found.Where(a => a.IsSid).ToList();
        if (kind.Count < 2) return [];
        bool oneName = kind.Select(a => a.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() < kind.Count;
        return kind.Select(a => oneName && a.Domain.Length > 0 ? a with { Shown = $@"{a.Domain}\{a.Name}" } : a).OrderBy(a => a.Shown, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static bool Names(string text, Account a) =>
        Regex.IsMatch(PathInText.Replace(text, " "), $@"(?<![\w.$-]){Regex.Escape(a.Name)}(?![\w$-]|\.\w)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
}
