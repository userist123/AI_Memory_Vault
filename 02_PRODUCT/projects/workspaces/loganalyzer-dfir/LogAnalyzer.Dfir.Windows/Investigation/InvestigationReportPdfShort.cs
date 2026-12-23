using System.Text.RegularExpressions;
using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Privacy;
using LogAnalyzer.Dfir.Reporting;

namespace LogAnalyzer.Dfir.Windows.Investigation;

/// <summary>
/// The words of the short report (T5-1): the audiences whose findings are printed in short („conducere”, „audit”) read what happened, when, how sure it is, what to do next and the
/// number of the finding. No commands, registry keys, hashes or code names; the same facts and the same numbers as the full report, and one sentence that says what was left out.
/// Pure functions over the result, so they are tested without producing a PDF.
/// </summary>
public static class InvestigationReportPdfShort
{
    public const string MeasuresHeading = "Ce facem mai departe";
    public const string MeasuresIntro = "Fiecare măsură este scrisă o singură dată, cu numerele constatărilor la care se referă. Le face sau le verifică un specialist IT ori de securitate.";
    public const string GapsHeading = "Surse lipsă sau incomplete: ce nu se știe";
    public const string GapsIntro = "Aceste surse lipsesc sau au fost citite doar în parte. Ce ar fi arătat ele nu se știe, nici într-un sens, nici în celălalt.";
    /// <summary>It says who does the work, not „ask a specialist”: the reader can be the specialist (T8-21).</summary>
    public const string SpecialistMeasure = "Un specialist IT verifică constatarea și face îndreptarea; pașii exacți sunt în raportul complet, la același număr.";
    public const string CardsIntro = "Pentru fiecare constatare: ce s-a întâmplat, când, cât de sigur este, o explicație nevinovată, dacă există, și ce faceți. Numărul este același în raportul complet.";
    public const string PeopleIntro = "Jurnalele arată contul folosit, nu omul de la tastatură: lista nu stabilește vinovăția nimănui.";
    public const string WhereHeading = "Unde sunt detaliile tehnice";
    public const string AlternativePrefix = "Explicație nevinovată posibilă: ";
    /// <summary>Members of a group told with a sentence of their own; the others are given by number.</summary>
    public const int MembersTold = 4;

    // ---- What a reader who is not a specialist cannot use ----

