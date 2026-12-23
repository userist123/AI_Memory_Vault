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
