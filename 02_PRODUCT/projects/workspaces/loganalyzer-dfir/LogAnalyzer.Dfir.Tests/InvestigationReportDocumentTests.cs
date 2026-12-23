using System.Text.RegularExpressions;
using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.Detection;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Memory;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Reporting;
using LogAnalyzer.Dfir.Tests.Demo;
using LogAnalyzer.Dfir.Windows.Investigation;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>The investigation PDF read as a document: what page 1 says, how findings are told once, and that shortening lost no fact.</summary>
public sealed class InvestigationReportDocumentTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ladfir_doc_" + Guid.NewGuid().ToString("N"));
    private static readonly DateTimeOffset T0 = new(2026, 11, 11, 8, 43, 0, TimeSpan.Zero);

    public InvestigationReportDocumentTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { InvestigationReportPdf.TextObserver.Value = null; DemoFixture.Delete(_dir); }

    private InvestigationResult Case(string zone = "GTB Standard Time", string marking = "")
    {
        var sample = Path.Combine(_dir, Guid.NewGuid().ToString("N") + ".bin");
        File.WriteAllText(sample, "not really a program");
        var ws = LogAnalyzer.Dfir.Case.CaseWorkspace.Create(Path.Combine(_dir, "case_" + Guid.NewGuid().ToString("N")),
            new CaseInfo { CaseId = "CASE-DOC", Name = "doc", CreatedAtUtc = T0, StartTimeUtc = T0, Timezone = zone, Scope = TestScopes.Valid() });
        InvestigationPipeline.Import(ws, [sample]);
        return new InvestigationResult { Case = ws };
    }

    private string Print(InvestigationResult r, ReportAudience audience = ReportAudience.Everything)
    {
        var text = "";
        InvestigationReportPdf.TextObserver.Value = t => text = t;
        InvestigationReportPdf.Write(r, Path.Combine(_dir, Guid.NewGuid().ToString("N") + ".pdf"), "investigator", audience: audience);
        return text;
    }

    private static Finding F(string id, InvestigationResult r, Severity sev = Severity.High, string title = "Program rulat de pe un suport amovibil") => new()
    {
        FindingId = id, RuleId = "EXEC-FROM-REMOVABLE", Title = title, Description = "descriere", Severity = sev, Classification = Classification.Candidate, Confidence = Confidence.Medium,
        ClassificationReason = "același motiv", FirstSeenUtc = T0, LastSeenUtc = T0,
        SupportingEvidence = [new(r.Case.LoadEvidence()[0].EvidenceId, "EventRecordID=" + id, "proces", r.Case.LoadEvidence()[0].Sha256, "quote " + id, "EVTX TimeCreated", "Security")],
        RecommendedNextSteps = ["Identificați suportul."],
    };

    private static DetectionRule Rule(string id, string level) => new(id, "1", DetectionKind.Sigma, "Regula " + id, new string('a', 64), id + ".yml", "", level, "");

    private static DetectionResult Hit(DetectionRule rule, string evidence, int n, Confidence c = Confidence.Medium) =>
        new(rule.RuleId, rule.Version, rule.Sha256, DetectionKind.Sigma, rule.Title, evidence, "row=" + n, "ab", "potrivit " + n, Classification.Direct, c, "x", T0);

    [Fact]
    public void A_case_whose_only_result_is_a_high_rule_match_is_not_nothing_found()
    {
        var r = Case();
        var rule = Rule("SIGMA:exp", "high");
        r.RulesUsed.Add(rule);
        r.Detections.Add(Hit(rule, r.Case.LoadEvidence()[0].EvidenceId, 1, Confidence.Medium));   // an experimental rule: the level decides, not the confidence
        var s = InvestigationReportText.Summarize(r, ReportIntegrity.Check(r));
        Assert.DoesNotContain("Nu s-a constatat nimic", s.Verdict);
        Assert.Contains("O regulă de detecție cu nivel ridicat sau critic s-a potrivit; o potrivire este un indiciu de verificat, nu o constatare", s.Verdict);
        Assert.Contains(s.Serious, x => x.Contains("s-a potrivit"));
        Assert.DoesNotContain("nu este nevoie de o acțiune urgentă", s.Meaning);
        Assert.DoesNotContain(s.NextSteps, x => x.StartsWith("Nicio acțiune urgentă"));
        Assert.Contains("evenimente, nu pe acțiuni", Print(r));
    }

    [Fact]
    public void A_high_rule_with_one_match_is_not_left_out_behind_noisy_ones()
    {
        var r = Case();
        var ev = r.Case.LoadEvidence()[0].EvidenceId;
        for (int i = 0; i < 27; i++)
        {
            var noisy = Rule($"SIGMA:noisy{i:00}", "medium");
            r.RulesUsed.Add(noisy);
            r.Detections.AddRange([Hit(noisy, ev, 100 + i), Hit(noisy, ev, 200 + i)]);
        }
        var high = Rule("SIGMA:grav", "high");
        r.RulesUsed.Add(high);
        r.Detections.Add(Hit(high, ev, 1));
        var text = Print(r);
        var section = text[text.IndexOf(". Detecții", StringComparison.Ordinal)..];
        Assert.Contains("Regula SIGMA:grav — 1 potrivire (nivel ridicat)", section);
        Assert.Contains("pe niveluri: mediu: 3 reguli", section);
    }

    [Fact]
    public void A_hundred_findings_of_one_kind_are_told_once_and_all_listed()
    {
        var r = Case();
        r.Findings.AddRange(Enumerable.Range(1, 100).Select(i => F($"F-{i:0000}", r)));
        r.Findings[57].ContradictingEvidence.Add("jurnalul arată altceva la numărul 58");
        var text = Print(r);
        Assert.Single(Regex.Matches(text, "(?m)^Grad de încredere:"));
        foreach (var f in r.Findings) Assert.Contains(f.FindingId, text);
        Assert.Contains("contrazice: jurnalul arată altceva la numărul 58", text);   // what contradicts one member stays on its row
        Assert.Contains("quote F-0100", text);
    }

    [Fact]
    public void The_times_are_in_the_zone_of_the_case_and_a_single_moment_is_said_once()
    {
        var r = Case("GTB Standard Time");
        r.Findings.Add(F("F-0001", r));
        var text = Print(r);
        Assert.Contains("În raport, orele sunt în fusul cazului, ora României (UTC+02:00)", text);
        Assert.Contains("Când: 2026-11-11 10:43 (UTC 08:43) · sursa orei", text);
        var utc = TimeZoneInfo.Utc;
        Assert.Equal("2026-11-11 08:43 UTC", InvestigationReportText.Span(T0, T0, utc));
        Assert.Contains("nu este cunoscut", Print(Case(zone: "")));
    }

    [Fact]
    public void The_clock_times_of_the_chain_steps_say_they_are_utc()
    {
        var r = Case("GTB Standard Time");
        r.Findings.Add(new Finding { FindingId = "F-0009", RuleId = "INCIDENT-CHAIN", Title = "lanț", Severity = Severity.High, Description = "[08:44] primul pas → [08:46] al doilea" });
        var text = Print(r);
        Assert.Contains("→ [08:44 UTC] primul pas", text);
        Assert.Contains("→ [08:46 UTC] al doilea", text);
    }

    [Fact]
    public void Sources_are_named_in_words_and_next_steps_name_their_finding()
    {
        var r = Case();
        r.Gaps.Add(new EvidenceGap("EventLogCollector", EvidenceStatus.Partial, "Sysmon lipsește. Alt detaliu", "Unele surse lipsesc", "import", ""));
        r.Findings.Add(F("F-0001", r));
        var s = InvestigationReportText.Summarize(r, ReportIntegrity.Check(r));
        Assert.Contains("jurnalele Windows — Sysmon lipsește", s.NotChecked[0]);
        Assert.DoesNotContain("EventLogCollector", s.NotChecked[0]);
        Assert.Contains("Identificați suportul. (F-0001)", s.NextSteps);
        Assert.Contains("Jurnalele Windows [EventLogCollector] — parțial", Print(r));
    }

    [Theory]
    [MemberData(nameof(Audiences))]
    public void Sections_are_numbered_without_holes_and_every_reference_points_to_a_printed_heading(ReportAudience audience)
    {
        var r = Case();
        r.Findings.Add(F("F-0001", r));
        r.Gaps.Add(new EvidenceGap("Security", EvidenceStatus.NotAvailable, "lipsă", "impact", "alt", ""));
        var text = Print(r, audience);
        var headings = Regex.Matches(text, @"(?m)^(\d+)\. (.+)$").ToList();
        Assert.Equal(Enumerable.Range(1, headings.Count), headings.Select(m => int.Parse(m.Groups[1].Value)));
        foreach (Match m in Regex.Matches(text, "secțiunea „([^”]+)”"))
            Assert.Contains(headings, h => h.Groups[2].Value.StartsWith(m.Groups[1].Value, StringComparison.Ordinal));
        Assert.DoesNotContain(r.Case.Root, text);   // the folder of the machine that printed is not part of the report
        Assert.DoesNotContain("%TEMP%" + Path.DirectorySeparatorChar + "ladfir_doc_", text);
        Assert.Contains("Folderul cazului (scris pe calculatorul care rulează aplicația): „" + Path.GetFileName(r.Case.Root) + "”.", text);
    }

    public static TheoryData<ReportAudience> Audiences => new(ReportAudiences.All);

    [Fact]
    public void The_intake_calls_unparsed_only_what_no_parser_reads()
    {
        var probe = Path.Combine(_dir, "in");
        Directory.CreateDirectory(probe);
        File.WriteAllText(Path.Combine(probe, "setupapi.dev.log"), "[Device Install Log]\r\n");
        File.WriteAllText(Path.Combine(probe, "pfirewall.log"), "#Version: 1.5\r\n");
        var scan = IncomingEvidence.Scan(probe);
        Assert.Equal(0, scan.OtherFiles);
        Assert.DoesNotContain("analizor dedicat", scan.Summary);
        File.WriteAllText(Path.Combine(probe, "notite.xyz"), "text");
        Assert.Contains("1 fișier nu au un analizor dedicat", IncomingEvidence.Scan(probe).Summary.Replace("1 fișier nu are", "1 fișier nu au"));
    }

    [Fact]
    public void A_vault_package_does_not_name_the_account_of_who_built_it()
    {
        var r = Case();
        var (proposals, _) = VaultExport.FromCase("CASE-DOC", r.Case.LoadEvidence(), [F("F-0001", r)], [], [], @"LogAnalyzer 1.0.0 (LAB-PC\user)");
        Assert.NotEmpty(proposals);
        Assert.All(proposals, p => Assert.DoesNotContain(@"LAB-PC\\user", System.Text.Json.JsonSerializer.Serialize(p)));
        Assert.Contains($"LogAnalyzer {LogAnalyzer.Dfir.Model.DfirInfo.ApplicationVersion} (operator)", System.Text.Json.JsonSerializer.Serialize(proposals[0]));
    }
}

