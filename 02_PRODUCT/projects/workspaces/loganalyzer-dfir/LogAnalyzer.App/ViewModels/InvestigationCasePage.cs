using System;
using System.Collections.Generic;
using System.Linq;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Windows.Investigation;

namespace LogAnalyzer.UI.ViewModels
{
    /// <summary>One matched rule of the „Reguli potrivite” panel: title, level, how many matches and the first places.</summary>
    public sealed record MatchedRule(string Title, string LevelText, bool High, string CountText, string Places);

    /// <summary>The texts of the investigation page's result: taken from the result only, nothing is computed a second time and nothing is assumed.</summary>
    public static class InvestigationCasePage
    {
        public const int MaxGravest = 5;
        private const int MaxNamedGaps = 4;

        /// <summary>"3 constatări: 0 critice, 1 ridicată, 2 medii, 0 scăzute, 0 informative".</summary>
        public static string SeverityLine(IReadOnlyList<Finding> findings)
        {
            if (findings.Count == 0)
                return "Nicio constatare din regulile de corelare ale aplicației. Aceasta nu înseamnă „curat”: regulile caută doar tipare cunoscute în ce s-a putut citi.";
            int N(Severity s) => findings.Count(f => f.Severity == s);
            return $"{RoText.Count(findings.Count, "constatare", "constatări")}: {RoText.Count(N(Severity.Critical), "critică", "critice")}, {RoText.Count(N(Severity.High), "ridicată", "ridicate")}, "
                 + $"{RoText.Count(N(Severity.Medium), "medie", "medii")}, {RoText.Count(N(Severity.Low), "scăzută", "scăzute")}, {RoText.Count(N(Severity.Info), "informativă", "informative")}.";
        }

        /// <summary>The same for a result: „nicio constatare” never stands alone over brought files that were not read (tester T8-1).</summary>
        public static string SeverityLine(IReadOnlyList<Finding> findings, IReadOnlyList<EvidenceGap> gaps) =>
            findings.Count == 0 && UnreadEvidence.Verdict(gaps) is { } unread ? unread : SeverityLine(findings);

        /// <summary>The order of the findings tables: the gravest first, then by time; a finding without a time after the dated ones.</summary>
        public static IEnumerable<Finding> BySeverity(IEnumerable<Finding> findings) =>
            findings.OrderByDescending(f => f.Severity).ThenBy(f => f.FirstSeenUtc ?? DateTimeOffset.MaxValue);

        /// <summary>
        /// The gravest findings (severity, then time), each as the plain sentence of the findings table. The chain that ties them is not one of the five, and what is as grave but does not
        /// fit is said on its own line, never left out in silence.
        /// </summary>
        public static List<string> Gravest(IReadOnlyList<Finding> findings)
        {
            var steps = findings.Where(f => f.RuleId != "INCIDENT-CHAIN").ToList();
            var shown = BySeverity(steps.Count > 0 ? steps : findings).Take(MaxGravest).ToList();
            var lines = shown.Select(f => $"{RoLabels.Severity(f.Severity)} · {PlainStory.Current(f)}").ToList();
            var grave = findings.Where(f => f.Severity >= Severity.High).ToList();
            if (grave.Count > 0 && InvestigationReportText.GraveLeftOut(grave, shown.Where(f => f.Severity >= Severity.High).ToList()) is { Length: > 0 } left)
                lines.Add(left.Replace("în secțiunile de mai jos", "în „Constatări”", StringComparison.Ordinal));
            return lines;
        }

        /// <summary>The same for the page of a case: first what contradicts a station declared isolated, last the answer to „au plecat date?”.</summary>
        public static List<string> Gravest(InvestigationResult r)
        {
            var lines = Gravest(r.Findings);
            if (LogAnalyzer.Dfir.Analysis.DeclaredIsolation.Doubt(r.Case.Info, r.Timeline) is { Length: > 0 } doubt) lines.Insert(0, doubt);
            lines.Add(InvestigationReportText.DataLeftLine(r.Findings, r.Timeline));
            lines.Add(InvestigationReportText.DeletedLine(r.Findings, r.Timeline, r.DeletedFiles));
            return lines;
        }

        public static string MoreLine(int total) =>
            total <= MaxGravest ? "" : $"Aici sunt cele mai grave {MaxGravest}; toate cele {RoText.Count(total, "constatare", "constatări")} sunt în „Constatări”.";

        private static bool IsHigh(string level) => level.Equals("high", StringComparison.OrdinalIgnoreCase) || level.Equals("critical", StringComparison.OrdinalIgnoreCase);

        private static string LevelText(string level) => level.ToLowerInvariant() switch
        {
            "critical" => "critic", "high" => "ridicat", "medium" => "mediu", "low" => "scăzut", "informational" => "informativ", "" => "nedeclarat", _ => level,
        };

