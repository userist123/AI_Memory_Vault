using System.Globalization;
using System.Text.RegularExpressions;
using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.FileSystem;
using LogAnalyzer.Dfir.IO;
using LogAnalyzer.Dfir.Language;

namespace LogAnalyzer.Dfir.Identity;

/// <summary>One row of „Autentificări pe cont și adresă”: texts for the reader, without control or direction characters.</summary>
public sealed record LogonRow(string Account, string Sid, string From, string Kind, string Result, long Count, DateTimeOffset? FirstUtc, DateTimeOffset? LastUtc)
{
    public string CountText => RoText.Number(Count);
}

/// <summary>
/// Who signed in, from where, how and how many times, added up from the logons that the identity reconstruction counted (<see cref="LogonCount"/>). The accounts of Windows itself and of the
/// computers stand in one row, with their number. In a case analysed before the logons were counted, only the kept sessions are added up, and it is said that the failed ones are missing.
/// </summary>
public sealed class LogonSummary
{
    public const int MaxRows = 500;
    public const string SystemAccounts = "conturi ale sistemului", Others = "altele";

    /// <summary>What the numbers are and are not; for the page and for the report.</summary>
    public const string Legend = "Se numără înregistrările din jurnale, nu persoanele. O singură intrare poate lăsa două înregistrări: la un administrator, Windows poate face două sesiuni pereche. " +
        "O parolă greșită poate fi scrisă și pe stație, și la controlerul de domeniu (rândurile Kerberos și NTLM). Numele stației de unde vine conectarea este cel trimis de acel calculator și poate fi inventat. " +
        "O înregistrare fără oră, sau cu una imposibilă, este numărată, dar nu schimbă prima și ultima oră.";

    private const string Again = "analizați din nou cazul, din „Rulări și diferențe”";

    // by name only when the log gives no SID: an account made by a person can have any name
    private static readonly Regex WindowsName = new(@"^(?:SYSTEM|LOCAL SERVICE|NETWORK SERVICE|DWM-\d+|UMFD-\d+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public IReadOnlyList<LogonRow> Rows { get; private init; } = [];
    /// <summary>The sentence above the table: how many logons, and what is not among them.</summary>
    public string Line { get; private init; } = "";
    /// <summary>What two of the rows put together, with their numbers.</summary>
    public IReadOnlyList<string> Notes { get; private init; } = [];
    /// <summary>The rows that did not fit in the table and the logons they count.</summary>
    public int RowsLeft { get; private init; }
    public long LogonsLeft { get; private init; }
    /// <summary>The sentence of the page about <see cref="RowsLeft"/>; empty when the table has all the rows.</summary>
    public string LeftLine => RowsLeft == 0 ? "" : $"Tabelul arată primele rânduri, în ordinea numărului. Alte {RoText.Count(RowsLeft, "rând", "rânduri")}, cu {Logons(LogonsLeft)}, sunt numai în fișierul CSV.";

    /// <param name="typeInWords">The kind of a logon in words, by its number in the log; null when it has none.</param>
    /// <param name="maxRows">The rows of the table; the exported file takes all of them.</param>
    public static LogonSummary Build(IdentityReport report, Func<string, string?>? typeInWords = null, int maxRows = MaxRows)
    {
        bool kept = report.LogonCounts is not null;
        var counts = (report.LogonCounts ?? FromSessions(report)).Where(c => c.Count > 0).ToList();
        var system = counts.Where(IsOfTheSystem).ToList();
        var people = counts.Where(c => !IsOfTheSystem(c)).OrderByDescending(c => c.Count).ThenBy(c => c.Account, StringComparer.OrdinalIgnoreCase).ThenBy(c => c.Address, StringComparer.Ordinal).ToList();

        var rows = people.Take(maxRows).Select(c => new LogonRow(AccountText(c), c.Sid, From(c, kept), Kind(c, typeInWords), Failed(c) ? "eșuată" : "reușită", c.Count, Moment(c.FirstUtc), Moment(c.LastUtc))).ToList();
        if (system.Count > 0) rows.Add(Together(SystemAccounts, Sum(system, failed: false), Sum(system, failed: true), system));
        long over = report.LogonsOver, failedOver = report.FailedLogonsOver;
        if (over + failedOver > 0) rows.Add(Together(Others, over, failedOver, []));

        var notes = new List<string>();
        if (system.Count > 0) notes.Add($"„{SystemAccounts}” adună conturile Windows (SYSTEM, LOCAL SERVICE, NETWORK SERVICE, DWM, UMFD) și conturile de calculator (nume terminate în $).{NotStations(system, report)}");
        if (over + failedOver > 0) notes.Add($"„{Others}” adună conectările care nu au mai încăput în rândurile păstrate (cel mult {RoText.Number(LogonTally.MaxRows)} pentru reușite și tot atâtea pentru eșecuri): sunt numărate, fără cont și adresă.");

        long ok = Sum(counts, failed: false) + over, failures = Sum(counts, failed: true) + failedOver;
        return new LogonSummary
        {
            Rows = rows, Notes = notes, Line = kept ? KeptLine(report, ok, failures) : OldLine(report, ok),
            RowsLeft = Math.Max(0, people.Count - maxRows), LogonsLeft = people.Skip(maxRows).Sum(c => (long)c.Count),
        };
    }

    /// <summary>The table as a file, with what the page says about it under the rows; the hours are in UTC.</summary>
    public void WriteCsv(string path)
    {
        using var w = new CsvWriter(path, ["Cont", "SID", "De unde", "Cum", "Rezultat", "Câte", "Prima (UTC)", "Ultima (UTC)"]);
        foreach (var r in Rows) w.WriteRow(new object?[] { r.Account, r.Sid, r.From, r.Kind, r.Result, r.Count, CsvTime(r.FirstUtc), CsvTime(r.LastUtc) });
        foreach (var note in Notes.Prepend(Line).Append(Legend)) w.WriteRow(new object?[] { "Notă: " + note, "", "", "", "", "", "", "" });
    }

    internal static string CsvTime(DateTimeOffset? t) => t is { } at ? at.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) : "";