/// <summary>Shortening lost no fact: checked on the demonstration case, the document the seller shows.</summary>
public sealed class InvestigationReportDemoFactsTests(DemoFixture demo) : IClassFixture<DemoFixture>
{
    [Fact]
    public void Every_finding_evidence_hash_limit_and_gap_is_still_printed()
    {
        var text = demo.PdfText;
        // nothing about where the importing machine kept the files it imported
        Assert.DoesNotContain(Path.Combine(demo.Folder, "probe"), text);
        string AsPrinted(string x) => demo.Result.Case.LoadEvidence().Aggregate(x, (t, e) => e.OriginalPath.Length > 0 ? t.Replace(e.OriginalPath, e.OriginalName) : t);
        foreach (var f in demo.Result.Findings)
        {
            Assert.Contains(f.FindingId, text);
            foreach (var x in f.AlternativeExplanations.Concat(f.MissingEvidence).Concat(f.ContradictingEvidence))
                Assert.Contains(AsPrinted(RoText.CleanPathsInText(x)).Split(" (volum")[0], text);
            foreach (var l in InvestigationReportText.SpecificLimitations(f).Specific) Assert.Contains(AsPrinted(l), text);
            foreach (var e in f.SupportingEvidence.Take(InvestigationReportText.MaxEvidencePerFinding)) Assert.Contains(e.EvidenceId, text);
        }
        // each general limit once, with the numbers of the findings it holds for
        var general = InvestigationReportText.GenericLimitationLines(demo.Result.Findings);
        Assert.Equal(InvestigationReportText.GenericLimitations(demo.Result.Findings).Count, general.Count);
        foreach (var l in general) Assert.Single(Regex.Matches(text, "(?m)^• " + Regex.Escape(l) + "$"));
        Assert.Contains("F-0001: este o deducție, nu o observație directă.", general);
        foreach (var e in demo.Result.Case.LoadEvidence())
        {
            Assert.Contains(e.EvidenceId + " disponibil", text);
            Assert.Single(Regex.Matches(text, "SHA-256 " + e.Sha256));
        }
        foreach (var g in demo.Result.Gaps) Assert.Contains(SourceNames.WithId(g.Artifact) + " — ", text);
    }
}