    private static readonly Regex TechnicalText = new(
        // commands and their switches, registry roots, consoles
        @"\bHK(?:LM|CU|U|CR|EY_\w+)\b|PowerShell|(?<=\s)/[a-z]{2,}\b|\b(?:auditpol|wevtutil|netsh|vssadmin|bcdedit|schtasks|icacls|certutil|fsutil|regedit|gpupdate)\b|\b\w+\.msc\b" +
        @"|\b(?:Get|Set|Enable|Disable|Remove|Add|New|Select|Start|Stop|Test|Copy)-[A-Z]\w+" +
        // hashes, identifiers, evidence numbers, places inside the evidence
        @"|\b[0-9A-Fa-f]{16,}\b|\bSHA-?\d+|\b[Hh]ash\w*|\bS-1-\d|\b[0-9A-Fa-f]{8}-[0-9A-Fa-f]{4}-|\bEV-\d+|\bEventRecordID\b|\bT\d{4}(?:\.\d{3})?\b|\bAF\d{2}\b|\b[45]\d{3}\b(?=\s*(?:/|,|\)|–))" +
        // paths, and the places where a specialist looks
        @"|\b[A-Za-z]:\\|\\[A-Za-z]|\bXML\b|\bcache-ul\b|\bEvent Viewer\b|\bWininit\b|\beveniment(?:ul|ele)? \d+|\bscor\b|\bRunAsPPL\b|\bLastWrite\b|\bgpresult\b|\bTaskScheduler\b|\bVSS\b|\bPartition/Diagnostic\b|\ba cheii\b|\bdefiniți\w+ stocat\w+" +
        // code names of sources and of settings
        @"|\b(?:BAM|ShimCache|AppCompatCache|TaskCache|Amcache|Prefetch|SRUM|USN|EVTX|MFT|LNK|ShellBags|UserAssist|MountPoints2|MountedDevices|RecentDocs|Sysmon|WFP|ETW|WMI|RecordID|hive\w*|parser\w*|connection_trace)\b" +
        @"|\b[Jj]ump ?[Ll]ists?\b|\bproces(?:ului|ul)?[- ]părinte|\bsubcategori\w+|\b(?:[A-Z][a-z]+){3,}\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex Parenthesis = new(@"\s*\([^()]*\)", RegexOptions.Compiled);

    /// <summary>True when the text carries a command, a registry key, a hash or the code name of a source.</summary>
    public static bool IsTechnical(string text) => TechnicalText.IsMatch(text);

    /// <summary>The text without the brackets meant for specialists; "" when what is left still needs one.</summary>
    public static string PlainOrEmpty(string text)
    {
        var t = Parenthesis.Replace(RoText.StripVolumes(SecretMask.Apply(text)), m => IsTechnical(m.Value) ? "" : m.Value);
        // the name of the zone stays: „(UTC 08:46)”, „decalajul față de UTC”
        t = PlainStory.WithoutTechnicalTerms(t.Replace("UTC", "\u0001", StringComparison.Ordinal)).Replace("\u0001", "UTC", StringComparison.Ordinal);
        return t.Length == 0 || IsTechnical(t) ? "" : Closed(t);
    }

    private static string Closed(string s) => s.TrimEnd().TrimEnd('.') + ".";

    private static readonly Regex FolderVariable = new(@"„(?:\$env:(?<v>\w+)|%(?<v>\w+)%)(?:\\(?<rest>[^”]*))?”", RegexOptions.Compiled);

    /// <summary>A folder that a command names with a variable, in words: „$env:USERPROFILE\Documents\X” is „Documents\X” (din profilul utilizatorului). The full report keeps the command as it was given.</summary>
    public static string FoldersInWords(string text) => FolderVariable.Replace(text, m =>
        m.Groups["v"].Value.ToUpperInvariant() switch
        {
            "USERPROFILE" or "HOME" => "profilul utilizatorului",
            "APPDATA" or "LOCALAPPDATA" => "datele programelor utilizatorului",
            "TEMP" or "TMP" => "folderul temporar",
            _ => "",
        } is { Length: > 0 } folder ? m.Groups["rest"].Length > 0 ? $"„{m.Groups["rest"].Value}” (din {folder})" : folder : m.Value);

    private static readonly Regex EvidenceNumbers = new(@" \(EV-\d+(?:, EV-\d+)*(?: și încă \d+)?\)|(?:, EV-\d+)+(?: și încă \d+)?(?=\))", RegexOptions.Compiled);

    /// <summary>A sentence of page 1 for a reader who has no list of the evidence in the report: without the numbers of the files it stands on. The full report has them.</summary>
    public static string WithoutEvidenceNumbers(string text) => EvidenceNumbers.Replace(text, "");

    // ---- The measures ----

    public sealed record Measure(string Text, IReadOnlyList<string> Findings)
    {
        public string Line => Findings.Count == 0 ? Text : $"{Text} ({string.Join(", ", Findings)})";
    }

    private static readonly Regex StepWithFindings = new(@"^(?<step>.+) \((?<ids>F-[^()]+)\)$", RegexOptions.Compiled | RegexOptions.Singleline);

    /// <summary>What to do about a finding, in words its reader can use: the first step of the finding, or the general sentence when that step is a command or a registry key.</summary>
    public static string MeasureFor(Finding f, IReadOnlyDictionary<string, string>? numberOfTitle = null)
    {
        var step = OwnerActions.For(f);
        // a step that sends to another finding by its title sends here to its number: the titles are not printed in a short report
        foreach (var (title, id) in numberOfTitle ?? new Dictionary<string, string>())
            if (step.Contains($"„{title}”", StringComparison.Ordinal)) { step = step.Replace($"„{title}”", id, StringComparison.Ordinal); break; }
        // without the title, only the hours were left of what the other finding tells
        step = step.Replace(" (între 10 minute înainte și 2 ore după conectări)", ": arată ce s-a pornit, s-a deschis și s-a descărcat pe stație de la 10 minute înainte până la 2 ore după conectarea suportului", StringComparison.Ordinal);
        step = step.Replace("din această constatare", "din constatarea indicată", StringComparison.Ordinal);
        return PlainOrEmpty(step) is { Length: > 0 } plain ? plain : SpecialistMeasure;
    }

    public static IReadOnlyDictionary<string, string> NumbersOfTitles(IEnumerable<Finding> findings)
    {
        var d = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var f in findings.Where(f => f.Title.Length > 0)) d.TryAdd(f.Title, f.FindingId);
        return d;
    }

