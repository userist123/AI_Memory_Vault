using System.IO;
using System.Threading;
using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.IO;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.UI.Services;
using LogAnalyzer.UI.ViewModels;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>
/// Lab T3 (22.12.2026), A1, A2, A7, B11: the report carries the act, the approver, the station and the marking the operator wrote for it, never the ones of another day or of another
/// station. The case of the station is in a temporary folder, the sealed audit is a real one in that folder too.
/// </summary>
[Collection(GlobalStateCollection.Name)]
public sealed class StationScopeTests : IDisposable
{
    private readonly ControlBench _b = new(audit: true);
    private readonly GapsTestKit _k = new();
    private readonly List<string> _made = [];
    private readonly List<(CaseScope Scope, string Marking)> _printed = [];
    private int _asked;
    private CaseScope? _shown;

    public StationScopeTests()
    {
        LiveCase.ResetSessionScope();
        LiveCase.ScopePrompt = null;
        LiveCase.RootForTests = Path.Combine(_b.Dir, "LIVE-TEST");
        ReportMarking.Level = () => "";
        _b.Vm.ReportCase = LiveCase.GetConfirmed;
        var write = _b.Vm.SaveReportFiles;
        _b.Vm.SaveReportFiles = (r, ws, who, notes, header, screen, manual, measures, comparison) =>
        {
            _printed.Add((ws.Info.Scope, header!.Marking));
            return write(r, ws, who, notes, header, screen, manual, measures, comparison);
        };
    }

