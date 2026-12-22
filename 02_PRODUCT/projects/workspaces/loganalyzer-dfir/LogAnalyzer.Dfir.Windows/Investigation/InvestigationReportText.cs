using System.Text.RegularExpressions;
using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Detection;
using LogAnalyzer.Dfir.Model;

namespace LogAnalyzer.Dfir.Windows.Investigation;

/// <summary>One group of findings of the same rule, severity, classification and reason (for example several vendor scheduled tasks); the lead is printed, the members are listed.</summary>
public sealed record FindingGroup(Finding Lead, IReadOnlyList<Finding> Members);

/// <summary>What the first page of the investigation report says (review 2026-10-12, A and D2): verdict, meaning for the reader, next steps, scope of the report.</summary>
public sealed record ReportSummary(
    string Verdict, IReadOnlyList<string> Serious, IReadOnlyList<string> NotChecked, string Meaning, IReadOnlyList<string> NextSteps,
    string CanProve, string CannotProve,
    int CriticalConfirmed, int CriticalIndicative, int HighConfirmed, int HighIndicative);

/// <summary>
/// The text decisions of the investigation report that are not layout: grouping of repeated errors and findings, which limitations
/// are general and which belong to one finding, the first-page summary, the legend of English codes. Pure functions over the result,
/// so they are tested without producing a PDF.
/// </summary>
public static class InvestigationReportText
{
    // ---- Repeated collector errors ----

    private static readonly Regex ChannelError = new(@"^(?<ch>[^:]{1,80}): (?<rest>.+)$", RegexOptions.Singleline | RegexOptions.Compiled);

    /// <summary>"A: x; B: x; C: y" → "x — 2 canale: A, B; C: y". Identical messages become one line with the list of channels.</summary>
    /// <summary>The finding told in plain words (who, what, with what, when; owner 2026-11-06), the first thing the report says about it; codes stay in the technical lines.</summary>
    public static string Plain(Finding f) => RoText.StripVolumes(LogAnalyzer.Dfir.Language.PlainStory.Current(f));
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

    /// <summary>
    /// The limitations that belong to this finding: the rule's own and, among parser limits, only those of parsers that supplied this
    /// finding's evidence (at most <paramref name="maxParserLimits"/>; the rest is counted, not dropped silently).
    /// </summary>
    public static (List<string> Specific, int OmittedParserLimits) SpecificLimitations(Finding f, int maxParserLimits = 3)
    {
        var relevant = f.Provenance?.Parsers.Select(FindingContract.ParserLabel).ToHashSet(StringComparer.Ordinal);
        var specific = new List<string>();
        int parserShown = 0, omitted = 0;
        foreach (var l in f.Limitations.Where(l => l.Length > 0 && !IsGenericLimitation(l)).Distinct(StringComparer.Ordinal))
        {
            var m = ParserLimit.Match(l);
            if (!m.Success) { specific.Add(l); continue; }
            if (relevant is not null && !relevant.Contains(m.Groups["p"].Value)) { omitted++; continue; }
            if (parserShown++ < maxParserLimits) specific.Add(l); else omitted++;
        }
        return (specific, omitted);
    }

    // ---- Grouping findings of the same kind ----

    public static List<FindingGroup> GroupFindings(IEnumerable<Finding> findings)
    {
        var groups = new List<FindingGroup>();
        foreach (var g in findings.GroupBy(f => (f.RuleId, f.Severity, f.Classification, f.Category, Reason: f.ClassificationReason.Length > 0 ? f.ClassificationReason : f.Title)))
        {
            var ordered = g.ToList();
            if (g.Key.RuleId == "INCIDENT-CHAIN" || ordered.Count == 1) groups.AddRange(ordered.Select(f => new FindingGroup(f, [f])));
            else groups.Add(new FindingGroup(ordered[0], ordered));
        }
        return groups.OrderByDescending(g => g.Lead.Severity).ThenBy(g => g.Lead.FirstSeenUtc ?? g.Lead.LastSeenUtc).ThenBy(g => g.Lead.FindingId, StringComparer.Ordinal).ToList();
    }

