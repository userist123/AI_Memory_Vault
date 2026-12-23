using System.IO;
using System.Linq;
using LogAnalyzer.Dfir.Auth;
using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Windows.Investigation;
using LogAnalyzer.UI.Services;
using LogAnalyzer.UI.ViewModels;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>Wave 19, „Flux de lucru”: a participant is an account of the station, the answer stands beside the button, a decision holds for its finding, a closed case says how it is reopened.</summary>
[Collection("CollectAllState")]
public sealed class WorkflowTabWave19Tests : IDisposable
{
    private readonly GapsTestKit _k = new();
    public void Dispose() { CollectAllState.Instance.Clear(); _k.Dispose(); }

    private static readonly AuthAccount[] Station =
    [
        new() { Account = "aprobator.demo", Person = "Maria Ionescu" }, new() { Account = "ofiter.demo", Person = "Ion Popescu" },
        new() { Account = "ion.vechi", Person = "Vasile Ene", Disabled = true },
    ];

    private static string Me => OperatorIdentity.Who;

    private static Finding F(string id, string rule, string title, Severity severity = Severity.High) => new() { FindingId = id, RuleId = rule, Title = title, Severity = severity, Description = "d" };

    private static InvestigationViewModel Page(string root, params Finding[] findings)
    {
        var loaded = CaseLoader.OpenAsync(root).GetAwaiter().GetResult().Case!;
        loaded.Result.Findings.AddRange(findings);
        var page = new InvestigationViewModel { StationAccounts = () => Station };
        Assert.True(page.ShowLoaded(loaded));
        return page;
    }

    private static void Add(InvestigationViewModel page, string account, CaseRole role)
    {
        page.NewParticipantAccount = account;
        page.NewParticipantRole = (int)role;
        page.WorkflowAddParticipantCommand.Execute(null);
    }

    private CaseWorkspace Case()
    {
        var ws = _k.Case(_k.File("a.bin", "alpha"));
        ws.Recheck();
        return ws;
    }

    private static void ToReview(CaseWorkspace ws)
    {
        foreach (var to in new[] { CaseStage.Triage, CaseStage.Investigation, CaseStage.Review })
            Assert.True(new CaseWorkflow(ws).Move(Me, to) is { Ok: true }, to.ToString());
    }

    // ---- T10-3 ----

    [Fact]
    public void The_accounts_of_the_station_are_offered_and_the_chosen_line_gives_the_account()
    {
        var ws = Case();
        var page = Page(ws.Root);
        Assert.Equal(["Ion Popescu (ofiter.demo)", "Maria Ionescu (aprobator.demo)"], page.WorkflowAccounts);   // a disabled account is not offered
        foreach (var (typed, account) in new[] { ("Maria Ionescu (aprobator.demo)", "aprobator.demo"), ("OFITER.demo", "ofiter.demo"), ("maria ionescu", "aprobator.demo") })
            Assert.Equal(account, InvestigationViewModel.AccountOf(typed, Station)!.Account);
        Assert.Null(InvestigationViewModel.AccountOf("Maria Ionescu", [.. Station, new() { Account = "maria.doi", Person = "Maria Ionescu" }]));   // two people with this name: it is asked

        Add(page, "Maria Ionescu (aprobator.demo)", CaseRole.Auditor);
        Assert.Equal(("aprobator.demo", CaseRole.Auditor), (page.WorkflowParticipants.Single().Account, page.WorkflowParticipants.Single().Role));
        Assert.Equal("Maria Ionescu (aprobator.demo): auditor", page.WorkflowParticipants.Single().Text);
        Assert.Equal("", page.ParticipantQuestion);
        Assert.True(new CaseWorkflow(ws).Load().History.Single().AccountKnown);
    }