    /// <summary>
    /// Every measure once: the steps of page 1 that name findings, then the first step of each finding to explain or to correct (the gravest first), then the general steps.
    /// Steps that are the same sentence are one line with all their numbers.
    /// </summary>
    public static IReadOnlyList<Measure> Measures(IReadOnlyList<string> nextSteps, IReadOnlyList<FindingGroup> mistakes, IReadOnlyDictionary<string, string>? numberOfTitle = null)
    {
        var order = new List<string>();
        var ids = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        void Add(string text, IEnumerable<string> findings)
        {
            if (!ids.TryGetValue(text, out var list)) { ids[text] = list = []; order.Add(text); }
            foreach (var id in findings) if (!list.Contains(id)) list.Add(id);
        }
        var general = new List<string>();
        var steps = new List<(string Step, string[] Ids)>();
        foreach (var s in nextSteps)
            if (StepWithFindings.Match(s) is { Success: true } m) steps.Add((m.Groups["step"].Value, m.Groups["ids"].Value.Split([", ", " și "], StringSplitOptions.RemoveEmptyEntries).Where(x => x.StartsWith("F-", StringComparison.Ordinal)).ToArray()));
            else general.Add(s);
        // the steps of a chain first: they are about all the serious facts together
        var own = mistakes.Select(g => g.Lead.FindingId).ToHashSet(StringComparer.Ordinal);
        foreach (var (step, about) in steps.Where(x => !x.Ids.Any(own.Contains))) Add(PlainOrEmpty(step) is { Length: > 0 } p ? p : SpecialistMeasure, about);
        foreach (var m in mistakes.SelectMany(g => g.Members)) Add(MeasureFor(m, numberOfTitle), [m.FindingId]);   // two findings of one kind can send to two places
        return order.Select(t => new Measure(t, ids[t]))
            .Concat(general.Select(s => new Measure(s.Replace(", cu pașii de la fiecare", "", StringComparison.Ordinal), []))).ToList();
    }

    // ---- The card of a finding ----

    /// <summary>How sure a finding is, in words: how it was seen, what the automatic check said, how much the analysis trusts it.</summary>
    public static string HowSure(Finding f) =>
        $"{RoLabels.Classification(f.Classification).ToLowerInvariant()} · verificarea automată: {StateLabels.Romanian(f.Verification.State).ToLowerInvariant()} · {RoLabels.Confidence(f.Confidence)}";

    /// <summary>What the words of the automatic check mean, only those that are printed.</summary>
    public static string HowSureMeaning(IEnumerable<Finding> findings) =>
        "Verificarea automată: " + string.Join("; ", findings.Select(f => f.Verification.State).Distinct().OrderBy(s => s).Select(s => $"„{StateLabels.Romanian(s).ToLowerInvariant()}” = {Meaning(s)}")) + ".";

    private static string Meaning(StandardState s) => s switch
    {
        StandardState.Verified => "cel puțin două surse independente din caz arată același fapt",
        StandardState.Supported => "probele există și sunt neschimbate, dar nu două surse independente arată același fapt",
        StandardState.Unproven => "probele din caz nu ajung ca să o demonstreze",
        StandardState.Unknown => "nu se poate spune cu probele din caz",
        StandardState.Contradicted => "alte probe din caz arată altceva",
        StandardState.Rejected => "constatarea nu are probe valide în caz",
        StandardState.NotAssessed => "verificarea nu s-a pronunțat",
        _ => LowerFirst(StateLabels.Meaning(s)).TrimEnd('.'),
    };

    private static string LowerFirst(string s) => s.Length == 0 ? s : char.ToLowerInvariant(s[0]) + s[1..];