    /// <summary>Evidence references of all members of a group, one per (evidence id, locator).</summary>
    public static List<EvidenceRef> GroupEvidence(FindingGroup g) =>
        g.Members.SelectMany(m => m.SupportingEvidence).GroupBy(e => (e.EvidenceId, e.Locator)).Select(x => x.First()).ToList();

    // ---- "Greșeli găsite" (planner #11 A3) ----

    public const string MistakesHeading = "Greșeli găsite";
    public const int MistakesCap = 50;
    public const string MistakesRule = "Regula de includere: constatările de peste nivelul informativ care nu sunt marcate drept inofensive sau contrazise de verificarea automată; ordinea este gravitatea, apoi ora primei apariții.";
    public const string RuleMistakesRule = "Potrivirile de reguli incluse: Sigma cu nivel high sau critical, YARA cu severitate high sau critical și indicatori IOC de încredere cel puțin medie; câte un bloc pentru fiecare pereche regulă și element de probă (cu numărul repetărilor), după constatările de mai sus.";
    public const string MistakesNone = "Nu s-au găsit greșeli în datele analizate. Absența constatărilor nu dovedește că nu există probleme: vedeți acoperirea și lacunele.";
    public const string NoAlternatives = "Constatarea nu are explicații alternative înregistrate; verificați totuși contextul.";
    public const string QuoteMissing = "citat indisponibil";

    /// <summary>One printable block of the section: the lines, each label starting its own line (steps and bullets are indented lines under their label).</summary>
    public sealed record MistakeBlock(string FindingId, IReadOnlyList<string> Lines);

    /// <summary>Inclusion rule: above informational level, not BenignKnown, and not contradicted or rejected by the verifier.</summary>
    public static bool IsMistake(Finding f) =>
        f.Severity > Severity.Info && f.Classification != Classification.BenignKnown && f.Verification.State is not (StandardState.Contradicted or StandardState.Rejected);

    public static List<Finding> Mistakes(IEnumerable<Finding> findings) =>
        findings.Where(f => f.RuleId != "INCIDENT-CHAIN" && IsMistake(f))
            .OrderByDescending(f => f.Severity).ThenBy(f => f.FirstSeenUtc ?? f.LastSeenUtc ?? DateTimeOffset.MaxValue).ThenBy(f => f.FindingId, StringComparer.Ordinal).ToList();

    // ---- Rule matches in "Greșeli găsite" (planner #11 A7) ----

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
        string level = m.Rule is { Level.Length: > 0 } ? m.Rule.Level : "";
        string what = $"Potrivire de regulă {kind}: {d.Title} (regula {d.RuleId})";
        if (m.Count > 1) what += $" — apare de {RoText.Count(m.Count, "dată", "ori")} pe același element";
        var lines = new List<string> { "Ce s-a întâmplat: " + what };
        string when = d.TimeUtc is { } t ? RoText.LocalWithUtc(t, zone) : "oră necunoscută";
        string ts = row is null ? LogAnalyzer.Dfir.Integrity.EvidenceQuote.UnknownTimeSource : LogAnalyzer.Dfir.Integrity.EvidenceQuote.From(row).TimeSource;
        lines.Add($"Când: {when} · sursa orei: {ts}");
        var where = new List<string>();
        if (row is { Host.Length: > 0 }) where.Add("stația " + row.Host);
        if (item is { OriginalName.Length: > 0 }) where.Add("fișierul " + item.OriginalName);
        where.Add($"locul în probă {d.EvidenceId} · {d.Locator}");
        lines.Add("Unde: " + string.Join(" · ", where));
        lines.Add("Dovada:");
        string quote = row is null ? "" : LogAnalyzer.Dfir.Integrity.EvidenceQuote.From(row).Quote;
        lines.Add(quote.Length > 0 ? $"  {d.EvidenceId} · {d.Locator} · Citat: „{quote}”" : $"  {d.EvidenceId} · {d.Locator} · Valoare potrivită: „{LogAnalyzer.Dfir.Integrity.EvidenceQuote.Truncate(d.Match, 300)}”");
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