    [Fact]
    public void A_name_that_is_no_account_is_asked_about_and_there_is_a_way_back()
    {
        var ws = Case();
        var page = Page(ws.Root);
        Add(page, "", CaseRole.Investigator);
        Add(page, "Elena Marin", CaseRole.Approver);
        Assert.Single(page.WorkflowParticipants);   // nothing was added
        Assert.Contains("„Elena Marin” nu este un cont al acestei stații", page.ParticipantQuestion);
        Assert.Contains("nimeni altcineva nu mai adaugă participanți", page.ParticipantQuestion);
        Assert.Contains("„Adaugă totuși”", page.ParticipantQuestion);

        page.NewParticipantAccount = "Elena";   // another text: the old question does not stay over it
        Assert.Equal("", page.ParticipantQuestion);
        page.WorkflowAddAnywayCommand.Execute(null);
        Assert.Single(page.WorkflowParticipants);

        Add(page, "Elena Marin", CaseRole.Approver);
        page.WorkflowAddAnywayCommand.Execute(null);
        var wrong = page.WorkflowParticipants.Single(p => p.Role == CaseRole.Approver);
        Assert.Equal(("Elena Marin: aprobator · cont inexistent pe această stație", true), (wrong.Text, wrong.MayBeTakenOut));
        Assert.Equal(("", ""), (page.ParticipantQuestion, page.NewParticipantAccount));

        page.WorkflowTakeOutCommand.Execute(wrong);
        Assert.True(page.IsTakingOut);
        page.WorkflowTakeOutConfirmCommand.Execute(null);
        Assert.Contains("motivul retragerii lipsește", page.ParticipantAnswer);
        Assert.True(page.IsTakingOut);
        page.TakeOutReason = "am scris numele în locul contului";
        page.WorkflowTakeOutConfirmCommand.Execute(null);
        Assert.False(page.IsTakingOut);
        Assert.Equal(Me, page.WorkflowParticipants.Single().Account);
        Assert.Contains("a retras pe Elena Marin din rolul de aprobator: am scris numele în locul contului", page.WorkflowHistory[0].What);

        // the only analyst of the station can close the case again
        Add(page, "", CaseRole.Approver);
        ToReview(ws);
        page.WorkflowCloseCommand.Execute(null);
        Assert.StartsWith("Cazul este închis.", page.WorkflowStatus);
    }

    [Fact]
    public void A_disabled_account_and_a_list_that_cannot_be_read_are_asked_about_too()
    {
        var page = Page(Case().Root);
        Add(page, "ion.vechi", CaseRole.Reviewer);
        Assert.Contains("Contul Vasile Ene (ion.vechi) este dezactivat", page.ParticipantQuestion);
        page.StationAccounts = () => null;
        Add(page, "aprobator.demo", CaseRole.Reviewer);
        Assert.Contains("nu poate fi citită acum", page.ParticipantQuestion);
        Assert.Empty(page.WorkflowParticipants);
        page.WorkflowAddCancelCommand.Execute(null);
        Assert.Equal("", page.ParticipantQuestion);
    }

    // ---- R18B-5, T10-9, T10-29 ----