    /// <param name="rejected">The reviewer rejected it: nothing more is asked for about it.</param>
    public static IReadOnlyList<string> CardLines(FindingGroup g, TimeZoneInfo zone, Func<Finding, string> plain, IReadOnlyDictionary<string, string>? numberOfTitle = null, bool rejected = false)
    {
        var f = SecretMask.Of(g.Lead);
        var lines = new List<string>
        {
            "Ce s-a întâmplat: " + plain(g.Lead),
            f.FirstSeenUtc is null && f.LastSeenUtc is null ? "Când: oră necunoscută" : $"Când: {InvestigationReportText.Span(f.FirstSeenUtc, f.LastSeenUtc, zone)}",
            "Cât de sigur: " + HowSure(f),
        };
        // what contradicts a finding is never left out, of any member
        foreach (var x in g.Members.Select(SecretMask.Of).SelectMany(m => m.ContradictingEvidence).Distinct(StringComparer.Ordinal))
            lines.Add("Contrazice: " + (PlainOrEmpty(x) is { Length: > 0 } p ? p : $"o altă probă din caz; care anume scrie în raportul complet, la {f.FindingId}."));
        var innocent = f.AlternativeExplanations.Select(PlainOrEmpty).FirstOrDefault(x => x.Length > 0) ?? "";
        if (innocent.Length > 0) lines.Add(AlternativePrefix + innocent);
        if (f.MissingEvidence.Select(PlainOrEmpty).FirstOrDefault(x => x.Length > 0) is { } missing) lines.Add("Ce lipsește: " + LowerFirst(missing));
        // the limit is told only when it says more than the innocent explanation above it
        if (InvestigationReportText.SpecificLimitations(f).Specific.Select(PlainOrEmpty).FirstOrDefault(x => x.Length > 0 && !SameWords(x, innocent)) is { } limit) lines.Add("Limită: " + limit);
        var others = g.Members.Skip(1).ToList();
        foreach (var m in others.Take(MembersTold)) lines.Add($"La fel: {plain(m)} ({m.FindingId})");
        if (!rejected) lines.Add("Ce faceți: " + MeasureFor(g.Lead, numberOfTitle));
        lines.Add($"Constatarea: {f.FindingId} · gravitate {RoLabels.Severity(f.Severity).ToLowerInvariant()}" +
                  (others.Count > MembersTold ? $" · încă {RoText.Count(others.Count - MembersTold, "constatare", "constatări")} de același fel: {string.Join(", ", others.Skip(MembersTold).Select(m => m.FindingId))}" : ""));
        return lines;
    }

    private static bool SameWords(string a, string b)
    {
        static HashSet<string> Words(string s) => Regex.Matches(s.ToLowerInvariant(), @"\p{L}{4,}").Select(m => m.Value).ToHashSet(StringComparer.Ordinal);
        var (x, y) = (Words(a), Words(b));
        return x.Count > 0 && y.Count > 0 && x.Count(y.Contains) >= 0.75 * Math.Min(x.Count, y.Count);
    }

    /// <summary>The card of a rule that matched: its matches are counted, their places are in the full report.</summary>
    public static IReadOnlyList<string> RuleCardLines(IReadOnlyList<InvestigationReportText.RuleMistake> matches, TimeZoneInfo zone)
    {
        var hit = matches[0].Hit;
        var times = matches.Select(m => m.Hit.TimeUtc).Where(t => t is not null).ToList();
        return
        [
            $"Ce s-a întâmplat: o regulă de detecție de nivel ridicat s-a potrivit: „{SecretMask.Apply(hit.Title)}” ({RoText.Count(matches.Count, "potrivire", "potriviri")}).",
            times.Count == 0 ? "Când: oră necunoscută" : $"Când: {InvestigationReportText.Span(times.Min(), times.Max(), zone)}",
            "Cât de sigur: " + InvestigationReportText.RuleNotProven + ".",
            "Ce faceți: cereți unui specialist IT să verifice potrivirea; pașii sunt în raportul complet, la regula cu același nume.",
        ];
    }

    /// <summary>A finding that is not to be corrected (informative, harmless or contradicted), on one line with its number, and what contradicts it.</summary>
    /// <param name="rejected">What the reviewer rejected: such a finding is told with the decision, not with its severity, and is never one of those given only by number.</param>
    public static IReadOnlyList<string> RestLines(FindingGroup g, Func<Finding, string> plain, IReadOnlyDictionary<string, LogAnalyzer.Dfir.Case.FindingReview>? rejected = null)
    {
        var lines = new List<string>();
        if (rejected is not null && g.Members.Any(m => rejected.ContainsKey(m.FindingId)))
        {
            lines.AddRange(g.Members.Where(m => rejected.ContainsKey(m.FindingId)).Select(m => $"• {plain(m)} ({ClosureSection.RejectedWords(rejected[m.FindingId])}; {m.FindingId})"));
            if (g.Members.Where(m => !rejected.ContainsKey(m.FindingId)).ToList() is { Count: > 0 } others) lines.AddRange(RestLines(new FindingGroup(others[0], others), plain));
            return lines;
        }
        foreach (var m in g.Members.Take(MembersTold + 1))
            lines.Add($"• {plain(m)} ({RoLabels.Severity(m.Severity).ToLowerInvariant()}, {StateLabels.Romanian(m.Status).ToLowerInvariant()}; {m.FindingId})");
        if (g.Members.Count > MembersTold + 1)
            lines.Add($"• Încă {RoText.Count(g.Members.Count - MembersTold - 1, "constatare", "constatări")} de același fel: {string.Join(", ", g.Members.Skip(MembersTold + 1).Select(m => m.FindingId))}");
        foreach (var x in g.Members.Select(SecretMask.Of).SelectMany(m => m.ContradictingEvidence).Distinct(StringComparer.Ordinal))
            lines.Add("  Contrazice: " + (PlainOrEmpty(x) is { Length: > 0 } p ? p : $"o altă probă din caz; care anume scrie în raportul complet, la {g.Lead.FindingId}."));
        return lines;
    }

