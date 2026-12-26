using System.Text.RegularExpressions;
using LogAnalyzer.Dfir.FileSystem;
using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Detection;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Privacy;

namespace LogAnalyzer.Dfir.Windows.Investigation;

/// <summary>One group of findings of the same rule, severity, classification and reason (for example several vendor scheduled tasks); the lead is printed, the members are listed.</summary>
public sealed record FindingGroup(Finding Lead, IReadOnlyList<Finding> Members);

/// <summary>What the first page of the investigation report says (review 2026-10-12, A and D2): verdict, meaning for the reader, next steps, scope of the report.</summary>
public sealed record ReportSummary(
    string Verdict, IReadOnlyList<string> Serious, IReadOnlyList<string> NotChecked, string Meaning, IReadOnlyList<string> NextSteps,
    string CanProve, string CannotProve,
    int CriticalConfirmed, int CriticalIndicative, int HighConfirmed, int HighIndicative)
{
    /// <summary>The findings told by name under "Ce este grav".</summary>
    public IReadOnlyList<string> NamedFindings { get; init; } = [];
    /// <summary>What the list leaves out of the grave findings that the verdict counts (the chain that ties them, more of the same kind); empty when all are told.</summary>
    public string SeriousMore { get; init; } = "";
    /// <summary>The findings of high severity that the reviewer rejected as „fals pozitiv”, with who did it: told after the grave ones, under a heading of their own; empty when there is none.</summary>
    public IReadOnlyList<string> Rejected { get; init; } = [];
    /// <summary>„Au plecat date?”: the commands that copy or pack files onto a removable medium, the allowed connections to outside addresses, and what they do not prove; empty when the case has neither.</summary>
    public IReadOnlyList<string> DataLeft { get; init; } = [];
    /// <summary>„Ce s-a șters și de cine?”: what was deleted, when, under which account the record stands and which source says it; never empty, a case without deletions says where it was looked.</summary>
    public IReadOnlyList<string> Deleted { get; init; } = [];
    /// <summary>The same answer in at most <see cref="DeletionsText.BriefLines"/> lines, for a reader who is not a specialist.</summary>
    public IReadOnlyList<string> DeletedShort { get; init; } = [];
}

/// <summary>
/// The text decisions of the investigation report that are not layout: grouping of repeated errors and findings, which limitations
/// are general and which belong to one finding, the first-page summary, the legend of English codes. Pure functions over the result,
/// so they are tested without producing a PDF.
/// </summary>
public static class InvestigationReportText
{
    // ---- The zone of the case and the times ----

    /// <summary>The zone the report's times are told in: the zone recorded in the case; when the case does not know it, this computer's zone, and <c>Known</c> is false so the header says it.</summary>
    public static (TimeZoneInfo Zone, bool Known) CaseZone(LogAnalyzer.Dfir.Model.CaseInfo info) => CaseClock.Of(info);

    /// <summary>"local (UTC …)", or just "… UTC" when the zone itself is UTC (the time is not said twice).</summary>
    public static string At(DateTimeOffset t, TimeZoneInfo zone) => CaseClock.At(t, zone);

    /// <summary>One time when the last is missing or prints like the first; "—" without a time.</summary>
    public static string Span(DateTimeOffset? first, DateTimeOffset? last, TimeZoneInfo zone)
    {
        var a = first is { } x ? At(x, zone) : "";
        var b = last is { } y ? At(y, zone) : "";
        return a.Length == 0 ? (b.Length == 0 ? "—" : b) : b.Length == 0 || a == b ? a : $"{a} – {b}";
    }

    /// <summary><see cref="Plain(Finding)"/> with its times in <paramref name="zone"/>. A stored sentence that says more than can be told again (a person's name) is kept.</summary>
    public static string Plain(Finding f, TimeZoneInfo zone, Func<string, string?>? accountOfSid = null)
    {
        if (zone.Id == TimeZoneInfo.Local.Id) return Plain(f);
        var personOf = LogAnalyzer.Dfir.Language.PlainStory.CurrentPersonOf;
        bool retell = personOf is not null || f.Plain.Length == 0 || f.Plain == LogAnalyzer.Dfir.Language.PlainStory.Tell(f, null, TimeZoneInfo.Local, accountOfSid);
        return RoText.StripVolumes(SecretMask.Apply(retell ? LogAnalyzer.Dfir.Language.PlainStory.Tell(f, personOf, zone, accountOfSid) : f.Plain));
    }

    // ---- The version that made the analysis ----

    /// <summary>
    /// Said when the analysis kept in the case was made by another version than the one that writes the report: the footer names only the second, and what it looks for in addition would seem looked for already
    /// (review R31-3). Empty when they are the same, or when the case does not say.
    /// </summary>
    public static string AnalysisVersionLine(InvestigationResult r)
    {
        const string Now = DfirInfo.ApplicationVersion;
        // the last run is the one whose results the case holds
        var made = r.Run?.ApplicationVersion ?? LogAnalyzer.Dfir.Case.AnalysisRuns.List(r.Case).LastOrDefault()?.ApplicationVersion ?? "";
        if (made.Length == 0 || made == Now) return "";
        // a text from the folder of the case: short, on one line, and nothing is concluded from one that is no version
        made = LogAnalyzer.Dfir.FileSystem.MftParser.SafeText(made.Length > 40 ? made[..40] + "…" : made);
        var by = $"Analiza a fost făcută cu LogAnalyzer {made}, iar raportul este scris cu ";
        return !Version.TryParse(made.Split('-', '+')[0], out var version) ? by + $"LogAnalyzer {Now}."
            : version > Version.Parse(Now) ? by + $"o versiune mai veche, LogAnalyzer {Now}."
            : by + $"LogAnalyzer {Now}. Ce caută în plus versiunea {Now} nu a fost încă căutat în probele acestui caz. Este nevoie de „Reanalizează cazul deschis”, iar pentru unele urme și de o colectare nouă.";
    }

    // ---- Repeated collector errors ----

    private static readonly Regex ChannelError = new(@"^(?<ch>[^:]{1,80}): (?<rest>.+)$", RegexOptions.Singleline | RegexOptions.Compiled);