    [Fact]
    public void Several_findings_get_one_decision_and_after_a_new_analysis_it_does_not_pass_to_another_finding()
    {
        var ws = Case();
        var wf = new CaseWorkflow(ws);
        Assert.True(wf.AddParticipant("ana", "ana", CaseRole.Investigator).Ok);
        Assert.True(wf.AddParticipant("ana", Me, CaseRole.Reviewer).Ok);
        foreach (var to in new[] { CaseStage.Triage, CaseStage.Investigation, CaseStage.Review }) Assert.True(wf.Move("ana", to).Ok);
        Finding tool = F("F-001", "R-1", "Program fără licență"), usb = F("F-002", "R-2", "Stick necunoscut", Severity.Critical);
        var page = Page(ws.Root, tool, usb);
        Assert.Equal(["◆ Critică", "▲ Ridicată"], page.WorkflowReviews.Select(r => r.SeverityText));
        Assert.Equal("Închis", page.SelectedNextStage);   // the step forward, not the way back

        page.WorkflowReviewChosenCommand.Execute(Array.Empty<object>());
        Assert.StartsWith("Alegeți în tabelul de mai jos", page.DecisionAnswer);
        page.SelectedDecision = (int)FindingDecision.FalsePositive;
        page.WorkflowReviewChosenCommand.Execute(page.WorkflowReviews.ToArray());
        Assert.Contains("cere o justificare: scrieți-o în „Motiv, justificare sau notă”", page.DecisionAnswer);
        page.WorkflowReason = "licență pe hârtie";
        page.WorkflowReviewChosenCommand.Execute(page.WorkflowReviews.ToArray());
        Assert.Equal(("Decizia pentru F-002, F-001: fals pozitiv.", "", ""), (page.DecisionAnswer, page.ParticipantAnswer, page.TaskAnswer));
        Assert.Equal("", page.WorkflowReason);
        Assert.All(page.WorkflowReviews, r => Assert.Equal((false, "fals pozitiv: licență pe hârtie"), (r.Pending, r.DecisionText)));

        ws.Audit("investigation.start", "profile=Quick");
        page = Page(ws.Root, F("F-001", "R-9", "Acces la distanță"), usb);
        var other = page.WorkflowReviews.Single(r => r.FindingId == "F-001");
        Assert.Equal((true, "", "fără decizie: decizia dată era pentru altă constatare („Program fără licență”)"), (other.Pending, other.Reviewer, other.DecisionText));
        Assert.False(page.WorkflowReviews.Single(r => r.FindingId == "F-002").Pending);
    }

    // ---- T17-2, T17-4, T16-6 ----

    private CaseWorkspace InReview()
    {
        var ws = Case();
        var wf = new CaseWorkflow(ws);
        Assert.True(wf.AddParticipant("ana", "ana", CaseRole.Investigator).Ok);
        Assert.True(wf.AddParticipant("ana", Me, CaseRole.Reviewer).Ok);
        foreach (var to in new[] { CaseStage.Triage, CaseStage.Investigation, CaseStage.Review }) Assert.True(wf.Move("ana", to).Ok);
        return ws;
    }

    [Fact]
    public void A_rejected_finding_is_told_apart_on_the_page_and_on_the_first_page_as_soon_as_it_is_decided()
    {
        var ws = InReview();
        var loaded = CaseLoader.OpenAsync(ws.Root).GetAwaiter().GetResult().Case!;
        loaded.Result.Findings.AddRange([F("F-001", "R-1", "Program fără licență"), F("F-002", "R-2", "Stick necunoscut", Severity.Critical)]);
        loaded.Result.Gaps.AddRange([new("Security.evtx", EvidenceStatus.NotAvailable, "lipsește", "i", "a", "r"), new("Security.evtx", EvidenceStatus.NotAvailable, "lipsește și copia", "i", "a", "r")]);
        var page = new InvestigationViewModel { StationAccounts = () => Station };
        // „Acasă”, as its page builds it from the same result (the page itself needs a window)
        LogAnalyzer.Dfir.Home.HomeSummary Home() => LogAnalyzer.Dfir.Home.HomeAggregator.Build(HomeViewModel.AsTheCaseSays(HomeBuilder.Build(loaded.Result, ws, null, null).Inputs, loaded.Result, closed: false));
        Assert.True(page.ShowLoaded(loaded));
        Assert.Contains(" · 1 critică · 1 ridicată · 2 constatări · ", page.Summary);
        Assert.StartsWith("CRITICĂ · ", page.CardGravest[0]);
        Assert.DoesNotContain("respins", page.CardCounts + string.Join("\n", page.CardGravest));
        Assert.Equal("Da: 2 constatări de severitate ridicată sau critică.", Home().Problem);
        // the sources are the ones of the case, each once
        Assert.Equal($"Completați sursele lipsă sau incomplete: {LogAnalyzer.Dfir.Language.SourceNames.Of("Security.evtx")} (vezi „Surse lipsă sau incomplete” în caz).", Assert.Single(Home().NextSteps, s => s.StartsWith("Completați", StringComparison.Ordinal)));
        string end = page.Summary[page.Summary.IndexOf(" · caz ", StringComparison.Ordinal)..];

        page.SelectedDecision = (int)FindingDecision.FalsePositive;
        page.WorkflowReason = "stick-ul este al unității";
        page.WorkflowReviewChosenCommand.Execute(page.WorkflowReviews.Where(r => r.FindingId == "F-002").ToArray());
        Assert.Equal("Decizia pentru F-002: fals pozitiv.", page.DecisionAnswer);
        Assert.Contains(" · 0 critice · 1 ridicată · 1 respinsă de revizor · 2 constatări · ", page.Summary);
        Assert.EndsWith(end, page.Summary);   // the state of the case stays after it
        Assert.Equal("2 constatări: 0 critice, 1 ridicată, 0 medii, 0 scăzute, 0 informative, 1 respinsă de revizor ca fals pozitiv.", page.CardCounts);   // as the line above and „Acasă” below count (T18)
        Assert.StartsWith("RIDICATĂ · ", page.CardGravest[0]);
        Assert.DoesNotContain(page.CardGravest, l => l.StartsWith("CRITICĂ", StringComparison.Ordinal));
        Assert.Single(page.CardGravest, l => l.StartsWith($"Respinsă de revizor ca fals pozitiv: {Me} · ", StringComparison.Ordinal) && l.EndsWith("(F-002)", StringComparison.Ordinal));
        Assert.Equal("Da: 1 constatare de severitate ridicată sau critică.", Home().Problem);
        Assert.Contains("2 constatări (1 ridicată, 1 respinsă de revizor ca fals pozitiv).", Home().Found);
        Assert.Contains("Primele: Program fără licență (severitate ridicată).", Home().Found);
    }

