using System.Text.Json;
using System.Text.Json.Nodes;
using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.IO;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Privacy;
using LogAnalyzer.Dfir.Registers;
using LogAnalyzer.Dfir.Reporting;
using LogAnalyzer.Dfir.Tests.Demo;
using LogAnalyzer.Dfir.Windows.Acquisition;
using LogAnalyzer.Dfir.Windows.Investigation;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>
/// R21B-1: a finding rejected as „fals pozitiv” stayed rejected after a new analysis that added other events to it, because only its rule and title were compared: new grave evidence left page 1 without
/// anybody having judged it. R21B-2: the report accepted a rejection that the closing list refuses. A decision counts for what the reviewer had seen, given by who may give it, in every place the same.
/// </summary>
public sealed class DecisionForEvidenceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"ladfir_decision_{Guid.NewGuid():N}");

    public void Dispose()
    {
        InvestigationReportPdf.TextObserver.Value = null;
        DemoFixture.Delete(_root);
    }

    private const string Ana = "ana", Radu = "radu", Maria = "maria";
    private const string OtherEvidence = "decizia dată era pentru alte probe; hotărâți din nou";
    private const string Changed = "după decizie s-a schimbat constatarea (severitatea, orele, stația, persoana sau descrierea ei); hotărâți din nou";
    private static readonly DateTimeOffset T0 = new(2026, 12, 21, 8, 0, 0, TimeSpan.Zero);

    private static void Ok(StateResult r) => Assert.True(r.Ok, r.Reason);

    private static EvidenceRef Event(int n) => new("EV-0001", $"înregistrarea {n}", $"evenimentul {n}", new string('a', 64), $"text {n}");

    private static Finding Grave(string id = "F-0001", int events = 1, Severity severity = Severity.Critical, string title = "Antivirus oprit", string host = "LAB-PC", string user = "ana.pop", DateTimeOffset? last = null, string? description = null) => new()
    {
        FindingId = id, RuleId = "AV-OFF", Title = title, Severity = severity, Host = host, User = user, PlainWhat = "a oprit antivirusul", RecommendedNextSteps = ["Izolați stația de rețea."],
        Description = description ?? $"{events} evenimente", FirstSeenUtc = T0, LastSeenUtc = last ?? T0, SupportingEvidence = [.. Enumerable.Range(1, events).Select(Event)],
    };

    private CaseWorkspace NewCase() => CaseWorkspace.Create(Path.Combine(_root, Guid.NewGuid().ToString("N")[..6]),
        new CaseInfo { CaseId = "CASE-N2", Name = "caz de probă", CreatedAtUtc = DateTimeOffset.UtcNow, Host = "LAB-PC", Scope = TestScopes.Valid() });

    private static CaseWorkflow InReview(CaseWorkspace ws, params (string Account, CaseRole Role)[] roles)
    {
        var wf = new CaseWorkflow(ws);
        foreach (var (account, role) in roles) Ok(wf.AddParticipant(Ana, account, role, true));
        foreach (var to in new[] { CaseStage.Triage, CaseStage.Investigation, CaseStage.Review }) Ok(wf.Move(Ana, to));
        return wf;
    }

    private static CaseWorkflow Team(CaseWorkspace ws) => InReview(ws, (Ana, CaseRole.Investigator), (Radu, CaseRole.Reviewer), (Maria, CaseRole.Approver));

    /// <summary>What an analysis leaves: the mark in the audit of the case and the findings in their file.</summary>
    private static InvestigationResult Analysed(CaseWorkspace ws, params Finding[] findings)
    {
        ws.Audit("investigation.start", "profile=Standard");
        var path = Path.Combine(ws.Root, "Analysis", "findings.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(new FindingsFile { SchemaVersion = SchemaVersions.Findings, Findings = [.. findings] }));
        var r = new InvestigationResult { Case = ws, State = OperationState.Completed, StateReason = "Analiza s-a încheiat." };
        r.Findings.AddRange(findings);
        return r;
    }

    private string Print(InvestigationResult r, ReportAudience audience = ReportAudience.Everything, PiiMasker? masker = null)
    {
        var text = "";
        InvestigationReportPdf.TextObserver.Value = t => text = t;
        InvestigationReportPdf.Write(r, Path.Combine(_root, Guid.NewGuid().ToString("N") + ".pdf"), "investigator", audience: audience, masker: masker);
        InvestigationReportPdf.TextObserver.Value = null;
        return text;
    }

    private static ChecklistItem Reviewed(CaseWorkflow wf, InvestigationResult r) => wf.Checklist(r.Findings).Items.Single(i => i.Id == "findings");

    private static void CountsEverywhere(CaseWorkflow wf, InvestigationResult r)
    {
        Assert.Null(wf.Load().OtherDecision(r.Findings[0]));
        Assert.Equal(["F-0001"], ClosureSection.Rejected(r.Case, r.Findings).Keys);
        Assert.Equal(ChecklistStatus.Pass, Reviewed(wf, r).Status);
    }

    /// <summary>The closing list, the first page, section 13 and page 1 of the management: all of them tell the finding as grave and say why the decision is not counted.</summary>
    private void CountsNowhere(CaseWorkflow wf, InvestigationResult r, string why)
    {
        var s = wf.Load();
        Assert.Null(s.ReviewOf(r.Findings[0]));
        Assert.Equal(why, s.OtherDecision(r.Findings[0]));
        Assert.Empty(ClosureSection.Rejected(r.Case, r.Findings));
        var line = Reviewed(wf, r);
        Assert.Equal(ChecklistStatus.Fail, line.Status);
        Assert.Contains($"; F-0001: {why}", line.Detail);

        var told = InvestigationReportText.Summarize(r, ReportIntegrity.Check(r));
        Assert.Empty(told.Rejected);
        Assert.Contains(told.Serious, l => l.Contains("F-0001", StringComparison.Ordinal));
        Assert.Contains($"Nu se numără la constatarea din acest raport: {why}.", Print(r));
        var management = Print(r, ReportAudience.Management);
        Assert.Contains("Niciuna nu se mai numără la constatările din acest raport.".Replace("Niciuna nu", s.Reviews.Count == 1 ? "Nu" : "Niciuna nu"), management);
        Assert.Contains("Izolați stația de rețea.", management);
        Assert.DoesNotContain("respinsă de revizor", management);
    }

    // ---- the value kept with the decision ----

    private static List<(string, string, string)> Prints(IEnumerable<Finding> findings) =>
        [.. findings.OrderBy(f => f.FindingId, StringComparer.Ordinal).Select(f => (f.FindingId, FindingPrint.Evidence(f), FindingPrint.Rest(f)))];

    /// <summary>The same probes give the same value: after the program is closed and opened, and after the case is analysed again. Otherwise every new analysis would ask for every decision again.</summary>
    [Fact]
    public void Every_finding_of_the_demonstration_has_the_same_value_read_back_and_after_a_new_analysis()
    {
        var first = DemoCase.Write(_root);
        var made = Prints(first.Findings);
        Assert.Equal((21, 21), (made.Count, made.Select(m => m.Item3).Distinct().Count()));
        var wf = InReview(first.Case, (Ana, CaseRole.Investigator), (Radu, CaseRole.Reviewer), (Maria, CaseRole.Approver));
        foreach (var f in first.Findings) Ok(wf.ReviewFinding(Radu, f, FindingDecision.FalsePositive, "verificată cu unitatea"));

        var reopened = CaseLoader.Open(first.Case.Root, recheck: false).Case!;
        Assert.Equal(made, Prints(reopened.Result.Findings));
        Assert.Equal(21, ClosureSection.Rejected(reopened.Workspace, reopened.Result.Findings).Count);

        var second = new InvestigationPipeline(DemoCase.Registry()).Run(reopened.Workspace, CollectionProfile.Standard, collect: false, mediaRegister: new MediaRegister(), usersRegister: new UsersRegister(), systemZone: DemoCase.Zone);
        Assert.Equal(made, Prints(second.Findings));
        Assert.Equal(21, ClosureSection.Rejected(second.Case, second.Findings).Count);
        Assert.Equal(made, Prints(CaseLoader.Open(first.Case.Root, recheck: false).Case!.Result.Findings));
    }

    [Fact]
    public void The_order_and_the_repetition_of_the_evidence_do_not_change_the_value_and_a_character_moved_from_one_text_to_the_next_does()
    {
        Finding With(params EvidenceRef[] evidence) => new() { FindingId = "F-0001", RuleId = "R", Title = "t", Description = "d", SupportingEvidence = [.. evidence] };
        Assert.Equal(FindingPrint.Evidence(With(Event(1), Event(2))), FindingPrint.Evidence(With(Event(2), Event(1), Event(2))));
        Assert.NotEqual(FindingPrint.Evidence(With(Event(1) with { Locator = "ab", Description = "c" })), FindingPrint.Evidence(With(Event(1) with { Locator = "a", Description = "bc" })));
        Assert.NotEqual(FindingPrint.Evidence(With(Event(1))), FindingPrint.Evidence(With(Event(1) with { Sha256 = new string('b', 64) })));
        Assert.NotEqual(FindingPrint.Evidence(With()), FindingPrint.Evidence(With(Event(1))));
        Assert.Matches("^[0-9a-f]{64}$", FindingPrint.Rest(With()));
    }

    /// <summary>A password is masked in memory and again when the file is read: the second time must change nothing, or the decision would be lost at the next start.</summary>
    [Theory]
    [InlineData("net use \\\\srv7\\date /user:ana.pop Parola!2026")]
    [InlineData("cmd /c sqlcmd -U sa -P \"Parola mea\" -S srv7 && curl -u ana.pop:Secret123 https://srv7/x?token=abcdef123456")]
    [InlineData("powershell -Command \"$p = ConvertTo-SecureString 'Parola!2026' -AsPlainText -Force\"")]
    public void A_finding_with_a_password_in_its_command_keeps_its_value_when_it_is_read_back(string command)
    {
        var f = SecretMask.Of(new Finding { FindingId = "F-0001", RuleId = "AV-OFF", Title = "Antivirus oprit", Severity = Severity.Critical, Description = "Comanda: " + command, SupportingEvidence = [new("EV-0001", "înregistrarea 1", command, "", command)] });
        Assert.DoesNotContain("Parola", f.Description + f.SupportingEvidence[0].Quote);
        var ws = NewCase();
        var wf = Team(ws);
        var r = Analysed(ws, f);
        Ok(wf.ReviewFinding(Radu, f, FindingDecision.FalsePositive, "comandă de administrare"));
        CountsEverywhere(wf, r);
        var read = FindingsFile.Read(Path.Combine(ws.Root, "Analysis", "findings.json")).Findings.Select(SecretMask.Of).ToList();
        Assert.Equal(Prints([f]), Prints(read));
        Assert.Equal(Prints([f]), Prints(read.Select(SecretMask.Of)));
    }

    // ---- a new analysis ----

    [Fact]
    public void The_same_evidence_analysed_again_keeps_the_decision()
    {
        var ws = NewCase();
        var wf = Team(ws);
        Ok(wf.ReviewFinding(Radu, Analysed(ws, Grave()).Findings[0], FindingDecision.FalsePositive, "oprire planificată"));
        var again = Analysed(ws, Grave());
        CountsEverywhere(wf, again);
        Assert.Contains("respinsă de revizor ca fals pozitiv: radu; F-0001", Print(again));
        Assert.DoesNotContain("Nu se numără", Print(again));
    }

    public static TheoryData<string, string> NewAnalyses => new()
    {
        { "one more event", OtherEvidence }, { "one event less", OtherEvidence }, { "another file", OtherEvidence },
        { "graver", Changed }, { "less grave", Changed }, { "a later event, not cited", Changed }, { "another station", Changed }, { "another person", Changed }, { "another description", Changed },
    };

    [Theory]
    [MemberData(nameof(NewAnalyses))]
    public void A_rejection_does_not_hide_what_a_new_analysis_brings(string what, string why)
    {
        var ws = NewCase();
        var wf = Team(ws);
        Ok(wf.ReviewFinding(Radu, Analysed(ws, Grave(events: 2, severity: Severity.High, description: "d")).Findings[0], FindingDecision.FalsePositive, "oprire planificată"));
        Finding now = what switch
        {
            "one more event" => Grave(events: 3, severity: Severity.High, description: "d"),
            "one event less" => Grave(events: 1, severity: Severity.High, description: "d"),
            "another file" => new() { FindingId = "F-0001", RuleId = "AV-OFF", Title = "Antivirus oprit", Severity = Severity.High, Host = "LAB-PC", User = "ana.pop", PlainWhat = "a oprit antivirusul", RecommendedNextSteps = ["Izolați stația de rețea."],
                                      Description = "d", FirstSeenUtc = T0, LastSeenUtc = T0, SupportingEvidence = [Event(1), Event(2) with { Sha256 = new string('c', 64) }] },
            "graver" => Grave(events: 2, severity: Severity.Critical, description: "d"),
            "less grave" => Grave(events: 2, severity: Severity.High, description: "d").WithSeverity(Severity.Medium, "recalibrată"),
            "a later event, not cited" => Grave(events: 2, severity: Severity.High, description: "d", last: T0.AddHours(3)),
            "another station" => Grave(events: 2, severity: Severity.High, description: "d", host: "LAB-PC2"),
            "another person" => Grave(events: 2, severity: Severity.High, description: "d", user: "ion.pop"),
            _ => Grave(events: 2, severity: Severity.High, description: "alta"),
        };
        var r = Analysed(ws, now);
        if (what != "less grave") { CountsNowhere(wf, r, why); return; }
        Assert.Equal(why, wf.Load().OtherDecision(now));   // below the threshold of the review: nothing is asked, and the decision still does not count for it
        Assert.Empty(ClosureSection.Rejected(ws, r.Findings));

        Ok(wf.ReviewFinding(Radu, now, FindingDecision.FalsePositive, "tot planificată"));
        CountsEverywhere(wf, r);
    }

    [Fact]
    public void Decided_again_it_counts_for_the_new_evidence()
    {
        var ws = NewCase();
        var wf = Team(ws);
        Ok(wf.ReviewFinding(Radu, Analysed(ws, Grave()).Findings[0], FindingDecision.FalsePositive, "oprire planificată"));
        var r = Analysed(ws, Grave(events: 2));
        CountsNowhere(wf, r, OtherEvidence);
        Ok(wf.ReviewFinding(Radu, r.Findings[0], FindingDecision.FalsePositive, "și a doua oprire era planificată"));
        CountsEverywhere(wf, r);
    }

    /// <summary>Two findings of one rule with one title: after a new analysis each has the number of the other. And two under one number, which a damaged file can hold: a decision takes off both or none.</summary>
    [Fact]
    public void Two_findings_with_one_title_never_take_each_others_decision()
    {
        Finding stick = Grave(), other = Grave("F-0002", events: 3);
        var ws = NewCase();
        var wf = Team(ws);
        Analysed(ws, stick, other);
        Ok(wf.ReviewFinding(Radu, stick, FindingDecision.FalsePositive, "oprire planificată"));
        var swapped = Analysed(ws, Grave(events: 3), Grave("F-0002"));
        CountsNowhere(wf, swapped, OtherEvidence);

        Assert.Equal(["F-0001"], ClosureSection.Rejected(ws, [stick, other]).Keys);
        Assert.Empty(ClosureSection.Rejected(ws, [stick, Grave(events: 3)]));
        Assert.Empty(ClosureSection.Rejected(ws, [Grave(events: 3), stick]));
    }

    // ---- older versions, a changed log ----

    /// <summary>Rewrites the last line of the log as another hand or another version would leave it, with a correct hash.</summary>
    private static void Rewrite(CaseWorkflow wf, Action<JsonObject> change, bool rehash = true)
    {
        var lines = File.ReadAllLines(wf.LogPath);
        var o = JsonNode.Parse(lines[^1])!.AsObject();
        var hash = o["hash"]!.DeepClone();
        o.Remove("hash");
        change(o);
        o["hash"] = rehash ? HashChain.HashOf(o) : hash;
        lines[^1] = o.ToJsonString();
        File.SetAttributes(wf.LogPath, FileAttributes.Normal);
        File.WriteAllLines(wf.LogPath, lines);
    }

    /// <summary>The version before this one wrote the rule and the title, without what the reviewer had seen: such a decision holds until the case is analysed again, then it is asked for.</summary>
    [Fact]
    public void A_decision_of_an_older_version_holds_until_the_case_is_analysed_again()
    {
        var ws = NewCase();
        var wf = Team(ws);
        var r = Analysed(ws, Grave());
        Ok(wf.ReviewFinding(Radu, r.Findings[0], FindingDecision.FalsePositive, "oprire planificată"));
        Rewrite(wf, o => { Assert.True(o.Remove("evidenceSha256") && o.Remove("findingSha256")); });
        var s = wf.Load();
        Assert.Equal((ChainStatus.Valid, "AV-OFF", null), (s.Chain!.Status, s.Reviews["F-0001"].RuleId, s.Reviews["F-0001"].EvidenceSha256));
        CountsEverywhere(wf, r);
        CountsNowhere(wf, Analysed(ws, Grave()), "decizia dată înaintea ultimei analize nu spune pentru ce probe a fost; hotărâți din nou");
    }

    /// <summary>The line as the version before this one reads it: the same members, without the two new ones.</summary>
    private sealed record OlderEvent(DateTimeOffset TimestampUtc, string Actor, string Kind, string Subject, string Value, string Reason) { public long Seq { get; init; } public string? Rule { get; init; } public string? Title { get; init; } }

    [Fact]
    public void An_older_version_reads_a_log_that_has_the_new_values()
    {
        var ws = NewCase();
        var wf = Team(ws);
        Ok(wf.ReviewFinding(Radu, Grave(), FindingDecision.FalsePositive, "oprire planificată"));
        var line = File.ReadAllLines(wf.LogPath)[^1];
        var e = JsonSerializer.Deserialize<OlderEvent>(line, Json.Options)!;
        Assert.Equal((Radu, "finding.review", "F-0001", "FalsePositive", "AV-OFF", "Antivirus oprit"), (e.Actor, e.Kind, e.Subject, e.Value, e.Rule, e.Title));
        var o = JsonNode.Parse(line)!.AsObject();
        Assert.Equal((FindingPrint.Evidence(Grave()), FindingPrint.Rest(Grave())), ((string?)o["evidenceSha256"], (string?)o["findingSha256"]));
        Assert.DoesNotContain("Sha256\"", File.ReadAllLines(wf.LogPath)[0]);   // only a decision has them
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_changed_log_counts_for_nothing(bool cutShort)
    {
        var ws = NewCase();
        var wf = Team(ws);
        var r = Analysed(ws, Grave());
        Ok(wf.ReviewFinding(Radu, r.Findings[0], cutShort ? FindingDecision.FalsePositive : FindingDecision.Confirmed, "văzută"));
        if (!cutShort) Rewrite(wf, o => o["value"] = nameof(FindingDecision.FalsePositive), rehash: false);
        else
        {
            Ok(wf.ReviewFinding(Radu, r.Findings[0], FindingDecision.Confirmed, "de fapt este reală"));   // taken out again by whoever wants the rejection back
            var lines = File.ReadAllLines(wf.LogPath);
            File.SetAttributes(wf.LogPath, FileAttributes.Normal);
            File.WriteAllLines(wf.LogPath, lines[..^1]);
        }
        var s = wf.Load();
        Assert.Equal((ChainStatus.Broken, FindingDecision.FalsePositive), (s.Chain!.Status, s.Reviews["F-0001"].Decision));
        CountsNowhere(wf, r, "jurnalul fluxului de lucru este compromis");
    }

    // ---- closed, opened again, masked ----

    [Fact]
    public void The_decision_holds_in_a_closed_case_in_one_opened_again_and_in_a_masked_report()
    {
        var ws = NewCase();
        var wf = Team(ws);
        var r = Analysed(ws, Grave());
        Ok(wf.ReviewFinding(Radu, r.Findings[0], FindingDecision.FalsePositive, "oprire planificată"));
        Ok(wf.Close(Maria, r.Findings).Result);
        var closed = CaseLoader.Open(ws.Root, recheck: false).Case!;
        CountsEverywhere(new CaseWorkflow(closed.Workspace), closed.Result);
        Ok(new CaseWorkflow(closed.Workspace).Move(Maria, CaseStage.Investigation, "a fost adusă o probă nouă"));
        var opened = CaseLoader.Open(ws.Root, recheck: false).Case!;
        CountsEverywhere(new CaseWorkflow(opened.Workspace), opened.Result);

        var masked = Print(opened.Result, masker: new PiiMasker().KnownHost("LAB-PC").KnownUser("ana.pop"));
        Assert.Matches(@"respinsă de revizor ca fals pozitiv: [^\n]*; F-0001", masked);
        Assert.DoesNotContain("Nu se numără", masked);
        CountsNowhere(new CaseWorkflow(opened.Workspace), Analysed(opened.Workspace, Grave(events: 2)), OtherEvidence);
    }

    // ---- R21B-2: who gave it ----

    /// <summary>
    /// The only analyst of the case rejected a critical finding, then an approver came in: from then on two people work on it, so the closing asks for another person's decision, and the report must
    /// not have the finding off its first page meanwhile.
    /// </summary>
    [Fact]
    public void A_rejection_by_whoever_investigated_counts_in_the_report_only_while_it_counts_for_the_closing()
    {
        var ws = NewCase();
        var wf = InReview(ws, (Ana, CaseRole.Investigator), (Ana, CaseRole.Reviewer), (Ana, CaseRole.Approver));
        var r = Analysed(ws, Grave());
        Ok(wf.ReviewFinding(Ana, r.Findings[0], FindingDecision.FalsePositive, "eu am oprit antivirusul"));
        CountsEverywhere(wf, r);   // alone on an isolated station: allowed, and the report says that nobody else checked

        Ok(wf.AddParticipant(Ana, Maria, CaseRole.Approver, true));
        CountsNowhere(wf, r, "ana a investigat cazul, iar asupra constatărilor hotărăște altă persoană");
        Assert.False(wf.Close(Maria, r.Findings).Result.Ok);

        Ok(wf.AddParticipant(Maria, Radu, CaseRole.Reviewer, true));
        Ok(wf.ReviewFinding(Radu, r.Findings[0], FindingDecision.FalsePositive, "oprirea era planificată"));
        CountsEverywhere(wf, r);
    }

    /// <summary>A waiver is counted among the approved exceptions by the same rule.</summary>
    [Fact]
    public void A_waiver_that_does_not_count_is_not_told_as_an_approved_exception()
    {
        var ws = NewCase();
        var wf = Team(ws);
        var r = Analysed(ws, Grave());
        Ok(wf.ReviewFinding(Maria, r.Findings[0], FindingDecision.Waived, "acceptată de conducere"));
        Assert.Contains(wf.Checklist(r.Findings).Items, i => i.Id == "waivers");
        Assert.DoesNotContain(wf.Checklist([Grave(events: 2)]).Items, i => i.Id == "waivers");
    }
}
