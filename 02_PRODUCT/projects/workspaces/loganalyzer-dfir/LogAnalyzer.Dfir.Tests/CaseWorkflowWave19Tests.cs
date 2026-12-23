using LogAnalyzer.Dfir.Auth;
using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Windows.Investigation;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>Wave 19 (23.12.2026): a name that is no account, decisions after a new analysis, a second program on a closed case, what a closed case says about itself.</summary>
public sealed class CaseWorkflowWave19Tests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"ladfir_wf19_{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (!Directory.Exists(_root)) return;
        foreach (var f in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
        Directory.Delete(_root, true);
    }

    private const string Ana = "ana", Ioana = "ioana", Name = "Maria Ionescu";

    /// <summary>A case with one piece of evidence, checked, as a real one is closed.</summary>
    private CaseWorkspace NewCase()
    {
        var file = Path.Combine(_root, "in", "nota.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, "o probă");
        var ws = InvestigationPipeline.NewCase(Path.Combine(_root, "cases"), "caz", TestScopes.Valid());
        InvestigationPipeline.Import(ws, [file]);
        ws.Recheck();
        return ws;
    }

    private static Finding F(string id, string rule, string title, Severity sev = Severity.High) => new() { FindingId = id, RuleId = rule, Title = title, Severity = sev, Description = "d" };

    private static void Ok(StateResult r) => Assert.True(r.Ok, r.Reason);

    private static void ToReview(CaseWorkflow wf)
    {
        foreach (var to in new[] { CaseStage.Triage, CaseStage.Investigation, CaseStage.Review }) Ok(wf.Move(Ana, to));
    }

    private static CaseWorkflow Team(CaseWorkspace ws)
    {
        var wf = new CaseWorkflow(ws);
        Ok(wf.AddParticipant(Ana, Ana, CaseRole.Investigator, true));
        Ok(wf.AddParticipant(Ana, Ioana, CaseRole.Approver, true));
        Ok(wf.AddParticipant(Ioana, Ioana, CaseRole.Reviewer, true));
        return wf;
    }

    private CaseWorkspace Closed(out CaseWorkflow wf)
    {
        var ws = NewCase();
        wf = Team(ws);
        ToReview(wf);
        Ok(wf.Close(Ioana, []).Result);
        return ws;
    }

    // ---- T10-3: a name written instead of an account ----

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_name_that_is_no_account_is_taken_out_by_whoever_added_it_and_the_only_analyst_can_close(bool noticedDuringReview)
    {
        var ws = NewCase();
        var wf = new CaseWorkflow(ws);
        Ok(wf.AddParticipant(Ana, Ana, CaseRole.Investigator, true));
        Ok(wf.AddParticipant(Ana, Name, CaseRole.Approver, false));
        Assert.Contains("doar aprobatorul", wf.AddParticipant(Ana, Ana, CaseRole.Approver, true).Reason);   // what locked the case for ever
        if (noticedDuringReview) ToReview(wf);

        Assert.Contains("motivul retragerii lipsește", wf.RemoveParticipant(Ana, Name, CaseRole.Approver, " ", false).Reason);
        Ok(wf.RemoveParticipant(Ana, Name, CaseRole.Approver, "am scris numele în locul contului", false));
        Ok(wf.AddParticipant(Ana, Ana, CaseRole.Approver, true));
        if (!noticedDuringReview) ToReview(wf);
        var s = wf.Load();
        Assert.Equal((1, Ana), (s.People, s.Founder));
        Ok(wf.Close(Ana, []).Result);
        Assert.Contains($"de reținut: Scos din caz, fără cont pe stație: {Name}", wf.Load().History[^1].Reason);   // the closing says it, whoever reads it later

        var removed = wf.Load().History.Single(e => e.Kind == "participant.remove");
        Assert.Equal((Ana, Name, "am scris numele în locul contului", (bool?)false), (removed.Actor, removed.Subject, removed.Reason, removed.AccountKnown));
        var audit = File.ReadAllText(ws.AppAuditLogPath);
        Assert.Contains("workflow.participant.remove", audit);
        Assert.Contains("contul nu exista pe stația de lucru", audit);
        Assert.Equal(ChainStatus.Valid, wf.Load().Chain!.Status);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(null, null)]     // could not be checked: treated as a real person
    [InlineData(true, false)]    // the account was deleted from the station in the meantime
    [InlineData(null, true)]
    public void A_real_second_person_taken_out_still_counts(bool? atAdding, bool? atRemoval)
    {
        var wf = new CaseWorkflow(NewCase());
        Ok(wf.AddParticipant(Ana, Ana, CaseRole.Investigator, true));
        Ok(wf.AddParticipant(Ana, Ioana, CaseRole.Approver, atAdding));
        Ok(wf.RemoveParticipant(Ana, Ioana, CaseRole.Approver, "greșeală", atRemoval));
        Ok(wf.AddParticipant(Ana, Ana, CaseRole.Approver, true));
        ToReview(wf);
        Assert.Equal(2, wf.Load().People);
        Assert.Contains("aceeași persoană", wf.Close(Ana, []).Result.Reason);
        Assert.Equal(CaseStage.Review, wf.Load().Stage);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(null)]
    public void During_the_review_a_real_reviewer_stays(bool? known)
    {
        var wf = Team(NewCase());
        ToReview(wf);
        Assert.Contains("nu se retrag cât cazul este în revizuire", wf.RemoveParticipant(Ana, Ioana, CaseRole.Approver, "greșeală", known).Reason);
        Assert.False(wf.MayRemove(wf.Load(), Ana, Ioana, CaseRole.Approver, known).Ok);
    }

    [Fact]
    public void An_approver_who_acted_or_who_opened_the_case_is_not_taken_out_even_when_the_account_is_not_on_this_station()
    {
        var acted = new CaseWorkflow(NewCase());
        Ok(acted.AddParticipant(Ana, Ana, CaseRole.Investigator, true));
        Ok(acted.AddParticipant(Ana, Ioana, CaseRole.Approver, false));
        Ok(acted.AddParticipant(Ioana, "radu", CaseRole.Reviewer, false));   // ioana works on the other station
        Assert.Contains("ultimul aprobator nu poate fi retras", acted.RemoveParticipant(Ana, Ioana, CaseRole.Approver, "greșeală", false).Reason);
        Assert.Contains("doar aprobatorul", acted.RemoveParticipant(Ana, "radu", CaseRole.Reviewer, "greșeală", false).Reason);   // added by somebody else

        var ws = NewCase();
        var opened = new CaseWorkflow(ws);
        Ok(opened.AddParticipant(Ana, Ana, CaseRole.Investigator, true));
        Ok(opened.AddParticipant(Ana, Ioana, CaseRole.Approver, false));
        using (OperatorIdentity.Scope(Session(Ioana), true)) ws.Audit("case.opened", "deschis de ioana");
        Assert.Contains("ultimul aprobator nu poate fi retras", opened.RemoveParticipant(Ana, Ioana, CaseRole.Approver, "greșeală", false).Reason);
        Assert.Equal(2, opened.Load().People);
    }

    private static AuthSession Session(string account) => new(account, account, AuthRole.Operator, false, SignInMode.Card, null, null, DateTimeOffset.UnixEpoch);

    [Fact]
    public void A_wrong_first_name_does_not_leave_the_case_without_anybody_who_may_add_people()
    {
        var wf = new CaseWorkflow(NewCase());
        Ok(wf.AddParticipant(Ana, Name, CaseRole.Investigator, false));
        Assert.Contains($"doar {Name}", wf.AddParticipant(Ana, Ana, CaseRole.Investigator, true).Reason);
        Ok(wf.RemoveParticipant(Ana, Name, CaseRole.Investigator, "nume scris greșit", false));
        Ok(wf.AddParticipant(Ana, Ana, CaseRole.Investigator, true));
        Assert.Equal((Ana, 1), (wf.Load().Founder, wf.Load().People));
    }

    // ---- R18B-5: a decision holds for the finding it was given for ----

    [Fact]
    public void After_a_new_analysis_a_decision_does_not_pass_to_another_finding_with_the_same_number()
    {
        var ws = NewCase();
        var wf = Team(ws);
        ToReview(wf);
        var tool = F("F-001", "R-LICENTA", "Program fără licență");
        var other = F("F-001", "R-ACCES", "Acces la distanță neautorizat", Severity.Critical);
        Ok(wf.ReviewFinding(Ioana, tool, FindingDecision.FalsePositive, "licența există pe hârtie"));
        Assert.True(wf.Checklist([tool]).CanClose);

        ws.Audit("investigation.start", "profile=Quick");
        var s = wf.Load();
        Assert.Equal(FindingDecision.FalsePositive, s.ReviewOf(tool)!.Decision);   // the same finding, found again
        Assert.Null(s.ReviewOf(other));
        var item = wf.Checklist([other]).Items.Single(i => i.Id == "findings");
        Assert.Equal(ChecklistStatus.Fail, item.Status);
        Assert.Contains("F-001: decizia dată era pentru altă constatare („Program fără licență”)", item.Detail);
        Assert.Contains("fără decizie: F-001", wf.Close(Ioana, [other]).Result.Reason);
        Assert.DoesNotContain(wf.Checklist([other]).Items, i => i.Id == "waivers");
    }

    [Fact]
    public void An_old_decision_without_rule_and_title_counts_only_until_the_case_is_analysed_again()
    {
        var ws = NewCase();
        var wf = Team(ws);
        ToReview(wf);
        var f = F("F-001", "R-1", "Titlu");
        Ok(wf.ReviewFinding(Ioana, "F-001", FindingDecision.Waived, "excepție"));   // as an older version wrote it
        Assert.DoesNotContain("\"rule\"", File.ReadAllText(wf.LogPath));
        Assert.NotNull(wf.Load().ReviewOf(f));
        Assert.Contains("o constatare închisă prin excepție", wf.Checklist([f]).Items.Single(i => i.Id == "waivers").Detail);

        ws.Audit("investigation.start", "profile=Quick");
        Assert.Null(wf.Load().ReviewOf(f));
        Assert.Equal("excepție", wf.Load().Reviews["F-001"].Reason);   // still readable
        Assert.Contains("nu spune pentru care constatare a fost", wf.Checklist([f]).Items.Single(i => i.Id == "findings").Detail);
        Ok(wf.ReviewFinding(Ioana, f, FindingDecision.Confirmed, "văzută din nou"));
        Assert.True(wf.Checklist([f]).CanClose);
    }

    // ---- R18B-6: a second program that had the case open before the closing ----

    [Fact]
    public void A_program_that_had_the_case_open_before_the_closing_writes_nothing_after_it()
    {
        var ws = NewCase();
        var wf = Team(ws);
        ToReview(wf);
        Ok(wf.AddTask(Ana, "o sarcină", Ana));
        var second = CaseLoader.Open(ws.Root).Case!.Workspace;
        var there = new CaseWorkflow(second);
        Assert.False(second.IsReadOnly);
        Ok(wf.SetTaskStatus(Ana, "T001", CaseTaskStatus.Done));
        Assert.False(CaseWorkflow.ClosedOnDisk(ws.Root));
        Ok(wf.Close(Ioana, []).Result);
        Assert.True(CaseWorkflow.ClosedOnDisk(ws.Root));

        var before = File.ReadAllLines(wf.LogPath);
        Assert.Contains("cazul este închis", there.AddNote(Ana, "o notă după închidere").Reason);
        Assert.Equal((true, true), (second.IsReadOnly, second.IsReadOnlyBecauseClosed));   // from now on nothing else is written from there either
        foreach (var step in new Func<CaseWorkflow, StateResult>[]
        {
            w => w.AddParticipant(Ioana, "mallory", CaseRole.Approver, true), w => w.RemoveParticipant(Ioana, Ana, CaseRole.Investigator, "motiv", true),
            w => w.AddTask(Ana, "alta", Ana), w => w.AssignTask(Ioana, "T001", Ioana), w => w.SetTaskStatus(Ana, "T001", CaseTaskStatus.Cancelled, "motiv"),
            w => w.ReviewFinding(Ioana, F("F-001", "R", "T"), FindingDecision.Waived, "motiv"), w => w.AddNote(Ioana, "o notă"), w => w.Close(Ioana, []).Result,
            w => w.Move(Ana, CaseStage.Triage),
        })
            Assert.False(step(new CaseWorkflow(CaseWorkspace.Open(ws.Root))).Ok);
        Assert.Equal(before, File.ReadAllLines(wf.LogPath));

        Ok(there.Move(Ioana, CaseStage.Investigation, "probă nouă"));   // the one step a closed case takes
        Assert.False(second.IsReadOnly);
        Assert.False(CaseWorkflow.ClosedOnDisk(ws.Root));
    }

    // ---- T10-6, T10-8, R18B-4: what a closed case says about itself ----

    [Fact]
    public void A_closed_case_passed_its_review_and_the_list_names_who_closed_it()
    {
        var wf = new CaseWorkflow(Closed(out _));
        var s = wf.Load();
        Assert.Equal(Ioana, s.ClosedBy);
        var list = wf.Checklist([], s, closer: Ana);   // whoever looks at the list afterwards is not the one who closed the case
        var stage = list.Items.Single(i => i.Id == "stage");
        Assert.Equal(ChecklistStatus.Pass, stage.Status);
        Assert.StartsWith("închis la ", stage.Detail);
        Assert.EndsWith("de ioana", stage.Detail);
        Assert.Equal((ChecklistStatus.Pass, "trimis de ana, închis de ioana"), (list.Items.Single(i => i.Id == "four-eyes").Status, list.Items.Single(i => i.Id == "four-eyes").Detail));
        Assert.True(list.CanClose);
        Ok(wf.Move(Ioana, CaseStage.Investigation, "probă nouă"));
        Assert.Null(wf.Load().ClosedBy);
        Assert.Null(wf.Load().ClosedUtc);
    }

    private enum Case { Open, Closed, OldClosing, ChangedEvidence, BrokenLog }

    [Theory]
    [InlineData(0, false, "nu a fost închis din „Flux de lucru”")]
    [InlineData(1, true, "")]
    [InlineData(2, false, "nu a fost închis din „Flux de lucru”")]
    [InlineData(3, false, "")]
    [InlineData(4, false, "jurnalul fluxului de lucru este compromis")]
    public void The_reopening_is_promised_exactly_when_the_step_is_accepted(int which, bool possible, string reason)
    {
        var kind = (Case)which;
        CaseWorkspace ws;
        if (kind is Case.Open or Case.OldClosing)
        {
            ws = NewCase();
            Team(ws);
            if (kind == Case.OldClosing) CaseClosure.Close(ws, Ioana);   // what the button of an older version did
        }
        else ws = Closed(out _);
        if (kind == Case.ChangedEvidence)
        {
            var stored = ws.FullPath(ws.LoadEvidence()[0].StoredPath);
            File.SetAttributes(stored, FileAttributes.Normal);
            File.WriteAllText(stored, "altceva");
        }
        if (kind == Case.BrokenLog)
        {
            var log = new CaseWorkflow(ws).LogPath;
            File.WriteAllText(log, File.ReadAllText(log).Replace("Investigator", "Approver", StringComparison.Ordinal));
        }

        var wf = new CaseWorkflow(CaseLoader.Open(ws.Root).Case!.Workspace);
        var promised = wf.Reopening;
        Assert.Equal(possible, promised.Ok);
        Assert.Contains(reason, promised.Reason);
        if (!possible) Assert.NotEqual("", promised.Reason);
        Assert.Equal(possible, wf.Move(Ioana, CaseStage.Investigation, "probă nouă").Ok);
    }

    // ---- T10-9, T10-29 ----

    [Fact]
    public void A_missing_role_says_where_it_is_given_and_by_whom()
    {
        var wf = new CaseWorkflow(NewCase());
        Ok(wf.AddParticipant(Ana, Ana, CaseRole.Reviewer, true));
        Assert.EndsWith("nu are rolul de investigator în acest caz. Rolul se dă în „Flux de lucru”, la „Participanți și roluri”; îl puteți da chiar dumneavoastră", wf.Move(Ana, CaseStage.Triage).Reason);
        Assert.EndsWith("îl dă ana, care a pornit fluxul", wf.Move("radu", CaseStage.Triage).Reason);
        Ok(wf.AddParticipant(Ana, Ioana, CaseRole.Approver, true));
        Assert.EndsWith("îl dă aprobatorul cazului: ioana", wf.Move("radu", CaseStage.Triage).Reason);

        Closed(out var closed);
        Assert.EndsWith("un caz închis îl redeschide numai aprobatorul lui: ioana", closed.Move(Ana, CaseStage.Investigation, "motiv").Reason);
    }

    [Fact]
    public void The_step_forward_is_the_first_one_offered()
    {
        Assert.Equal([CaseStage.Closed, CaseStage.Investigation], CaseWorkflow.NextStages(CaseStage.Review));
        Assert.Equal(CaseStage.Review, CaseWorkflow.NextStages(CaseStage.Investigation)[0]);
        Assert.Equal([CaseStage.Investigation], CaseWorkflow.NextStages(CaseStage.Closed));
    }
}