    [Fact]
    public void The_decision_chosen_for_one_case_does_not_wait_in_the_next()
    {
        string first = InReview().Root, second = InReview().Root;
        var page = Page(first, F("F-001", "R-1", "Program fără licență"));
        page.SelectedDecision = (int)FindingDecision.FalsePositive;
        page.WorkflowReason = "început aici";
        Assert.True(page.ShowLoaded(CaseLoader.OpenAsync(first).GetAwaiter().GetResult().Case!));   // the same case, read again: what was begun stays
        Assert.Equal(((int)FindingDecision.FalsePositive, "început aici"), (page.SelectedDecision, page.WorkflowReason));
        Assert.True(page.ShowLoaded(CaseLoader.OpenAsync(second).GetAwaiter().GetResult().Case!));
        Assert.Equal((-1, ""), (page.SelectedDecision, page.WorkflowReason));
    }

    // ---- T18, R21B-1 ----

    [Fact]
    public void No_decision_waits_already_taken_and_without_a_choice_nothing_is_recorded()
    {
        var ws = InReview();
        var page = Page(ws.Root, F("F-001", "R-1", "Program fără licență"));
        Assert.Equal(-1, page.SelectedDecision);
        page.WorkflowReason = "văzută";
        foreach (var none in new[] { -1, 4 })
        {
            page.SelectedDecision = none;
            page.WorkflowReviewChosenCommand.Execute(page.WorkflowReviews.ToArray());
            Assert.Equal("Alegeți întâi decizia din lista „Decizia”: nu s-a înregistrat nimic.", page.DecisionAnswer);
            Assert.Equal((true, "fără decizie", "văzută"), (page.WorkflowReviews.Single().Pending, page.WorkflowReviews.Single().DecisionText, page.WorkflowReason));
        }
        Assert.Empty(new CaseWorkflow(ws).Load().Reviews);

        page.SelectedDecision = (int)FindingDecision.Confirmed;
        page.WorkflowReviewChosenCommand.Execute(page.WorkflowReviews.ToArray());
        Assert.Equal("Decizia pentru F-001: confirmată.", page.DecisionAnswer);

        var view = System.Xml.Linq.XDocument.Load(Path.Combine(DesignSweepTests.AppDir(), "Views", "InvestigationView.xaml"));
        var hint = Assert.Single(view.Descendants(), e => (string?)e.Attribute("Text") == "alegeți decizia");
        var shown = Assert.Single(hint.Descendants(), e => e.Name.LocalName == "DataTrigger");
        Assert.Equal(("{Binding SelectedDecision}", "-1"), ((string?)shown.Attribute("Binding"), (string?)shown.Attribute("Value")));
    }

