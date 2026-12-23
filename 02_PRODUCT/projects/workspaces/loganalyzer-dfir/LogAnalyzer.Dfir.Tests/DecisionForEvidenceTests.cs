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

    /// <summary>
    /// Two findings of one rule with one title: after a new analysis each has the number of the other, and the decision goes with the one it was given for. And two under one number, which a damaged file
    /// can hold: a decision takes off both or none.
    /// </summary>
    [Fact]
    public void Two_findings_with_one_title_never_take_each_others_decision()
    {
        Finding stick = Grave(), other = Grave("F-0002", events: 3);
        var ws = NewCase();
        var wf = Team(ws);
        Analysed(ws, stick, other);
        Ok(wf.ReviewFinding(Radu, stick, FindingDecision.FalsePositive, "oprire planificată"));
        var swapped = Analysed(ws, Grave(events: 3), Grave("F-0002"));
        Assert.Equal((null, OtherEvidence), (Counts(wf, swapped.Findings[0]), wf.Load().OtherDecision(swapped.Findings[0])));
        Assert.Equal(["F-0002"], ClosureSection.Rejected(ws, swapped.Findings).Keys);
        Assert.Equal((ChecklistStatus.Fail, $"1 din 2 fără decizie: F-0001; F-0001: {OtherEvidence}"), (Reviewed(wf, swapped).Status, Reviewed(wf, swapped).Detail));
        Assert.Equal(["F-0001"], InvestigationReportText.Summarize(swapped, ReportIntegrity.Check(swapped)).NamedFindings);
        Assert.StartsWith("• F-0001 (acum F-0002): fals pozitiv, radu, ", Assert.Single(Listed(swapped)));

        Assert.Equal(["F-0001"], ClosureSection.Rejected(ws, [stick, other]).Keys);
        Assert.Empty(ClosureSection.Rejected(ws, [stick, Grave(events: 3)]));
        Assert.Empty(ClosureSection.Rejected(ws, [Grave(events: 3), stick]));
        Ok(wf.ReviewFinding(Radu, other, FindingDecision.FalsePositive, "și aceasta era planificată"));
        Assert.Empty(ClosureSection.Rejected(ws, [stick, Grave(events: 3)]));   // each has its own decision, and under one number only one of them could be told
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

    // ---- R22B-1: a decision follows its finding, whatever number the finding has after the next analysis ----

    private static Finding Stick(string id) => new()
    {
        FindingId = id, RuleId = "USB-NOU", Title = "Stick necunoscut", Severity = Severity.Critical, Host = "LAB-PC", User = "ana.pop", PlainWhat = "a conectat un stick necunoscut",
        RecommendedNextSteps = ["Întrebați persoana despre stick."], Description = "d", FirstSeenUtc = T0.AddHours(1), LastSeenUtc = T0.AddHours(1), SupportingEvidence = [Event(50)],
    };

    /// <summary>The decisions as section 13 lists them, one line each.</summary>
    private static string[] Listed(InvestigationResult r) =>
        [.. ClosureSection.Lines(ClosureSection.Of(r.Case, closed: false)!, r.Findings, TimeZoneInfo.Utc).Where(l => l.StartsWith("• ", StringComparison.Ordinal))];

    /// <summary>The sentence of page 1 about the closing.</summary>
    private static string PageOne(InvestigationResult r) => ClosureSection.Line(ClosureSection.Of(r.Case, closed: false)!, TimeZoneInfo.Utc);

    private static FindingDecision? Counts(CaseWorkflow wf, Finding f) => wf.Load().ReviewOf(f)?.Decision;

    /// <summary>What the reviewer measured: 21 decisions on the demonstration, one more service in the evidence, a new analysis. One decision of 22 still counted, though 19 findings had only another number.</summary>
    [Fact]
    public void One_more_service_in_the_evidence_moves_the_numbers_and_only_the_new_finding_is_asked()
    {
        var first = DemoCase.Write(_root);
        var wf = Team(first.Case);
        foreach (var f in first.Findings) Ok(wf.ReviewFinding(Radu, f, FindingDecision.FalsePositive, "verificată cu unitatea"));

        var more = Path.Combine(first.Case.RawDir("DATE SINTETICE"), "jurnal-System-2-DATE-SINTETICE.json");
        File.WriteAllBytes(more, JsonSerializer.SerializeToUtf8Bytes(new List<DemoEvent>
        {
            new("System", 7045, "Service Control Manager", 503, DemoStory.Update.AddMinutes(20), 4, new() { ["ServiceName"] = "DemoSync", ["ImagePath"] = @"C:\Users\Public\sync.exe", ["StartType"] = "auto start", ["AccountName"] = "LocalSystem" }),
        }));
        first.Case.RegisterStored(more, "evenimente-date-sintetice/jurnal-System-2-DATE-SINTETICE.json", "DATE SINTETICE", DemoEvents.SourceType, TemporalType.Historical, "Import", DfirInfo.ApplicationVersion,
            action: "imported", notes: "date sintetice", timezone: DemoCase.Zone);
        var second = new InvestigationPipeline(DemoCase.Registry()).Run(first.Case, CollectionProfile.Standard, collect: false, mediaRegister: new MediaRegister(), usersRegister: new UsersRegister(), systemZone: DemoCase.Zone);

        var fresh = Assert.Single(second.Findings, f => f.RuleId == "PERSIST-SERVICE-USERPATH");
        string Before(Finding f) => first.Findings.Single(x => (x.RuleId, x.Title) == (f.RuleId, f.Title)).FindingId;
        var old = second.Findings.Where(f => f != fresh).ToList();
        Assert.Equal((22, 21), (second.Findings.Count, old.Count));
        Assert.InRange(old.Count(f => Before(f) != f.FindingId), 15, 21);
        Assert.Contains(first.Findings, f => f.FindingId == fresh.FindingId);   // the number of the new one was that of a rejected one

        void OnlyTheNewOneIsAsked(CaseWorkspace ws, InvestigationResult r)
        {
            var flow = new CaseWorkflow(ws);
            var s = flow.Load();
            Assert.Equal([fresh.FindingId], r.Findings.Where(f => s.ReviewOf(f) is null).Select(f => f.FindingId));
            Assert.All(r.Findings.Where(f => f.FindingId != fresh.FindingId), f => Assert.Equal((f.RuleId, f.Title), (s.ReviewOf(f)!.RuleId, s.ReviewOf(f)!.Title)));
            Assert.Equal(21, ClosureSection.Rejected(ws, r.Findings).Count);
            Assert.StartsWith($"1 din {r.Findings.Count(f => f.Severity >= Severity.High)} fără decizie: {fresh.FindingId}; {fresh.FindingId}: decizia dată era pentru altă constatare („", Reviewed(flow, r).Detail);
            Assert.Equal([fresh.FindingId], InvestigationReportText.Summarize(r, ReportIntegrity.Check(r)).NamedFindings);
            Assert.EndsWith(" 21 de decizii asupra constatărilor (21 fals pozitive).", PageOne(r));   // all of them still count: nothing more is said
            var lines = Listed(r);
            Assert.Equal(21, lines.Length);
            Assert.DoesNotContain(lines, l => l.Contains("Nu se numără", StringComparison.Ordinal) || l.Contains("nu mai este în raport", StringComparison.Ordinal));
            Assert.All(old, f => Assert.Single(lines, l => l.StartsWith($"• {Before(f)}{(Before(f) == f.FindingId ? "" : $" (acum {f.FindingId})")}: fals pozitiv, radu, ", StringComparison.Ordinal)));
        }
        OnlyTheNewOneIsAsked(second.Case, second);
        var reopened = CaseLoader.Open(first.Case.Root, recheck: false).Case!;
        OnlyTheNewOneIsAsked(reopened.Workspace, reopened.Result);

        Ok(wf.ReviewFinding(Radu, fresh, FindingDecision.Confirmed, "serviciul nu este al unității"));
        Assert.EndsWith(" 22 de decizii asupra constatărilor (1 confirmată, 21 fals pozitive).", PageOne(second));
        Assert.Equal(2, Listed(second).Count(l => l.StartsWith($"• {fresh.FindingId}", StringComparison.Ordinal)));   // its own, and the one given to the finding that had its number
        Assert.Equal(21, ClosureSection.Rejected(second.Case, second.Findings).Count);
        Ok(wf.Close(Maria, second.Findings).Result);
    }

    [Fact]
    public void A_new_grave_finding_with_the_number_of_a_rejected_one_is_asked_and_stands_on_page_1()
    {
        var ws = NewCase();
        var wf = Team(ws);
        Ok(wf.ReviewFinding(Radu, Analysed(ws, Grave()).Findings[0], FindingDecision.FalsePositive, "oprire planificată"));
        var r = Analysed(ws, Stick("F-0001"), Grave("F-0002"));
        const string why = "decizia dată era pentru altă constatare („Antivirus oprit”)";
        Assert.Equal((null, FindingDecision.FalsePositive), (Counts(wf, r.Findings[0]), Counts(wf, r.Findings[1])));
        Assert.Equal((why, null), (wf.Load().OtherDecision(r.Findings[0]), wf.Load().OtherDecision(r.Findings[1])));
        Assert.Equal(["F-0002"], ClosureSection.Rejected(ws, r.Findings).Keys);

        Assert.Equal((ChecklistStatus.Fail, $"1 din 2 fără decizie: F-0001; F-0001: {why}"), (Reviewed(wf, r).Status, Reviewed(wf, r).Detail));
        Assert.False(wf.Close(Maria, r.Findings).Result.Ok);
        var told = InvestigationReportText.Summarize(r, ReportIntegrity.Check(r));
        Assert.Equal(["F-0001"], told.NamedFindings);
        Assert.EndsWith("(respinsă de revizor ca fals pozitiv: radu; F-0002)", Assert.Single(told.Rejected));
        var printed = Print(r);
        Assert.Contains("Întrebați persoana despre stick.", printed);
        Assert.DoesNotContain("Izolați stația de rețea.", printed);
        Assert.Matches(@"(?m)^• F-0001 \(acum F-0002\): fals pozitiv, radu, [^\n]+\. Motivul: oprire planificată\.$", printed);
        Assert.Matches(@"(?m)^Închiderea cazului: [^\n]+ O decizie asupra constatărilor \(1 fals pozitiv\)\.$", Print(r, ReportAudience.Management));

        Ok(wf.ReviewFinding(Radu, r.Findings[0], FindingDecision.Confirmed, "stick-ul nu este al unității"));   // two decisions under one number, each for its own finding
        Assert.Equal((FindingDecision.Confirmed, FindingDecision.FalsePositive), (Counts(wf, r.Findings[0]), Counts(wf, r.Findings[1])));
        Assert.Collection(Listed(r), l => Assert.StartsWith("• F-0001 (acum F-0002): fals pozitiv, radu, ", l), l => Assert.StartsWith("• F-0001: confirmată, radu, ", l));
        Assert.EndsWith(" 2 decizii asupra constatărilor (1 confirmată, 1 fals pozitiv).", PageOne(r));
        Ok(wf.Close(Maria, r.Findings).Result);
    }

    [Fact]
    public void The_latest_decision_for_a_finding_counts_whatever_number_it_had_then()
    {
        var ws = NewCase();
        var wf = Team(ws);
        Ok(wf.ReviewFinding(Radu, Analysed(ws, Grave("F-0003")).Findings[0], FindingDecision.FalsePositive, "oprire planificată"));
        var r = Analysed(ws, Stick("F-0003"), Grave("F-0005"));
        Assert.Equal(FindingDecision.FalsePositive, Counts(wf, r.Findings[1]));
        Ok(wf.ReviewFinding(Radu, r.Findings[1], FindingDecision.Confirmed, "nu era planificată"));

        foreach (var number in new[] { "F-0005", "F-0003", "F-0004" })   // it stays, goes back to its first number, gets a third one
        {
            r = Analysed(ws, Grave(number));
            Assert.Equal(FindingDecision.Confirmed, Counts(wf, r.Findings[0]));
            Assert.Empty(ClosureSection.Rejected(ws, r.Findings));
            Assert.Equal([number], InvestigationReportText.Summarize(r, ReportIntegrity.Check(r)).NamedFindings);
            Assert.StartsWith($"• F-0005{(number == "F-0005" ? "" : $" (acum {number})")}: confirmată, radu, ", Assert.Single(Listed(r)));   // the one that was replaced stays in the log, not in the list
            Assert.EndsWith(" O decizie asupra constatărilor (1 confirmată).", PageOne(r));
        }
    }

    [Fact]
    public void A_finding_that_was_gone_for_one_analysis_has_its_decision_when_it_comes_back()
    {
        var ws = NewCase();
        var wf = Team(ws);
        Ok(wf.ReviewFinding(Radu, Analysed(ws, Grave("F-0002")).Findings[0], FindingDecision.FalsePositive, "oprire planificată"));
        Assert.EndsWith(" Constatarea cu acest număr nu mai este în raport.", Assert.Single(Listed(Analysed(ws, Stick("F-0001")))));
        var gone = Analysed(ws, Stick("F-0002"));
        Assert.EndsWith(" Nu se numără la constatarea din acest raport: decizia dată era pentru altă constatare („Antivirus oprit”).", Assert.Single(Listed(gone)));
        Assert.EndsWith(" O decizie asupra constatărilor (1 fals pozitiv). Nu se mai numără la constatările din acest raport.", PageOne(gone));
        Ok(wf.ReviewFinding(Radu, gone.Findings[0], FindingDecision.Confirmed, "stick-ul nu este al unității"));

        var back = Analysed(ws, Stick("F-0001"), Grave("F-0002"));
        Assert.Equal((FindingDecision.Confirmed, FindingDecision.FalsePositive), (Counts(wf, back.Findings[0]), Counts(wf, back.Findings[1])));
        Assert.Collection(Listed(back), l => Assert.StartsWith("• F-0002: fals pozitiv, radu, ", l), l => Assert.StartsWith("• F-0002 (acum F-0001): confirmată, radu, ", l));
    }

    /// <summary>The finding at the number of an old decision has its own one, given under another number: nobody is told to decide again.</summary>
    [Fact]
    public void A_decision_whose_finding_is_gone_does_not_ask_again_for_the_one_that_has_its_number()
    {
        var ws = NewCase();
        var wf = Team(ws);
        var two = Analysed(ws, Grave("F-0001"), Grave("F-0002", events: 3));
        foreach (var f in two.Findings) Ok(wf.ReviewFinding(Radu, f, FindingDecision.FalsePositive, "oprire planificată"));
        var r = Analysed(ws, Stick("F-0001"), Grave("F-0002"));   // the one with three events is gone, and the other one has its number
        Assert.Equal(["F-0002"], ClosureSection.Rejected(ws, r.Findings).Keys);
        Assert.Collection(Listed(r), l => Assert.EndsWith(". Motivul: oprire planificată.", l), l => Assert.EndsWith(" Nu se numără la constatarea din acest raport: decizia dată era pentru alte probe.", l));
        Assert.EndsWith(" 2 decizii asupra constatărilor (2 fals pozitive). Numai una se mai numără la constatările din acest raport.", PageOne(r));
    }

    /// <summary>The latest decision for the finding is the one that is looked at: when it does not count, the one before it does not come back.</summary>
    [Fact]
    public void Under_another_number_a_decision_of_whoever_investigated_does_not_count_and_a_broken_log_counts_for_nothing()
    {
        const string ion = "ion";
        var ws = NewCase();
        var wf = InReview(ws, (Ana, CaseRole.Investigator), (Radu, CaseRole.Reviewer), (ion, CaseRole.Reviewer), (Maria, CaseRole.Approver));
        Ok(wf.ReviewFinding(Radu, Analysed(ws, Grave()).Findings[0], FindingDecision.FalsePositive, "oprire planificată"));
        Ok(wf.ReviewFinding(ion, Analysed(ws, Stick("F-0001"), Grave("F-0002")).Findings[1], FindingDecision.FalsePositive, "am oprit eu antivirusul"));
        var r = Analysed(ws, Grave("F-0003"));
        Assert.Equal(["F-0003"], ClosureSection.Rejected(ws, r.Findings).Keys);

        Ok(wf.AddParticipant(Maria, ion, CaseRole.Investigator, true));
        void NotCounted(string why)
        {
            Assert.Equal((null, why), (Counts(wf, r.Findings[0]), wf.Load().OtherDecision(r.Findings[0])));
            Assert.Empty(ClosureSection.Rejected(ws, r.Findings));
            Assert.EndsWith($"F-0003: {why}", Reviewed(wf, r).Detail);
            var line = Assert.Single(Listed(r));
            Assert.StartsWith("• F-0002 (acum F-0003): fals pozitiv, ion, ", line);
            Assert.EndsWith($" Nu se numără la constatarea din acest raport: {why}.", line);
            Assert.EndsWith(" Nu se mai numără la constatările din acest raport.", PageOne(r));
        }
        NotCounted("ion a investigat cazul, iar asupra constatărilor hotărăște altă persoană");

        Rewrite(wf, o => o["reason"] = "schimbat", rehash: false);
        Assert.Equal(ChainStatus.Broken, wf.Load().Chain!.Status);
        NotCounted("jurnalul fluxului de lucru este compromis");
    }

    /// <summary>A decision that does not hold both values says nothing about the content: it holds under its number until the next analysis, as in the versions that wrote it so, and never under another one.</summary>
    [Theory]
    [InlineData("without both")]
    [InlineData("without the evidence")]
    [InlineData("without the rest")]
    [InlineData("empty")]
    public void A_decision_that_does_not_say_its_content_never_follows_a_finding(string what)
    {
        var ws = NewCase();
        var wf = Team(ws);
        Ok(wf.ReviewFinding(Radu, Analysed(ws, Grave()).Findings[0], FindingDecision.FalsePositive, "oprire planificată"));
        Rewrite(wf, o =>
        {
            if (what is "without both" or "without the evidence") Assert.True(o.Remove("evidenceSha256"));
            if (what is "without both" or "without the rest") Assert.True(o.Remove("findingSha256"));
            if (what == "empty") { o["evidenceSha256"] = ""; o["findingSha256"] = ""; }
        });
        Assert.Equal(ChainStatus.Valid, wf.Load().Chain!.Status);
        Assert.Equal(what == "empty" ? null : FindingDecision.FalsePositive, Counts(wf, Grave()));
        var r = Analysed(ws, Stick("F-0001"), Grave("F-0002"));
        Assert.Equal((null, null), (Counts(wf, r.Findings[0]), Counts(wf, r.Findings[1])));
        Assert.Empty(ClosureSection.Rejected(ws, r.Findings));
        Assert.StartsWith("2 din 2 fără decizie: F-0001, F-0002", Reviewed(wf, r).Detail);
    }

    /// <summary>The case was opened meanwhile in an older version, whose decision names only the number: it was the last word, so a rejection given before it does not come back.</summary>
    [Fact]
    public void A_later_decision_of_an_older_version_is_not_hidden_by_an_earlier_one_that_says_its_content()
    {
        var ws = NewCase();
        var wf = Team(ws);
        Ok(wf.ReviewFinding(Radu, Analysed(ws, Grave()).Findings[0], FindingDecision.FalsePositive, "oprire planificată"));
        var r = Analysed(ws, Stick("F-0001"), Grave("F-0002"));
        Ok(wf.ReviewFinding(Radu, "F-0002", FindingDecision.Confirmed, "nu era planificată"));
        Assert.Equal(FindingDecision.Confirmed, Counts(wf, r.Findings[1]));
        Assert.Empty(ClosureSection.Rejected(ws, r.Findings));

        r = Analysed(ws, Stick("F-0001"), Grave("F-0002"));
        Assert.Null(Counts(wf, r.Findings[1]));
        Assert.Equal("decizia dată înaintea ultimei analize nu spune pentru care constatare a fost", wf.Load().OtherDecision(r.Findings[1]));
        Assert.Empty(ClosureSection.Rejected(ws, r.Findings));
        Ok(wf.ReviewFinding(Radu, r.Findings[1], FindingDecision.FalsePositive, "era planificată"));
        Assert.Equal(["F-0005"], ClosureSection.Rejected(ws, Analysed(ws, Grave("F-0005")).Findings).Keys);
    }

    /// <summary>Two findings that say the same thing of the same evidence: what was decided about one was decided about both, and the list names both.</summary>
    [Fact]
    public void One_decision_serves_two_findings_with_the_same_content()
    {
        var ws = NewCase();
        var wf = Team(ws);
        var r = Analysed(ws, Grave("F-0001"), Grave("F-0002"));
        Ok(wf.ReviewFinding(Radu, r.Findings[0], FindingDecision.FalsePositive, "oprire planificată"));
        Assert.Equal(["F-0001", "F-0002"], ClosureSection.Rejected(ws, r.Findings).Keys);
        Assert.StartsWith("• F-0001 (și F-0002): fals pozitiv, radu, ", Assert.Single(Listed(r)));
        Assert.StartsWith("• F-0001 (acum F-0003, F-0004): fals pozitiv, radu, ", Assert.Single(Listed(Analysed(ws, Grave("F-0003"), Grave("F-0004")))));
    }

    /// <summary>A sentence that cites other findings by number says the same when only their numbers moved; another hour, title or link of theirs, and a number that is not a link, are seen as before.</summary>
    [Fact]
    public void The_numbers_of_the_cited_findings_do_not_enter_the_value()
    {
        static Finding Cites(string link, string text, string evidence = "conectare") => new()
        {
            FindingId = "F-0009", RuleId = "EXEC-USERPATH-CORRELATED", Title = "t", Description = text, RelatedFindingIds = [link], SupportingEvidence = [Event(1) with { Description = evidence }],
        };
        static (string, string) Of(Finding f) => (FindingPrint.Evidence(f), FindingPrint.Rest(f));
        var before = Of(Cites("F-0002", "Rulat. Legături: F-0002, 2026-12-21 10:46: Activitate planificată."));
        Assert.Equal(before, Of(Cites("F-0013", "Rulat. Legături: F-0013, 2026-12-21 10:46: Activitate planificată.")));
        Assert.NotEqual(before, Of(Cites("F-0013", "Rulat. Legături: F-0013, 2026-12-21 10:47: Activitate planificată.")));
        Assert.NotEqual(before, Of(Cites("F-0013", "Rulat. Legături: F-0013, 2026-12-21 10:46: Serviciu.")));
        Assert.NotEqual(before, Of(Cites("F-0013", "Rulat. Legături: F-0002, 2026-12-21 10:46: Activitate planificată.")));
        Assert.NotEqual(Of(Cites("F-0002", @"Rulat C:\F-0002.exe")), Of(Cites("F-0003", @"Rulat C:\F-0003.exe")));
        Assert.Equal(Of(Cites("F-0002", "d", "excludere (prima detecție: F-0002, 2026-12-21)")), Of(Cites("F-0003", "d", "excludere (prima detecție: F-0003, 2026-12-21)")));
        Assert.Equal(Of(Cites("F-0002", "Aceeași adresă apare și în CRED-BRUTEFORCE F-0002, în aceeași perioadă.")), Of(Cites("F-0003", "Aceeași adresă apare și în CRED-BRUTEFORCE F-0003, în aceeași perioadă.")));
        // the list of links is in a file of the case: only a number of a finding can be passed over (review R24, 4)
        Assert.All(new[] { "nesemnat", "F-", "F-00x2" }, word => Assert.NotEqual(Of(Cites(word, $"Program {word}, rulat.")), Of(Cites("F-0002", "Program , rulat."))));
    }

    /// <summary>The findings that tell a sequence cite the numbers of its steps too („constatări F-0002, F-0003)”): the text is the one written by the rule.</summary>
    [Fact]
    public void The_numbers_of_the_steps_of_a_sequence_do_not_enter_the_value()
    {
        static Finding Told(int from, List<TimelineEvent> events)
        {
            string Next() => $"F-{++from:D4}";
            List<Finding> found = [.. Wp14Rules.Run(events, Next, new Wp14Input { Scope = Wp14b.Scope() }), Wp14b.Gap("Audit dispozitive amovibile", 10, 120, Next())];
            return Assert.Single(SequenceRules.Run(events, found, Next, new SequenceInput { Scope = Wp14b.Scope() }));
        }
        static (string, string) Of(Finding f) => (FindingPrint.Evidence(f), FindingPrint.Rest(f));
        List<TimelineEvent> stick = [W14.Usb("AA001", 30, letter: "E:")];
        var (before, after) = (Told(0, stick), Told(10, stick));
        Assert.All(before.RelatedFindingIds, id => Assert.Contains($" {id}", before.Description));
        Assert.All(before.RelatedFindingIds, id => Assert.DoesNotContain(id, after.Description));
        Assert.Equal(Of(before), Of(after));
        Assert.NotEqual(Of(before), Of(Told(10, [W14.Usb("AA001", 31, letter: "E:")])));
    }

    /// <summary>Neither its number nor what it says is that of the decision: it is asked, and the decision is listed under the number that it was given with.</summary>
    [Fact]
    public void A_finding_that_moved_and_has_one_more_event_is_decided_again()
    {
        var ws = NewCase();
        var wf = Team(ws);
        Ok(wf.ReviewFinding(Radu, Analysed(ws, Grave("F-0001")).Findings[0], FindingDecision.FalsePositive, "oprire planificată"));
        var r = Analysed(ws, Stick("F-0001"), Grave("F-0002", events: 2));
        Assert.Empty(ClosureSection.Rejected(ws, r.Findings));
        Assert.All(r.Findings, f => Assert.Null(Counts(wf, f)));
        Assert.StartsWith("2 din 2 fără decizie: F-0001, F-0002; F-0001: decizia dată era pentru altă constatare („Antivirus oprit”)", Reviewed(wf, r).Detail);
        Assert.Matches(@"^• F-0001: fals pozitiv, radu, .+ Nu se numără la constatarea din acest raport: decizia dată era pentru altă constatare", Assert.Single(Listed(r)));
    }
}