    // ---- the sentence above the table ----

    private static string KeptLine(IdentityReport report, long ok, long failed) =>
        ok + failed > 0 ? $"{RoText.Capitalize(Some(ok, "reușită", "reușite"))} și {Some(failed, "eșuată", "eșuate")}."
        : report.EventsUsed == 0 ? "Cazul nu are evenimente de securitate Windows despre conturi, deci nu se poate spune cine s-a autentificat. Adăugați jurnalul Securitate (Security.evtx) al stației."
        : "Jurnalele din caz nu au nicio înregistrare de autentificare (evenimentele 4624, 4625, 4771, 4776). Nu înseamnă că nu s-a conectat nimeni: auditul lor poate fi oprit sau jurnalul suprascris.";

    private static string OldLine(IdentityReport report, long ok)
    {
        if (ok == 0) return $"Cazul a fost analizat cu o versiune care nu număra autentificările pe adrese: {Again}.";
        long all = report.Identities.Sum(i => (long)i.Logons);
        return $"Din sesiunile păstrate în caz: {Some(ok, "reușită", "reușite")}{(all > ok ? $", din {RoText.Number(all)} câte au jurnalele" : "")}. Eșecurile pe adrese nu sunt păstrate " +
               $"(cazul a fost analizat cu o versiune anterioară): {Again}.";
    }

    private static string Some(long n, string one, string many) => n == 0 ? "nicio autentificare " + one : RoText.CountFem(n, "autentificare " + one, "autentificări " + many);

    private static string Logons(long n) => RoText.CountFem(n, "autentificare", "autentificări");

    // ---- the rows ----

    private static bool Failed(LogonCount c) => c.EventId != "4624";

    private static long Sum(IEnumerable<LogonCount> counts, bool failed) => counts.Where(c => Failed(c) == failed).Sum(c => (long)c.Count);

    private static string Name(LogonCount c) => c.Account[(c.Account.LastIndexOf('\\') + 1)..].Trim();

    private static bool IsComputer(LogonCount c) => Name(c) is { Length: > 1 } name && name.EndsWith('$');

    /// <summary>
    /// A computer signs in over the network or as a service, and Windows' own accounts only on the station itself. A name with $ at the keyboard or through Remote Desktop, and a „SYSTEM” that
    /// comes from an address, are somebody's: they keep their own row.
    /// </summary>
    private static bool IsOfTheSystem(LogonCount c) =>
        IsComputer(c) ? c.LogonType is "" or "0" or "3" or "4" or "5"
        : c.Address.Length == 0 && c.Workstation.Length == 0 && (c.Sid.Length == 0 ? WindowsName.IsMatch(Name(c))
            : c.Sid is "S-1-5-18" or "S-1-5-19" or "S-1-5-20" || c.Sid.StartsWith("S-1-5-90-", StringComparison.Ordinal) || c.Sid.StartsWith("S-1-5-96-", StringComparison.Ordinal));