    [Fact]
    public void A_rejection_given_for_other_evidence_is_asked_again_and_the_finding_is_grave_until_then()
    {
        static Finding Stopped(int events) => new()
        {
            FindingId = "F-001", RuleId = "R-1", Title = "Antivirus oprit", Severity = Severity.High, Description = "d",
            SupportingEvidence = [.. Enumerable.Range(1, events).Select(n => new EvidenceRef("EV-0001", $"înregistrarea {n}", "oprire"))],
        };
        var ws = InReview();
        var page = Page(ws.Root, Stopped(1), F("F-002", "R-2", "Notă", Severity.Low));
        page.SelectedDecision = (int)FindingDecision.FalsePositive;
        page.WorkflowReason = "oprire planificată";
        page.WorkflowReviewChosenCommand.Execute(page.WorkflowReviews.ToArray());
        Assert.Contains(", 0 ridicate, ", page.CardCounts);

        ws.Audit("investigation.start", "profile=Quick");
        Assert.False(Page(ws.Root, Stopped(1)).WorkflowReviews.Single().Pending);   // the same evidence: the decision holds
        page = Page(ws.Root, Stopped(2), F("F-002", "R-2", "Notă", Severity.Low));
        var row = page.WorkflowReviews.Single();
        Assert.Equal((true, "", "fără decizie: decizia dată era pentru alte probe; hotărâți din nou"), (row.Pending, row.Reviewer, row.DecisionText));
        Assert.Equal("2 constatări: 0 critice, 1 ridicată, 0 medii, 1 scăzută, 0 informative.", page.CardCounts);
        Assert.StartsWith("RIDICATĂ · ", page.CardGravest[0]);
        Assert.Contains("; F-001: decizia dată era pentru alte probe; hotărâți din nou", page.WorkflowChecklist.Single(i => i.Id == "findings").Detail);
    }

    // ---- R22B-1 ----

    /// <summary>One more finding moves the numbers: on the page of the stage, on the card of the case, on „Acasă” and among the alerts each decision stands at its finding, and only the new one is asked.</summary>
    [Fact]
    public void After_a_new_analysis_a_decision_stands_at_its_finding_under_the_new_number()
    {
        var ws = InReview();
        var page = Page(ws.Root, F("F-001", "R-1", "Program fără licență"));
        page.SelectedDecision = (int)FindingDecision.FalsePositive;
        page.WorkflowReason = "licență pe hârtie";
        page.WorkflowReviewChosenCommand.Execute(page.WorkflowReviews.ToArray());

        ws.Audit("investigation.start", "profile=Quick");
        var loaded = CaseLoader.OpenAsync(ws.Root).GetAwaiter().GetResult().Case!;
        loaded.Result.Findings.AddRange([F("F-001", "R-2", "Stick necunoscut", Severity.Critical), F("F-002", "R-1", "Program fără licență")]);
        page = new InvestigationViewModel { StationAccounts = () => Station };
        Assert.True(page.ShowLoaded(loaded));
        WorkflowReviewRow Row(string id) => page.WorkflowReviews.Single(r => r.FindingId == id);
        Assert.Equal((true, "", "fără decizie: decizia dată era pentru altă constatare („Program fără licență”)"), (Row("F-001").Pending, Row("F-001").Reviewer, Row("F-001").DecisionText));
        Assert.Equal((false, Me, "fals pozitiv: licență pe hârtie"), (Row("F-002").Pending, Row("F-002").Reviewer, Row("F-002").DecisionText));
        Assert.StartsWith("1 din 2 fără decizie: F-001; F-001: ", page.WorkflowChecklist.Single(i => i.Id == "findings").Detail);
        Assert.Equal("2 constatări: 1 critică, 0 ridicate, 0 medii, 0 scăzute, 0 informative, 1 respinsă de revizor ca fals pozitiv.", page.CardCounts);
        Assert.StartsWith("CRITICĂ · ", page.CardGravest[0]);
        Assert.Single(page.CardGravest, l => l.StartsWith($"Respinsă de revizor ca fals pozitiv: {Me} · ", StringComparison.Ordinal) && l.EndsWith("(F-002)", StringComparison.Ordinal));

        var home = HomeViewModel.AsTheCaseSays(HomeBuilder.Build(loaded.Result, ws, null, null).Inputs, loaded.Result, closed: false);
        Assert.Equal((1, 1), (Assert.Single(home.DecidedBySeverity!).Value, home.DecidedBySeverity![Severity.High]));
        Assert.Equal("Da: 1 constatare de severitate ridicată sau critică.", LogAnalyzer.Dfir.Home.HomeAggregator.Build(home).Problem);
        Assert.Equal(["Stick necunoscut (severitate critică)"], home.TopFindings);
        Assert.Equal([("F-001 · Stick necunoscut", "Critical"), ($"F-002 · Program fără licență (respinsă de revizor ca fals pozitiv: {Me})", "Info")],
            MainViewModel.IssuesFromFindings(loaded.Result.Findings, null, ClosureSection.Rejected(ws, loaded.Result.Findings)).Select(i => (i.Title, i.Severity)));
    }