        /// <summary>The matched rules, the high ones first; every matched rule is listed (none is cut), each with its first places.</summary>
        public static List<MatchedRule> MatchedRules(InvestigationResult r)
        {
            var levels = r.RulesUsed.GroupBy(x => (x.RuleId, x.Sha256)).ToDictionary(g => g.Key, g => g.First().Level);
            return r.Detections.GroupBy(d => (d.RuleId, d.RuleVersion, d.RuleSha256, d.Title))
                .Select(g =>
                {
                    var level = levels.GetValueOrDefault((g.Key.RuleId, g.Key.RuleSha256), "");
                    var places = string.Join(Environment.NewLine, g.Take(InvestigationReportText.MaxReportedHits)
                        .Select(d => $"Proba {d.EvidenceId} · {RoText.CleanPathsInText(d.Locator)} · {LogAnalyzer.Dfir.Privacy.SecretMask.Apply(d.Match)}"));
                    if (g.Count() > InvestigationReportText.MaxReportedHits)
                        places += $"{Environment.NewLine}… încă {RoText.Count(g.Count() - InvestigationReportText.MaxReportedHits, "potrivire", "potriviri")}, în Analysis/detections.json.";
                    return (Count: g.Count(), Rule: new MatchedRule(g.Key.Title, "nivel: " + LevelText(level), IsHigh(level), RoText.Count(g.Count(), "potrivire", "potriviri"), places));
                })
                .OrderByDescending(x => x.Rule.High).ThenByDescending(x => x.Count).ThenBy(x => x.Rule.Title, StringComparer.Ordinal)
                .Select(x => x.Rule).ToList();
        }

        // the number of a feminine noun already named, with its verb: „una a avut”, „3 au avut”, „50 au avut”
        private static string Rules(int n, string one, string many) => n == 1 ? "una " + one : $"{RoText.Number(n)} {many}";

        /// <summary>What the „Reguli potrivite” panel says above its list: how many rules ran, how many had nothing to check.</summary>
        public static string RulesIntro(InvestigationResult r)
        {
            var lines = InvestigationReportText.DetectionStatusLines(r);
            if (r.DetectionsNotKept.Length == 0)
            {
                var blind = r.RulesNotCheckable;
                lines.Insert(0, blind is null
                    ? $"{RoText.Count(r.RulesUsed.Count, "regulă încărcată", "reguli încărcate")} la analiză."
                    : $"{RoText.Count(r.RulesUsed.Count, "regulă încărcată", "reguli încărcate")}: {Rules(r.RulesUsed.Count - blind.Count, "a avut", "au avut")} ce verifica, {Rules(blind.Count, "nu a avut", "nu au avut")}.");
            }
            if (r.Detections.Count > 0)
                lines.Add("O potrivire arată că elementul de probă îndeplinește criteriile regulii; nu dovedește singură intenția sau rezultatul unei activități.");
            return string.Join(Environment.NewLine, lines);
        }

        /// <summary>The rule matches of the summary card, said apart from the findings.</summary>
        public static string DetectionsLine(InvestigationResult r)
        {
            if (r.DetectionsNotKept.Length > 0) return r.DetectionsNotKept;
            var rules = MatchedRules(r);
            if (rules.Count == 0) return InvestigationReportText.DetectionStatusLines(r)[0];
            int high = rules.Count(x => x.High), other = rules.Count - high;
            var head = high > 0
                ? $"{RoText.Count(high, "regulă de detecție cu nivel ridicat sau critic s-a potrivit", "reguli de detecție cu nivel ridicat sau critic s-au potrivit")}"
                  + (other > 0 ? $" (și {RoText.Count(other, "altă regulă", "alte reguli")} cu alt nivel)" : "")
                : $"{RoText.Count(other, "regulă de detecție s-a potrivit", "reguli de detecție s-au potrivit")} (niciuna de nivel ridicat sau critic)";
            return head + ": indicii de verificat, nu constatări. Vedeți „Reguli potrivite”.";
        }

        /// <summary>What could not be read or checked. A note about how a source was read, with nothing missing because of it, is not counted here (<see cref="GapsText"/> says it).</summary>
        public static string CouldNotReadLine(IReadOnlyList<EvidenceGap> all)
        {
            var gaps = ReadingNotes.Missing(all);
            if (gaps.Count == 0) return "Nu s-au înregistrat surse lipsă sau incomplete.";
            var names = gaps.Select(g => SourceNames.Of(g.Artifact)).Distinct(StringComparer.Ordinal).ToList();
            // tester T8-1: how many of the brought files were not read, before any other source
            return (UnreadEvidence.Sentence(gaps) is { Length: > 0 } unread ? unread + ". " : "") + $"Ce nu s-a putut citi sau verifica: {RoText.Count(gaps.Count, "intrare", "intrări")} ({string.Join("; ", names.Take(MaxNamedGaps))}"
                 + (names.Count > MaxNamedGaps ? "; …" : "") + "). Toate, cu motivul, sunt în „Surse lipsă sau incomplete”.";
        }

