using System.Globalization;
using LogAnalyzer.Dfir.FileSystem;
using LogAnalyzer.Dfir.Identity;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Privacy;

namespace LogAnalyzer.Dfir.Analysis;

/// <summary>
/// The answer to „ce s-a șters și de cine?” in sentences, for the full report, for the short one and for the page of the case. Each sentence says under which account the record stands and which
/// source says it; a source that names no account is said so. When nothing is found, it says in what was looked and which source would have shown it.
/// </summary>
public static class DeletionsText
{
    public const string Heading = "Ce s-a șters și de cine?";
    /// <summary>The short report answers in at most this many lines.</summary>
    public const int BriefLines = 5;
    private const int MaxGroups = 4;

    private static string Files(int n) => n == 1 ? "un fișier" : RoText.Count(n, "fișier", "fișiere");

    private static string When(IEnumerable<DateTimeOffset?> times, TimeZoneInfo? zone)
    {
        var known = times.OfType<DateTimeOffset>().ToList();
        return known.Count == 0 ? "la o oră care nu este înregistrată" : CaseClock.Between(known.Min(), known.Max(), zone);
    }

    private static string Evidence(IEnumerable<TimelineEvent> rows)
    {
        var ids = rows.Select(r => r.EvidenceId).Where(i => i.Length > 0).Distinct(StringComparer.Ordinal).ToList();
        return ids.Count == 0 ? "" : ", " + string.Join(", ", ids.Take(3)) + (ids.Count > 3 ? $" și încă {ids.Count - 3}" : "");
    }

    /// <summary>The name of the account of a record; a SID that the case cannot name is said as a SID, and in the short report as an account without a name.</summary>
    private static string Who(string account, Func<string, string?>? accountOfSid, bool brief) =>
        !AccountResolver.IsSid(account) ? $"contul „{(brief ? PlainPhrases.ShortAccount(account) : account)}”"
        : accountOfSid?.Invoke(account) is { Length: > 0 } name ? $"contul „{(brief ? PlainPhrases.ShortAccount(name) : name)}”"
        : brief ? "un cont al cărui nume nu este în caz" : $"contul cu SID {account}";

    private static string From(string who) => who.StartsWith("un cont", StringComparison.Ordinal) ? "dintr-" + who : "din " + who;

    private static string Named(IEnumerable<DeletedFile> files, bool brief)
    {
        // a path that begins with „…” and has only the name after it says nothing more than the name
        var names = files.Select(f => SecretMask.Apply(brief || f.Path.StartsWith('…') && f.Path.Count(c => c == '\\') <= 1 ? f.Name : RoText.StripVolumes(f.Path))).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        int max = brief ? 2 : 3;
        return string.Join(", ", names.Take(max).Select(n => $"„{n}”")) + (names.Count > max ? $" și încă {names.Count - max}" : "");
    }

    private static string Source(DeletionSource s, bool confirmed) => s switch
    {
        DeletionSource.RecycleBin => "Coșul de reciclare",
        DeletionSource.Sysmon => "Sysmon 23 și 26",
        DeletionSource.Audit => confirmed ? "jurnalul Security, 4663 și 4660" : "jurnalul Security, 4663",
        _ => "jurnalul de modificări al discului",
    };

    private static List<IGrouping<(DeletionSource Source, bool Confirmed, string Account), DeletedFile>> ByAccount(DeletionReport d) =>
        [.. d.Files.Where(f => f.Source != DeletionSource.Journal && !f.IsRunTrace).GroupBy(f => (f.Source, f.Confirmed, Account: f.Account.Trim())).OrderBy(g => g.Key.Account.Length == 0).ThenByDescending(g => g.Key.Confirmed).ThenByDescending(g => g.Count())];

    private static bool StillInBin(DeletedFile f) =>
        f.Event.Fields.GetValueOrDefault("RContent", "") is { Length: > 0 } r ? r.StartsWith("present", StringComparison.Ordinal) : f.Event.Summary.Contains("($R) exist", StringComparison.Ordinal);