    [Fact]
    public void When_every_finding_is_rejected_the_card_counts_none_of_them_as_grave()
    {
        var page = Page(InReview().Root, F("F-001", "R-1", "Program fără licență"), F("F-002", "R-2", "Stick necunoscut", Severity.Critical));
        page.SelectedDecision = (int)FindingDecision.FalsePositive;
        page.WorkflowReason = "văzute împreună";
        page.WorkflowReviewChosenCommand.Execute(page.WorkflowReviews.ToArray());
        Assert.Equal("2 constatări: 0 critice, 0 ridicate, 0 medii, 0 scăzute, 0 informative, 2 respinse de revizor ca fals pozitive.", page.CardCounts);
        Assert.Contains(" · 0 critice · 0 ridicate · 2 respinse de revizor · 2 constatări · ", page.Summary);
    }

    [Fact]
    public void The_answer_stands_beside_the_pressed_button_and_only_the_step_that_used_the_reason_erases_it()
    {
        var page = Page(Case().Root);
        page.WorkflowReason = "o notă începută";
        Add(page, "", CaseRole.Reviewer);
        Assert.Equal((page.WorkflowStatus, "", ""), (page.ParticipantAnswer, page.DecisionAnswer, page.TaskAnswer));
        Assert.Equal("o notă începută", page.WorkflowReason);

        page.NewTaskTitle = "de verificat";
        page.WorkflowAddTaskCommand.Execute(null);
        Assert.Equal((page.WorkflowStatus, "", ""), (page.TaskAnswer, page.DecisionAnswer, page.ParticipantAnswer));
        Assert.Equal(("Sarcina a fost adăugată.", "", "o notă începută"), (page.TaskAnswer, page.NewTaskTitle, page.WorkflowReason));

        page.WorkflowMoveCommand.Execute(null);   // the reviewer may not: the answer says where the role is given
        Assert.Contains("nu are rolul de investigator", page.WorkflowStatus);
        Assert.Contains("„Participanți și roluri”", page.WorkflowStatus);
        Assert.Equal(("", "", "o notă începută"), (page.TaskAnswer, page.ParticipantAnswer, page.WorkflowReason));

        page.WorkflowAddNoteCommand.Execute(null);
        Assert.Equal("", page.WorkflowReason);
    }

    // ---- T10-6, T10-8, R18B-4, T10-30 ----