    // ---- What is not known ----

    private static readonly Regex GapCount = new(@"^(?<n>\d[\d.]* (?:de )?surs\p{L}+ lipsă sau incomplet\p{L}+): .+$", RegexOptions.Compiled | RegexOptions.Singleline);

    /// <summary>A line of „Ce nu s-a putut verifica” for page 1: the number of missing sources without their technical reasons; a source the case must name stays named.</summary>
    public static string NotCheckedLine(string line, IEnumerable<EvidenceGap> gaps) =>
        GapCount.Match(line) is { Success: true } m
            ? $"{m.Groups["n"].Value}{(UnreadEvidence.Sentence(gaps) is { Length: > 0 } unread ? $" ({unread})" : "")}{(ProfileUnread.In(gaps) ? $", între ele {SourceNames.Of(ProfileUnread.Artifact)}" : "")}: ce nu se știe din cauza lor este în secțiunea „Surse lipsă sau incomplete”."
            : line;

    /// <summary>What each missing source leaves unknown, each thing once; the sources whose words are for specialists are counted, and the sentence says where they are told.</summary>
    public static IReadOnlyList<string> GapLines(IReadOnlyList<EvidenceGap> missing)
    {
        var lines = new List<string>();
        int technical = 0;
        foreach (var g in missing)
        {
            var impact = PlainOrEmpty(RoText.CleanPathsInText(g.Impact));
            if (impact.Length == 0) { technical++; continue; }
            var name = SourceNames.Title(RoText.CleanPathsInText(g.Artifact));
            var line = IsTechnical(name) || name.Any(char.IsDigit) ? impact : $"{name}: {LowerFirst(impact)}";
            if (!lines.Contains(line)) lines.Add(line);
        }
        if (technical > 0) lines.Add($"{(lines.Count == 0 ? "" : "Încă ")}{RoText.Count(technical, "sursă tehnică", "surse tehnice")}: ce lipsește și ce înseamnă scrie în raportul complet, în aceeași secțiune.");
        return lines;
    }

    // ---- Hidden traces ----