    /// <summary>"A: x; B: x; C: y" → "x — 2 canale: A, B; C: y". Identical messages become one line with the list of channels.</summary>
    /// <summary>The finding told in plain words (who, what, with what, when; owner 2026-11-06), the first thing the report says about it; codes stay in the technical lines.</summary>
    public static string Plain(Finding f) => RoText.StripVolumes(SecretMask.Apply(LogAnalyzer.Dfir.Language.PlainStory.Current(f)));
    public static string GroupErrors(string errors)
    {
        if (string.IsNullOrWhiteSpace(errors)) return "";
        var order = new List<string>();
        var channels = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var part in errors.Split("; ", StringSplitOptions.RemoveEmptyEntries))
        {
            var m = ChannelError.Match(part);
            if (!m.Success) { if (!channels.ContainsKey("\0" + part)) { channels["\0" + part] = []; order.Add("\0" + part); } continue; }
            var rest = m.Groups["rest"].Value;
            if (!channels.TryGetValue(rest, out var l)) { channels[rest] = l = []; order.Add(rest); }
            l.Add(m.Groups["ch"].Value);
        }
        var lines = order.Select(k => k[0] == '\0' ? k[1..]
            : channels[k].Count == 1 ? $"{channels[k][0]}: {k}"
            : $"{k} — {RoText.Count(channels[k].Count, "canal", "canale")}: {string.Join(", ", channels[k])}");
        return string.Join("; ", lines);
    }

    // ---- Limitations: general once, specific per finding ----

    private static readonly string[] GenericPrefixes = ["Probe contradictorii: regula nu le evaluează", "Dovezi contradictorii: regula nu le evaluează", "Verificare independentă: neefectuată"];
    private static readonly Regex ParserLimit = new(@"^(?<p>.+?) nu (?:poate|pot) dovedi ", RegexOptions.Compiled);

    /// <summary>A limitation every finding of a kind carries (the semantic type's own limit, the unevaluated contradiction check, no independent verification).</summary>
    public static bool IsGenericLimitation(string limitation) =>
        GenericPrefixes.Any(p => limitation.StartsWith(p, StringComparison.Ordinal))
        || Enum.GetValues<SemanticType>().Any(t => FindingContract.SemanticLimitation(t) is { Length: > 0 } s && s == limitation);

    /// <summary>The user-activity part of the report (E7): counts, the strongest rows with the meaning of their time, the limits. Pure, so the tests read it without parsing the PDF.</summary>
    public static List<(string Text, bool Head)> UserActivityLines(InvestigationResult r) => UserActivityAnalysis.ReportLines(r.UserActivityView());

    /// <summary>The general limitations present in these findings, each once.</summary>
    public static IReadOnlyList<string> GenericLimitations(IEnumerable<Finding> findings) =>
        findings.SelectMany(f => f.Limitations).Where(IsGenericLimitation).Distinct(StringComparer.Ordinal).ToList();

    public const string GenericLimitationsHeading = "Limitări după felul constatării (fiecare rând este valabil numai pentru constatările numite)";

    /// <summary>
    /// The general limitations, each once, with the numbers of the findings it holds for: „este o deducție, nu o observație directă”, true for one finding, was printed as „valabil pentru toate” and
    /// took away from the ones that were seen directly (P3-13).
    /// </summary>
    public static IReadOnlyList<string> GenericLimitationLines(IReadOnlyCollection<Finding> findings) =>
        GenericLimitations(findings).Select(l => (Limit: l, Of: findings.Where(f => f.Limitations.Contains(l)).Select(f => f.FindingId).Distinct(StringComparer.Ordinal).ToList()))
            .Select(x => (x.Of.Count == findings.Count ? "Toate constatările" : Numbers(x.Of)) + (x.Limit.Contains(": ", StringComparison.Ordinal) ? " — " : ": ") + LowerFirst(x.Limit)).ToList();

    private static readonly Regex NumberedId = new(@"^(?<p>.*?)(?<n>\d{1,9})$", RegexOptions.Compiled);

    /// <summary>Every number, none left out: „F-0002, F-0005 și F-0009”; three or more in a row are „F-0011–F-0017”.</summary>
    internal static string Numbers(IEnumerable<string> ids)
    {
        var all = ids.Select(id => (Id: id, Match: NumberedId.Match(id))).Select(x => (x.Id, Prefix: x.Match.Success ? x.Match.Groups["p"].Value : x.Id, N: x.Match.Success ? int.Parse(x.Match.Groups["n"].Value, System.Globalization.CultureInfo.InvariantCulture) : -1))
            .OrderBy(x => x.Prefix, StringComparer.Ordinal).ThenBy(x => x.N).ToList();
        var parts = new List<string>();
        for (int i = 0; i < all.Count;)
        {
            int j = i;
            while (j + 1 < all.Count && all[j + 1].Prefix == all[i].Prefix && all[j + 1].N == all[j].N + 1) j++;
            if (j - i >= 2) { parts.Add($"{all[i].Id}–{all[j].Id}"); i = j + 1; }
            else parts.Add(all[i++].Id);
        }
        return parts.Count < 2 ? string.Concat(parts) : string.Join(", ", parts.Take(parts.Count - 1)) + " și " + parts[^1];
    }

    /// <summary>
    /// The limitations that belong to this finding: the rule's own and, among parser limits, only those of parsers that supplied this
    /// finding's evidence (at most <paramref name="maxParserLimits"/>; the rest is counted, not dropped silently).
    /// </summary>
    public static (List<string> Specific, int OmittedParserLimits) SpecificLimitations(Finding f, int maxParserLimits = 3)
    {
        var relevant = f.Provenance?.Parsers.Select(FindingContract.ParserLabel).ToHashSet(StringComparer.Ordinal);
        var specific = new List<string>();
        int parserShown = 0, omitted = 0;
        // a limit about Amcache says nothing about a finding none of whose evidence is Amcache (it rests on BAM, Prefetch or a log)
        bool amcache = f.SupportingEvidence.Count == 0 || f.SupportingEvidence.Any(r => (r.Channel + " " + r.Description + " " + r.Locator).Contains("Amcache", StringComparison.OrdinalIgnoreCase));
        var said = new List<HashSet<string>>();
        foreach (var l in f.Limitations.Where(l => l.Length > 0 && !IsGenericLimitation(l)).Distinct(StringComparer.Ordinal))
        {
            if (!amcache && l.Contains("Amcache", StringComparison.Ordinal) && (l.Contains("prezența", StringComparison.Ordinal) || l.StartsWith("Amcache", StringComparison.Ordinal))) continue;
            if (SaysAgain(l, said)) continue;
            var m = ParserLimit.Match(l);
            if (!m.Success) { specific.Add(l); continue; }
            if (relevant is not null && !relevant.Contains(m.Groups["p"].Value)) { omitted++; continue; }
            if (parserShown++ < maxParserLimits) specific.Add(l); else omitted++;
        }
        return (specific, omitted);
    }

    /// <summary>The same limit worded twice (the finding's own and the rule's): nearly all the words of the shorter are in the longer, and the two are of one size.</summary>
    private static bool SaysAgain(string limit, List<HashSet<string>> said)
    {
        var words = System.Text.RegularExpressions.Regex.Matches(limit.ToLowerInvariant(), @"[\p{L}\p{N}]+").Select(m => m.Value).ToHashSet(StringComparer.Ordinal);
        foreach (var other in said)
        {
            int common = words.Count(other.Contains);
            if (common >= 0.9 * Math.Min(words.Count, other.Count) && common >= 0.75 * Math.Max(words.Count, other.Count)) return true;
        }
        said.Add(words);
        return false;
    }

    // ---- Grouping findings of the same kind ----

    public static List<FindingGroup> GroupFindings(IEnumerable<Finding> findings)
    {
        var groups = new List<FindingGroup>();
        findings = findings.ToList();
        var steps = findings.Where(f => f.RuleId == "INCIDENT-CHAIN").SelectMany(f => f.RelatedFindingIds).ToHashSet(StringComparer.Ordinal);
        foreach (var g in findings.GroupBy(f => (f.RuleId, f.Severity, f.Classification, f.Category, Reason: f.ClassificationReason.Length > 0 ? f.ClassificationReason : f.Title)))
        {
            var ordered = g.ToList();
            if (g.Key.RuleId == "INCIDENT-CHAIN" || ordered.Count == 1) groups.AddRange(ordered.Select(f => new FindingGroup(f, [f])));
            else
            {
                // printed in full: the one that is a step of the incident, else the one with the most traces; the first of the list only among equals
                var lead = ordered.OrderByDescending(f => steps.Contains(f.FindingId)).ThenByDescending(f => f.SupportingEvidence.Select(e => (e.EvidenceId, e.Locator)).Distinct().Count()).First();
                groups.Add(new FindingGroup(lead, [lead, .. ordered.Where(f => !ReferenceEquals(f, lead))]));
            }
        }
        return groups.OrderByDescending(g => g.Lead.Severity).ThenBy(g => g.Lead.FirstSeenUtc ?? g.Lead.LastSeenUtc).ThenBy(g => g.Lead.FindingId, StringComparer.Ordinal).ToList();
    }

    /// <summary>Evidence references of all members of a group, one per (evidence id, locator).</summary>
    public static List<EvidenceRef> GroupEvidence(FindingGroup g) =>
        g.Members.SelectMany(m => m.SupportingEvidence).GroupBy(e => (e.EvidenceId, e.Locator)).Select(x => x.First()).ToList();

    // ---- "Ce trebuie explicat sau îndreptat" (planner #11 A3) ----

    public const string MistakesHeading = "Ce trebuie explicat sau îndreptat";
    public const int MistakesCap = 50;
    /// <summary>
    /// A line of „Cine ce a făcut” with the mark of the automatic check: the sentence of a contradicted or rejected finding never reads like the others.
    /// A line that tells several findings names, by code, the ones among them that are so.
    /// </summary>
    public static string PeopleLine(LogAnalyzer.Dfir.Language.PersonStoryLine line, IEnumerable<Finding> findings)
    {
        var bad = findings.Where(f => f.Verification.State is StandardState.Contradicted or StandardState.Rejected).ToList();
        var mark = bad.FirstOrDefault(f => f.FindingId == line.FindingId) is { } own
            ? own.Verification.State == StandardState.Rejected ? " — RESPINSĂ de verificarea automată (fără probe valide)" : " — CONTRAZISĂ de alte probe (verificarea automată)"
            : "";
        var named = bad.Where(f => f.FindingId != line.FindingId && System.Text.RegularExpressions.Regex.IsMatch(line.Sentence, $@"[(,] ?{System.Text.RegularExpressions.Regex.Escape(f.FindingId)}[,)]"))
            .Select(f => f.FindingId).ToList();
        if (named.Count > 0) mark += $" — contrazise sau respinse de verificarea automată dintre ele: {string.Join(", ", named)}";
        return SecretMask.Apply(line.Sentence) + mark;
    }

    /// <summary>
    /// „Cine ce a făcut” as it is printed and shown: one text for the report and for the page, told in the zone of the case, each line with the mark of the automatic check
    /// (<see cref="PeopleLine"/>) and with its severity when it is serious, or with the decision of the reviewer when he rejected it (<see cref="ClosureSection.Rejected"/>).
    /// </summary>
    public static IReadOnlyList<LogAnalyzer.Dfir.Language.PersonStory> PeopleStories(IReadOnlyCollection<Finding> findings, TimeZoneInfo zone, Func<string, string?>? accountOfSid,
        IReadOnlyDictionary<string, LogAnalyzer.Dfir.Case.FindingReview>? rejected = null)
    {
        bool Out(LogAnalyzer.Dfir.Language.PersonStoryLine l) => rejected?.ContainsKey(l.FindingId) == true;
        string Line(LogAnalyzer.Dfir.Language.PersonStoryLine l)
        {
            var told = PeopleLine(l, findings) + (Out(l) ? " — " + ClosureSection.RejectedWords(rejected![l.FindingId])
                : l.Severity >= Severity.High ? $" ({LogAnalyzer.Dfir.Language.RoLabels.Severity(l.Severity).ToLowerInvariant()})" : "");
            var among = rejected?.Keys.Where(id => id != l.FindingId && Regex.IsMatch(l.Sentence, $@"[(,] ?{Regex.Escape(id)}[,)]")).ToList() ?? [];
            return among.Count == 0 ? told : told + $" — respinse de revizor ca fals pozitive dintre ele: {string.Join(", ", among)}";
        }
        return LogAnalyzer.Dfir.Language.PeopleStory.Build(findings, LogAnalyzer.Dfir.Language.PlainStory.CurrentPersonOf, f => Plain(f, zone, accountOfSid), accountOfSid)
            .Select(s => s with { Lines = s.Lines.Select(l => l with { Sentence = Line(l) }).ToList(), Serious = Math.Max(0, s.Serious - s.Lines.Count(l => l.Severity >= Severity.High && Out(l))) }).ToList();
    }

    public const string MistakesRule = "Regula de includere: constatările de peste nivelul informativ care nu sunt marcate drept inofensive sau contrazise de verificarea automată; ordinea este gravitatea, apoi ora primei apariții.";
    public const string RuleMistakesRule = "Potrivirile de reguli incluse: Sigma cu nivel high sau critical, YARA cu severitate high sau critical și indicatori IOC de încredere cel puțin medie; câte un bloc pentru fiecare pereche regulă și element de probă (cu numărul repetărilor), după constatările de mai sus.";
    /// <summary>Said after the rule above when the reviewer rejected some of them.</summary>
    public const string MistakesWithoutRejected = "Cele respinse de revizor ca fals pozitive nu sunt aici: sunt între celelalte constatări, mai jos, cu decizia.";
    public const string MistakesNone = "Nu s-au găsit greșeli în datele analizate. Absența constatărilor nu dovedește că nu există probleme: vedeți acoperirea și lacunele.";
    public const string NoAlternatives = "Constatarea nu are explicații alternative înregistrate; verificați totuși contextul.";
    public const string QuoteMissing = "citat indisponibil";

    public const string CountedAsEvents = "Potrivirile de reguli se numără pe evenimente, nu pe acțiuni: aceeași acțiune poate fi înregistrată de mai multe ori (de exemplu de Security 4688 și de Sysmon 1).";
    /// <summary>Said where the full cards end: the findings that follow are all there, in a shorter form.</summary>
    public static string ShortCardsNote(int n) => $"{(n == 1 ? "Constatarea care urmează este descrisă" : $"Următoarele {RoText.CountFem(n, "constatare", "constatări")} sunt descrise")} pe scurt: citatele, detaliile și explicațiile nevinovate sunt în Analysis/findings.json.";

    /// <summary>Page 1 of a masked report: what the mask does not reach.</summary>
    public static string MaskedNotice(IReadOnlySet<LogAnalyzer.Dfir.Privacy.PiiCategory> kept) =>
        (kept.Count == 0 ? "Raport mascat: " : $"Raport mascat parțial (lăsate nemascate la cererea operatorului: {string.Join(", ", kept.OrderBy(c => c).Select(LogAnalyzer.Dfir.Privacy.RedactionPolicy.Name))}). ")
        + "numele și seriile cunoscute aplicației sunt înlocuite cu pseudonime. Comenzile și căile care conțin un pseudonim nu se pot rula ca atare. "
        + "Nu se maschează amprentele SHA-256 (ale probelor și ale jurnalelor). " + LogAnalyzer.Dfir.Privacy.RedactionPolicy.NotSeen;

    /// <summary>Once in the report, beside the other notes of page 1: where the commands have „•••”. Null when no finding, rule match or timeline row it can show had a password.</summary>
    public static string? PasswordNotice(InvestigationResult r) =>
        r.Findings.Any(f => !ReferenceEquals(SecretMask.Of(f), f) || SecretMask.AnyHidden(f.SupportingEvidence.Select(e => e.Quote).Append(f.Title).Append(f.Description).Append(f.Plain).Append(f.PlainWhat)))
        || r.Detections.Any(d => SecretMask.Apply(d.Match) != d.Match) ? SecretMask.Notice : null;

    public const string SupportedMeans = "„Susținută de probele verificate” = verificarea automată a găsit proba indicată, neschimbată; nu înseamnă că este adevărată concluzia trasă din ea. „Indicativă” = verificată, dar probele nu ajung ca să o susțină (sau verificarea nu s-a putut face); este de confirmat.";

    /// <summary>One row of the table of further matches of a rule already printed in full.</summary>
    public static string[] RuleRowOf(RuleMistake m, TimeZoneInfo zone, TimelineEvent? row)
    {
        var quote = row is null ? "" : LogAnalyzer.Dfir.Integrity.EvidenceQuote.From(row).Quote;
        var what = LogAnalyzer.Dfir.Integrity.EvidenceQuote.Truncate(quote.Length > 0 ? quote : SecretMask.Apply(m.Hit.Match), 200);
        if (m.Count > 1) what += $" — apare de {RoText.Count(m.Count, "dată", "ori")} pe același element";
        return [$"{m.Hit.Title}: {what}", $"{m.Hit.EvidenceId} · {m.Hit.Locator}", m.Hit.TimeUtc is { } t ? At(t, zone) : "oră necunoscută"];
    }

    /// <summary>One printable block of the section: the lines, each label starting its own line (steps and bullets are indented lines under their label).</summary>
    public sealed record MistakeBlock(string FindingId, IReadOnlyList<string> Lines);

    /// <summary>Inclusion rule: above informational level, not BenignKnown, and not contradicted or rejected by the verifier.</summary>
    public static bool IsMistake(Finding f) =>
        f.Severity > Severity.Info && f.Classification != Classification.BenignKnown && f.Verification.State is not (StandardState.Contradicted or StandardState.Rejected);

    public static List<Finding> Mistakes(IEnumerable<Finding> findings) =>
        findings.Where(f => f.RuleId != "INCIDENT-CHAIN" && IsMistake(f))
            .OrderByDescending(f => f.Severity).ThenBy(f => f.FirstSeenUtc ?? f.LastSeenUtc ?? DateTimeOffset.MaxValue).ThenBy(f => f.FindingId, StringComparer.Ordinal).ToList();

    // ---- Rule matches in the same section (planner #11 A7) ----

    /// <summary>
    /// Inclusion rule for detections: Sigma and Sigma-correlation matches whose rule level is high or critical; YARA matches whose rule meta severity is high or critical;
    /// IOC-list matches (a list of known-bad indicators) of at least medium confidence. Known-bad hash-set matches already produce their own finding, so they are not counted twice.
    /// A rule that is not among the rules used falls back to the confidence the engine gave the match (High only for high/critical rules).
    /// </summary>
    public static bool IsRuleMistake(DetectionResult d, IReadOnlyDictionary<string, DetectionRule> rules)
    {
        switch (d.Kind)
        {
            case LogAnalyzer.Dfir.Detection.DetectionKind.Sigma:
            case LogAnalyzer.Dfir.Detection.DetectionKind.Correlation:
            case LogAnalyzer.Dfir.Detection.DetectionKind.Yara:
                return rules.TryGetValue(d.RuleId, out var rule) ? LevelRank(rule.Level) >= 3 : d.Confidence == Confidence.High;
            case LogAnalyzer.Dfir.Detection.DetectionKind.Ioc:
                return d.Confidence >= Confidence.Medium;
            default: return false;
        }
    }

    private static int LevelRank(string level) => (level ?? "").Trim().ToLowerInvariant() switch { "critical" => 4, "high" => 3, "medium" => 2, "low" => 1, _ => 0 };

    /// <summary>One rule match per (rule, evidence, locator); <paramref name="Count"/> says how many times it repeated.</summary>
    public sealed record RuleMistake(DetectionResult Hit, DetectionRule? Rule, int Count, DateTimeOffset? FirstUtc);

    public static List<RuleMistake> RuleMistakes(IEnumerable<DetectionResult> detections, IEnumerable<DetectionRule> rulesUsed)
    {
        var rules = new Dictionary<string, DetectionRule>(StringComparer.Ordinal);
        foreach (var r in rulesUsed) rules.TryAdd(r.RuleId, r);
        return detections.Where(d => IsRuleMistake(d, rules))
            .GroupBy(d => (d.RuleId, d.EvidenceId, d.Locator))
            .Select(g => new RuleMistake(g.First(), rules.GetValueOrDefault(g.Key.RuleId), g.Count(), g.Select(x => x.TimeUtc).Where(t => t is not null).Min()))
            .OrderByDescending(m => m.Rule is null ? 3 : LevelRank(m.Rule.Level)).ThenBy(m => m.FirstUtc ?? DateTimeOffset.MaxValue)
            .ThenBy(m => m.Hit.RuleId, StringComparer.Ordinal).ThenBy(m => m.Hit.EvidenceId, StringComparer.Ordinal).ThenBy(m => m.Hit.Locator, StringComparer.Ordinal).ToList();
    }

    private static string KindWord(LogAnalyzer.Dfir.Detection.DetectionKind k) => k switch
    {
        LogAnalyzer.Dfir.Detection.DetectionKind.Sigma => "Sigma", LogAnalyzer.Dfir.Detection.DetectionKind.Correlation => "Sigma (corelare)",
        LogAnalyzer.Dfir.Detection.DetectionKind.Yara => "YARA", LogAnalyzer.Dfir.Detection.DetectionKind.Ioc => "IOC", _ => k.ToString(),
    };

    public const string RuleNotProven = "o potrivire de regulă nu dovedește intenția; regula poate avea rezultate fals pozitive";

    public static MistakeBlock RuleMistakeBlockOf(RuleMistake m, TimeZoneInfo zone, TimelineEvent? row, EvidenceItem? item,
                                                  Func<EvidenceRef, IReadOnlyList<LogAnalyzer.Dfir.Presentation.VerificationStep>> steps)
    {
        var d = m.Hit;
        string kind = KindWord(d.Kind);
        // the level is a word of the rule file (high, critical): said in Romanian, left out when it is not one of them
        string level = m.Rule is not null && LevelRank(m.Rule.Level) > 0 ? LevelWord(LevelRank(m.Rule.Level)) : "";
        string what = $"Potrivire de regulă {kind}: {d.Title} (regula {d.RuleId})";
        if (m.Count > 1) what += $" — apare de {RoText.Count(m.Count, "dată", "ori")} pe același element";
        var lines = new List<string> { "Ce s-a întâmplat: " + what };
        string when = d.TimeUtc is { } t ? At(t, zone) : "oră necunoscută";
        string ts = row is null ? LogAnalyzer.Dfir.Integrity.EvidenceQuote.UnknownTimeSource : LogAnalyzer.Dfir.Integrity.EvidenceQuote.From(row).TimeSource;
        lines.Add(d.TimeUtc is null || !HasTime(ts) ? $"Când: {when}" : $"Când: {when} · sursa orei: {TimeOrigin(ts)}");
        var where = new List<string>();
        if (row is { Host.Length: > 0 }) where.Add("stația " + row.Host);
        if (item is { OriginalName.Length: > 0 }) where.Add("fișierul " + item.OriginalName);
        where.Add(LineLocator.IsMatch(d.Locator) ? Place(d.EvidenceId, d.Locator) : $"locul în probă {d.EvidenceId} · {d.Locator}");
        lines.Add("Unde: " + string.Join(" · ", where));
        lines.Add("Dovada:");
        string quote = row is null ? "" : LogAnalyzer.Dfir.Integrity.EvidenceQuote.From(row).Quote;
        lines.Add(quote.Length > 0 ? $"  {d.EvidenceId} · {d.Locator} · Citat: „{quote}”" : $"  {d.EvidenceId} · {d.Locator} · Valoare potrivită: „{LogAnalyzer.Dfir.Integrity.EvidenceQuote.Truncate(SecretMask.Apply(d.Match), 300)}”");
        lines.Add("Cum verificați:");
        var ev = new EvidenceRef(d.EvidenceId, d.Locator, d.Title, d.EvidenceSha256, quote, row is null ? "Necunoscut" : ts, "");
        var how = steps(ev).Take(2).ToList();
        int n = 0;
        foreach (var h in how) lines.Add($"  {++n}. {h.ToLine()}");
        string ruleName = d.Kind is LogAnalyzer.Dfir.Detection.DetectionKind.Ioc ? $"lista de indicatori (intrarea {d.RuleId})" : $"regula {d.RuleId} „{d.Title}” (versiunea {d.RuleVersion})";
        lines.Add($"  {++n}. Căutați {ruleName} după identificator în fișierul de reguli folosit (vezi Analysis/rules.json, SHA-256 {(d.RuleSha256.Length >= 12 ? d.RuleSha256[..12] : d.RuleSha256)}) și verificați că potrivirea din citat respectă condiția ei.");
        lines.Add("Ce NU dovedește:");
        lines.Add("  • " + RuleNotProven);
        if (m.Rule is { FalsePositives.Length: > 0 }) lines.Add("  • Rezultate fals pozitive cunoscute de regulă: " + m.Rule.FalsePositives);
        lines.Add("Grad de încredere: " + (level.Length > 0 ? $"nivelul regulii: {level}; " : d.Kind is LogAnalyzer.Dfir.Detection.DetectionKind.Ioc ? "indicator dintr-o listă IOC; " : "") + $"încredere {ConfidenceWord(d.Confidence)}.");
        return new MistakeBlock(d.RuleId + "|" + d.EvidenceId + "|" + d.Locator, lines);
    }

    /// <summary>The evidence says „Din sursă: …” where it stands alone; after „sursa orei:” or „Ora din:” the two words are not said again.</summary>
    private static string TimeOrigin(string source) => TimeSources.Ro(source.StartsWith("Din sursă: ", StringComparison.Ordinal) ? source["Din sursă: ".Length..] : source);

    /// <summary>True when the evidence says where its time comes from (not „Necunoscut”, not „fără oră”).</summary>
    private static bool HasTime(string source) =>
        source.Length > 0 && source != LogAnalyzer.Dfir.Integrity.EvidenceQuote.UnknownTimeSource && !TimeOrigin(source).StartsWith("fără oră", StringComparison.Ordinal);

    /// <summary>Only a Windows event log keeps its name after „canal:”. Every other channel is an internal name (RunKey, Artifact:…); the artifact is already told by its description.</summary>
    private static string ChannelText(string channel) =>
        channel is "Security" or "System" or "Application" or "Setup" or "ForwardedEvents" or "Windows PowerShell"
        || channel.StartsWith("Microsoft-", StringComparison.Ordinal) ? channel : "";

    private static string ConfidenceWord(Confidence c) => c switch { Confidence.High => "ridicată", Confidence.Medium => "medie", _ => "scăzută" };

    /// <summary>
    /// Everything the report says about one finding, printed once: the story, where, the evidence, how to check it by hand, what it does not prove, what to do.
    /// <paramref name="steps"/> gives the manual steps of one evidence reference; the caller keeps a command from being printed twice.
    /// </summary>
    /// <param name="fileOf">The name of the file behind an evidence number, for the place that is a line of a text file.</param>
    /// <param name="hasHour">Whether the record that the evidence points to has this hour; null for an evidence without a record in the timeline (a registry value).</param>
    public static MistakeBlock MistakeBlockOf(Finding f, TimeZoneInfo zone, Func<EvidenceRef, IReadOnlyList<string>> steps,
                                              IReadOnlyList<EvidenceRef>? evidence = null, int sameKind = 0, string? plain = null, Func<string, string?>? fileOf = null,
                                              Func<EvidenceRef, DateTimeOffset, bool?>? hasHour = null)
    {
        f = SecretMask.Of(f);
        var refs = evidence?.Select(SecretMask.Of).ToList() ?? f.SupportingEvidence;
        var lines = new List<string> { "Ce s-a întâmplat: " + (plain is null ? Plain(f) : SecretMask.Apply(plain)) + (sameKind > 0 ? $" (și {RoText.MoreOfSameKind(sameKind)}, în tabelul de mai jos)" : "") };
        lines.Add($"Pentru specialiști: {f.FindingId} · {RoText.StripVolumes(f.Title)}");
        lines.Add($"{RoLabels.Severity(f.Severity)} · {RoLabels.Classification(f.Classification)} · {RoLabels.Confidence(f.Confidence)} · {RoLabels.Category(f.Category)}{(f.MitreTechniqueId.Length > 0 ? " · MITRE " + f.MitreTechniqueId : "")} · tip: {RoLabels.Semantic(f.SemanticType)} · stare: {StateLabels.Romanian(f.Status)}");
        var first = refs.FirstOrDefault();
        // the source is that of the evidence with the hour written here, not of the first one in the list (review R19B, 4); a finding that has a time never says its source is unknown
        var timed = refs.Where(e => HasTime(e.TimeSource)).ToList();
        string Source(DateTimeOffset at) => (hasHour is null || timed.All(e => hasHour(e, at) is null) ? timed.FirstOrDefault() : timed.Find(e => hasHour(e, at) == true)) is { } of ? TimeOrigin(of.TimeSource) : "";
        string from = (f.FirstSeenUtc ?? f.LastSeenUtc) is { } first1 ? Source(first1) : "", to = (f.LastSeenUtc ?? f.FirstSeenUtc) is { } last1 ? Source(last1) : "";
        lines.Add(f.FirstSeenUtc is null && f.LastSeenUtc is null ? "Când: oră necunoscută"
            : $"Când: {Span(f.FirstSeenUtc, f.LastSeenUtc, zone)}" + (from.Length == 0 ? "" : to.Length == 0 || to == from ? $" · sursa orei: {from}" : $" · sursa orei de la început: {from}; a celei de la sfârșit: {to}"));
        var where = new List<string>();
        if (f.Host.Length > 0) where.Add("stația " + f.Host);
        if (f.User.Length > 0) where.Add("contul " + f.User);
        if (f.File.Length > 0) where.Add("fișierul " + f.File);
        if (f.Process.Length > 0) where.Add("procesul " + f.Process);
        if (f.Ip.Length > 0) where.Add("adresa " + f.Ip);
        if (first is not null) where.Add(Place(first.EvidenceId, first.Locator, fileOf?.Invoke(first.EvidenceId)) + (ChannelText(first.Channel) is { Length: > 0 } channel ? $" (canal: {channel})" : ""));
        lines.Add("Unde: " + (where.Count > 0 ? string.Join(" · ", where) : "nespecificat în date"));
        if (f.Description.Length > 0) lines.Add("Detalii: " + RoText.StripVolumes(f.Description));
        if (f.ClassificationReason.Length > 0) lines.Add("De ce: " + RoText.StripVolumes(f.ClassificationReason));
        if (f.Verification.State != StandardState.NotAssessed && f.Verification.Reason.Length > 0) lines.Add("Verificare: " + f.Verification.Reason);
        lines.Add("Dovada:");
        var how = new List<string>();
        foreach (var e in refs.Take(MaxEvidencePerFinding))
        {
            lines.Add($"  {e.EvidenceId} · {ShownLocator(e.Locator)} · Citat: " + (e.Quote.Length > 0 ? $"„{e.Quote}”" : LogAnalyzer.Dfir.Presentation.EvidenceLevels.QuoteUnavailable));
            var origin = TimeOrigin(e.TimeSource.Length > 0 ? e.TimeSource : LogAnalyzer.Dfir.Integrity.EvidenceQuote.UnknownTimeSource);
            var about = new List<string>();
            if (e.Description.Length > 0) about.Add(RoText.CleanPathsInText(e.Description));
            // no „Ora din:” for evidence of a finding that has no time at all
            if (origin != LogAnalyzer.Dfir.Integrity.EvidenceQuote.UnknownTimeSource) about.Add("Ora din: " + origin);
            if (ChannelText(e.Channel) is { Length: > 0 } c) about.Add("canal: " + c);
            if (about.Count > 0) lines.Add("    " + string.Join(" · ", about));
            how.AddRange(steps(e).Take(3));
        }
        if (refs.Count > MaxEvidencePerFinding) lines.Add($"  … încă {RoText.Count(refs.Count - MaxEvidencePerFinding, "referință", "referințe")} la elemente de probă (în Analysis/findings.json)");
        if (f.SupportingEvidence.Count == 0) lines.Add("  nicio dovadă atașată");
        AddHowToCheck(lines, how);
        lines.Add("Ce NU dovedește:");
        var (specific, omitted) = SpecificLimitations(f);
        var not = f.AlternativeExplanations.Select(a => "Explicație nevinovată posibilă: " + a)
            .Concat(f.MissingEvidence.Select(m => "Lipsește: " + m))
            .Concat(f.ContradictingEvidence.Select(c => "Contrazice: " + c))
            .Concat(specific.Select(l => "Limită: " + l))
            .Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.Ordinal).ToList();
        if (not.Count == 0) lines.Add("  " + NoAlternatives);
        foreach (var x in not) lines.Add("  • " + x);
        if (omitted > 0) lines.Add("  • " + OmittedLimits(omitted));
        lines.Add($"Grad de încredere: încredere {ConfidenceWord(f.Confidence)}; verificarea automată: {StateLabels.Romanian(f.Verification.State)}" +
                  (f.Verification.State == StandardState.NotAssessed ? " (nu s-a pronunțat)" : "") + ".");
        var todo = OwnerActions.For(f);
        var others = f.RecommendedNextSteps.Where(x => x != todo).Distinct(StringComparer.Ordinal).ToList();
        lines.Add("Ce faceți: " + todo + (others.Count > 0 ? " Apoi: " + string.Join(" ", others) : ""));
        return new MistakeBlock(f.FindingId, lines);
    }

    /// <summary>
    /// The card of a finding beyond <see cref="MistakesCap"/> (and of a condensed audience): shorter, never silent. It keeps what happened, severity, confidence
    /// and verification state, time, evidence and place, every contradiction, limit and missing piece, how to check it and what to do; only the quotes,
    /// the details, the reason and the innocent explanations are left to Analysis/findings.json.
    /// </summary>
    public static MistakeBlock ShortBlockOf(Finding f, TimeZoneInfo zone, Func<EvidenceRef, IReadOnlyList<string>> steps,
                                            IReadOnlyList<EvidenceRef>? evidence = null, int sameKind = 0, string? plain = null)
    {
        f = SecretMask.Of(f);
        var refs = evidence?.Select(SecretMask.Of).ToList() ?? f.SupportingEvidence;
        var lines = new List<string> { "Ce s-a întâmplat: " + (plain is null ? Plain(f) : SecretMask.Apply(plain)) + (sameKind > 0 ? $" (și {RoText.MoreOfSameKind(sameKind)}, în tabelul de mai jos)" : "") };
        lines.Add($"Pentru specialiști: {f.FindingId} · {RoText.StripVolumes(f.Title)}");
        lines.Add($"{RoLabels.Severity(f.Severity)} · {RoLabels.Classification(f.Classification)} · încredere {ConfidenceWord(f.Confidence)} · stare: {StateLabels.Romanian(f.Status)} · verificarea automată: {StateLabels.Romanian(f.Verification.State)}");
        lines.Add(f.FirstSeenUtc is null && f.LastSeenUtc is null ? "Când: oră necunoscută" : $"Când: {Span(f.FirstSeenUtc, f.LastSeenUtc, zone)}");
        var where = new List<string>();
        if (f.Host.Length > 0) where.Add("stația " + f.Host);
        if (f.User.Length > 0) where.Add("contul " + f.User);
        if (f.File.Length > 0) where.Add("fișierul " + f.File);
        lines.Add("Unde: " + (where.Count > 0 ? string.Join(" · ", where) : "nespecificat în date"));
        lines.Add("Dovada: " + (refs.Count == 0 ? "nicio dovadă atașată" : string.Join("; ", refs.Take(MaxEvidencePerFinding).Select(e => $"{e.EvidenceId} {ShownLocator(e.Locator)}"))
            + (refs.Count > MaxEvidencePerFinding ? $"; … încă {RoText.Count(refs.Count - MaxEvidencePerFinding, "referință", "referințe")} în Analysis/findings.json" : "")));
        var (specific, omitted) = SpecificLimitations(f);
        foreach (var x in f.ContradictingEvidence.Distinct(StringComparer.Ordinal)) lines.Add("  • Contrazice: " + x);
        foreach (var x in f.MissingEvidence.Distinct(StringComparer.Ordinal)) lines.Add("  • Lipsește: " + x);
        foreach (var x in specific) lines.Add("  • Limită: " + x);
        if (omitted > 0) lines.Add("  • " + OmittedLimits(omitted));
        AddHowToCheck(lines, refs.Take(1).SelectMany(e => steps(e).Take(3)).ToList());
        lines.Add("Ce faceți: " + OwnerActions.For(f));
        return new MistakeBlock(f.FindingId, lines);
    }

    /// <summary>"Cum verificați" from the steps of the references; the steps already printed at an earlier finding become one line saying where.</summary>
    private static void AddHowToCheck(List<string> lines, List<string> how)
    {
        lines.Add("Cum verificați:");
        var elsewhere = how.Where(x => x.StartsWith(ElsewherePrefix, StringComparison.Ordinal)).Select(x => x[ElsewherePrefix.Length..].Split('|')).ToList();
        how.RemoveAll(x => x.StartsWith(ElsewherePrefix, StringComparison.Ordinal));
        if (how.Count == 0 && elsewhere.Count == 0) lines.Add("  1. Cereți unui specialist să verifice constatarea în elementul de probă original.");
        for (int i = 0; i < how.Count; i++) lines.Add($"  {i + 1}. {how[i]}");
        if (elsewhere.Count > 0)
            lines.Add($"  {(how.Count > 0 ? "Ceilalți pași" : "Pașii")} pentru {string.Join(", ", elsewhere.Select(x => x[0]).Distinct())}: la {(elsewhere.Select(x => x[1]).Distinct().Count() == 1 ? "constatarea" : "constatările")} {string.Join(", ", elsewhere.Select(x => x[1]).Distinct())}.");
    }

    private static readonly Regex LineLocator = new(@"^(?:(?<file>.+):)?line=(?<n>\d+)$", RegexOptions.Compiled);

    /// <summary>„rândul 5 din ConsoleHost_history.txt (EV-000005)” for a line of a text file, never „line=5” (P3-21); any other place as <see cref="ShownLocator"/> prints it.</summary>
    internal static string Place(string evidenceId, string locator, string? file = null)
    {
        if (LineLocator.Match(locator) is not { Success: true } m) return $"locul în probă {ShownLocator(locator)}";
        var name = RoText.CleanPathsInText(m.Groups["file"].Success ? m.Groups["file"].Value : file ?? "");
        return $"rândul {m.Groups["n"].Value} din " + (name.Length > 0 ? $"{name} ({evidenceId})" : $"proba {evidenceId}");
    }

    /// <summary>A registry locator is the key and the value as they are written, with the readable name of a program that Windows keeps coded; only a file path is shortened for reading.</summary>
    public static string ShownLocator(string locator) => LogAnalyzer.Dfir.Presentation.ManualVerification.IsRegistryLocator(locator)
        ? LogAnalyzer.Dfir.Presentation.ManualVerification.WithDecodedName(locator) : RoText.CleanPathsInText(locator);

    public const int MaxEvidencePerFinding = 8;

    private const string ElsewherePrefix = "\u0001";
    /// <summary>Marks, among the manual steps of a reference, one already printed at another finding; <see cref="MistakeBlockOf"/> gathers these into one line.</summary>
    public static string StepElsewhere(string evidenceId, string findingId) => $"{ElsewherePrefix}{evidenceId}|{findingId}";

    public static string OmittedLimits(int n) => n == 1 ? "Încă o limită a citirii surselor: Analysis/parsers.json." : $"Încă {RoText.CountFem(n, "limită", "limite")} ale citirii surselor: Analysis/parsers.json.";

    /// <summary>One row of the table of findings of the same kind: what differs from the one printed in full, so nothing is lost by not repeating it.</summary>
    public sealed record MemberRow(string What, string Code, string When, string Who, string Evidence);

    public static MemberRow MemberRowOf(Finding lead, Finding m, TimeZoneInfo zone)
    {
        (lead, m) = (SecretMask.Of(lead), SecretMask.Of(m));
        var title = RoText.StripVolumes(m.Title);
        var what = new List<string>();
        if (m.Title != lead.Title) what.Add(title);   // the same title on every row says nothing
        void Differs(string label, string a, string b) { if (b.Length > 0 && b != a && !(what.Count > 0 && what[0].Contains(b, StringComparison.Ordinal))) what.Add($"{label} {b}"); }
        Differs("fișierul", lead.File, m.File);
        Differs("procesul", lead.Process, m.Process);
        Differs("adresa", lead.Ip, m.Ip);
        Differs("stația", lead.Host, m.Host);
        var quote = m.SupportingEvidence.FirstOrDefault()?.Quote ?? "";
        if (quote.Length > 0 && quote != lead.SupportingEvidence.FirstOrDefault()?.Quote) what.Add($"citat: „{LogAnalyzer.Dfir.Integrity.EvidenceQuote.Truncate(quote, 160)}”");
        if (m.Status != lead.Status) what.Add("stare: " + StateLabels.Romanian(m.Status));
        if (m.Verification.State != lead.Verification.State) what.Add("verificare automată: " + StateLabels.Romanian(m.Verification.State));
        if (m.Confidence != lead.Confidence) what.Add(RoLabels.Confidence(m.Confidence));
        // whatever limits or contradicts this member and not the printed one stays beside it
        what.AddRange(m.AlternativeExplanations.Except(lead.AlternativeExplanations).Select(x => "explicație nevinovată posibilă: " + x));
        what.AddRange(m.MissingEvidence.Except(lead.MissingEvidence).Select(x => "lipsește: " + x));
        what.AddRange(m.ContradictingEvidence.Except(lead.ContradictingEvidence).Select(x => "contrazice: " + x));
        what.AddRange(SpecificLimitations(m).Specific.Except(SpecificLimitations(lead).Specific).Select(x => "limită: " + x));
        return new MemberRow(what.Count > 0 ? string.Join(" · ", what) : "aceleași date, alt loc în probe", m.FindingId, Span(m.FirstSeenUtc, m.LastSeenUtc, zone), m.User.Length > 0 ? m.User : "—",
            string.Join("; ", m.SupportingEvidence.Select(e => $"{e.EvidenceId} {e.Locator}").Distinct(StringComparer.Ordinal)));
    }

    // ---- The short list for the person responsible and the "Cum verificați" checklist (planner #14 E1) ----

    public const string OwnerSummaryHeading = "Pe scurt, pentru responsabilul stației";
    public const string ChecklistHeading = "Listă de verificare (Cum verificați)";
    public const int OwnerSummaryCap = 15;
    /// <summary>Stands for the drawn square in the text the tests read; no font character is printed.</summary>
    public const string ChecklistBox = "☐";
    public const string OwnerSummaryRule = "Toate greșelile de gravitate medie sau mai mare, câte o linie, cu ce faceți; lista cu pașii de verificare este în ultima anexă a raportului.";

    /// <summary>The owner's list: the grouped mistakes of medium severity or higher, in the order of <see cref="GroupFindings"/> (severity, then first time seen).</summary>
    public static List<FindingGroup> OwnerGroups(IEnumerable<Finding> mistakes) => GroupFindings(mistakes.Where(f => f.Severity >= Severity.Medium));

    private static string SeverityWord(Severity s) => RoText.Capitalize(RoLabels.Severity(s).ToLowerInvariant());

    private static string ShortTitle(FindingGroup g) =>
        RoText.StripVolumes(SecretMask.Apply(g.Lead.Title)) + (g.Members.Count > 1 ? $" (și {RoText.MoreOfSameKind(g.Members.Count - 1)})" : "");

    public const string SettingsBlockHeading = "Setări de corectat";
    public const string TracesBlockHeading = "Urme de investigat";

    /// <summary>One block of the owner's summary: its heading with the total number of groups of that kind, and the lines shown (within the overall cap).</summary>
    public sealed record OwnerSummaryBlock(string Heading, int Total, IReadOnlyList<string> Lines)
    {
        public string HeadingWithCount => $"{Heading} ({Total})";
    }

    /// <summary>
    /// A configuration finding that belongs to what happened: a step of a chain or told together with a grave finding, or about the program of one. „Setări de corectat” would ask the reader to erase
    /// it before anybody looked at it (T10-25).
    /// </summary>
    private static bool TiedToGrave(Finding f, IReadOnlyCollection<Finding> all) => all.Any(g => g.FindingId != f.FindingId && g.Severity >= Severity.High
        && (g.RelatedFindingIds.Contains(f.FindingId) || f.RelatedFindingIds.Contains(g.FindingId)
            || f.Process.Length > 0 && g.SemanticType != SemanticType.Configuration && WinPath.GetFileName(g.Process).Equals(WinPath.GetFileName(f.Process), StringComparison.OrdinalIgnoreCase)));

    /// <summary>The owner's summary split in two (G5): "Setări de corectat" (configuration findings, <see cref="SemanticType.Configuration"/>, that no grave finding is tied to) and "Urme de investigat"
    /// (everything else), each in the order of <see cref="GroupFindings"/> (severity, then first time seen). The first <see cref="OwnerSummaryCap"/> groups overall are
    /// shown; <c>More</c> is the "… și încă N" line when there are more. An empty block is left out.</summary>
    public static (List<OwnerSummaryBlock> Blocks, string? More) OwnerSummary(IReadOnlyList<FindingGroup> groups, IReadOnlySet<string>? namedAbove = null, IReadOnlyCollection<Finding>? findings = null)
    {
        var all = findings ?? [.. groups.SelectMany(g => g.Members)];
        bool IsSetting(FindingGroup g) => g.Lead.SemanticType == SemanticType.Configuration && !g.Members.Any(m => TiedToGrave(m, all));
        var shown = groups.Take(OwnerSummaryCap).ToList();
        var blocks = new List<OwnerSummaryBlock>();
        foreach (var (heading, setting) in new[] { (SettingsBlockHeading, true), (TracesBlockHeading, false) })
        {
            int total = groups.Count(g => IsSetting(g) == setting);
            if (total == 0) continue;
            blocks.Add(new OwnerSummaryBlock(heading, total, shown.Where(g => IsSetting(g) == setting).Select(g => OwnerSummaryLine(g, namedAbove)).ToList()));
        }
        string? more = groups.Count > OwnerSummaryCap ? $"… și încă {groups.Count - OwnerSummaryCap} în secțiunea {MistakesHeading}" : null;
        return (blocks, more);
    }

    /// <summary>"gravitate · titlu → Ce faceți: propoziție"; a finding already told by name under "Ce este grav" is referred to by its code, not told again.</summary>
    public static string OwnerSummaryLine(FindingGroup g, IReadOnlySet<string>? namedAbove = null) =>
        $"{SeverityWord(g.Lead.Severity)} · {(namedAbove?.Contains(g.Lead.FindingId) == true ? g.Lead.FindingId + " (descrisă mai sus)" : ShortTitle(g))} → Ce faceți: {OwnerActions.For(g.Lead)}";

    /// <summary>The summary flattened, block headings included: at most <see cref="OwnerSummaryCap"/> finding lines and then how many more the "Greșeli găsite" section holds.</summary>
    public static List<string> OwnerSummaryLines(IReadOnlyList<FindingGroup> groups)
    {
        var (blocks, more) = OwnerSummary(groups);
        var l = new List<string>();
        foreach (var b in blocks) { l.Add(b.HeadingWithCount); l.AddRange(b.Lines); }
        if (more is not null) l.Add(more);
        return l;
    }

    /// <summary>The grave findings that the list leaves out, and why: a chain has no steps of its own (P3-20). Empty when there is no chain.</summary>
    public static string ChecklistWithout(IReadOnlyList<Finding> chains) => chains.Count == 0 ? ""
        : $"{Numbers(chains.Select(c => c.FindingId))} ({(chains.Count == 1 ? "lanțul" : "lanțurile")}) nu {(chains.Count == 1 ? "are" : "au")} pași proprii: se verifică prin constatările pe care le leagă.";

    /// <summary>The line filled in by hand by whoever registers the report.</summary>
    public const string RegisterLine = "Nr. de înregistrare ________________ · Exemplarul ______ · Întocmit de ______________________________ (semnătura)";

    /// <summary>One row of the printed checklist per group: what to tick and where its steps are (the steps are printed once, at the finding).</summary>
    public sealed record ChecklistRow(string Title, string FindingId);

    public static List<ChecklistRow> ChecklistRows(IReadOnlyList<FindingGroup> groups) =>
        groups.Select(g => new ChecklistRow($"{SeverityWord(g.Lead.Severity)} · {ShortTitle(g)}", g.Lead.FindingId)).ToList();

    // ---- First-page summary ----

    private static bool Solid(Finding f) => f.Verification.State is StandardState.Verified or StandardState.Supported;

    public const string CanProveText = "Poate arăta ce urme există în elementele de probă colectate, de unde provin (cu amprenta fiecărui element) și cât de sigură este fiecare constatare.";
    public const string CannotProveText = "Nu poate dovedi intenția sau persoana care a acționat și nu spune nimic despre ce nu a fost colectat. Absența unei constatări nu înseamnă că sistemul este curat. " +
        "Verificarea din raport este automată (făcută de un alt modul al aplicației), nu externă. Nu este un raport de constatare tehnico-științifică și nici un raport de expertiză: " +
        "acestea se întocmesc de un specialist sau un expert numit (art. 172 din Codul de procedură penală) și pot folosi acest raport doar ca material de lucru.";

    public const string SupportedWords = "susținută de probele verificate";
    public const string MatchIsAClue = "o potrivire este un indiciu de verificat, nu o constatare";
    private const int MaxGrave = 5, MaxGapsNamed = 5, MaxGapReason = 130, MaxNotBrought = 6;

    /// <summary>The high-level rules that matched (see <see cref="RuleMistakes"/>), said as what they are.</summary>
    private static string RuleSentence(int rules) =>
        $"{RoText.CountFem(rules, "regulă de detecție cu nivel ridicat sau critic s-a potrivit", "reguli de detecție cu nivel ridicat sau critic s-au potrivit")}; {MatchIsAClue}";

    /// <summary>A missing source on page 1: its name and what is not known without it. The state of a registry key says nothing to the reader; it stays in the section of the missing sources.</summary>
    private static string GapShort(EvidenceGap g)
    {
        var reason = RoText.CleanPathsInText(g.Reason).Trim();
        // what was not brought is told by name: the list is the news
        if (g.Artifact == IncomingEvidence.NotBroughtArtifact && reason.IndexOf(": ", StringComparison.Ordinal) is > 0 and var list)
        {
            var sources = reason[(list + 2)..].TrimEnd('.').Split("; ").Select(LowerFirst).ToList();
            return "nu au fost aduse: " + string.Join(", ", sources.Take(MaxNotBrought)) + (sources.Count > MaxNotBrought ? $" și încă {sources.Count - MaxNotBrought}" : "");
        }
        int dot = reason.IndexOf(". ", StringComparison.Ordinal);
        if (dot > 0) reason = reason[..dot];
        var words = g.Artifact switch
        {
            "BAM" => "nu se știe din ea ce programe a pornit fiecare cont",
            "ShimCache" => "nu se știe din ea ce programe au fost pe stație",
            _ => RegistryState.IsMatch(reason) ? InvestigationReportPdfShort.PlainOrEmpty(RoText.CleanPathsInText(g.Impact)) : "",
        };
        var said = AtWord((words.Length > 0 ? LowerFirst(words) : reason).TrimEnd('.'), MaxGapReason);
        var name = LogAnalyzer.Dfir.Language.SourceNames.Of(RoText.CleanPathsInText(g.Artifact));
        return said.Length > 0 ? $"{name} — {said}" : name;
    }

    private static readonly Regex RegistryState = new(@"\b(?:hive|cheia|valoarea)\b", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>At most <paramref name="max"/> characters, cut between two words.</summary>
    private static string AtWord(string s, int max)
    {
        if (s.Length <= max) return s;
        int cut = s.LastIndexOf(' ', max - 1);
        return cut < max / 2 ? LogAnalyzer.Dfir.Integrity.EvidenceQuote.Truncate(s, max) : s[..cut].TrimEnd(',', ';', ':', '(', ' ') + "…";
    }

    /// <summary>
    /// How the analysis behind these results ended, when it did not come to its end (stopped, failed, refused, never made, not known): the first words of page 1. Empty after an analysis that
    /// ended, also in part, and for a result that says nothing about itself.
    /// </summary>
    public static string NotFinished(InvestigationResult r)
    {
        var reason = RoText.CleanPathsInText(r.StateReason).Replace(OlderFindings, "", StringComparison.Ordinal).Trim().TrimEnd('.', ' ');
        return r.State switch
        {
            OperationState.Completed or OperationState.Partial => "",
            OperationState.NotStarted when reason.Length == 0 => "",
            OperationState.NotStarted when reason.Contains("necunoscută", StringComparison.Ordinal) => "Nu se știe dacă analiza s-a încheiat: "
                + (reason.Contains("lipsește", StringComparison.Ordinal) ? "din caz lipsește fișierul run_state.json." : "fișierul run_state.json nu este cel scris de analiza acestui caz."),
            OperationState.NotStarted => "Analiza nu a fost făcută pentru acest caz.",
            // the reason of a run cut short says it whole, with the hour; an analysis whose findings are gone from the case did end
            _ when reason.Contains("nu s-a încheiat", StringComparison.Ordinal) || reason.StartsWith("Constatările ultimei analize", StringComparison.Ordinal) => reason + ".",
            OperationState.Cancelled => "Analiza nu s-a încheiat: a fost oprită de operator.",
            OperationState.Blocked => $"Analiza nu s-a putut face: {LowerFirst(reason)}.",
            _ => reason.Length == 0 ? "Analiza nu s-a încheiat." : $"Analiza nu s-a încheiat: {LowerFirst(reason)}.",
        };
    }

    /// <summary>The words with which the loader of the case says that the run cut short left the findings of the one before it.</summary>
    private const string OlderFindings = "Constatările arătate sunt ale analizei dinainte";

    /// <summary>Said in the place of „nicio sursă lipsă” when the analysis did not end: what it had not read yet is in no list.</summary>
    public const string GapsNotWhole = "Lista surselor lipsă poate să nu fie completă: ce nu a apucat analiza să citească nu apare nicăieri în raport.";

    private static string LowerFirst(string s) => s.Length < 2 || char.IsUpper(s[1]) ? s : char.ToLowerInvariant(s[0]) + s[1..];

    public static ReportSummary Summarize(InvestigationResult r, ReportIntegrity.Result integrity, TimeZoneInfo? zone = null, Func<string, string?>? accountOfSid = null)
    {
        zone ??= CaseZone(r.Case.Info).Zone;
        var all = r.Findings.ToList();
        // what the reviewer rejected as „fals pozitiv” is neither grave nor to be investigated: it is counted and told apart, with the decision (tester T17-2)
        var rejected = ClosureSection.Rejected(r.Case, all);
        var grave = all.Where(f => f.Severity >= Severity.High && !rejected.ContainsKey(f.FindingId)).ToList();
        var rejectedF = all.Where(f => f.Severity >= Severity.High && rejected.ContainsKey(f.FindingId)).OrderByDescending(f => f.Severity).ThenBy(f => f.FirstSeenUtc ?? f.LastSeenUtc ?? DateTimeOffset.MaxValue).ToList();
        var graveF = grave.Where(f => f.RuleId != "INCIDENT-CHAIN").ToList();
        int h = grave.Count;
        int contradicted = all.Count(f => f.Verification.State is StandardState.Contradicted or StandardState.Rejected);
        int Conf(Severity s) => grave.Count(f => f.Severity == s && Solid(f));
        int Ind(Severity s) => grave.Count(f => f.Severity == s && !Solid(f));
        // a case whose only result is a rule match is not "nothing found" (the rule's level decides, never the engine's confidence in the match)
        int rules = RuleMistakes(r.Detections, r.RulesUsed).Select(m => m.Hit.RuleId).Distinct(StringComparer.Ordinal).Count();

        var unfinished = NotFinished(r);
        string verdict;
        if (!integrity.AllIntact) verdict = "Rezultatele nu pot fi folosite ca probă: " + integrity.Banner;
        else if (all.Count == 0 && rules == 0) verdict = unfinished.Length > 0 ? "Că nu există constatări nu spune nimic despre stație: nu se poate trage nicio concluzie."
            : UnreadEvidence.Verdict(r.Gaps) ?? "Nu s-a constatat nimic în sursele analizate. Aceasta nu dovedește că sistemul este curat: vezi ce nu s-a putut verifica.";
        else if (h == 0)
        {
            var none = "niciuna de severitate ridicată sau critică" + (rejectedF.Count == 0 ? "" : $" în afară de {ClosureSection.RejectedCount(rejectedF.Count)}");
            verdict = unfinished.Length > 0 ? $"{RoText.Capitalize(RoText.CountFem(all.Count, "constatare", "constatări"))}, {none}, dar până nu se încheie o analiză nu se poate trage o concluzie."
                : $"Nu s-a stabilit o compromitere: {RoText.Count(all.Count, "constatare", "constatări")}, {none}.";
        }
        else
        {
            int conf = grave.Count(Solid), ind = h - conf;
            verdict = $"Există {RoText.CountFem(h, "constatare", "constatări")} de severitate ridicată sau critică: {RoText.Pronoun(conf, SupportedWords, "susținute de probele verificate")} și {RoText.Pronoun(ind, "doar indicativă", "doar indicative")} (de confirmat). " +
                      (rejectedF.Count == 0 ? "" : $"Încă {ClosureSection.RejectedAre(rejectedF.Count)}. ") +
                      "Un indiciu nu stabilește singur o compromitere.";
        }
        // the results of a run cut short, or the ones of the run before it, are never told as the conclusion of a whole analysis
        if (unfinished.Length > 0) verdict = unfinished + (all.Count == 0 && rules == 0 ? " " : r.StateReason.Contains(OlderFindings, StringComparison.Ordinal) ? $" {OlderFindings}. "
            : " Ce urmează este ce s-a găsit până atunci sau la analiza dinainte. ") + verdict;
        if (rules > 0) verdict += $" {RoText.Capitalize(RuleSentence(rules))}.";
        if (contradicted > 0) verdict += $" {RoText.Capitalize(RoText.CountFem(contradicted, "constatare", "constatări"))} {(contradicted == 1 ? "este contrazisă" : "sunt contrazise")} de alte probe.";

        // the gravest and surest are chosen, then told in the order in which they happened; a chain is told by name only when nothing else is
        var told = (graveF.Count > 0 ? graveF : grave).OrderByDescending(f => f.Severity).ThenByDescending(Solid).GroupBy(f => f.Title).Select(g => g.First())
            .Take(MaxGrave).OrderBy(f => f.FirstSeenUtc ?? f.LastSeenUtc ?? DateTimeOffset.MaxValue).ToList();
        var serious = new List<string>();
        if (DeclaredIsolation.Doubt(r.Case.Info, r.Timeline) is { Length: > 0 } doubt) serious.Add(doubt);
        // when all the grave ones are supported the verdict above says it once: repeated at each, the words push the end of the conclusion to the next page
        bool allSupported = grave.All(Solid);
        foreach (var f in told)
            serious.Add($"{Plain(f, zone, accountOfSid)} ({RoLabels.Severity(f.Severity).ToLowerInvariant()}{(allSupported ? "" : Solid(f) ? ", " + SupportedWords : f.Verification.State is StandardState.Contradicted or StandardState.Rejected ? ", contrazisă de alte probe" : ", doar indicativă")}; {f.FindingId})");
        var named = told.Select(f => f.FindingId).ToList();
        var more = GraveLeftOut(grave, told);
        var notGrave = rejectedF.Take(MaxGrave).Select(f => $"{Plain(f, zone, accountOfSid)} ({ClosureSection.RejectedWords(rejected[f.FindingId])}; {f.FindingId})").ToList();
        if (rejectedF.Count > MaxGrave) notGrave.Add($"Și încă {rejectedF.Count - MaxGrave}, în secțiunile de mai jos: {string.Join(", ", rejectedF.Skip(MaxGrave).Select(f => f.FindingId))}.");
        if (rules > 0) serious.Add(RoText.Capitalize(RuleSentence(rules)) + ".");
        // which traces, not only how many checks found one (P3-18)
        var traces = r.AntiForensics.Where(a => a.Result == AntiForensicResult.Detected).OrderBy(a => a.Id, StringComparer.Ordinal).Select(InvestigationReportPdfShort.CheckName).ToList();
        if (traces.Count > 0) serious.Add($"{RoText.Capitalize(RoText.CountFem(traces.Count, "urmă poate", "urme pot"))} arăta ascundere sau ștergere: {string.Join("; ", traces)}. {(traces.Count == 1 ? "Nu dovedește" : "Niciuna nu dovedește")} singură intenția.");

        var notChecked = new List<string>();
        var gaps = r.Gaps.Where(g => g.Status != EvidenceStatus.Success).GroupBy(g => g.Artifact, StringComparer.Ordinal).Select(g => g.First())
            .OrderByDescending(g => g.Artifact == ProfileUnread.Artifact).ToList();   // an unread profile is said by name on page 1, never behind „și încă N”
        if (gaps.Count > 0)
            notChecked.Add($"{RoText.Count(gaps.Count, "sursă lipsă sau incompletă", "surse lipsă sau incomplete")}: " + string.Join("; ", gaps.Take(MaxGapsNamed).Select(GapShort))
                           + (gaps.Count > MaxGapsNamed ? $"; și încă {gaps.Count - MaxGapsNamed} (toate în secțiunea „Surse lipsă sau incomplete”)" : "") + ".");
        int undetermined = r.AntiForensics.Count(a => a.Result == AntiForensicResult.Undetermined);
        if (undetermined > 0) notChecked.Add($"{RoText.Capitalize(RoText.CountFem(undetermined, "verificare", "verificări"))} de ascundere a urmelor {(undetermined == 1 ? "este nedeterminată" : "sunt nedeterminate")} (sursa lipsește sau nu a putut fi citită).");
        if (r.DetectionsNotKept.Length > 0) notChecked.Add(r.DetectionsNotKept);
        if (r.AntiForensicsNotKept.Length > 0) notChecked.Add(r.AntiForensicsNotKept);
        if (DeclaredIsolation.NotKnown(r.Case.Info, r.Timeline) is { Length: > 0 } notKnown) notChecked.Add(notKnown);
        if (integrity.HasNotices) notChecked.Add("Unele elemente de probă sunt goale sau de format neașteptat și nu au fost interpretate.");
        if (unfinished.Length > 0) notChecked.Insert(0, GapsNotWhole);
        if (notChecked.Count == 0) notChecked.Add("Nicio sursă lipsă raportată pentru această analiză.");

        string meaning = !integrity.AllIntact
            ? "Nu folosiți constatările ca probă până nu sunt reachiziționate elementele de probă modificate sau lipsă."
            : h > 0
                ? "Constatările grave trebuie verificate de personalul de IT sau de securitate înainte de orice concluzie sau măsură. Până atunci nu reporniți, nu curățați și nu reinstalați stația, ca să nu se piardă urme."
                : rules > 0
                    ? "Potrivirile de reguli trebuie verificate de personalul de IT sau de securitate înainte de orice concluzie sau măsură. Până atunci nu curățați și nu reinstalați stația, ca să nu se piardă urme."
                    : unfinished.Length > 0 ? "Nu trageți încă nicio concluzie despre stație: analiza trebuie dusă până la capăt. Până atunci nu curățați și nu reinstalați stația, ca să nu se piardă urme."
                    : UnreadEvidence.Meaning(r.Gaps) ?? "Pe baza surselor analizate nu este nevoie de o acțiune urgentă. Lipsa constatărilor nu dovedește lipsa activității, iar sursele lipsă limitează concluzia.";

        var steps = new List<string>();
        if (!integrity.AllIntact) steps.Add("Reachiziționați din sursa originală elementele de probă modificate sau lipsă și reluați analiza.");
        if (unfinished.Length > 0) steps.Add("Porniți din nou analiza, lăsați-o să se încheie, apoi faceți raportul din nou.");
        // each step says which findings it is about
        foreach (var s in grave.OrderByDescending(f => f.Severity).ThenByDescending(Solid)
                     .SelectMany(f => f.RecommendedNextSteps.Select(step => (Step: step, f.FindingId))).GroupBy(x => x.Step, x => x.FindingId, StringComparer.Ordinal).Take(5))
            steps.Add($"{s.Key} ({string.Join(", ", s.Distinct().Take(6))}{(s.Distinct().Count() > 6 ? $" și încă {s.Distinct().Count() - 6}" : "")})");
        if (rules > 0) steps.Add($"Verificați potrivirile de reguli din secțiunea „{MistakesHeading}”, cu pașii de la fiecare.");
        if (gaps.Count > 0) steps.Add("Completați sursele lipsă sau incomplete (secțiunea „Surse lipsă sau incomplete”) și reluați analiza.");
        if (h > 0 || rules > 0) steps.Add("Hotărâți măsurile (izolare, schimbarea parolelor, sesizare) doar după ce un specialist a verificat constatările.");
        if (steps.Count == 0) steps.Add("Nicio acțiune urgentă; păstrați cazul și lanțul de custodie.");

        var deleted = r.DeletedFiles ?? Deletions.Of(r.Timeline);
        return new ReportSummary(RoText.FixSentences(verdict), serious, notChecked, meaning, steps, CanProveText, CannotProveText,
            Conf(Severity.Critical), Ind(Severity.Critical), Conf(Severity.High), Ind(Severity.High)) { NamedFindings = named, SeriousMore = more, Rejected = notGrave,
            DataLeft = DataLeft(all.Where(f => !rejected.ContainsKey(f.FindingId)), zone, r.Timeline, accountOfSid),
            Deleted = DeletionsText.Lines(deleted, all, zone, accountOfSid, r.Identity?.Sessions), DeletedShort = DeletionsText.Lines(deleted, all, zone, accountOfSid, r.Identity?.Sessions, brief: true) };
    }

    private static readonly string[] Ordinals = ["", "", "A doua", "A treia", "A patra", "A cincea", "A șasea"];

    /// <summary>The grave findings that are counted but not told by name: the number announced and the number shown must add up. Empty when all are told.</summary>
    public static string GraveLeftOut(IReadOnlyList<Finding> grave, IReadOnlyList<Finding> told)
    {
        var left = grave.Where(f => !told.Contains(f)).ToList();
        if (left.Count == 0) return "";
        var chains = left.Where(f => f.RuleId == "INCIDENT-CHAIN").ToList();
        if (left.Count == 1 && chains.Count == 1 && grave.Count < Ordinals.Length)
            return $"{Ordinals[grave.Count]} constatare gravă, {chains[0].FindingId}, leagă între ele {(told.All(f => chains[0].RelatedFindingIds.Contains(f.FindingId)) ? "constatările de mai sus" : "mai multe constatări")}: arată că s-au petrecut una după alta.";
        int same = left.Count(f => f.RuleId != "INCIDENT-CHAIN" && told.Any(t => t.Title == f.Title)), other = left.Count - chains.Count - same;
        var parts = new List<string>();
        if (chains.Count == 1) parts.Add($"una care leagă între ele constatări petrecute una după alta ({chains[0].FindingId})");
        if (chains.Count > 1) parts.Add($"{chains.Count} care leagă între ele constatări petrecute una după alta ({string.Join(", ", chains.Take(3).Select(c => c.FindingId))}{(chains.Count > 3 ? $" și încă {chains.Count - 3}" : "")})");
        if (same > 0) parts.Add($"{same} la fel cu cele de aici, în alt loc");
        if (other > 0) parts.Add($"{other} de alt fel");
        return $"Din cele {grave.Count} constatări grave, aici sunt {told.Count}. {(left.Count == 1 ? "Cealaltă este" : $"Celelalte {left.Count} sunt")} în secțiunile de mai jos: {(parts.Count == 1 ? parts[0] : string.Join(", ", parts.Take(parts.Count - 1)) + " și " + parts[^1])}.";
    }

    public const string RejectedHeading = "Respinse de revizor ca fals pozitive (nu sunt numărate la cele grave)";

    public const string DataLeftHeading = "Au plecat date?";
    private const int MaxOutside = 3;

    private static List<Finding> Copies(IEnumerable<Finding> findings) =>
        findings.Where(f => f.RuleId == Wp14Rules.CopyOutRule && f.Severity > Severity.Info && f.Verification.State is not (StandardState.Contradicted or StandardState.Rejected))
            .OrderByDescending(f => f.Confidence).ThenBy(f => f.FirstSeenUtc ?? DateTimeOffset.MaxValue).ToList();

    /// <summary>
    /// The answer to „au plecat date?” that the case gives: the commands that copy or pack onto a medium (when, onto what, and that the command does not show its result; findings about a drive
    /// the case does not know are not told here) and the allowed connections to addresses outside the station's networks. Empty when the case has neither.
    /// </summary>
    public static IReadOnlyList<string> DataLeft(IEnumerable<Finding> findings, TimeZoneInfo zone, IReadOnlyList<TimelineEvent>? timeline = null, Func<string, string?>? accountOfSid = null)
    {
        var all = findings.ToList();
        var copies = Copies(all);
        // the sentence of the finding, not its title: „comandă de arhivare pe un suport amovibil: E:\x.zip” says nothing to a reader who is not a specialist (P3-11)
        var lines = copies.Take(3).Select(f => $"{(f.Confidence == Confidence.High ? "Posibil" : "Posibil, dar nesigur")}: {LowerFirst(Plain(f, zone, accountOfSid).TrimEnd('.'))}{(f.FirstSeenUtc is null ? ", la o oră care nu este înregistrată" : "")} ({f.FindingId}).").ToList();
        if (copies.Count > 3) lines.Add($"Încă {RoText.CountFem(copies.Count - 3, "constatare de acest fel", "constatări de acest fel")}, în secțiunile de mai jos.");
        if (copies.Count > 0) lines.Add("Probele arată comanda, nu rezultatul ei: ce a ajuns pe suport se vede doar pe suport.");
        if (timeline is not null) lines.AddRange(OutsideLines(timeline, all, zone));
        return lines;
    }

    /// <summary>The allowed connections to addresses outside the station's networks: how many, where, when, the program when a log names it, and what else in the case has the address.</summary>
    private static List<string> OutsideLines(IReadOnlyList<TimelineEvent> timeline, IReadOnlyList<Finding> findings, TimeZoneInfo zone)
    {
        var lines = new List<string>();
        var all = OutsideConnections.Of(timeline);
        if (all.Count > 0)
        {
            var also = AlsoNamed(timeline, findings);
            // an address that something else in the case names is told before a busier one
            var told = all.OrderBy(a => also.ContainsKey(a.Ip) ? 0 : 1).ToList();
            foreach (var a in told.Take(MaxOutside))
            {
                var ports = a.Ports.Count == 0 ? "" : a.Ports.Count == 1 ? $", portul {a.Ports[0]}" : a.Ports.Count <= 3 ? $", porturile {string.Join(", ", a.Ports)}" : $", pe {RoText.Count(a.Ports.Count, "port", "porturi")}";
                var program = a.Programs.Count switch
                {
                    0 => a.Count == 1 ? "programul care a deschis-o nu este cunoscut" : "programul care le-a deschis nu este cunoscut",
                    1 => $"programul: {a.Programs[0]}",
                    _ => $"programele: {string.Join(", ", a.Programs.Take(3))}{(a.Programs.Count > 3 ? $" și încă {a.Programs.Count - 3}" : "")}",
                };
                lines.Add($"{RoText.Capitalize(RoText.CountFem(a.Count, "conexiune permisă", "conexiuni permise"))} din stație către {a.Ip}{ports}, {CaseClock.Between(a.First, a.Last, zone)} "
                        + $"({string.Join(", ", a.Logs)}, {string.Join(", ", a.Evidence.Take(3))}); {program}{(also.TryGetValue(a.Ip, out var where) ? "; " + where : "")}.");
            }
            if (told.Count > MaxOutside)
                lines.Add($"Încă {RoText.CountFem(told.Count - MaxOutside, "adresă din afara rețelei stației", "adrese din afara rețelei stației")}, cu {RoText.CountFem(told.Skip(MaxOutside).Sum(a => a.Count), "conexiune permisă", "conexiuni permise")}, în cronologia cazului.");
            lines.Add($"Nu se știe ce s-a trimis prin {(all.Sum(a => a.Count) == 1 ? "ea" : "ele")}: jurnalele păstrează adresa și ora conexiunii, nu conținutul.");
        }
        if (Srum(timeline, zone) is { Length: > 0 } srum) lines.Add(srum);
        // timeline.csv keeps no fields: a case that is only reopened would tell less than on the day of the analysis, and say nothing about it
        if (OutsideConnections.LostText(timeline) is { Length: > 0 } lost) lines.Add(lost);
        return lines;
    }

    /// <summary>What Windows measured per program (SRUM): how much was sent, never where.</summary>
    private static string Srum(IReadOnlyList<TimelineEvent> timeline, TimeZoneInfo zone)
    {
        var rows = timeline.Where(e => e.Source == "SRUM" && e.Fields.ContainsKey("BytesSent"))
            .Select(e => (Event: e, Sent: long.TryParse(e.Fields["BytesSent"], out var n) ? n : 0)).Where(x => x.Sent > 0).ToList();
        if (rows.Count == 0) return "";
        static string Size(long b) => LogAnalyzer.Dfir.Devices.DeviceText.BinaryBytes(b).Replace('.', ',');
        var most = rows.GroupBy(x => x.Event.Process, StringComparer.OrdinalIgnoreCase).Select(g => (Program: g.Key, Sent: g.Sum(x => x.Sent))).OrderByDescending(g => g.Sent).First();
        return $"Windows a măsurat cât au trimis programele prin rețea (SRUM, {rows[0].Event.EvidenceId}): {Size(rows.Sum(x => x.Sent))}, {CaseClock.Between(rows.Min(x => x.Event.Time.Utc), rows.Max(x => x.Event.Time.Utc), zone)}, "
             + $"cel mai mult „{most.Program}” ({Size(most.Sent)}). Măsurătoarea nu spune către ce adresă: poate fi și trafic în rețeaua internă.";
    }

    private static readonly Regex AddressRx = new(@"(?<![0-9A-Fa-f.:])(?:\d{1,3}(?:\.\d{1,3}){3}(?!\.?\d)|[0-9A-Fa-f]{0,4}(?::[0-9A-Fa-f]{0,4}){2,7})", RegexOptions.CultureInvariant, LogAnalyzer.Dfir.RegexDefaults.RuleMatchTimeout);

    /// <summary>The addresses named by the hosts file or by a finding, with where: „adresa este scrisă și în fișierul hosts, la numele „x” (F-0005)”.</summary>
    private static Dictionary<string, string> AlsoNamed(IReadOnlyList<TimelineEvent> timeline, IReadOnlyList<Finding> findings)
    {
        static IEnumerable<string> In(string text) => AddressRx.Matches(text).Select(m => System.Net.IPAddress.TryParse(m.Value, out var a) ? (a.IsIPv4MappedToIPv6 ? a.MapToIPv4() : a).ToString() : "").Where(a => a.Length > 0);
        var byFinding = findings.SelectMany(f => In($"{f.Ip} {f.Title} {f.Description}").Distinct().Select(ip => (Ip: ip, f.FindingId))).ToLookup(x => x.Ip, x => x.FindingId);
        var hosts = timeline.Where(e => e.Source == LogAnalyzer.Dfir.Network.HostsFileParser.EventSource).SelectMany(e => In(e.Summary).Take(1).Select(ip => (Ip: ip, Name: e.Dns))).ToLookup(x => x.Ip, x => x.Name);
        var o = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var ip in byFinding.Select(g => g.Key).Concat(hosts.Select(g => g.Key)).Distinct())
        {
            var ids = byFinding[ip].Distinct().ToList();
            var at = ids.Count == 0 ? "" : string.Join(", ", ids.Take(4)) + (ids.Count > 4 ? $" și încă {ids.Count - 4}" : "");
            o[ip] = hosts[ip].FirstOrDefault(n => n.Length > 0) is { } name ? $"adresa este scrisă și în fișierul hosts, la numele „{name}”{(at.Length > 0 ? $" ({at})" : "")}" : $"adresa apare și la {at}";
        }
        return o;
    }

    /// <summary>The same answer in one line, for the page of the case.</summary>
    public static string DataLeftLine(IReadOnlyList<Finding> findings, IReadOnlyList<TimelineEvent> timeline)
    {
        var copies = Copies(findings);
        var outside = OutsideConnections.Of(timeline);
        int connections = outside.Sum(a => a.Count);
        var found = new List<string>();
        if (copies.Count > 0) found.Add($"{RoText.CountFem(copies.Count, "comandă de copiere sau de arhivare", "comenzi de copiere sau de arhivare")} pe un suport amovibil ({string.Join(", ", copies.Take(3).Select(f => f.FindingId))}{(copies.Count > 3 ? $" și încă {copies.Count - 3}" : "")})");
        if (outside.Count > 0) found.Add($"{RoText.CountFem(connections, "conexiune permisă", "conexiuni permise")} către {(outside.Count == 1 ? $"o adresă din afara rețelei, {outside[0].Ip}" : RoText.Count(outside.Count, "adresă din afara rețelei", "adrese din afara rețelei"))}");
        // a reopened case may not keep the addresses: it never says that there was no connection when it can no longer know
        var lost = OutsideConnections.LostText(timeline);
        if (found.Count == 0 && lost.Length > 0) return $"{DataLeftHeading} Nu se poate spune din ce păstrează cazul. {lost} Nu s-a găsit nicio comandă de copiere pe un suport.";
        if (found.Count == 0)
            return $"{DataLeftHeading} Probele citite nu răspund: nu s-a găsit nicio comandă de copiere pe un suport și nicio conexiune permisă cu o adresă din afara rețelei. Aceasta nu dovedește că nu au plecat date.";
        return $"{DataLeftHeading} Posibil: {string.Join(" și ", found)}. Nu se știe ce {(copies.Count > 0 ? outside.Count > 0 ? "a ajuns pe suport și nici ce s-a trimis" : "a ajuns pe suport" : "s-a trimis")}.{(lost.Length > 0 ? " " + lost : "")}";
    }

    /// <summary>„Ce s-a șters și de cine?” in one line, for the page of the case.</summary>
    /// <param name="kept">The answer of the analysis (<see cref="InvestigationResult.DeletedFiles"/>), when the case has it.</param>
    public static string DeletedLine(IReadOnlyList<Finding> findings, IReadOnlyList<TimelineEvent> timeline, DeletionReport? kept = null) =>
        DeletionsText.Line(kept ?? Deletions.Of(timeline), findings, AccountResolver.FromEvents(timeline));

    /// <summary>The line under the title of the report: the investigator named in the case and, apart from him, the account that made this document.</summary>
    public static string CaseLine(LogAnalyzer.Dfir.Model.CaseInfo info, string station, string printedBy)
    {
        var who = info.Investigator.Trim();
        return $"Caz {info.CaseId} · {station} · investigatorul cazului: {(who.Length > 0 ? who : "nespecificat")}" + (printedBy.Trim().Length > 0 ? $" · raport întocmit de: {printedBy.Trim()}" : "");
    }

    /// <summary>ATT&amp;CK numbers printed in the report: the ones replaced since, and the notice MITRE asks for; empty when no number is printed.</summary>
    public static IReadOnlyList<string> AttackNotes(IEnumerable<string> techniques)
    {
        var ids = techniques.SelectMany(t => t.Split([' ', ',', ';', '/'], StringSplitOptions.RemoveEmptyEntries)).Where(t => t.Length >= 5 && t[0] == 'T' && char.IsAsciiDigit(t[1])).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (ids.Count == 0) return [];
        var note = AttackNumbers.Note(ids);
        const string mitre = "© 2026 The MITRE Corporation. This work is reproduced and distributed with the permission of The MITRE Corporation.";
        return note.Length > 0 ? [note, mitre] : [mitre];
    }

    // ---- Headline counters ----

    /// <param name="rulesLoaded">Rules loaded for the run.</param>
    /// <param name="notCheckable">Of those, how many had nothing to check.</param>
    public static string DetectionsNoneText(int rulesLoaded, int notCheckable = 0)
    {
        if (rulesLoaded == 0) return "Nicio regulă de detecție nu a fost aplicată în această analiză: lipsa potrivirilor nu spune nimic.";
        if (notCheckable >= rulesLoaded)
            return $"{(rulesLoaded == 1 ? "Singura regulă încărcată" : "Niciuna dintre cele " + RoText.Count(rulesLoaded, "regulă încărcată", "reguli încărcate"))} nu a avut ce verifica (jurnalele sau fișierele lor lipsesc din caz sau nu au fost citite): lipsa potrivirilor nu spune nimic.";
        return $"Nicio potrivire din {RoText.Count(rulesLoaded - notCheckable, "regulă aplicată", "reguli aplicate")}"
             + (notCheckable > 0 ? $"; alte {notCheckable} nu au avut ce verifica" : "")
             + ". Aceasta nu înseamnă „curat”: regulile caută doar tipare cunoscute.";
    }

    public const int MaxReportedRules = 25, MaxReportedHits = 3;

    /// <summary>What the detections section says before the matches: nothing kept, nothing found, or what was not looked at.</summary>
    public static List<string> DetectionStatusLines(InvestigationResult r)
    {
        if (r.DetectionsNotKept.Length > 0) return [r.DetectionsNotKept];
        var lines = new List<string>();
        var blind = r.RulesNotCheckable;
        if (r.Detections.Count == 0) lines.Add(DetectionsNoneText(r.RulesUsed.Count, blind?.Count ?? 0));
        if (blind is { Count: > 0 })
            lines.Add($"Reguli fără ce verifica: {blind.Count} din {r.RulesUsed.Count}. Lipsește: {LogAnalyzer.Dfir.Detection.UncheckedRules.Describe(blind)}.");
        else if (blind is null && r.RulesUsed.Count > 0) lines.Add("Cazul nu păstrează câte dintre reguli au avut ce verifica.");
        return lines;
    }

    /// <summary>The level of one rule's matches: the rule's own; an IOC indicator of at least medium confidence counts as high (it is a list of known-bad values).</summary>
    public static int DetectionRank(DetectionResult d, IReadOnlyDictionary<string, DetectionRule> rules) =>
        rules.TryGetValue(d.RuleId, out var rule) && LevelRank(rule.Level) > 0 ? LevelRank(rule.Level)
        : d.Kind == LogAnalyzer.Dfir.Detection.DetectionKind.Ioc && d.Confidence >= Confidence.Medium ? 3 : 0;

    public static string LevelWord(int rank) => rank switch { 4 => "critic", 3 => "ridicat", 2 => "mediu", 1 => "scăzut", _ => "fără nivel declarat" };

    /// <summary>What the report leaves out, said where it is left out; null when every matched rule is printed. <paramref name="levels"/>, when given, is the level of each rule in the same (printed) order.</summary>
    public static string? OmittedRulesText(IReadOnlyList<int> matchesPerRule, IReadOnlyList<int>? levels = null) =>
        matchesPerRule.Count <= MaxReportedRules ? null
        : $"Încă {RoText.Count(matchesPerRule.Count - MaxReportedRules, "regulă cu potriviri nu este afișată", "reguli cu potriviri nu sunt afișate")} aici "
          + $"({RoText.Count(matchesPerRule.Skip(MaxReportedRules).Sum(), "potrivire", "potriviri")}"
          + (levels is null ? "" : "; pe niveluri: " + string.Join(", ", levels.Skip(MaxReportedRules).GroupBy(l => l).OrderByDescending(g => g.Key).Select(g => $"{LevelWord(g.Key)}: {RoText.Count(g.Count(), "regulă", "reguli")}")))
          + "); lista completă: Analysis/detections.json din dosarul cazului.";

    // ---- Section numbering ----

    /// <summary>Numbers sections 1, 2, 3 … in the order they are printed, whatever sections the audience includes.</summary>
    public sealed class SectionCounter
    {
        private int _n;
        public string Next(string title) => $"{++_n}. {title}";
        public int Count => _n;
    }

    // ---- Identities (master plan 6.10) ----

    public sealed record IdentityLine(string Text, bool Heading = false, bool Warn = false);
    public const int MaxIdentityRows = 20;

    /// <summary>
    /// The identities section: the totals, every gap first (a missing DC log limits all that follows), the privileged accounts with their reason and
    /// path (hosts, sessions, processes, resources) and the group policy changes. An old case without identity.json says so instead of printing nothing.
    /// </summary>
    public static IReadOnlyList<IdentityLine> IdentityLines(LogAnalyzer.Dfir.Identity.IdentityReport? rep, LogAnalyzer.Dfir.Identity.IdentityGraphReport? graph, bool masked = false)
    {
        var l = new List<IdentityLine>();
        if (rep is null) { l.Add(new("Identitățile nu au fost reconstituite pentru acest caz (analizat cu o versiune anterioară); reanalizați cazul.", Warn: true)); return l; }
        if (rep.Identities.Count == 0) { l.Add(new("Nicio identitate: cazul nu are evenimente de securitate Windows despre conturi.")); }
        else
            l.Add(new($"{RoText.Count(rep.Identities.Count, "identitate", "identități")}, "
                // the list of the administrators is not among what this section reads: „niciuna privilegiată” denied what nobody looked at (P3-6)
                + (rep.Identities.Count(i => i.Privileged) is var p && p == 0 ? $"nu se știe dacă {(rep.Identities.Count == 1 ? "" : "vreuna ")}are drepturi de administrator (evenimentele citite nu o spun, iar lista administratorilor nu este printre ele); " : $"dintre care {RoText.CountFem(p, "privilegiată", "privilegiate")}; ")
                + $"{Some(rep.Sessions.Count, "nicio sesiune", "sesiune", "sesiuni")}; {Some(rep.DirectoryChanges.Count, "nicio modificare de director", "modificare de director", "modificări de director")}"
                + (rep.DomainControllers.Count > 0 ? $"; controlere de domeniu: {string.Join(", ", rep.DomainControllers)}." : "; fără jurnale de controler de domeniu.")));
        foreach (var g in rep.Gaps) l.Add(new($"Lacună: {g.What} {g.Why}", Warn: true));
        if (graph is not null) foreach (var g in graph.Gaps) l.Add(new($"Lacună în căi: {g.What} {g.Why}", Warn: true));

        static int Count(IEnumerable<LogAnalyzer.Dfir.Identity.IdentityPathNode> nodes, string kind) =>
            nodes.Sum(n => (n.Kind == kind ? 1 : 0) + Count(n.Children, kind));
        var privileged = rep.Identities.Where(i => i.Privileged).OrderByDescending(i => i.Logons + i.FailedLogons).ThenBy(i => i.Key, StringComparer.Ordinal).ToList();
        if (privileged.Count > 0) l.Add(new("Conturi privilegiate", Heading: true));
        foreach (var i in privileged.Take(MaxIdentityRows))
        {
            var path = graph?.Paths.GetValueOrDefault(i.Key) ?? [];
            l.Add(new($"{i.DisplayName}{(i.KnownByNameOnly ? " (doar după nume)" : $" · SID {i.Sid}")} · {i.PrivilegedReason} · {LogAnalyzer.Dfir.Identity.LogonSummary.Records(i.Logons, "reușită")}, {LogAnalyzer.Dfir.Identity.LogonSummary.Records(i.FailedLogons, "eșuată")}"
                + (i.Hosts.Count > 0 ? $" · stații: {string.Join(", ", i.Hosts.Take(8))}{(i.Hosts.Count > 8 ? $" și încă {i.Hosts.Count - 8}" : "")}" : "")
                + (graph is null ? "" : $" · cale: {Some(Count(path, "session"), "nicio sesiune", "sesiune", "sesiuni")}, {Some(Count(path, "process"), "niciun proces", "proces", "procese")}, {Some(Count(path, "resource"), "nicio resursă", "resursă", "resurse")}")
                + (i.Names.Count > 1 ? $" · nume în timp: {i.NameHistory}" : "") + (i.SidHistory.Count > 0 ? $" · istoric SID: {string.Join(", ", i.SidHistory)}" : "")));
        }
        if (privileged.Count > MaxIdentityRows) l.Add(new($"… și încă {privileged.Count - MaxIdentityRows} conturi privilegiate, în Analysis/identity.json."));
        if (rep.EventsUsed > 0) l.AddRange(LogonLines(rep));
        var gpo = rep.DirectoryChanges.Where(c => c.IsGpo).OrderBy(c => c.Utc, StringComparer.Ordinal).ToList();
        if (gpo.Count > 0) l.Add(new("Modificări ale politicilor de grup", Heading: true));
        foreach (var c in gpo.Take(MaxIdentityRows))
            l.Add(new($"{(DateTimeOffset.TryParse(c.Utc, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var at) ? CaseClock.At(at) : c.Utc)} · {c.Dc} · {c.Operation} · {(masked ? WithoutDomain(c.ObjectDn) : c.ObjectDn)}{(c.Attribute.Length > 0 ? $" · {c.Attribute}" : "")} · de {(c.ActorName.Length > 0 ? c.ActorName : c.ActorSid)} · {c.EvidenceId} {c.Locator}"));
        if (gpo.Count > MaxIdentityRows) l.Add(new($"… și încă {gpo.Count - MaxIdentityRows} modificări GPO, în Analysis/identity.json."));
        return l;
    }

    public const int MaxLogonRows = 10;

    /// <summary>Who signed in, from where and how many times: the first rows of the table of the page „Identități”, then the rows that stand for many accounts.</summary>
    private static IEnumerable<IdentityLine> LogonLines(LogAnalyzer.Dfir.Identity.IdentityReport rep)
    {
        var s = LogAnalyzer.Dfir.Identity.LogonSummary.Build(rep, LogAnalyzer.Dfir.Windows.Audit.CodeExplainer.LogonTypeWords, MaxLogonRows);
        yield return new("Autentificări pe cont și adresă", Heading: true);
        yield return new(s.Line, Warn: rep.LogonCounts is null);
        foreach (var r in s.Rows)
            yield return new(RoText.Capitalize(RoText.CountFem(r.Count, "înregistrare", "înregistrări")) + ": " + string.Join(" · ", new[] { r.Account, r.From, r.Kind, r.Result, CaseClock.Between(r.FirstUtc, r.LastUtc) }.Where(t => t.Length > 0)));
        if (s.RowsLeft > 0) yield return new($"… și alte {RoText.Count(s.RowsLeft, "rând", "rânduri")}, în pagina Identități.");
        foreach (var note in s.Notes) yield return new(note);
        yield return new(LogAnalyzer.Dfir.Identity.LogonSummary.Legend);
    }

    /// <summary>A count in a sentence: „nicio sesiune” instead of „0 sesiuni”.</summary>
    public static string Some(long n, string none, string one, string many) => n == 0 ? none : RoText.Count(n, one, many);

    /// <summary>A directory name without its DC= parts: the mask has no pattern for them, so a masked export leaves the domain out instead of printing it.</summary>
    internal static string WithoutDomain(string dn) =>
        string.Join(",", dn.Split(',').Where(p => !p.TrimStart().StartsWith("DC=", StringComparison.OrdinalIgnoreCase))) is { Length: > 0 } s ? s + " (domeniu omis)" : "(domeniu omis)";

    // ---- Legend of English codes ----

    public static IReadOnlyList<string> Legend()
    {
        var l = new List<string>
        {
            "Severitate: " + string.Join(", ", new[] { Severity.Critical, Severity.High, Severity.Medium, Severity.Low, Severity.Info }.Select(s => $"{RoLabels.Severity(s)} = {s.ToSpec()}")) + ".",
            "Stare: " + string.Join(", ", StateLabels.RomanianTable.Select(kv => $"{kv.Value} = {kv.Key.ToSpec()}")) + ".",
            "Clasificare: " + string.Join(", ", Enum.GetValues<Classification>().Select(c => $"{RoLabels.Classification(c)} = {c.ToSpec()}")) + ".",
            "Rezultat al verificărilor de ascundere a urmelor: " + string.Join(", ", Enum.GetValues<AntiForensicResult>().Select(a => $"{RoLabels.AntiForensic(a)} = {a.ToString().ToUpperInvariant().Replace("NOTDETECTED", "NOT_DETECTED")}")) + ".",
            "Stare a unei surse: " + string.Join(", ", Enum.GetValues<EvidenceStatus>().Select(s => $"{RoLabels.Source(s)} = {s.ToSpec()}")) + ".",
            "Starea unui parser: " + string.Join(", ", new[] { "VALIDATED", "TESTED", "EXPERIMENTAL" }.Select(c => $"{ParserStatusRomanian(c)} = {c}")) + ".",
            "Stare a unui element de probă la reverificare: " + string.Join(", ", new[] { "AVAILABLE", "UNVERIFIED", "NO_EVIDENCE", "READ_ERROR", "MUTATED" }.Select(c => $"{SpecStatusRomanian(c)} = {c}")) + ".",
            "Tip de afirmație: " + string.Join(", ", Enum.GetValues<SemanticType>().Select(t => $"{RoLabels.Semantic(t)} = {t.ToSpec()}")) + ".",
        };
        return l;
    }

    /// <summary>How an evidence item entered the case, in words: "importat la" / "achiziționat la" (the data keeps "imported" / "acquired").</summary>
    public static string AcquisitionRomanian(string method) => method switch
    {
        "imported" => "importat la", "acquired" => "achiziționat la", "" => "intrat în caz la", _ => method,
    };

    public static string ParserStatusRomanian(string status) => status.ToUpperInvariant() switch
    {
        "VALIDATED" => "validat pe date reale", "TESTED" => "testat doar pe date sintetice", "EXPERIMENTAL" => "experimental", _ => status,
    };

    public static string SpecStatusRomanian(string spec) => spec switch
    {
        "AVAILABLE" => "disponibil", "UNVERIFIED" => "neverificat", "NO_EVIDENCE" => "lipsă", "READ_ERROR" => "eroare de citire", "MUTATED" => "modificat", _ => spec,
    };
}