    [Fact]
    public void A_closed_case_offers_its_tab_and_only_its_approver_the_way_back_with_a_reason()
    {
        var ws = Case();
        var wf = new CaseWorkflow(ws);
        Assert.True(wf.AddParticipant("ana", "ana", CaseRole.Investigator).Ok);
        Assert.True(wf.AddParticipant("ana", "ioana", CaseRole.Approver).Ok);
        foreach (var to in new[] { CaseStage.Triage, CaseStage.Investigation, CaseStage.Review }) Assert.True(wf.Move("ana", to).Ok);
        Assert.True(wf.Close("ioana", []).Result.Ok);

        var page = Page(ws.Root);
        Assert.True(page.OffersWorkflow);
        Assert.Contains("Aprobatorul îl poate redeschide", page.ReadOnlyNotice);
        Assert.Equal((true, false), (page.IsWorkflowClosed, page.IsWorkflowOpen));
        Assert.False(page.WorkflowReopenCommand.CanExecute(null));
        Assert.Equal("Cazul îl redeschide numai aprobatorul lui: ioana.", page.ReopenNote);
        Assert.Equal(ChecklistStatus.Pass, page.WorkflowChecklist.Single(i => i.Id == "stage").Status);
        Assert.False(page.ShowAllSections);
        page.OpenWorkflowCommand.Execute(null);
        Assert.Equal((true, true), (page.ShowAllSections, page.IsWorkflowSelected));
    }

    [Fact]
    public void The_approver_reopens_the_case_from_its_own_button()
    {
        var ws = Case();
        var page = Page(ws.Root);
        Assert.False(page.OffersWorkflow);
        Add(page, "", CaseRole.Investigator);
        Add(page, "", CaseRole.Approver);
        ToReview(ws);
        page.WorkflowReason = "notă neterminată";
        page.WorkflowCloseCommand.Execute(null);
        Assert.Equal((true, true, ""), (page.OffersWorkflow, page.IsWorkflowClosed, page.ReopenNote));
        Assert.Equal("notă neterminată", page.WorkflowReason);

        page.WorkflowReopenCommand.Execute(null);
        Assert.True(page.IsReopenAsked);
        page.WorkflowReopenConfirmCommand.Execute(null);
        Assert.Contains("redeschiderea cere un motiv", page.WorkflowStatus);
        Assert.True(page.IsReadOnlyCase);
        page.ReopenReason = "probă nouă";
        page.WorkflowReopenConfirmCommand.Execute(null);
        Assert.Equal("Cazul este redeschis, în etapa Investigație.", page.WorkflowStatus);
        Assert.Equal((false, false, false, ""), (page.IsReopenAsked, page.IsWorkflowClosed, page.OffersWorkflow, page.ReadOnlyNotice));
        Assert.Contains(" · redeschis o dată · ", page.WorkflowStageText);
    }

    [Fact]
    public void A_case_closed_from_another_program_is_shown_closed_after_the_first_refusal()
    {
        var ws = Case();
        var page = Page(ws.Root);
        Add(page, "", CaseRole.Investigator);
        Add(page, "", CaseRole.Approver);
        ToReview(ws);
        Assert.True(new CaseWorkflow(ws).Close(Me, []).Result.Ok);   // the other program
        Assert.False(page.IsReadOnlyCase);
        page.WorkflowReason = "o notă";
        page.WorkflowAddNoteCommand.Execute(null);
        Assert.Contains("cazul este închis", page.WorkflowStatus);
        Assert.Equal((true, true, true), (page.IsReadOnlyCase, page.OffersWorkflow, page.IsWorkflowClosed));
        Assert.EndsWith("sigilat (închis)", page.Summary);
    }

    [Fact]
    public void A_reopening_that_would_be_refused_is_not_promised()
    {
        var ws = Case();
        CaseClosure.Close(ws, Me);   // what the button of an older version did: not a step of the workflow
        var page = Page(ws.Root);
        Assert.True(page.IsReadOnlyCase);
        Assert.DoesNotContain("îl poate redeschide", page.ReadOnlyNotice);
    }

    [Fact]
    public void The_prints_for_the_register_name_who_works_in_the_application()
    {
        var source = File.ReadAllText(Path.Combine(DesignSweepTests.AppDir(), "ViewModels", "InvestigationViewModel.cs"));
        Assert.Contains("CaseClosure.RegisterPrints(_result.Case, LogAnalyzer.Dfir.Auth.OperatorIdentity.WhoNamed)", source);   // T10-14: it printed the account of Windows
    }
}