    private static readonly IReadOnlyDictionary<string, string> CheckNames = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["AF01"] = "un jurnal Windows golit", ["AF02"] = "un jurnal Windows stricat", ["AF03"] = "un jurnal Windows tăiat", ["AF04"] = "goluri în numerotarea unui jurnal Windows",
        ["AF05"] = "ceasul calculatorului schimbat", ["AF06"] = "evidența programelor rulate, oprită sau ștearsă", ["AF07"] = "evidența modificărilor de pe disc, ștearsă sau făcută din nou",
        ["AF08"] = "data unor fișiere, schimbată", ["AF09"] = "setările jurnalelor, schimbate în registrul Windows", ["AF10"] = "înregistrarea evenimentelor, slăbită",
        ["AF11"] = "un serviciu Windows șters", ["AF12"] = "o activitate planificată ștearsă", ["AF13"] = "un program cu numele unuia de sistem, în alt loc", ["AF14"] = "date ascunse în spatele altor fișiere",
        ["AF15"] = "un program de sistem redenumit", ["AF16"] = "setările firewall-ului, schimbate",
    };

    internal static string CheckName(AntiForensicCheck a) => CheckNames.TryGetValue(a.Id, out var n) ? n : PlainOrEmpty(a.Technique) is { Length: > 0 } t ? t.TrimEnd('.') : "o verificare pentru specialiști";

    /// <summary>The checks for hidden or deleted traces: what was seen is told, what was not seen and what could not be checked are named. None of them says „curat”.</summary>
    public static IReadOnlyList<string> HiddenTraceLines(IReadOnlyList<AntiForensicCheck> checks)
    {
        string Names(AntiForensicResult r) => string.Join("; ", checks.Where(a => a.Result == r).OrderBy(a => a.Id, StringComparer.Ordinal).Select(CheckName));
        int N(AntiForensicResult r) => checks.Count(a => a.Result == r);
        var lines = checks.Where(a => a.Result == AntiForensicResult.Detected).OrderBy(a => a.Id, StringComparer.Ordinal)
            .Select(a => "Urmă observată: " + (a.Plain.Length > 0 && !IsTechnical(a.Plain) ? a.Plain : CheckName(a) + ".")).ToList();
        if (N(AntiForensicResult.NotDetected) > 0) lines.Add($"Căutate și negăsite ({N(AntiForensicResult.NotDetected)}): {Names(AntiForensicResult.NotDetected)}.");
        if (N(AntiForensicResult.Undetermined) > 0) lines.Add($"Nu s-au putut verifica ({N(AntiForensicResult.Undetermined)}), pentru că sursa lipsește, nu a fost citită sau nu acoperă perioada: {Names(AntiForensicResult.Undetermined)}.");
        lines.Add("O urmă observată nu dovedește intenția, iar o urmă negăsită nu înseamnă „curat”.");
        return lines;
    }

    // ---- People ----

    private static readonly Regex FindingNumber = new(@"\bF-\d{4,}\b", RegexOptions.Compiled);

    /// <summary>One line per person: how many findings, how many serious, and their numbers.</summary>
    public static string PersonLine(PersonStory s)
    {
        var ids = s.Lines.SelectMany(l => FindingNumber.Matches(l.Sentence).Select(m => m.Value).Prepend(l.FindingId)).Where(x => x.Length > 0).Distinct(StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal);
        return $"• {s.Title}: {string.Join(", ", ids)}{(s.Omitted > 0 ? $" și încă {s.Omitted}" : "")}.";
    }

    // ---- What was left out and where it is ----

    /// <summary>One sentence with everything the short report leaves out, and one with where it is, under which numbers.</summary>
    public static IReadOnlyList<string> WhereLines(IReadOnlyCollection<Finding> findings, ReportAudience audience)
    {
        var left = new List<string>
        {
            "citatele din probe", "descrierile tehnice și locul fiecărei urme", "pașii și comenzile de verificare",
            "celelalte explicații nevinovate, lipsuri și limite ale fiecărei constatări", "motivele verificărilor de ascundere a urmelor", "evidența folosirii folderelor și a fișierelor",
        };
        left.AddRange(Enum.GetValues<ReportSection>().Except(ReportAudiences.Sections(audience)).Select(SectionWords).Where(w => w.Length > 0));
        if (!ReportAudiences.TechnicalAnnexes(audience)) left.AddRange(["motivul fiecărei surse lipsă", "notele despre citire", "amprenta analizei pe țintă", "lista probelor cu amprentele lor", "legenda codurilor"]);
        var ids = findings.Select(f => f.FindingId).OrderBy(x => x, StringComparer.Ordinal).ToList();
        var where = ids.Count == 0 ? "" : ids.Count == 1 ? $", la constatarea {ids[0]}" : $", la constatările cu aceleași numere, de la {ids[0]} la {ids[^1]}";
        return
        [
            $"Acest raport lasă la o parte {string.Join(", ", left)} și lista de verificare de tipărit.",
            $"Toate sunt în raportul complet („{ReportAudiences.Label(ReportAudience.Everything)}”, la „Pentru cine este raportul?”){where}.",
        ];
    }

    /// <summary>A section that not every audience gets, as the sentence about what was left out names it; "" for the sections of every report.</summary>
    public static string SectionWords(ReportSection s) => s switch
    {
        ReportSection.EvidenceCollected => "colectarea și citirea probelor",
        ReportSection.Detections => "regulile de detecție",
        ReportSection.PolicyTimeline => "cronologia politicilor",
        ReportSection.Integrity => "reverificarea fiecărei probe",
        ReportSection.LegalNotes => "notele juridice",
        ReportSection.Identities => "conturile și sesiunile",
        _ => "",
    };
}
