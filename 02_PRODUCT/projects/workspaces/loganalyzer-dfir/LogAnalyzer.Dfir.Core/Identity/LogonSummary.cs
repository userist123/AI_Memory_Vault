using System.Globalization;
using System.Text.RegularExpressions;
using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.FileSystem;
using LogAnalyzer.Dfir.IO;
using LogAnalyzer.Dfir.Language;

namespace LogAnalyzer.Dfir.Identity;

/// <summary>One row of „Autentificări pe cont și adresă”: texts for the reader, without control or direction characters.</summary>
/// <param name="Station">The station whose log holds the records; „toate” when the row adds up several.</param>
public sealed record LogonRow(string Account, string Sid, string From, string Kind, string Result, long Count, DateTimeOffset? FirstUtc, DateTimeOffset? LastUtc, string Station = "")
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
    public const string SystemAccounts = "conturi ale sistemului", Others = "altele", AllStations = "toate";

    /// <summary>What the numbers are and are not; for the page and for the report.</summary>
    public const string Legend = "Se numără înregistrările din jurnale, nu persoanele. O singură intrare poate lăsa două înregistrări: la un administrator, Windows poate face două sesiuni pereche. " +
        "O parolă greșită poate lăsa și ea două înregistrări: pe aceeași stație, la un cont local (evenimentele 4625 și 4776), sau una pe stație și una la controlerul de domeniu (rândurile Kerberos și NTLM). Numele stației de unde vine conectarea este cel trimis de acel calculator și poate fi inventat. " +
        "O înregistrare fără oră, sau cu una imposibilă, este numărată, dar nu schimbă prima și ultima oră.";

    private const string Again = "analizați din nou cazul, din „Rulări și diferențe”";

    // by name only when the log gives no SID: an account made by a person can have any name
    private static readonly Regex WindowsName = new(@"^(?:SYSTEM|LOCAL SERVICE|NETWORK SERVICE|DWM-\d+|UMFD-\d+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public IReadOnlyList<LogonRow> Rows { get; private init; } = [];
    /// <summary>The sentences above the table: how many records of logons, what is not among them, and whose logs they are when these name several stations.</summary>
    public string Line { get; private init; } = "";
    /// <summary>What two of the rows put together, with their numbers.</summary>
    public IReadOnlyList<string> Notes { get; private init; } = [];
    /// <summary>The rows that did not fit in the table and the logons they count.</summary>
    public int RowsLeft { get; private init; }
    public long LogonsLeft { get; private init; }
    /// <summary>The sentence of the page about <see cref="RowsLeft"/>; empty when the table has all the rows.</summary>
    public string LeftLine => RowsLeft == 0 ? "" : $"Tabelul arată primele rânduri, în ordinea numărului. Alte {RoText.Count(RowsLeft, "rând", "rânduri")}, cu {RoText.CountFem(LogonsLeft, "înregistrare", "înregistrări")}, sunt numai în fișierul CSV.";

    /// <param name="typeInWords">The kind of a logon in words, by its number in the log; null when it has none.</param>
    /// <param name="maxRows">The rows of the table; the exported file takes all of them.</param>
    /// <param name="byStation">A row for each station, for the exported file; the page and the report add the stations up and say so in <see cref="Line"/>.</param>
    public static LogonSummary Build(IdentityReport report, Func<string, string?>? typeInWords = null, int maxRows = MaxRows, bool byStation = false)
    {
        bool kept = report.LogonCounts is not null;
        var counts = (report.LogonCounts ?? FromSessions(report)).Where(c => c.Count > 0).ToList();
        var hosts = counts.Select(c => c.Host).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var every = hosts.Count == 1 ? hosts[0] : AllStations;
        if (!byStation) counts = Merged(counts);
        long over = report.LogonsOver, failedOver = report.FailedLogonsOver;
        // the names that no account has are taken out first: a typed password can end in $ too, and the note about the computers prints such names
        var unknown = counts.Where(Unknown).ToList();
        var system = counts.Where(c => !Unknown(c) && IsOfTheSystem(c)).ToList();
        var people = counts.Where(c => !Unknown(c) && !IsOfTheSystem(c)).Concat(Unnamed(unknown, more: failedOver > 0))
            .OrderByDescending(c => c.Count).ThenBy(c => c.Account, StringComparer.OrdinalIgnoreCase).ThenBy(c => c.Address, StringComparer.Ordinal).ThenBy(c => c.Host, StringComparer.Ordinal).ToList();

        var rows = people.Take(maxRows).Select(c => new LogonRow(AccountText(c), c.Sid, From(c, kept), Kind(c, typeInWords), Failed(c) ? "eșuată" : "reușită", c.Count, Moment(c.FirstUtc), Moment(c.LastUtc),
            MftParser.SafeText(byStation ? c.Host : every))).ToList();
        if (system.Count > 0) rows.Add(Together(SystemAccounts, Sum(system, failed: false), Sum(system, failed: true), system, MftParser.SafeText(every)));
        if (over + failedOver > 0) rows.Add(Together(Others, over, failedOver, [], MftParser.SafeText(every)));

        var notes = new List<string>();
        if (unknown.Count > 0) notes.Add("„Nume necunoscut în caz”: niciun cont din caz nu are numele încercat (s-au căutat autentificările reușite, motivul refuzului, evenimentele care au și identificatorul contului și lista conturilor locale, dacă a " +
            "fost colectată). Nu este tipărit aici, pentru că poate fi o parolă tastată în locul numelui; textul exact este în cronologie. Multe nume diferite din același loc pot arăta că cineva caută un cont existent.");
        if (system.Count > 0) notes.Add($"„{SystemAccounts}” adună conturile Windows (SYSTEM, LOCAL SERVICE, NETWORK SERVICE, DWM, UMFD) și conturile de calculator (nume terminate în $).{NotStations(system, report)}");
        if (over + failedOver > 0) notes.Add($"„{Others}” adună înregistrările care nu au mai încăput în rândurile păstrate (cel mult {RoText.Number(LogonTally.MaxRows)} pentru reușite și tot atâtea pentru eșecuri): sunt numărate, fără cont și adresă.");

        long ok = Sum(counts, failed: false) + over, failures = Sum(counts, failed: true) + failedOver;
        return new LogonSummary
        {
            Rows = rows, Notes = notes,
            Line = (kept ? KeptLine(report, ok, failures) : OldLine(report, ok)) + Stations(hosts, over + failedOver > 0, !byStation ? "numerele sunt ale tuturor la un loc"
                : "fiecare rând numără o singură stație (coloana „Stația”)" + (rows.Count > Math.Min(people.Count, maxRows) ? $", în afară de „{SystemAccounts}” și „{Others}”, care le adună pe toate" : "")),
            RowsLeft = Math.Max(0, people.Count - maxRows), LogonsLeft = people.Skip(maxRows).Sum(c => (long)c.Count),
        };
    }

    /// <summary>The table as a file, with what the page says about it under the rows; the hours are in UTC.</summary>
    public void WriteCsv(string path)
    {
        using var w = new CsvWriter(path, ["Cont", "SID", "Stația", "De unde", "Cum", "Rezultat", "Câte", "Prima (UTC)", "Ultima (UTC)"]);
        foreach (var r in Rows) w.WriteRow(new object?[] { r.Account, r.Sid, r.Station, r.From, r.Kind, r.Result, r.Count, CsvTime(r.FirstUtc), CsvTime(r.LastUtc) });
        foreach (var note in Notes.Prepend(Line).Append(Legend)) w.WriteRow(new object?[] { "Notă: " + note, "", "", "", "", "", "", "", "" });
    }

    internal static string CsvTime(DateTimeOffset? t) => t is { } at ? at.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) : "";

    // ---- the sentence above the table ----

    private static string KeptLine(IdentityReport report, long ok, long failed) =>
        ok + failed > 0 ? $"{RoText.Capitalize(Records(ok, "reușită"))} și {Records(failed, "eșuată")}."
        : report.EventsUsed == 0 ? "Cazul nu are evenimente de securitate Windows despre conturi, deci nu se poate spune cine s-a autentificat. Adăugați jurnalul Securitate (Security.evtx) al stației."
        : "Jurnalele din caz nu au nicio înregistrare de autentificare (evenimentele 4624, 4625, 4771, 4776). Nu înseamnă că nu s-a conectat nimeni: auditul lor poate fi oprit sau jurnalul suprascris.";

    private static string OldLine(IdentityReport report, long ok)
    {
        if (ok == 0) return $"Cazul a fost analizat cu o versiune care nu număra autentificările pe adrese: {Again}.";
        long all = report.Identities.Sum(i => (long)i.Logons);
        return $"Din sesiunile păstrate în caz: {Records(ok, "reușită")}{(all > ok ? $", din {RoText.Number(all)} câte au jurnalele" : "")}. Eșecurile pe adrese nu sunt păstrate " +
               $"(cazul a fost analizat cu o versiune anterioară): {Again}.";
    }

    /// <summary>What is counted are records: one wrong password can leave two of them, so „2 autentificări eșuate” would say more than the logs do (R29-6).</summary>
    public static string Records(long n, string result) => n == 0 ? "nicio înregistrare de autentificare " + result : RoText.CountFem(n, "înregistrare de autentificare " + result, "înregistrări de autentificare " + result);

    /// <summary>
    /// Whose the numbers are, when the logs name more than one station; empty otherwise. A renamed station has both names in one log, so these are names and not stations (R29-2).
    /// </summary>
    /// <param name="more">Some records were counted without their station, so there can be other names.</param>
    internal static string Stations(IEnumerable<string> hosts, bool more, string numbers)
    {
        var names = hosts.Select(h => h.Trim().ToUpperInvariant()).Where(h => h is not ("" or "-")).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).Select(h => MftParser.SafeText(LogonTally.Short(h, LogonTally.MaxHost))).ToList();
        return names.Count < 2 ? "" : $" Jurnalele au {(more ? "cel puțin " : "")}{RoText.Count(names.Count, "nume de stație", "nume de stații")}: {PlainPhrases.List(names, 5, ("nume", "nume"))}; {numbers}. O stație redenumită apare cu fiecare nume.";
    }

    // ---- the rows ----

    private static bool Failed(LogonCount c) => c.EventId != "4624";

    private static long Sum(IEnumerable<LogonCount> counts, bool failed) => counts.Where(c => Failed(c) == failed).Sum(c => (long)c.Count);

    private static string Name(LogonCount c) => c.Account[(c.Account.LastIndexOf('\\') + 1)..].Trim();

    /// <summary>The name of a refused logon that no account of the case has. The words of Windows itself (SYSTEM) are no secret.</summary>
    private static bool Unknown(LogonCount c) => Failed(c) && c.Sid.Length == 0 && !c.Known && Name(c) is not ("" or "-") && !WindowsName.IsMatch(Name(c));

    /// <summary>One row for the unknown names of one place and one kind, with how many different ones were tried: the names themselves are not printed.</summary>
    /// <param name="more">Some refused logons were counted without their name, so there can be other names.</param>
    private static IEnumerable<LogonCount> Unnamed(IEnumerable<LogonCount> unknown, bool more) => unknown.GroupBy(c => c with { Account = "", Count = 0, FirstUtc = "", LastUtc = "" }).Select(g =>
    {
        int names = g.Select(Name).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        return Sum(g.Key, g) with
        {
            Account = names == 1 ? "nume necunoscut în caz (poate fi o parolă tastată în locul numelui)"
                : $"{(more ? "cel puțin " : "")}{RoText.Count(names, "nume diferit", "nume diferite")}, necunoscute în caz (între ele poate fi o parolă tastată în locul numelui)",
        };
    });

    /// <summary>The same rows without the station: what one account did on several of them is one row.</summary>
    private static List<LogonCount> Merged(IEnumerable<LogonCount> counts) => [.. counts.GroupBy(c => c with { Host = "", Count = 0, FirstUtc = "", LastUtc = "" }).Select(g => Sum(g.Key, g))];

    private static LogonCount Sum(LogonCount kind, IEnumerable<LogonCount> counts) => kind with
    {
        Count = (int)Math.Min(int.MaxValue, counts.Sum(c => (long)c.Count)), FirstUtc = counts.Select(c => Moment(c.FirstUtc)).Min()?.ToString("o") ?? "", LastUtc = counts.Select(c => Moment(c.LastUtc)).Max()?.ToString("o") ?? "",
    };

    private static bool IsComputer(LogonCount c) => Name(c) is { Length: > 1 } name && name.EndsWith('$');

    /// <summary>
    /// A computer signs in over the network or as a service, and Windows' own accounts only on the station itself. A name with $ at the keyboard or through Remote Desktop, and a „SYSTEM” that
    /// comes from an address, are somebody's: they keep their own row. So is a refused „SYSTEM” without a SID that Windows itself did not start (0, 5): somebody typed it.
    /// </summary>
    private static bool IsOfTheSystem(LogonCount c) =>
        IsComputer(c) ? c.LogonType is "" or "0" or "3" or "4" or "5"
        : c.Address.Length == 0 && c.Workstation.Length == 0 && (c.Sid.Length == 0 ? WindowsName.IsMatch(Name(c)) && (!Failed(c) || c.LogonType is "0" or "5")
            : c.Sid is "S-1-5-18" or "S-1-5-19" or "S-1-5-20" || c.Sid.StartsWith("S-1-5-90-", StringComparison.Ordinal) || c.Sid.StartsWith("S-1-5-96-", StringComparison.Ordinal));

    private static LogonRow Together(string name, long ok, long failed, IReadOnlyList<LogonCount> counts, string station) =>
        new(name, "", "", "", $"{RoText.Pronoun(ok, "reușită", "reușite")}, {RoText.Pronoun(failed, "eșuată", "eșuate")}", ok + failed,
            counts.Select(c => Moment(c.FirstUtc)).Min(), counts.Select(c => Moment(c.LastUtc)).Max(), station);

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
        return report.Sessions.Where(s => s.StartUtc.Length > 0).GroupBy(s => (s.Sid, s.LogonType, Host: s.Host.Trim().ToUpperInvariant(), Place: LogonTally.Place(s.SourceIp, s.Workstation, s.Host))).Select(g =>
        {
            var times = g.Select(s => Moment(s.StartUtc)).Where(t => t is not null).ToList();
            return new LogonCount("4624", LogonTally.Short(g.Key.LogonType.Trim(), LogonTally.MaxType), g.Key.Sid.StartsWith("S-1-", StringComparison.OrdinalIgnoreCase) ? g.Key.Sid : "",
                names.GetValueOrDefault(g.Key.Sid, g.First().Account), g.Key.Place.Address, g.Key.Place.Workstation, g.Key.Place.Local, g.Count(), times.Min()?.ToString("o") ?? "", times.Max()?.ToString("o") ?? "", g.Key.Host, Known: true);
        });
    }
}
