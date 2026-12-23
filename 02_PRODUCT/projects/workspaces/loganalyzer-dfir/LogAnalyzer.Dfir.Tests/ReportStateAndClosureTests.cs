using System.Text.Json;
using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Privacy;
using LogAnalyzer.Dfir.Reporting;
using LogAnalyzer.Dfir.Tests.Demo;
using LogAnalyzer.Dfir.Windows.Investigation;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>
/// R18B-2: a report over an analysis that was stopped concluded „Nu s-a stabilit o compromitere … nu este nevoie de o acțiune urgentă” from the findings of the run before it.
/// T10-2: no report said who closed the case, whether a second person approved it, what was decided about the findings and why it was reopened.
/// </summary>
public sealed class ReportStateAndClosureTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"ladfir_closure_{Guid.NewGuid():N}");

    public void Dispose()
    {
        InvestigationReportPdf.TextObserver.Value = null;
        DemoFixture.Delete(_root);
    }

    private const string Investigator = "ion.popescu", Reviewer = "radu.stan", Approver = "maria.ionescu";

    private CaseWorkspace NewCase() =>
        CaseWorkspace.Create(Path.Combine(_root, Guid.NewGuid().ToString("N")[..6]), new CaseInfo { CaseId = "CASE-X7", Name = "caz de probă", CreatedAtUtc = DateTimeOffset.UtcNow, Host = "LAB-PC", Scope = TestScopes.Valid() });

    private static Finding F(string id, Severity severity) => new() { FindingId = id, RuleId = "R", Title = "constatarea " + id, Severity = severity, Description = "d" };

    private string Print(InvestigationResult r, ReportAudience audience = ReportAudience.Everything, PiiMasker? masker = null)
    {
        var text = "";
        InvestigationReportPdf.TextObserver.Value = t => text = t;
        InvestigationReportPdf.Write(r, Path.Combine(_root, Guid.NewGuid().ToString("N") + ".pdf"), "investigator", audience: audience, masker: masker);
        InvestigationReportPdf.TextObserver.Value = null;
        return text;
    }

    private static void SaysNoConclusion(ReportSummary s)
    {
        var all = string.Join("\n", [s.Verdict, s.Meaning, .. s.NextSteps, .. s.NotChecked]);
        foreach (var calm in new[] { "Nu s-a stabilit o compromitere", "nu este nevoie de o acțiune urgentă", "Nicio acțiune urgentă", "Nicio sursă lipsă raportată", "Nu s-a constatat nimic" })
            Assert.DoesNotContain(calm, all);
        Assert.Contains("Porniți din nou analiza, lăsați-o să se încheie, apoi faceți raportul din nou.", s.NextSteps);
    }

    [Theory]
    [InlineData(OperationState.Cancelled, "Oprit de operator; rezultatele parțiale nu sunt complete.", "Analiza nu s-a încheiat: a fost oprită de operator.")]
    [InlineData(OperationState.Failed, "Eroare internă în analiză (InvalidOperationException): discul este plin.", "Analiza nu s-a încheiat: eroare internă în analiză (InvalidOperationException): discul este plin.")]
    [InlineData(OperationState.Failed, "Analiza a început la 2026-12-23 10:00 și nu s-a încheiat: programul a fost închis sau calculatorul s-a oprit.", "Analiza a început la 2026-12-23 10:00 și nu s-a încheiat: programul a fost închis sau calculatorul s-a oprit.")]
    [InlineData(OperationState.Running, "Analiza rulează.", "Analiza nu s-a încheiat: analiza rulează.")]
    [InlineData(OperationState.Blocked, "Toate probele au fost refuzate de verificarea de integritate (2); nimic nu a fost parsat.", "Analiza nu s-a putut face: toate probele au fost refuzate de verificarea de integritate (2); nimic nu a fost parsat.")]
    [InlineData(OperationState.NotStarted, "Analiza nu a fost rulată pentru acest caz.", "Analiza nu a fost făcută pentru acest caz.")]
    public void The_verdict_of_an_analysis_that_did_not_end_begins_with_it_and_concludes_nothing(OperationState state, string reason, string said)
    {
        var none = new InvestigationResult { Case = NewCase(), State = state, StateReason = reason };
        var s = InvestigationReportText.Summarize(none, ReportIntegrity.Check(none));
        Assert.StartsWith(said, s.Verdict);
        Assert.Contains("nu se poate trage nicio concluzie", s.Verdict);
        SaysNoConclusion(s);

        var some = new InvestigationResult { Case = NewCase(), State = state, StateReason = reason };
        some.Findings.Add(F("F-0001", Severity.Low));
        s = InvestigationReportText.Summarize(some, ReportIntegrity.Check(some));
        Assert.StartsWith(said + " Ce urmează este ce s-a găsit până atunci sau la analiza dinainte. O constatare, niciuna de severitate ridicată sau critică", s.Verdict);
        SaysNoConclusion(s);
        foreach (var audience in new[] { ReportAudience.Everything, ReportAudience.Management })
        {
            var printed = Print(some, audience);
            Assert.Contains(said, printed);
            Assert.Contains(InvestigationReportText.GapsNotWhole, printed);
            Assert.DoesNotContain("Nicio sursă lipsă raportată", printed);
            Assert.DoesNotContain("nu este nevoie de o acțiune urgentă", printed);
        }
    }

    [Theory]
    [InlineData(OperationState.Failed, "Analiza a început la 2026-12-23 10:00 și nu s-a încheiat: programul a fost închis sau calculatorul s-a oprit. Constatările arătate sunt ale analizei dinainte.",
        "Analiza a început la 2026-12-23 10:00 și nu s-a încheiat: programul a fost închis sau calculatorul s-a oprit. Constatările arătate sunt ale analizei dinainte. O constatare")]
    [InlineData(OperationState.Cancelled, "Oprit de operator; rezultatele parțiale nu sunt complete. Constatările arătate sunt ale analizei dinainte.",
        "Analiza nu s-a încheiat: a fost oprită de operator. Constatările arătate sunt ale analizei dinainte. O constatare")]
    [InlineData(OperationState.Failed, "Constatările ultimei analize nu mai sunt în caz (Analysis/findings.json lipsește): rulați din nou analiza.",
        "Constatările ultimei analize nu mai sunt în caz (Analysis/findings.json lipsește): rulați din nou analiza. ")]
    [InlineData(OperationState.NotStarted, "Starea analizei este necunoscută: run_state.json nu este cel scris de analiza acestui caz și nu a fost citit.",
        "Nu se știe dacă analiza s-a încheiat: fișierul run_state.json nu este cel scris de analiza acestui caz. ")]
    public void The_verdict_says_of_which_analysis_the_findings_are_when_the_case_knows_it(OperationState state, string reason, string said)
    {
        var r = new InvestigationResult { Case = NewCase(), State = state, StateReason = reason };
        r.Findings.Add(F("F-0001", Severity.Low));
        var verdict = InvestigationReportText.Summarize(r, ReportIntegrity.Check(r)).Verdict;
        Assert.StartsWith(said, verdict);
        Assert.Equal(!reason.Contains("dinainte", StringComparison.Ordinal), verdict.Contains("până atunci sau la analiza dinainte", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(OperationState.Completed)]
    [InlineData(OperationState.Partial)]
    public void The_verdict_of_an_analysis_that_ended_is_not_changed(OperationState state)
    {
        var r = new InvestigationResult { Case = NewCase(), State = state, StateReason = "Analiza s-a încheiat (3 parsări). Aceasta nu verifică constatările." };
        r.Findings.Add(F("F-0001", Severity.Low));
        var s = InvestigationReportText.Summarize(r, ReportIntegrity.Check(r));
        Assert.StartsWith("Nu s-a stabilit o compromitere: 1 constatare", s.Verdict);
        Assert.Equal("", InvestigationReportText.NotFinished(r));
    }

    [Fact]
    public void A_case_reopened_after_a_stopped_analysis_says_it_before_the_old_findings()
    {
        var made = DemoPackage.Write(Path.Combine(_root, "demo"));
        var path = Path.Combine(made.Case.Root, "Analysis", "run_state.json");
        File.SetAttributes(path, FileAttributes.Normal);
        void Save(OperationState state, string reason) => File.WriteAllText(path, JsonSerializer.Serialize(new RunState(made.Case.Info.CaseId, state, reason, DateTimeOffset.UtcNow)));
        ReportSummary Reopened()
        {
            var r = CaseLoader.Open(made.Case.Root, recheck: false).Case!.Result;
            return InvestigationReportText.Summarize(r, ReportIntegrity.Check(r));
        }

        Assert.StartsWith("Există ", Reopened().Verdict);
        Save(OperationState.Cancelled, "Oprit de operator; rezultatele parțiale nu sunt complete.");
        Assert.StartsWith("Analiza nu s-a încheiat: a fost oprită de operator. Ce urmează este ce s-a găsit până atunci sau la analiza dinainte. Există ", Reopened().Verdict);
        File.Delete(path);
        Assert.StartsWith("Nu se știe dacă analiza s-a încheiat: din caz lipsește fișierul run_state.json. ", Reopened().Verdict);
    }

    // ---- T10-2 ----

    private static CaseWorkflow Team(CaseWorkspace ws, params (string Account, CaseRole Role)[] people)
    {
        var wf = new CaseWorkflow(ws);
        foreach (var (account, role) in people) Ok(wf.AddParticipant(people[0].Account, account, role));
        foreach (var to in new[] { CaseStage.Triage, CaseStage.Investigation, CaseStage.Review }) Ok(wf.Move(people[0].Account, to));
        return wf;
    }

    private static void Ok(StateResult r) => Assert.True(r.Ok, r.Reason);

    private InvestigationResult Result(CaseWorkspace ws)
    {
        var r = new InvestigationResult { Case = ws, State = OperationState.Completed, StateReason = "Analiza s-a încheiat." };
        r.Findings.AddRange([F("F-0001", Severity.Low), F("F-0002", Severity.Low)]);
        return r;
    }

    [Fact]
    public void A_closed_case_says_who_closed_it_who_approved_and_what_was_decided_and_the_masked_report_names_nobody()
    {
        var ws = NewCase();
        var wf = Team(ws, (Investigator, CaseRole.Investigator), (Reviewer, CaseRole.Reviewer), (Approver, CaseRole.Approver));
        Ok(wf.ReviewFinding(Reviewer, "F-0001", FindingDecision.Confirmed, "văzută și în jurnalul serverului"));
        Ok(wf.ReviewFinding(Reviewer, "F-0002", FindingDecision.FalsePositive, "programul este al unității"));
        Ok(wf.ReviewFinding(Reviewer, "F-0009", FindingDecision.Confirmed, "dată la analiza dinainte"));
        Ok(wf.Close(Approver, []).Result);

        var r = Result(ws);
        var full = Print(r);
        Assert.DoesNotContain("document în lucru", full);
        Assert.Matches(@"(?m)^\d+\. Închiderea cazului$", full);
        Assert.Matches($@"(?m)^Cazul este închis de {Approver}, la 20\d\d-[^\n]+, cu aprobarea unei a doua persoane \(la revizuire l-a trimis {Investigator}\)\.$", full);
        Assert.Contains("3 decizii asupra constatărilor (2 confirmate, 1 fals pozitiv):", full);
        Assert.Matches($@"(?m)^• F-0002: fals pozitiv, {Reviewer}, 20\d\d-[^\n]+\. Motivul: programul este al unității\.$", full);
        Assert.Matches($@"(?m)^• F-0009: [^\n]+ Constatarea cu acest număr nu mai este în raport\.$", full);

        var brief = Print(r, ReportAudience.Management);
        Assert.Single(brief.Split('\n'), l => l.Contains(Approver, StringComparison.Ordinal));
        Assert.Matches($@"(?m)^Închiderea cazului: Cazul este închis de {Approver}, la [^\n]+ cu aprobarea unei a doua persoane [^\n]+ 3 decizii asupra constatărilor \(2 confirmate, 1 fals pozitiv\)\.$", brief);

        var masked = Print(r, masker: new PiiMasker());
        Assert.Matches(@"(?m)^Cazul este închis de Utilizator-?_?\d+, la ", masked);
        foreach (var who in new[] { Investigator, Reviewer, Approver, "popescu", "ionescu" }) Assert.DoesNotContain(who, masked, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_case_closed_by_its_only_person_says_that_nobody_else_approved()
    {
        var ws = NewCase();
        var wf = Team(ws, (Investigator, CaseRole.Investigator), (Investigator, CaseRole.Reviewer), (Investigator, CaseRole.Approver));
        Ok(wf.Close(Investigator, []).Result);
        var printed = Print(Result(ws));
        Assert.Contains("fără a doua persoană: cine l-a investigat l-a și închis.", printed);
        Assert.DoesNotContain("cu aprobarea unei a doua persoane", printed);
        Assert.Contains("Nicio decizie asupra constatărilor nu este înregistrată.", printed);
    }

    [Fact]
    public void A_reopened_case_is_a_working_document_that_says_who_reopened_it_and_why()
    {
        var ws = NewCase();
        var wf = Team(ws, (Investigator, CaseRole.Investigator), (Approver, CaseRole.Approver));
        Assert.Contains("Închiderea cazului: Cazul nu este închis: document în lucru. Etapa: Revizuire", Print(Result(ws), ReportAudience.Management));
        Ok(wf.Close(Approver, []).Result);
        var again = CaseLoader.Open(ws.Root, recheck: false).Case!.Workspace;
        Ok(new CaseWorkflow(again).Move(Approver, CaseStage.Investigation, "a fost adusă o probă nouă"));

        var printed = Print(Result(again));
        Assert.Contains("Cazul nu este închis: document în lucru. Etapa: Investigație", printed);
        Assert.Matches($@"(?m)^Redeschis de {Approver}, la [^\n]+, după închiderea făcută de {Approver}, la [^\n]+\. Motivul: a fost adusă o probă nouă\.$", printed);
        Assert.Contains("A fost redeschis o dată.", Print(Result(again), ReportAudience.Management));
    }

    [Fact]
    public void A_decision_older_than_the_last_analysis_and_a_changed_log_are_said()
    {
        var ws = NewCase();
        var wf = Team(ws, (Investigator, CaseRole.Investigator), (Reviewer, CaseRole.Reviewer), (Approver, CaseRole.Approver));
        Ok(wf.ReviewFinding(Reviewer, "F-0001", FindingDecision.Confirmed, "verificată"));   // as the versions before 23.12.2026 wrote it: the finding is not named
        Assert.DoesNotContain("Nu se numără", Print(Result(ws)));
        ws.Audit("investigation.start", "a doua analiză");
        Assert.Contains("Nu se numără la constatarea din acest raport: decizia dată înaintea ultimei analize nu spune pentru care constatare a fost.", Print(Result(ws)));

        var lines = File.ReadAllLines(wf.LogPath);
        File.SetAttributes(wf.LogPath, FileAttributes.Normal);
        File.WriteAllLines(wf.LogPath, lines[..^1]);
        Assert.Contains("Jurnalul etapelor cazului este compromis (jurnal trunchiat)", Print(Result(ws)));
    }

    /// <summary>R19B-7: page 1 wrote „6 decizii” after an analysis that left one of them, while the section said of the others that they do not count.</summary>
    [Fact]
    public void Page_1_says_how_many_decisions_still_count_as_the_section_does()
    {
        var ws = NewCase();
        void Analysed(params Finding[] findings)
        {
            var path = Path.Combine(ws.Root, "Analysis", "findings.json");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, JsonSerializer.Serialize(new LogAnalyzer.Dfir.IO.FindingsFile { SchemaVersion = LogAnalyzer.Dfir.IO.SchemaVersions.Findings, Findings = [.. findings] }));
        }
        InvestigationResult With(params Finding[] findings)
        {
            var r = new InvestigationResult { Case = ws, State = OperationState.Completed, StateReason = "Analiza s-a încheiat." };
            r.Findings.AddRange(findings);
            return r;
        }
        var first = Enumerable.Range(1, 6).Select(i => F($"F-000{i}", Severity.Low)).ToArray();
        Analysed(first);
        var wf = Team(ws, (Investigator, CaseRole.Investigator), (Reviewer, CaseRole.Reviewer), (Approver, CaseRole.Approver));
        foreach (var f in first) Ok(wf.ReviewFinding(Reviewer, f, f.FindingId is "F-0001" or "F-0002" ? FindingDecision.FalsePositive : FindingDecision.Confirmed, "văzută"));
        Assert.EndsWith(" 6 decizii asupra constatărilor (4 confirmate, 2 fals pozitive).", PageOne(With(first)));   // all of them count: nothing more is said

        // the new analysis keeps one of the six under its number, gives two numbers to other findings and drops three
        Finding[] second = [first[0], new() { FindingId = "F-0002", RuleId = "R", Title = "altă constatare", Description = "d" }, new() { FindingId = "F-0003", RuleId = "R2", Title = first[2].Title, Description = "d" }];
        Analysed(second);
        var printed = Print(With(second));
        Assert.Equal(5, printed.Split('\n').Count(l => l.Contains("Nu se numără la constatarea din acest raport", StringComparison.Ordinal) || l.Contains("Constatarea cu acest număr nu mai este în raport.", StringComparison.Ordinal)));
        Assert.EndsWith(" 6 decizii asupra constatărilor (4 confirmate, 2 fals pozitive). Numai una se mai numără la constatările din acest raport.", PageOne(With(second)));

        Finding[] none = [new() { FindingId = "F-0001", RuleId = "R9", Title = "altceva", Description = "d" }];
        Analysed(none);
        Assert.EndsWith(" Niciuna nu se mai numără la constatările din acest raport.", PageOne(With(none)));
    }

    private string PageOne(InvestigationResult r) => Print(r, ReportAudience.Management).Split('\n').Single(l => l.StartsWith("Închiderea cazului: ", StringComparison.Ordinal)).TrimEnd();

    // ---- T17-2: a finding that the reviewer rejected was still told as grave, and its investigation was still asked for ----

    /// <summary>Two grave findings of one person, each with its own advice; the decision, when there is one, is about the first.</summary>
    private InvestigationResult TwoGrave(FindingDecision? decision, out CaseWorkflow wf)
    {
        static Finding Grave(string id, Severity severity, string did, string step, int hour) => new()
        {
            FindingId = id, RuleId = "R-" + id, Title = "constatarea " + id, Severity = severity, Description = "d", User = "ana.pop", PlainWhat = did, RecommendedNextSteps = [step],
            FirstSeenUtc = new DateTimeOffset(2026, 12, 21, hour, 0, 0, TimeSpan.Zero), LastSeenUtc = new DateTimeOffset(2026, 12, 21, hour, 0, 0, TimeSpan.Zero),
        };
        var r = new InvestigationResult { Case = NewCase(), State = OperationState.Completed, StateReason = "Analiza s-a încheiat." };
        r.Findings.AddRange([Grave("F-0001", Severity.Critical, "a oprit antivirusul", "Izolați stația de rețea.", 8), Grave("F-0002", Severity.High, "a conectat un stick", "Întrebați persoana despre stick.", 9)]);
        wf = Team(r.Case, (Investigator, CaseRole.Investigator), (Reviewer, CaseRole.Reviewer), (Approver, CaseRole.Approver));
        if (decision is { } d) Ok(wf.ReviewFinding(d == FindingDecision.Waived ? Approver : Reviewer, r.Findings[0], d, "oprirea era planificată"));
        return r;
    }

    private static ReportSummary Told(InvestigationResult r) => InvestigationReportText.Summarize(r, ReportIntegrity.Check(r));

    [Fact]
    public void A_grave_finding_that_the_reviewer_rejected_is_told_apart_with_the_decision_and_nothing_is_asked_about_it()
    {
        var r = TwoGrave(FindingDecision.FalsePositive, out _);
        var s = Told(r);
        Assert.StartsWith("Există o constatare de severitate ridicată sau critică: ", s.Verdict);
        Assert.Contains(" Încă una este respinsă de revizor ca fals pozitiv. ", s.Verdict);
        Assert.Equal((0, 0, 1), (s.CriticalConfirmed, s.CriticalIndicative, s.HighConfirmed + s.HighIndicative));
        Assert.DoesNotContain(s.Serious, l => l.Contains("F-0001", StringComparison.Ordinal));
        Assert.Contains(s.Serious, l => l.Contains("F-0002", StringComparison.Ordinal));
        Assert.EndsWith($"(respinsă de revizor ca fals pozitiv: {Reviewer}; F-0001)", Assert.Single(s.Rejected));
        Assert.DoesNotContain(s.NextSteps, l => l.Contains("Izolați stația", StringComparison.Ordinal));
        Assert.Contains(s.NextSteps, l => l.StartsWith("Întrebați persoana despre stick.", StringComparison.Ordinal));

        var story = Assert.Single(InvestigationReportText.PeopleStories(r.Findings, TimeZoneInfo.Utc, null, ClosureSection.Rejected(r.Case, r.Findings)));
        Assert.Equal(1, story.Serious);
        Assert.EndsWith($" — respinsă de revizor ca fals pozitiv: {Reviewer}", story.Lines.Single(l => l.FindingId == "F-0001").Sentence);
        Assert.EndsWith(" (ridicată)", story.Lines.Single(l => l.FindingId == "F-0002").Sentence);
    }

    [Theory]
    [InlineData(ReportAudience.Everything)]
    [InlineData(ReportAudience.Management)]
    [InlineData(ReportAudience.Legal)]
    [InlineData(ReportAudience.Audit)]
    [InlineData(ReportAudience.ItSecurity)]
    [InlineData(ReportAudience.IncidentResponse)]
    [InlineData(ReportAudience.Forensic)]
    public void Every_kind_of_report_says_the_decision_and_leaves_out_the_advice(ReportAudience audience)
    {
        var printed = Print(TwoGrave(FindingDecision.FalsePositive, out _), audience);
        Assert.Contains("Există o constatare de severitate ridicată sau critică", printed);
        Assert.Contains(InvestigationReportText.RejectedHeading, printed);
        Assert.Contains($"respinsă de revizor ca fals pozitiv: {Reviewer}; F-0001", printed);
        Assert.Contains("Întrebați persoana despre stick.", printed);
        Assert.DoesNotContain("Izolați stația", printed);
        Assert.DoesNotMatch(@"\(critică[^)\n]*F-0001\)", printed);

        // a finding without a decision, or a confirmed one, stays as it was
        foreach (var decision in new FindingDecision?[] { null, FindingDecision.Confirmed })
        {
            printed = Print(TwoGrave(decision, out _), audience);
            Assert.Contains("Există 2 constatări de severitate ridicată sau critică", printed);
            Assert.Contains("Izolați stația", printed);
            Assert.DoesNotContain("respinsă de revizor", printed);
            Assert.DoesNotContain(InvestigationReportText.RejectedHeading, printed);
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData(FindingDecision.Confirmed)]
    [InlineData(FindingDecision.NeedsMoreEvidence)]
    [InlineData(FindingDecision.Waived)]
    public void A_finding_that_was_not_rejected_is_told_as_grave(FindingDecision? decision)
    {
        var s = Told(TwoGrave(decision, out _));
        Assert.StartsWith("Există 2 constatări de severitate ridicată sau critică: ", s.Verdict);
        Assert.DoesNotContain("respins", s.Verdict);
        Assert.Empty(s.Rejected);
        Assert.Equal(["F-0001", "F-0002"], s.NamedFindings);
        Assert.Contains(s.NextSteps, l => l.StartsWith("Izolați stația de rețea.", StringComparison.Ordinal));
    }

    [Fact]
    public void When_every_grave_finding_is_rejected_none_is_told_as_grave_and_a_cut_log_rejects_nothing()
    {
        var r = TwoGrave(FindingDecision.FalsePositive, out var wf);
        Ok(wf.ReviewFinding(Reviewer, r.Findings[1], FindingDecision.FalsePositive, "stick-ul este al unității"));
        var s = Told(r);
        Assert.StartsWith("Nu s-a stabilit o compromitere: 2 constatări, niciuna de severitate ridicată sau critică în afară de 2 respinse de revizor ca fals pozitive.", s.Verdict);
        Assert.Equal(2, s.Rejected.Count);
        Assert.Empty(s.NamedFindings);
        foreach (var audience in Enum.GetValues<ReportAudience>())
        {
            var printed = Print(r, audience);
            Assert.DoesNotContain("Izolați stația", printed);
            Assert.DoesNotContain("Întrebați persoana", printed);
            Assert.DoesNotContain(InvestigationReportText.MistakesNone, printed);   // something was found, and it was looked at
        }
        Assert.DoesNotContain(Reviewer, Print(r, masker: new PiiMasker()), StringComparison.OrdinalIgnoreCase);

        // the log of the stages was cut: its decisions cannot be relied on, so nothing is taken off the first page
        var lines = File.ReadAllLines(wf.LogPath);
        File.SetAttributes(wf.LogPath, FileAttributes.Normal);
        File.WriteAllLines(wf.LogPath, lines[..^1]);
        Assert.StartsWith("Există 2 constatări de severitate ridicată sau critică: ", Told(r).Verdict);
    }

    [Fact]
    public void A_case_whose_stages_were_never_started_has_no_section_about_its_closing()
    {
        var ws = NewCase();
        Assert.Null(ClosureSection.Of(ws, closed: false));
        Assert.DoesNotContain(ClosureSection.Heading, Print(Result(ws)));
    }
}