    private static LogonRow Together(string name, long ok, long failed, IReadOnlyList<LogonCount> counts) =>
        new(name, "", "", "", $"{RoText.Pronoun(ok, "reușită", "reușite")}, {RoText.Pronoun(failed, "eșuată", "eșuate")}", ok + failed,
            counts.Select(c => Moment(c.FirstUtc)).Min(), counts.Select(c => Moment(c.LastUtc)).Max());

    /// <summary>The names with $ that no station of the case has. „labbackup$” is a name an attacker gives, so such accounts are never put together without being named.</summary>
    private static string NotStations(List<LogonCount> system, IdentityReport report)
    {
        var stations = report.Identities.SelectMany(i => i.Hosts).Select(h => h.Trim().Split('.', 2)[0] + "$").ToHashSet(StringComparer.OrdinalIgnoreCase);
        var others = system.Where(c => IsComputer(c) && !stations.Contains(Name(c))).GroupBy(AccountText, StringComparer.OrdinalIgnoreCase)
            .Select(g => (Name: g.Key, Count: g.Sum(c => (long)c.Count))).OrderByDescending(g => g.Count).ThenBy(g => g.Name, StringComparer.OrdinalIgnoreCase).Select(g => $"{g.Name} ({RoText.Number(g.Count)})").ToList();
        return others.Count == 0 ? "" : $" Dintre acestea, nu sunt ale stațiilor din caz: {PlainPhrases.List(others, 5, ("cont", "conturi"))}. Verificați-le: și un om poate da unui cont un nume terminat în $.";
    }

    private static string AccountText(LogonCount c) => c.Account.Trim() is { Length: > 0 } and not "-" ? MftParser.SafeText(LogonTally.Short(c.Account.Trim(), LogonTally.MaxAccount)) : "cont fără nume în jurnal";

    private static string From(LogonCount c, bool kept) =>
        c.Address.Length > 0 ? MftParser.SafeText(c.Address) : c.Workstation.Length > 0 ? "stația " + MftParser.SafeText(c.Workstation)
        : c.Local ? "chiar de pe stație" : kept ? "fără adresă în jurnal" : "fără adresă";

    private static string Kind(LogonCount c, Func<string, string?>? typeInWords) => c.EventId switch
    {
        "4771" => "Kerberos, la controlerul de domeniu",
        "4776" => "NTLM, verificarea parolei",
        _ when c.LogonType is "" or "-" => "Felul nu este scris în jurnal",
        _ when typeInWords?.Invoke(c.LogonType) is { Length: > 0 } words => $"{RoText.Capitalize(words)} · tip {c.LogonType}",
        _ => "Tip " + MftParser.SafeText(c.LogonType),
    };

    private static DateTimeOffset? Moment(string utc) =>
        LogonTally.Usable(DateTimeOffset.TryParse(utc, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var t) ? t.ToUniversalTime() : null);

    /// <summary>A file of an older version: the sessions whose beginning is in the log are the logons that succeeded.</summary>
    private static IEnumerable<LogonCount> FromSessions(IdentityReport report)
    {
        var names = report.Identities.GroupBy(i => i.Key, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().DisplayName, StringComparer.OrdinalIgnoreCase);
        return report.Sessions.Where(s => s.StartUtc.Length > 0).GroupBy(s => (s.Sid, s.LogonType, Place: LogonTally.Place(s.SourceIp, s.Workstation, s.Host))).Select(g =>
        {
            var times = g.Select(s => Moment(s.StartUtc)).Where(t => t is not null).ToList();
            return new LogonCount("4624", LogonTally.Short(g.Key.LogonType.Trim(), LogonTally.MaxType), g.Key.Sid.StartsWith("S-1-", StringComparison.OrdinalIgnoreCase) ? g.Key.Sid : "",
                names.GetValueOrDefault(g.Key.Sid, g.First().Account), g.Key.Place.Address, g.Key.Place.Workstation, g.Key.Place.Local, g.Count(), times.Min()?.ToString("o") ?? "", times.Max()?.ToString("o") ?? "");
        });
    }
}