    private static string Group(IGrouping<(DeletionSource Source, bool Confirmed, string Account), DeletedFile> g, TimeZoneInfo zone, Func<string, string?>? accountOfSid, bool brief)
    {
        var files = g.ToList();
        int n = files.Select(f => f.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        var place = $"{Named(files, brief)}, {When(files.Select(f => f.At), zone)}";
        var source = brief ? g.Key.Source switch { DeletionSource.RecycleBin => "", DeletionSource.Sysmon => " (jurnalul unui program de supraveghere)", _ => " (jurnalul de securitate Windows)" } : $" ({Source(g.Key.Source, g.Key.Confirmed)}{Evidence(files.Select(f => f.Event))})";
        var from = g.Key.Account.Length == 0 ? "" : RoText.Capitalize(From(Who(g.Key.Account, accountOfSid, brief))) + " ";
        if (g.Key.Source == DeletionSource.RecycleBin)
        {
            int there = files.Count(StillInBin);
            return (from.Length > 0 ? from + (n == 1 ? "a fost trimis" : "au fost trimise") : n == 1 ? "A fost trimis" : "Au fost trimise") + $" în Coșul de reciclare {Files(n)}: {place}{source}"
                + (from.Length > 0 ? "" : "; al cărui cont este Coșul nu se știe din ce păstrează cazul") + (there == 0 ? "" : there == n ? n == 1 ? "; mai era în Coș la colectare" : "; mai erau în Coș la colectare" : $"; {there} mai {(there == 1 ? "era" : "erau")} în Coș la colectare") + ".";
        }
        var programs = files.Select(f => f.Program).Where(p => p.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var with = programs.Count == 0 ? "" : $", cu {(programs.Count == 1 ? "programul" : "programele")} {string.Join(", ", programs.Take(2).Select(p => $"„{p}”"))}{(programs.Count > 2 ? $" și încă {programs.Count - 2}" : "")}";
        if (g.Key.Confirmed) return (from.Length > 0 ? from + (n == 1 ? "a fost șters" : "au fost șterse") : n == 1 ? "A fost șters" : "Au fost șterse") + $" {Files(n)}: {place}{with}{source}" + (from.Length > 0 ? "" : "; contul nu este în înregistrare") + ".";
        return (from.Length > 0 ? from + "s-a folosit" : "S-a folosit") + $" dreptul de ștergere pe {Files(n)}: {place}{with}{source}. Același drept este cerut și la mutarea sau redenumirea unui fișier.";
    }

    /// <summary>The commands that delete: from the timeline, and on a reopened case, which no longer has their text, from the finding.</summary>
    private static List<string> CommandLines(DeletionReport d, IReadOnlyList<Finding> findings, TimeZoneInfo zone, Func<string, string?>? accountOfSid, bool brief)
    {
        var told = findings.Where(f => f.RuleId == DeletionFindings.RuleId && f.Verification.State is not (StandardState.Contradicted or StandardState.Rejected)).ToList();
        var lines = new List<string>();
        string HourAndAccount(IEnumerable<DateTimeOffset?> times, string account) => account.Length > 0 ? $"{When(times, zone)}, {From(Who(account, accountOfSid, brief))}"
            : times.All(t => t is null) ? "fără oră și fără cont în înregistrare" : $"{When(times, zone)}, fără cont în înregistrare";
        string Target(CopyCommand c) => $"„{(brief && c.Source.Contains('\\') ? WinPath.GetFileName(c.Source.TrimEnd('\\')) is { Length: > 0 } leaf ? leaf : "un folder" : DeletionFindings.Shown(c))}”";
        foreach (var g in d.Commands.GroupBy(c => PlainPhrases.ShortAccount(c.Account), StringComparer.OrdinalIgnoreCase).OrderByDescending(g => g.Any(c => c.Sure)))
        {
            var targets = g.OrderByDescending(c => c.Sure).Select(c => Target(c.Command)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var account = g.Select(c => c.Account).FirstOrDefault(a => a.Length > 0) ?? "";
            int max = brief ? 2 : 3;
            var id = told.FirstOrDefault(f => PlainPhrases.ShortAccount(f.User).Equals(g.Key, StringComparison.OrdinalIgnoreCase))?.FindingId;
            var where = brief ? id is null ? "" : $" ({id})" : $" ({string.Join(", ", g.Select(c => c.Channel).Distinct())}{Evidence(g.Select(c => c.Event))}{(id is null ? "" : $"; {id}")})";
            lines.Add($"{(targets.Count == 1 ? "Comandă de ștergere pentru" : $"{RoText.Count(targets.Count, "comandă", "comenzi")} de ștergere pentru")} {string.Join(", ", targets.Take(max))}{(targets.Count > max ? $" și încă {targets.Count - max}" : "")}, "
                + $"{HourAndAccount(g.Select(c => c.At), account)}{where}.{(brief ? "" : " Comanda arată cererea, nu rezultatul ei.")}");
        }
        if (d.Commands.Count == 0)
            foreach (var f in told)
                lines.Add($"{RoText.Capitalize(brief ? "o comandă sau mai multe de ștergere a unor fișiere" : SecretMask.Apply(f.Title))}, {HourAndAccount([f.FirstSeenUtc, f.LastSeenUtc], f.User)} ({f.FindingId}).");
        return lines;
    }

    /// <summary>
    /// Who was logged on at the station around the deletions, when the case has the logons of one station; it does not show who deleted. An account is told as logged on then only when the log has the
    /// logoff that came after; without one the log shows only the last logon before, with its hour, and that is what is said (tester P3-9).
    /// </summary>
    private static string LoggedOn(IReadOnlyList<DeletedFile> files, IReadOnlyList<HostSession>? sessions, TimeZoneInfo zone, bool brief)
    {
        static DateTimeOffset? At(string s) => DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var t) ? t : null;
        var times = files.Select(f => f.At).OfType<DateTimeOffset>().ToList();
        if (sessions is null || times.Count == 0 || sessions.Select(s => s.Host).Distinct(StringComparer.OrdinalIgnoreCase).Count() != 1) return "";
        var logons = sessions.Where(s => s.LogonType is "2" or "7" or "10" or "11" && !PlainPhrases.IsStationAccount(s.Account, s.Host, s.Sid) && At(s.StartUtc) is not null)
            .Select(s => (Name: PlainPhrases.ShortAccount(s.Account), From: At(s.StartUtc)!.Value, To: At(s.EndUtc))).Where(s => s.Name.Length > 0).ToList();
        var source = brief ? "" : ", după jurnalul Security";
        static string More(int n, int shown) => n > shown ? $" și încă {n - shown}" : "";

        var present = logons.GroupBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g => (Name: g.Key, Times: times.Count(t => g.Any(s => s.To is { } end && s.From <= t && t <= end)))).Where(x => x.Times > 0).OrderByDescending(x => x.Times).ToList();
        var said = present.Count == 0 ? "" : $" {(present.Count == 1 ? "Conectat" : "Conectați")} {(present.Any(x => x.Times < times.Count) ? "la o parte dintre aceste ștergeri" : "atunci la stație")}{source}: "
            + $"{string.Join(", ", present.Take(3).Select(x => $"„{x.Name}”"))}{More(present.Count, 3)}; aceasta nu arată cine a șters.";

        // the last logon before, of each account with a session whose end the log does not have
        var first = times.Min();
        var before = logons.Where(s => s.From <= first).ToList();
        var open = before.Where(s => s.To is null && !present.Any(p => p.Name.Equals(s.Name, StringComparison.OrdinalIgnoreCase))).Select(s => s.Name).Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(name => (Name: name, Last: before.Where(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).Max(s => s.From))).OrderByDescending(x => x.Last).ToList();
        if (open.FindAll(x => first - x.Last <= TimeSpan.FromHours(16)) is { Count: > 0 } sameDay) open = sameDay; else open = [.. open.Take(1)];
        if (open.Count == 0) return said;
        bool one = open.Count == 1, last = one && before.All(s => s.From <= open[0].Last);
        return said + $" {(last ? "Ultima autentificare dinainte" : one ? "Autentificat mai devreme" : "Autentificați mai devreme")}{source}: {string.Join("; ", open.Take(3).Select(x => $"„{x.Name}”, la {CaseClock.At(x.Last, zone)}"))}{More(open.Count, 3)}; "
            + $"jurnalul nu arată când s-{(one ? "a închis sesiunea" : "au închis sesiunile")}{(said.Length > 0 ? "" : " și nici cine a șters")}.";
    }

    /// <summary>
    /// The deleted Prefetch files of the programs that have a finding of their own: the trace that such a program ran is never told as an ordinary file of Windows (tester P3-5). Windows deletes such
    /// files by itself, and the sentence says so.
    /// </summary>
    private static List<(DeletedFile Trace, string Program, Finding Of)> RunTraces(DeletionReport d, IReadOnlyList<Finding> findings)
    {
        // Windows writes the name of the program in capitals and keeps at most its first 29 characters
        static string Short(string program) => program.Length > 29 ? program[..29] : program;
        var told = findings.Where(f => f.Verification.State is not (StandardState.Contradicted or StandardState.Rejected)).OrderByDescending(f => f.Severity)
            .SelectMany(f => new[] { f.Process, f.File }.Select(p => (Program: WinPath.GetFileName((p ?? "").Trim('"').TrimEnd('\\')), Of: f))).Where(x => x.Program.Length > 0)
            .ToLookup(x => Short(x.Program), StringComparer.OrdinalIgnoreCase);
        return [.. d.Files.Where(f => f.IsRunTrace && told[f.TracedProgram].Any()).Select(f => (f, told[f.TracedProgram].First().Program, told[f.TracedProgram].First().Of))];
    }

    private static List<string> RunTraceLines(IEnumerable<(DeletedFile Trace, string Program, Finding Of)> traces, TimeZoneInfo zone, Func<string, string?>? accountOfSid, bool brief) =>
        [.. traces.GroupBy(x => (x.Trace.Source, x.Trace.Confirmed, Account: x.Trace.Account.Trim())).Select(g =>
        {
            var programs = g.GroupBy(x => x.Program, StringComparer.OrdinalIgnoreCase).Select(p => $"„{SecretMask.Apply(p.Key)}” ({p.First().Of.FindingId})").ToList();
            bool one = programs.Count == 1, disk = g.Key.Source == DeletionSource.Journal;
            var from = g.Key.Account.Length == 0 ? "" : From(Who(g.Key.Account, accountOfSid, brief)) + " ";
            var what = g.Key.Confirmed ? one ? "a fost ștearsă și urma de rulare" : "au fost șterse și urmele de rulare" : $"s-a folosit dreptul de ștergere și pe {(one ? "urma de rulare" : "urmele de rulare")}";
            return RoText.Capitalize($"{from}{what}{(brief ? "" : one ? " (fișierul Prefetch)" : " (fișierele Prefetch)")} {(one ? "a programului" : "ale programelor")} {string.Join(", ", programs.Take(3))}{(programs.Count > 3 ? $" și încă {programs.Count - 3}" : "")}, "
                + $"{When(g.Select(x => x.Trace.At), zone)}{(brief ? "" : $" ({Source(g.Key.Source, g.Key.Confirmed)}{Evidence(g.Select(x => x.Trace.Event))})")}. Windows șterge și singur asemenea urme{(disk ? ", iar jurnalul discului nu arată cine a șters" : "")}.");
        })];

    private static List<string> Journal(DeletionReport d, TimeZoneInfo zone, IReadOnlyList<HostSession>? sessions, bool brief)
    {
        var o = new List<string>();
        var targets = d.Commands.Select(c => WinPath.GetFileName(c.Command.Source.TrimEnd('\\'))).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (bool bin in new[] { false, true })
        {
            // documents and archives before shortcuts
            var files = d.Files.Where(f => f.Source == DeletionSource.Journal && !f.IsRunTrace && f.ToBin == bin).OrderBy(f => f.Name.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)).ThenBy(f => f.At ?? DateTimeOffset.MaxValue).ToList();
            if (files.Count == 0) continue;
            int n = files.Select(f => (f.Path, f.At)).Distinct().Count();
            var both = bin || brief ? [] : files.Where(f => targets.Contains(f.Name)).Select(f => f.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            o.Add($"{(n == 1 ? "A fost" : "Au fost")} {(bin ? (n == 1 ? "trimis" : "trimise") + " în Coșul de reciclare" : n == 1 ? "șters" : "șterse")} {Files(n)}: {Named(files, brief)}, {When(files.Select(f => f.At), zone)}{(brief ? "" : $" (jurnalul de modificări al discului{Evidence(files.Select(f => f.Event))})")}. "
                + $"Jurnalul discului nu arată contul.{(both.Count == 0 ? "" : $" {string.Join(", ", both.Take(2).Select(b => $"„{b}”"))} {(both.Count == 1 ? "este" : "sunt")} și în comanda de ștergere.")}{LoggedOn(files, sessions, zone, brief)}");
        }
        return o;
    }

    /// <summary>What left the Recycle Bin for good, by the name it had before, when the journal still has it.</summary>
    private static string FromBin(DeletionReport d, TimeZoneInfo zone, bool brief)
    {
        if (d.FromBin.Count == 0) return "";
        var known = d.FromBin.Where(f => f.Path.Length > 0).ToList();
        int n = d.FromBin.Count, unknown = n - known.Count;
        var names = known.Count == 0 ? "" : ": " + Named(known, brief);
        var rest = unknown == 0 ? "" : known.Count > 0 ? $"; la {unknown} dintre ele numele de dinainte nu este în jurnal" : n == 1 ? "; numele lui de dinainte nu este în jurnal" : "; numele lor de dinainte nu este în jurnal";
        return $"Din Coșul de reciclare {(n == 1 ? "a fost eliminat definitiv un fișier" : $"au fost eliminate definitiv {Files(n)}")}{names}, {When(d.FromBin.Select(f => f.At), zone)}{(brief ? "" : $" (jurnalul de modificări al discului{Evidence(d.FromBin.Select(f => f.Event))})")}{rest}.";
    }

    private static string Unplaced(DeletionReport d) => d.Unplaced == 0 ? "" :
        $"Jurnalul discului mai arată {RoText.CountFem(d.Unplaced, "ștergere", "ștergeri")} de fișiere sau foldere al căror nume nu spune ale cui sunt: {(d.Unplaced == 1 ? "este" : "sunt")} în cronologia cazului.";

    private static string Lost(DeletionReport d) => d.Lost == 0 ? "" :
        $"Cazul păstrează {RoText.CountFem(d.Lost, "înregistrare căreia îi lipsește", "înregistrări cărora le lipsește")} fișierul, contul sau comanda: ce {(d.Lost == 1 ? "arăta" : "arătau")} despre ștergeri se află numai analizând din nou cazul.";

    private static string Missing(DeletionReport d, bool brief)
    {
        if (!brief) return d.Missing.Count == 0 ? "" : $"Fără nicio înregistrare în caz: {string.Join("; ", d.Missing.Select(m => $"{m.Source} ({m.Shows})"))}.";
        var who = d.Missing.Where(m => m.Account).Select(m => m.Source).ToList();
        return who.Count == 0 ? "" : $"Contul s-ar vedea în {string.Join(" și în ", who)}: {(who.Count == 1 ? "această sursă nu are" : "aceste surse nu au")} nicio înregistrare în caz.";
    }

    private static string None(DeletionReport d) =>
        d.Lost > 0 ? "Nu se poate spune din ce păstrează cazul. " + Lost(d)
        : d.Counted.Told.Any(c => c.OfFolders || d.Read.Count == 0) ? "Nicio înregistrare din caz nu numește fișiere ale utilizatorilor care au fost șterse; Windows a numărat însă ștergeri, fără să le numească."
        : d.Read.Count == 0 && d.Counted.Unusable + d.Counted.Unread > 0 ? "Nu se poate spune: singurele înregistrări din caz care arată ștergeri sunt numărători făcute de Windows, iar ele nu au putut fi folosite."
        : d.Read.Count == 0 ? "Nu se poate spune: cazul nu are nicio înregistrare dintr-o sursă care arată ștergeri."
        : $"Nu s-au găsit ștergeri de fișiere ale utilizatorilor în ce s-a putut citi: {string.Join(", ", d.Read)}. Aceasta nu dovedește că nu s-a șters nimic.";

    /// <summary>The section of the report. <paramref name="brief"/> is for a reader who is not a specialist: names without folders, no code names, at most <see cref="BriefLines"/> lines.</summary>
    public static IReadOnlyList<string> Lines(DeletionReport d, IReadOnlyList<Finding> findings, TimeZoneInfo zone, Func<string, string?>? accountOfSid = null, IReadOnlyList<HostSession>? sessions = null, bool brief = false)
    {
        var groups = ByAccount(d);
        var commands = CommandLines(d, findings, zone, accountOfSid, brief);
        var journal = Journal(d, zone, sessions, brief);
        var bin = FromBin(d, zone, brief);
        var traces = RunTraces(d, findings);
        int other = d.Other + d.Files.Count(f => f.IsRunTrace) - traces.Count;
        bool found = groups.Count + commands.Count + journal.Count + bin.Length > 0;
        var lines = new List<string>();
        if (!found) lines.Add(None(d));
        else
        {
            int max = brief ? 2 : MaxGroups;
            lines.AddRange(groups.Take(brief && groups.Count > max ? max - 1 : max).Select(g => Group(g, zone, accountOfSid, brief)));
            if (groups.Count > max) lines.Add($"Încă {RoText.CountFem(groups.Skip(lines.Count).Sum(g => g.Count()), "înregistrare", "înregistrări")} de ștergere, {(brief ? "în raportul complet" : "în cronologia cazului")}.");
            lines.AddRange(brief ? commands.Take(1) : commands.Take(MaxGroups));
            lines.AddRange(journal);
            if (bin.Length > 0) lines.Add(bin);
            if (!brief && Lost(d) is { Length: > 0 } lost) lines.Add(lost);
        }
        lines.AddRange(WindowsDeletionCounts.Lines(d.Counted, zone, found, brief));
        lines.AddRange(SysinternalsTools.Lines(d.Erasers, zone, brief));
        lines.AddRange(RunTraceLines(traces, zone, accountOfSid, brief));
        if ((!brief || !found) && Unplaced(d) is { Length: > 0 } unplaced) lines.Add(unplaced);
        if (!brief && d.Restored > 0) lines.Add($"{(d.Restored == 1 ? "Un fișier a fost scos" : $"{RoText.Count(d.Restored, "fișier", "fișiere")} au fost scoase")} înapoi din Coșul de reciclare: nu {(d.Restored == 1 ? "este socotit șters" : "sunt socotite șterse")}.");
        if (!brief && other == 1) lines.Add("O altă ștergere este a unui fișier al Windows sau al unui program (temporar, evidența programelor rulate, memoria browserului) ori înlocuit la salvare: este în cronologia cazului.");
        else if (!brief && other > 1) lines.Add($"Alte {RoText.CountFem(other, "ștergere", "ștergeri")} sunt de fișiere ale Windows sau ale programelor (temporare, evidența programelor rulate, memoria browserului) ori înlocuite la salvare: sunt în cronologia cazului.");
        bool named = groups.Any(g => g.Key.Account.Length > 0) || d.Commands.Any(c => c.Account.Length > 0);
        if (Missing(d, brief) is { Length: > 0 } missing && (!brief || !named)) lines.Add(missing);
        if (!named) return brief ? [.. lines.Take(BriefLines)] : lines;
        // the line that keeps the account apart from the person is never the one left out
        const string caution = "Contul arată sub ce nume s-a lucrat, nu ce om era la tastatură.";
        return brief ? [.. lines.Take(BriefLines - 1), caution] : [.. lines, caution];
    }

    /// <summary>The same answer in one line, for the page of the case.</summary>
    public static string Line(DeletionReport d, IReadOnlyList<Finding> findings, Func<string, string?>? accountOfSid = null)
    {
        var groups = ByAccount(d);
        var parts = groups.Take(2).Select(g => $"{(g.Key.Confirmed ? "" : "dreptul de ștergere folosit pe ")}{Files(g.Count())} {(g.Key.Account.Length == 0 ? "fără cont în ce păstrează cazul" : From(Who(g.Key.Account, accountOfSid, true)))} ({(g.Key.Source == DeletionSource.RecycleBin ? "Coșul de reciclare" : "jurnalele Windows")})").ToList();
        if (groups.Count > 2) parts.Add($"încă {RoText.Count(groups.Skip(2).Sum(g => g.Count()), "înregistrare", "înregistrări")}");
        if (d.Files.Count(f => f.Source == DeletionSource.Journal && !f.IsRunTrace) is > 0 and var n) parts.Add($"{Files(n)} după jurnalul discului, care nu arată contul");
        var told = findings.Where(f => f.RuleId == DeletionFindings.RuleId).Select(f => f.FindingId).ToList();
        int commands = d.Commands.Select(c => c.Command.Source).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        if (commands > 0 || told.Count > 0) parts.Add($"{(commands > 0 ? RoText.CountFem(commands, "comandă de ștergere", "comenzi de ștergere") : "comenzi de ștergere")}{(told.Count > 0 ? $" ({string.Join(", ", told.Take(3))}{(told.Count > 3 ? $" și încă {told.Count - 3}" : "")})" : "")}");
        if (d.FromBin.Count > 0) parts.Add($"{Files(d.FromBin.Count)} {(d.FromBin.Count == 1 ? "eliminat" : "eliminate")} definitiv din Coș");
        if (RunTraces(d, findings).Where(x => x.Trace.Confirmed).GroupBy(x => x.Program, StringComparer.OrdinalIgnoreCase).Select(g => $"„{SecretMask.Apply(g.Key)}” ({g.First().Of.FindingId})").ToList() is { Count: > 0 } ran)
            parts.Add($"{(ran.Count == 1 ? "urma de rulare a programului" : "urmele de rulare ale programelor")} {string.Join(", ", ran.Take(3))}{(ran.Count > 3 ? $" și încă {ran.Count - 3}" : "")} (Windows șterge și singur asemenea urme)");
        if (WindowsDeletionCounts.Clause(d.Counted) is { Length: > 0 } counted) parts.Add(counted);
        return parts.Count == 0 ? $"{Heading} {None(d)}{(d.Unplaced > 0 ? " " + Unplaced(d) : "")}" : $"{Heading} Șterse: {string.Join("; ", parts)}.{(d.Lost > 0 ? " " + Lost(d) : "")}";
    }
}