    private static string ConfidenceWord(Confidence c) => c switch { Confidence.High => "ridicată", Confidence.Medium => "medie", _ => "scăzută" };

    public static MistakeBlock MistakeBlockOf(Finding f, TimeZoneInfo zone, Func<EvidenceRef, IReadOnlyList<LogAnalyzer.Dfir.Presentation.VerificationStep>> steps)
    {
        var lines = new List<string> { "Ce s-a întâmplat: " + Plain(f) };
        var first = f.SupportingEvidence.FirstOrDefault();
        string when = f.FirstSeenUtc is { } a ? RoText.LocalWithUtc(a, zone) : "oră necunoscută";
        if (f.FirstSeenUtc is { } a2 && f.LastSeenUtc is { } b && b != a2) when += " – " + RoText.LocalWithUtc(b, zone);
        string ts = first is null ? LogAnalyzer.Dfir.Integrity.EvidenceQuote.UnknownTimeSource : first.TimeSource.Length > 0 ? first.TimeSource : LogAnalyzer.Dfir.Integrity.EvidenceQuote.UnknownTimeSource;
        lines.Add($"Când: {when} · sursa orei: {ts}");
        var where = new List<string>();
        if (f.Host.Length > 0) where.Add("stația " + f.Host);
        if (f.User.Length > 0) where.Add("contul " + f.User);
        if (f.File.Length > 0) where.Add("fișierul " + f.File);
        if (f.Process.Length > 0) where.Add("procesul " + f.Process);
        if (f.Ip.Length > 0) where.Add("adresa " + f.Ip);
        if (first is not null) where.Add($"locul în probă {first.Locator}" + (first.Channel.Length > 0 ? $" (canal: {first.Channel})" : ""));
        lines.Add("Unde: " + (where.Count > 0 ? string.Join(" · ", where) : "nespecificat în date"));
        lines.Add("Dovada:");
        foreach (var e in f.SupportingEvidence.Take(3))
            lines.Add($"  {e.EvidenceId} · {e.Locator} · Citat: " + (e.Quote.Length > 0 ? $"„{e.Quote}”" : QuoteMissing));
        if (f.SupportingEvidence.Count == 0) lines.Add("  nicio dovadă atașată");
        lines.Add("Cum verificați:");
        var how = first is null ? [] : steps(first).Take(3).ToList();
        if (how.Count == 0) lines.Add("  1. Cereți unui specialist să verifice constatarea în elementul de probă original.");
        for (int i = 0; i < how.Count; i++) lines.Add($"  {i + 1}. {how[i].ToLine()}");
        lines.Add("Ce NU dovedește:");
        var not = f.AlternativeExplanations.Concat(SpecificLimitations(f, 2).Specific).Concat(f.MissingEvidence.Select(m => "Lipsește: " + m))
            .Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.Ordinal).Take(3).ToList();
        if (not.Count == 0) lines.Add("  " + NoAlternatives);
        foreach (var x in not) lines.Add("  • " + x);
        lines.Add($"Grad de încredere: încredere {ConfidenceWord(f.Confidence)}; verificarea automată: {StateLabels.Romanian(f.Verification.State)}" +
                  (f.Verification.State == StandardState.NotAssessed ? " (nu s-a pronunțat)" : "") + ".");
        lines.Add("Ce faceți: " + OwnerActions.For(f));
        return new MistakeBlock(f.FindingId, lines);
    }

    // ---- "Rezumat pentru proprietar" and the "Cum verificați" checklist (planner #14 E1) ----

    public const string OwnerSummaryHeading = "Rezumat pentru proprietar";
    public const string ChecklistHeading = "Listă de verificare (Cum verificați)";
    public const int OwnerSummaryCap = 15;
    public const string ChecklistBox = "☐";
    public const string OwnerSummaryRule = "Toate greșelile de gravitate medie sau mai mare, câte o linie, cu ce faceți; lista cu pașii de verificare este în ultima anexă a raportului.";

    /// <summary>The owner's list: the grouped mistakes of medium severity or higher, in the order of <see cref="GroupFindings"/> (severity, then first time seen).</summary>
    public static List<FindingGroup> OwnerGroups(IEnumerable<Finding> mistakes) => GroupFindings(mistakes.Where(f => f.Severity >= Severity.Medium));

    private static string SeverityWord(Severity s) => RoText.Capitalize(RoLabels.Severity(s).ToLowerInvariant());

    private static string ShortTitle(FindingGroup g) =>
        RoText.StripVolumes(g.Lead.Title) + (g.Members.Count > 1 ? $" (și {RoText.MoreOfSameKind(g.Members.Count - 1)})" : "");

    public const string SettingsBlockHeading = "Setări de corectat";
    public const string TracesBlockHeading = "Urme de investigat";

    /// <summary>One block of the owner's summary: its heading with the total number of groups of that kind, and the lines shown (within the overall cap).</summary>
    public sealed record OwnerSummaryBlock(string Heading, int Total, IReadOnlyList<string> Lines)
    {
        public string HeadingWithCount => $"{Heading} ({Total})";
    }

    /// <summary>The owner's summary split in two (G5): "Setări de corectat" (configuration findings, <see cref="SemanticType.Configuration"/>) and "Urme de investigat"
    /// (everything else), each in the order of <see cref="GroupFindings"/> (severity, then first time seen). The first <see cref="OwnerSummaryCap"/> groups overall are
    /// shown; <c>More</c> is the "… și încă N" line when there are more. An empty block is left out.</summary>
    public static (List<OwnerSummaryBlock> Blocks, string? More) OwnerSummary(IReadOnlyList<FindingGroup> groups)
    {
        static bool IsSetting(FindingGroup g) => g.Lead.SemanticType == SemanticType.Configuration;
        var shown = groups.Take(OwnerSummaryCap).ToList();
        var blocks = new List<OwnerSummaryBlock>();
        foreach (var (heading, setting) in new[] { (SettingsBlockHeading, true), (TracesBlockHeading, false) })
        {
            int total = groups.Count(g => IsSetting(g) == setting);
            if (total == 0) continue;
            blocks.Add(new OwnerSummaryBlock(heading, total, shown.Where(g => IsSetting(g) == setting).Select(OwnerSummaryLine).ToList()));
        }
        string? more = groups.Count > OwnerSummaryCap ? $"… și încă {groups.Count - OwnerSummaryCap} în secțiunea {MistakesHeading}" : null;
        return (blocks, more);
    }

    /// <summary>"gravitate · titlu → Ce faceți: propoziție".</summary>
    public static string OwnerSummaryLine(FindingGroup g) => $"{SeverityWord(g.Lead.Severity)} · {ShortTitle(g)} → Ce faceți: {OwnerActions.For(g.Lead)}";

    /// <summary>The summary flattened, block headings included: at most <see cref="OwnerSummaryCap"/> finding lines and then how many more the "Greșeli găsite" section holds.</summary>
    public static List<string> OwnerSummaryLines(IReadOnlyList<FindingGroup> groups)
    {
        var (blocks, more) = OwnerSummary(groups);
        var l = new List<string>();
        foreach (var b in blocks) { l.Add(b.HeadingWithCount); l.AddRange(b.Lines); }
        if (more is not null) l.Add(more);
        return l;
    }

    /// <summary>One printable, tick-able entry per group: the box and title, the locator, all verification steps numbered, and a line to sign.</summary>
    public static List<IReadOnlyList<string>> ChecklistEntries(IReadOnlyList<FindingGroup> groups, Func<EvidenceRef, IReadOnlyList<LogAnalyzer.Dfir.Presentation.VerificationStep>> steps)
    {
        var entries = new List<IReadOnlyList<string>>();
        foreach (var g in groups)
        {
            var refs = GroupEvidence(g);
            var lines = new List<string> { $"{ChecklistBox} {SeverityWord(g.Lead.Severity)} · {ShortTitle(g)}" };
            lines.Add("  Unde: " + (refs.Count > 0 ? $"{refs[0].EvidenceId} · {RoText.CleanPathsInText(refs[0].Locator)}" + (refs.Count > 1 ? $" (și încă {RoText.Count(refs.Count - 1, "loc", "locuri")} în probe)" : "") : "nespecificat în date"));
            var how = refs.Take(5).SelectMany(e => steps(e)).Select(s => s.ToLine()).Distinct(StringComparer.Ordinal).ToList();
            lines.Add("  Cum verificați:");
            if (how.Count == 0) lines.Add("  1. Cereți unui specialist să verifice constatarea în elementul de probă original.");
            for (int i = 0; i < how.Count; i++) lines.Add($"  {i + 1}. {how[i]}");
            lines.Add("  Ce faceți: " + OwnerActions.For(g.Lead));
            lines.Add("  Verificat de: ______________________  Data: ____________");
            entries.Add(lines);
        }
        return entries;
    }

    // ---- First-page summary ----

    private static bool Solid(Finding f) => f.Verification.State is StandardState.Verified or StandardState.Supported;

    public const string CanProveText = "Poate arăta ce urme există în elementele de probă colectate, de unde provin (cu amprenta fiecărui element) și cât de sigură este fiecare constatare.";
    public const string CannotProveText = "Nu poate dovedi intenția sau persoana care a acționat și nu spune nimic despre ce nu a fost colectat. Absența unei constatări nu înseamnă că sistemul este curat. " +
        "Verificarea din raport este automată (făcută de un alt modul al aplicației), nu externă. Nu este un raport de constatare tehnico-științifică și nici un raport de expertiză: " +
        "acestea se întocmesc de un specialist sau un expert numit (art. 172 din Codul de procedură penală) și pot folosi acest raport doar ca material de lucru.";

    public static ReportSummary Summarize(InvestigationResult r, ReportIntegrity.Result integrity)
    {
        var all = r.Findings.ToList();
        var graveF = all.Where(f => f.Severity >= Severity.High && f.RuleId != "INCIDENT-CHAIN").ToList();
        int h = all.Count(f => f.Severity >= Severity.High);
        int contradicted = all.Count(f => f.Verification.State is StandardState.Contradicted or StandardState.Rejected);
        int Conf(Severity s) => all.Count(f => f.Severity == s && Solid(f));
        int Ind(Severity s) => all.Count(f => f.Severity == s && !Solid(f));

        string verdict;
        if (!integrity.AllIntact) verdict = "Rezultatele nu pot fi folosite ca probă: " + integrity.Banner;
        else if (all.Count == 0) verdict = "Nu s-a constatat nimic în sursele analizate. Aceasta nu dovedește că sistemul este curat: vezi ce nu s-a putut verifica.";
        else if (h == 0) verdict = $"Nu s-a stabilit o compromitere: {RoText.Count(all.Count, "constatare", "constatări")}, niciuna de severitate ridicată sau critică.";
        else
        {
            int conf = all.Count(f => f.Severity >= Severity.High && Solid(f)), ind = h - conf;
            verdict = $"Există {RoText.CountFem(h, "constatare", "constatări")} de severitate ridicată sau critică: {RoText.Pronoun(conf, "confirmată", "confirmate")} de verificarea automată și {RoText.Pronoun(ind, "doar indicativă", "doar indicative")} (de confirmat). " +
                      "Un indiciu nu stabilește singur o compromitere.";
        }
        if (contradicted > 0) verdict += $" {RoText.Capitalize(RoText.CountFem(contradicted, "constatare", "constatări"))} {(contradicted == 1 ? "este contrazisă" : "sunt contrazise")} de alte probe.";

        var serious = new List<string>();
        foreach (var f in graveF.OrderByDescending(f => f.Severity).ThenByDescending(Solid).GroupBy(f => f.Title).Select(g => g.First()).Take(5))
            serious.Add($"{Plain(f)} ({RoLabels.Severity(f.Severity).ToLowerInvariant()}, {(Solid(f) ? "confirmată" : "doar indicativă")}; {f.FindingId})");
        int detected = r.AntiForensics.Count(a => a.Result == AntiForensicResult.Detected);
        if (detected > 0) serious.Add($"{RoText.Capitalize(RoText.CountFem(detected, "verificare", "verificări"))} de ascundere sau ștergere a urmelor {(detected == 1 ? "a găsit" : "au găsit")} o urmă observată (nu dovada intenției).");

        var notChecked = new List<string>();
        var gapNames = r.Gaps.Where(g => g.Status != EvidenceStatus.Success).Select(g => g.Artifact).Distinct(StringComparer.Ordinal).ToList();
        if (gapNames.Count > 0)
            notChecked.Add($"{RoText.Count(gapNames.Count, "sursă lipsă sau incompletă", "surse lipsă sau incomplete")}: " + string.Join(", ", gapNames.Take(5).Select(RoText.CleanPathsInText)) + (gapNames.Count > 5 ? $" și încă {gapNames.Count - 5}" : "") + ".");
        int undetermined = r.AntiForensics.Count(a => a.Result == AntiForensicResult.Undetermined);
        if (undetermined > 0) notChecked.Add($"{RoText.Capitalize(RoText.CountFem(undetermined, "verificare", "verificări"))} de ascundere a urmelor {(undetermined == 1 ? "este nedeterminată" : "sunt nedeterminate")} (sursa lipsește sau nu a putut fi citită).");
        if (r.DetectionsNotKept.Length > 0) notChecked.Add(r.DetectionsNotKept);
        if (integrity.HasNotices) notChecked.Add("Unele elemente de probă sunt goale sau de format neașteptat și nu au fost interpretate.");
        if (notChecked.Count == 0) notChecked.Add("Nicio sursă lipsă raportată pentru această analiză.");

        string meaning = !integrity.AllIntact
            ? "Nu folosiți constatările ca probă până nu sunt reachiziționate elementele de probă modificate sau lipsă."
            : h > 0
                ? "Constatările grave trebuie verificate de personalul de IT sau de securitate înainte de orice concluzie sau măsură. Până atunci nu reporniți, nu curățați și nu reinstalați stația, ca să nu se piardă urme."
                : "Pe baza surselor analizate nu este nevoie de o acțiune urgentă. Lipsa constatărilor nu dovedește lipsa activității, iar sursele lipsă limitează concluzia.";

        var steps = new List<string>();
        if (!integrity.AllIntact) steps.Add("Reachiziționați din sursa originală elementele de probă modificate sau lipsă și reluați analiza.");
        foreach (var s in all.Where(f => f.Severity >= Severity.High).OrderByDescending(f => f.Severity).ThenByDescending(Solid).SelectMany(f => f.RecommendedNextSteps).Distinct(StringComparer.Ordinal).Take(5))
            steps.Add(s);
        if (gapNames.Count > 0) steps.Add("Completați sursele lipsă sau incomplete (secțiunea „Surse lipsă sau incomplete”) și reluați analiza.");
        if (h > 0) steps.Add("Hotărâți măsurile (izolare, schimbarea parolelor, sesizare) doar după ce un specialist a verificat constatările.");
        if (steps.Count == 0) steps.Add("Nicio acțiune urgentă; păstrați cazul și lanțul de custodie.");

        return new ReportSummary(RoText.FixSentences(verdict), serious, notChecked, meaning, steps, CanProveText, CannotProveText,
            Conf(Severity.Critical), Ind(Severity.Critical), Conf(Severity.High), Ind(Severity.High));
    }

    // ---- Headline counters ----

    /// <param name="rulesLoaded">Rules loaded for the run.</param>
    /// <param name="notCheckable">Of those, how many had nothing to check.</param>
    public static string DetectionsNoneText(int rulesLoaded, int notCheckable = 0)
    {
        if (rulesLoaded == 0) return "Nicio regulă de detecție nu a fost aplicată în această analiză: lipsa potrivirilor nu spune nimic.";
        if (notCheckable >= rulesLoaded)
            return $"Niciuna dintre cele {rulesLoaded} reguli încărcate nu a avut ce verifica (jurnalele sau fișierele lor lipsesc din caz): lipsa potrivirilor nu spune nimic.";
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

    /// <summary>What the report leaves out, said where it is left out; null when every matched rule is printed.</summary>
    public static string? OmittedRulesText(IReadOnlyList<int> matchesPerRule) =>
        matchesPerRule.Count <= MaxReportedRules ? null
        : $"Încă {RoText.Count(matchesPerRule.Count - MaxReportedRules, "regulă cu potriviri nu este afișată", "reguli cu potriviri nu sunt afișate")} aici "
          + $"({RoText.Count(matchesPerRule.Skip(MaxReportedRules).Sum(), "potrivire", "potriviri")}); lista completă: Analysis/detections.json din dosarul cazului.";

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
            l.Add(new($"{RoText.Count(rep.Identities.Count, "identitate", "identități")}, dintre care {rep.Identities.Count(i => i.Privileged)} privilegiate; "
                + $"{RoText.Count(rep.Sessions.Count, "sesiune", "sesiuni")}; {RoText.Count(rep.DirectoryChanges.Count, "modificare de director", "modificări de director")}"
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
            l.Add(new($"{i.DisplayName}{(i.KnownByNameOnly ? " (doar după nume)" : $" · SID {i.Sid}")} · {i.PrivilegedReason} · {i.Logons} autentificări reușite, {i.FailedLogons} eșuate"
                + (i.Hosts.Count > 0 ? $" · stații: {string.Join(", ", i.Hosts.Take(8))}{(i.Hosts.Count > 8 ? $" și încă {i.Hosts.Count - 8}" : "")}" : "")
                + (graph is null ? "" : $" · cale: {RoText.Count(Count(path, "session"), "sesiune", "sesiuni")}, {RoText.Count(Count(path, "process"), "proces", "procese")}, {RoText.Count(Count(path, "resource"), "resursă", "resurse")}")
                + (i.Names.Count > 1 ? $" · nume în timp: {i.NameHistory}" : "") + (i.SidHistory.Count > 0 ? $" · istoric SID: {string.Join(", ", i.SidHistory)}" : "")));
        }
        if (privileged.Count > MaxIdentityRows) l.Add(new($"… și încă {privileged.Count - MaxIdentityRows} conturi privilegiate, în Analysis/identity.json."));
        var gpo = rep.DirectoryChanges.Where(c => c.IsGpo).OrderBy(c => c.Utc, StringComparer.Ordinal).ToList();
        if (gpo.Count > 0) l.Add(new("Modificări ale politicilor de grup", Heading: true));
        foreach (var c in gpo.Take(MaxIdentityRows))
            l.Add(new($"{c.Utc} · {c.Dc} · {c.Operation} · {(masked ? WithoutDomain(c.ObjectDn) : c.ObjectDn)}{(c.Attribute.Length > 0 ? $" · {c.Attribute}" : "")} · de {(c.ActorName.Length > 0 ? c.ActorName : c.ActorSid)} · {c.EvidenceId} {c.Locator}"));
        if (gpo.Count > MaxIdentityRows) l.Add(new($"… și încă {gpo.Count - MaxIdentityRows} modificări GPO, în Analysis/identity.json."));
        return l;
    }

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