    public void Dispose()
    {
        CloseProgram();
        LiveCase.ScopePrompt = null; LiveCase.RootForTests = null; ReportMarking.Level = null;
        CollectAllState.Instance.Clear();
        foreach (var root in _made)
        {
            foreach (var f in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(root, true);
        }
        _k.Dispose(); _b.Dispose();
    }

    private static CaseScope Scope(string approver, string act, string marking = "", string system = "STATIE-A") => new()
    {
        Purpose = "control periodic", Approver = approver, SystemsInScope = [system], AuthorizingAct = act, Marking = marking,
        PeriodFromUtc = new DateTimeOffset(2026, 10, 1, 0, 0, 0, TimeSpan.Zero), PeriodToUtc = new DateTimeOffset(2026, 10, 31, 0, 0, 0, TimeSpan.Zero).AddDays(1).AddTicks(-1),
        LegalBasis = LegalBasis.Control, Network = NetworkCategory.AirGappedNetwork, Classification = ClassificationLevel.Classified,
    };

    /// <summary>What the person confirms in the window of the scope (null = „Mai târziu”).</summary>
    private void Answer(CaseScope? s) => LiveCase.ScopePrompt = (shown, _) => { _asked++; _shown = shown; return s; };

    /// <summary>The program is closed: only the case on disk is left. The re-check of the case that was opened ends first, so its files can be deleted.</summary>
    private static void CloseProgram()
    {
        SpinWait.SpinUntil(() => LiveCase.IntegrityLine is null || !LiveCase.IntegrityLine.Contains("în curs"), TimeSpan.FromSeconds(20));
        LiveCase.ResetSessionScope();
    }

    private static string CaseFile => Path.Combine(LiveCase.Root, "case.json");
    private static CaseScope Stored() => Json.Read<CaseInfo>(CaseFile).Scope;
    private static List<string> CaseAudit(string ev) => File.ReadAllLines(Path.Combine(LiveCase.Root, "Logs", "LogAnalyzer_Audit.log")).Where(l => l.Contains(ev)).ToList();

    private void Control() { _b.Finish(); _b.Vm.SaveReportCommand.Execute(null); }

    // ---- A1, case a: the second control, after a restart ----

    [Fact]
    public void A_scope_confirmed_after_a_restart_replaces_the_confirmed_one_of_the_case_and_both_audits_name_the_changed_fields()
    {
        Answer(Scope("Director", "Ordin 1"));
        Control();
        CloseProgram();

        Answer(Scope("Comandant T3", "Ordin 2 T3"));
        Assert.True(LiveCase.EnsureScopeAtStart());
        Assert.Equal("Ordin 1", _shown!.AuthorizingAct);                                              // the window starts from the last one
        Assert.Equal(("Comandant T3", "Ordin 2 T3"), (Stored().Approver, Stored().AuthorizingAct));   // written when it is confirmed, not only when a report is asked for
        Control();

        Assert.Equal(["Ordin 1", "Ordin 2 T3"], _printed.Select(p => p.Scope.AuthorizingAct));
        Assert.Equal(["Director", "Comandant T3"], _printed.Select(p => p.Scope.Approver));
        Assert.Equal(2, _asked);   // once in each session
        const string changed = "changed: Aprobator: „Director” → „Comandant T3”; Actul care autorizează: „Ordin 1” → „Ordin 2 T3”";
        Assert.Contains(changed, Assert.Single(CaseAudit("case.scope_confirmed")));
        Assert.Contains(changed, Assert.Single(ControlBench.Audited(LiveCase.ScopeConfirmedEvent)));
    }

    [Fact]
    public void An_ordinary_day_of_two_controls_under_the_same_act_asks_once_and_changes_nothing_in_the_case()
    {
        Answer(Scope("Director", "Ordin 1"));
        Control();
        CloseProgram();
        var stored = File.ReadAllText(CaseFile);

        Control();
        Control();
        Assert.Equal(3, _printed.Count);
        Assert.All(_printed, p => Assert.Equal(("Director", "Ordin 1"), (p.Scope.Approver, p.Scope.AuthorizingAct)));
        Assert.Equal(2, _asked);   // yesterday and today
        Assert.Equal(stored, File.ReadAllText(CaseFile));
        Assert.Empty(CaseAudit("case.scope_confirmed"));
        Assert.Empty(ControlBench.Audited(LiveCase.ScopeConfirmedEvent));
    }

    [Fact]
    public void A_case_another_page_opened_does_not_take_the_place_of_the_question()
    {
        Answer(Scope("Director", "Ordin 1"));
        Control();
        CloseProgram();
        Assert.True(LiveCase.Get().Info.Scope.IsConfirmed);   // the page „Izolare” opens the case when it is shown
        Answer(Scope("Comandant T3", "Ordin 2 T3"));
        Assert.True(LiveCase.EnsureScopeAtStart());
        Assert.Equal(2, _asked);
        Assert.Equal("Ordin 2 T3", Stored().AuthorizingAct);
    }

    [Fact]
    public void The_scope_is_changed_from_the_control_page_and_the_saved_report_is_no_longer_the_one_on_the_screen()
    {
        Answer(Scope("Director", "Ordin 1"));
        Assert.Contains("nu este confirmat", _b.Vm.ScopeLine);
        Control();
        Answer(Scope("Director", "Ordin 7", "SECRET"));
        _b.Vm.ChangeScopeCommand.Execute(null);
        Assert.Contains("„Ordin 7”", _b.Vm.ScopeLine);
        Assert.Contains("„SECRET”", _b.Vm.ReportMarkingLine);
        Assert.Null(_b.Field("_lastReportPdf"));
        _b.Vm.SaveReportCommand.Execute(null);
        Assert.Equal([("Ordin 1", ""), ("Ordin 7", "SECRET")], _printed.Select(p => (p.Scope.AuthorizingAct, p.Marking)));

        Answer(null);   // „Mai târziu”: nothing changes
        _b.Vm.ChangeScopeCommand.Execute(null);
        Assert.Equal("Ordin 7", Stored().AuthorizingAct);
        Assert.NotNull(_b.Field("_lastReportPdf"));
    }

    [Fact]
    public void A_case_that_cannot_be_written_gives_no_report_with_the_older_scope_and_says_why()
    {
        Answer(Scope("Director", "Ordin 1"));
        Control();
        CloseProgram();
        var blocked = Directory.CreateDirectory(CaseFile + ".tmp");   // case.json is written through this name
        Answer(Scope("Comandant T3", "Ordin 2 T3"));
        Assert.True(LiveCase.EnsureScopeAtStart());
        Assert.Contains("nu a putut fi scris", _b.Vm.ScopeLine);
        Control();
        Assert.StartsWith("Raportul NU a fost salvat", _b.Vm.Status);
        Assert.Single(_printed);
        Assert.Equal("Ordin 1", Stored().AuthorizingAct);

        blocked.Delete();
        _b.Vm.SaveReportCommand.Execute(null);
        Assert.Equal("Ordin 2 T3", _printed[^1].Scope.AuthorizingAct);
        Assert.Equal("", LiveCase.ScopeNotWritten);
    }

    // ---- A1, cases b and c, B11: evidence brought from another station ----

    private async Task<CaseScope> Investigate(InvestigationViewModel inv, string station)
    {
        inv.CollectFromThisStation = false;
        inv.ImportFiles.Add(_k.File(station + ".bin", "probe " + station));
        inv.ScopePurpose = "incident"; inv.ScopeApprover = "Director " + station; inv.ScopeSystems = station;
        inv.ScopeFrom = DateTime.UtcNow.AddDays(-1); inv.ScopeTo = DateTime.UtcNow;
        inv.LegalBasisIndex = 0; inv.NetworkIndex = 1; inv.ClassificationIndex = 1;
        await inv.RunCommand.ExecuteAsync(null);
        _made.Add(inv.CurrentResult!.Case.Root);
        return inv.CurrentResult.Case.Info.Scope;
    }

    [Fact]
    public async Task The_scope_of_evidence_from_another_station_never_becomes_the_scope_of_this_one()
    {
        Answer(Scope("Director A", "Ordin A"));
        var inv = new InvestigationViewModel { ScopeAct = "Ordin B", ScopeMarking = "SECRET DE SERVICIU" };
        var scope = await Investigate(inv, "STATIE-B");
        Assert.Equal(("Director STATIE-B", "Ordin B", "SECRET DE SERVICIU"), (scope.Approver, scope.AuthorizingAct, scope.Marking));
        Assert.Equal(0, _asked);
        Assert.False(LiveCase.ScopeConfirmedThisSession);
        Assert.Equal("", ReportMarking.Proposed);

        Control();
        Assert.Equal(1, _asked);   // the control of this station asks for its own
        var printed = Assert.Single(_printed);
        Assert.Equal(("Director A", "Ordin A", ""), (printed.Scope.Approver, printed.Scope.AuthorizingAct, printed.Marking));
        Assert.Equal(["STATIE-A"], printed.Scope.SystemsInScope);
    }

    [Fact]
    public async Task A_new_investigation_does_not_carry_the_act_the_marking_or_the_station_of_the_one_before()
    {
        var inv = new InvestigationViewModel { ScopeAct = "Ordin B", ScopeMarking = "SECRET DE SERVICIU" };
        await Investigate(inv, "STATIE-B");
        inv.NewInvestigationCommand.Execute(null);
        Assert.Equal(("", "", ""), (inv.ScopeAct, inv.ScopeMarking, inv.ScopeSystems));
        var second = await Investigate(inv, "STATIE-C");
        Assert.Equal(("", ""), (second.AuthorizingAct, second.Marking));
        Assert.Equal(["STATIE-C"], second.SystemsInScope);
    }

    [Fact]
    public async Task This_station_after_another_one_gets_its_own_scope_also_without_the_button_for_a_new_investigation()
    {
        Answer(Scope("Director A", "Ordin A", "SECRET"));
        var inv = new InvestigationViewModel { ScopeAct = "Ordin B", ScopeMarking = "SECRET DE SERVICIU" };
        await Investigate(inv, "STATIE-B");
        inv.CollectFromThisStation = true;   // what „Colectează tot” does before it starts
        Assert.True(inv.AskScopeAtStart());
        Assert.Equal(("Director A", "Ordin A", "SECRET", "STATIE-A"), (inv.ScopeApprover, inv.ScopeAct, inv.ScopeMarking, inv.ScopeSystems));
    }

    [Fact]
    public async Task The_window_of_this_station_comes_only_for_this_station_and_its_act_and_marking_are_shown_in_the_form()
    {
        Answer(Scope("Director A", "Ordin A", "SECRET"));
        var folder = Path.GetDirectoryName(_k.File("adus/Security.evtx", "x"))!;
        var inv = new InvestigationViewModel { IntakeFolder = folder };
        await inv.IntakeNextCommand.ExecuteAsync(null);
        Assert.Equal((0, 1, ""), (_asked, inv.IntakeStepIndex, inv.ScopeAct));

        inv.IntakeRestartCommand.Execute(null);
        inv.IntakeFromThisStation = true;
        await inv.IntakeNextCommand.ExecuteAsync(null);
        Assert.Equal((1, 2, "Ordin A", "SECRET"), (_asked, inv.IntakeStepIndex, inv.ScopeAct, inv.ScopeMarking));
    }

    [Fact]
    public async Task A_marking_that_is_not_one_is_refused_in_the_form_as_in_the_window()
    {
        var inv = new InvestigationViewModel { ScopeMarking = "neclasificat", CollectFromThisStation = false };
        inv.ImportFiles.Add(_k.File("x.bin", "x"));
        inv.ScopePurpose = "incident"; inv.ScopeApprover = "a"; inv.ScopeSystems = "STATIE-B";
        inv.ScopeFrom = DateTime.UtcNow.AddDays(-1); inv.ScopeTo = DateTime.UtcNow;
        inv.LegalBasisIndex = 0; inv.NetworkIndex = 1; inv.ClassificationIndex = 1;
        await inv.RunCommand.ExecuteAsync(null);
        Assert.Null(inv.CurrentResult);
        Assert.Contains("„neclasificat” nu este un nivel de clasificare", inv.RunNotice);
    }

    // ---- A2: the marking of the control report ----

    [Fact]
    public async Task The_marking_field_starts_from_the_proposal_and_keeps_what_a_person_wrote_or_emptied()
    {
        ReportMarking.Level = () => "SECRET DE SERVICIU";
        var vm = new StationControlViewModel();
        Assert.Equal("SECRET DE SERVICIU", vm.MarkingLevel);
        Assert.Contains("„SECRET DE SERVICIU”", vm.ReportMarkingLine);
        Assert.Contains(vm.ReportMarkingLine, vm.PlannedPeriod);   // Acasă says it beside „Pornește controlul”

        Answer(Scope("Director", "Ordin 1", "SECRET"));
        await vm.FlowNextCommand.ExecuteAsync(null);
        Assert.Equal("SECRET", vm.MarkingLevel);                   // the scope comes before the level of the station

        vm.MarkingLevel = "";
        vm.FlowBackCommand.Execute(null);
        await vm.FlowNextCommand.ExecuteAsync(null);
        Assert.Equal("", vm.MarkingLevel);
        Assert.Equal(StationControlViewModel.NoMarking, vm.ReportMarkingLine);
    }

    [Fact]
    public async Task One_click_uses_the_same_marking_and_asks_about_nothing_nobody_typed()
    {
        Answer(Scope("Director", "Ordin 1", "SECRET"));
        _b.Vm.AskAboutTyped = () => throw new InvalidOperationException("nothing was typed");
        _b.Vm.RunStarting = () => throw new IOException("oprit de test");   // what follows needs Windows
        await _b.Vm.RunQuickAsync();
        Control();
        Assert.Equal("SECRET", Assert.Single(_printed).Marking);
        _b.Vm.MarkingLevel = "STRICT SECRET";
        _b.Vm.SaveReportCommand.Execute(null);
        _b.Vm.FlowRestartCommand.Execute(null);
        Assert.Equal("SECRET", _b.Vm.MarkingLevel);   // the marking typed for that control went with its report
    }

    [Fact]
    public void A_station_level_that_is_not_a_marking_is_not_proposed()
    {
        ReportMarking.Level = () => "NECLASIFICAT";
        Assert.Equal("", ReportMarking.Proposed);
    }

    // ---- A7, D1, D4 ----

    [Fact]
    public void The_proposed_name_of_a_case_has_this_computer_only_for_its_own_evidence()
    {
        var inv = new InvestigationViewModel { IntakeFromThisStation = true };
        Assert.Contains(Environment.MachineName, inv.CaseName);
        inv.CollectFromThisStation = false;
        Assert.StartsWith("Investigație probe importate ", inv.CaseName);
        inv.NewInvestigationCommand.Execute(null);
        Assert.StartsWith("Investigație probe importate ", inv.CaseName);
        inv.CaseName = "Incident 12";
        inv.CollectFromThisStation = true;
        Assert.Equal("Incident 12", inv.CaseName);
    }

    [Fact]
    public async Task The_button_for_brought_evidence_leads_to_the_form_when_a_case_is_on_the_page()
    {
        var inv = new InvestigationViewModel();
        await Investigate(inv, "STATIE-B");
        Assert.False(inv.IsFormShown);
        inv.StartFrom(thisStation: false);
        Assert.True(inv.IsFormShown);
        Assert.Equal((false, false, 0, ""), (inv.CollectFromThisStation, inv.IntakeFromThisStation, inv.ImportFiles.Count, inv.ScopeAct));
        Assert.NotNull(inv.CurrentResult);   // it stays open until a new run produces its result
    }

    [Fact]
    public void The_collection_page_says_the_classification_of_the_station_case_and_where_it_comes_from()
    {
        Assert.Equal("Clasificat · SECRET", MainViewModel.ClassificationOf(Scope("a", "", "SECRET"), "").Value);
        Assert.Equal(("Clasificat", "Din scopul cazului acestei stații; fără marcaj introdus"), MainViewModel.ClassificationOf(Scope("a", ""), "SECRET"));
        Assert.Equal("SECRET", MainViewModel.ClassificationOf(null, "SECRET").Value);
        var (value, note) = MainViewModel.ClassificationOf(null, "");
        Assert.Equal("Nesetată", value);
        Assert.Contains("nu este confirmat", note);
        Assert.DoesNotContain("Text=\"Nesetată\"", Source("Views", "DataCollectionView.xaml"));
    }

    private static string Source(params string[] parts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "LogAnalyzer.App", "MainWindow.xaml"))) dir = dir.Parent;
        return File.ReadAllText(Path.Combine([dir!.FullName, "LogAnalyzer.App", .. parts]));
    }

    [Fact]
    public void Both_forms_of_an_investigation_show_the_act_and_the_marking_and_the_window_says_when_it_comes()
    {
        var page = Source("Views", "InvestigationView.xaml");
        Assert.Equal(3, page.Split("{Binding ScopeAct, ").Length);       // Simplu and Expert
        Assert.Equal(3, page.Split("{Binding ScopeMarking, ").Length);
        var control = Source("Views", "StationControlView.xaml");
        Assert.Contains("Command=\"{Binding ChangeScopeCommand}\"", control);
        Assert.Contains("{Binding ScopeLine}", control);
        var window = Source("Views", "ScopeDialog.xaml");
        Assert.Contains("o dată la fiecare pornire a programului", window);
        Assert.Contains("raportul nu se face până nu confirmați scopul", window);
        Assert.DoesNotContain("scop provizoriu", window);
    }
}