        /// <summary>One line of „Surse lipsă sau incomplete”: the source by its name, its state in words, the reason.</summary>
        public static string GapLine(EvidenceGap g) => $"{SourceNames.Title(g.Artifact)}: {RoLabels.Source(g.Status)} — {g.Reason}";

        /// <summary>The whole „Surse lipsă sau incomplete”: what is missing first, then, under its own heading, what must be known about the reading although nothing is missing.</summary>
        public static string GapsText(IReadOnlyList<EvidenceGap> all)
        {
            var missing = ReadingNotes.Missing(all);
            var lines = missing.Count == 0 ? ["Nicio sursă lipsă sau incompletă nu a fost înregistrată în acest caz."] : missing.Select(GapLine).ToList();
            if (ReadingNotes.Lines(all) is { Count: > 0 } notes) lines.AddRange(["", ReadingNotes.Heading + ":", .. notes]);
            return string.Join(Environment.NewLine, lines);
        }

        /// <summary>The one line the collapsed form becomes: what was collected, when.</summary>
        public static string CollectionLine(InvestigationResult r, int evidenceCount)
        {
            var run = r.AcquisitionRuns.Where(a => a.IsTrusted).OrderByDescending(a => a.StartUtc).FirstOrDefault();
            var probes = evidenceCount < 0 ? "numărul probelor necunoscut" : RoText.Count(evidenceCount, "probă în caz", "probe în caz");
            var how = run is not null
                ? $"Colectare: {RoText.Count(run.CollectorCount, "sursă", "surse")}, {run.StartLocalText}, {probes}"
                : r.AcquisitionRuns.Count > 0 || r.AcquisitionRunsError.Length > 0
                    ? $"Colectare: fișa colectării nu poate fi citită sau nu este de încredere, {probes}"
                    : $"Fără colectare de pe stație (probe importate): {probes}";
            return $"{how} · caz {r.Case.Info.CaseId}";
        }

        /// <summary>A run refused because the scope is not complete: no case is made without it. <paramref name="shownCase"/>: the case still on the page, or null.</summary>
        public static string NoScopeNotice(IEnumerable<string> missing, string? shownCase, bool thisStation = true) =>
            "Nu s-a colectat și nu s-a analizat nimic: fără scop complet nu se creează un caz. Lipsesc: " + string.Join(", ", missing) + ". "
            + $"Completați scopul ({(thisStation ? "în fereastra „Scopul cazului stației” sau " : "")}în formularul de mai jos) și porniți din nou."
            + (shownCase is null ? "" : $" Secțiunile de mai jos arată în continuare cazul deschis dinainte („{shownCase}”), nu rezultatul acestei încercări.");

        /// <summary>Asked before a start that would put two computers in one case (tester T8-3).</summary>
        public static string TwoComputersQuestion(int brought) =>
            $"Ați cerut și colectarea de pe această stație, și analiza a {RoText.Count(brought, "fișier adus", "fișiere aduse")}. Dacă fișierele sunt de pe altă stație, rezultatul va amesteca două calculatoare într-un singur caz. Porniți cu amândouă?";

        public const string TwoComputersRefused =
            "Nu s-a pornit nimic. Pentru probele aduse, debifați „Colectează de pe această stație”; pentru stația aceasta, goliți lista de probe aduse. Apoi porniți din nou.";

        public static string StoppedNotice(string? caseRoot, bool earlierShown) =>
            "Analiza a fost oprită înainte de final. " + Kept(caseRoot, earlierShown) + "Verificați datele din formular și apăsați din nou „Pornește analiza”.";

        public static string FailedNotice(string reason, string? caseRoot, bool earlierShown) =>
            // tester T7-10: a failure is not put on the form, which said „Gata”
            $"Analiza nu s-a încheiat: {reason} " + Kept(caseRoot, earlierShown)
            + "Apăsați din nou „Pornește analiza”; dacă se oprește la fel, trimiteți furnizorului motivul de mai sus și jurnalul de pornire.";

        private static string Kept(string? caseRoot, bool earlierShown) =>
            (caseRoot is null
                ? "Nu s-a creat niciun caz nou. "
                : $"Dosarul cazului început rămâne pe disc ({caseRoot}), cu ce s-a copiat în el până la oprire; analiza lui nu este completă. ")
            + (earlierShown ? "Rezultatele de pe pagină sunt ale cazului anterior. " : "");

        public static string Elapsed(TimeSpan t) => t.TotalHours >= 1 ? $"Timp scurs: {(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"Timp scurs: {t.Minutes:00}:{t.Seconds:00}";
    }
}
