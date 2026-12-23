using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using LogAnalyzer.Dfir.Auth;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Reporting;
using LogAnalyzer.Dfir.Windows.Audit;
using LogAnalyzer.UI.Services;
using LogAnalyzer.UI.ViewModels;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>The page „Control stație” does not contradict itself (lab T10, T11, T12 and review R18B, 23.12.2026).</summary>
[Collection(GlobalStateCollection.Name)]
public sealed class ControlPageAgreesX13Tests : IDisposable
{
    private readonly ControlBench _b = new(audit: true);
    private readonly IDisposable _nobodyRequired = OperatorIdentity.Scope(null, false);

    public ControlPageAgreesX13Tests()
    {
        LiveCase.ResetSessionScope();
        LiveCase.ScopePrompt = null;
        LiveCase.RootForTests = Path.Combine(_b.Dir, "LIVE-TEST");
        ReportMarking.Level = () => "";
    }

    public void Dispose()
    {
        // the re-check of the case a test opened ends first, so its files can be deleted
        SpinWait.SpinUntil(() => LiveCase.IntegrityLine is null || !LiveCase.IntegrityLine.Contains("în curs"), TimeSpan.FromSeconds(20));
        LiveCase.ResetSessionScope();
        LiveCase.ScopePrompt = null; LiveCase.RootForTests = null; ReportMarking.Level = null;
        _nobodyRequired.Dispose(); _b.Dispose();
    }

    private static string Page(string name)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(dir!.FullName, "LogAnalyzer.App", "Views", name))) dir = dir.Parent;
        return File.ReadAllText(Path.Combine(dir.FullName, "LogAnalyzer.App", "Views", name));
    }

    /// <summary>What a table shows for the rows of a list: a cell is made when its row is added (or another object takes its place) and read again only when the row announces a change.</summary>
    private sealed class Shown<T> where T : class, INotifyPropertyChanged
    {
        private readonly Dictionary<T, string> _cells = new(ReferenceEqualityComparer.Instance);
        private readonly Func<T, string> _read;
        public Shown(INotifyCollectionChanged rows, IEnumerable<T> now, Func<T, string> read)
        {
            _read = read;
            foreach (var r in now) Make(r);
            rows.CollectionChanged += (_, e) =>
            {
                if (e.Action == NotifyCollectionChangedAction.Replace && ReferenceEquals(e.OldItems![0], e.NewItems![0])) return;   // the same object: the row keeps its cells
                foreach (T r in e.OldItems ?? Array.Empty<T>()) { r.PropertyChanged -= Again; _cells.Remove(r); }
                foreach (T r in e.NewItems ?? Array.Empty<T>()) Make(r);
            };
        }
        private void Make(T row) { _cells[row] = _read(row); row.PropertyChanged += Again; }
        private void Again(object? sender, PropertyChangedEventArgs e) => _cells[(T)sender!] = _read((T)sender);
        public string this[T row] => _cells[row];
    }

    private Shown<CorrectiveAction> States() => new(_b.Vm.CorrectiveActionItems, _b.Vm.CorrectiveActionItems, a => a.ClosedBy.Length > 0 ? "Închisă de ofițer" : a.StateText);
    private static ManualCheckItem Question(StationControlViewModel vm, string id) => vm.ManualItems.Single(m => m.Check.Id == id);

    // ---- T10-4: the state of a measure ----

    [Fact]
    public void The_row_of_a_measure_the_officer_closes_says_so_at_once()
    {
        _b.Finish("P01");
        Question(_b.Vm, "M02").IsNo = true;
        var shown = States();
        var row = _b.Vm.CorrectiveActionItems.Single(a => a.CheckId == "M02");
        Assert.Equal("Deschisă", shown[row]);
        _b.Vm.AskCloseReason = (_, _) => "Procedura nouă a fost aprobată";
        int at = _b.Vm.CorrectiveActionItems.IndexOf(row);
        _b.Vm.CloseByOfficerCommand.Execute(new[] { row }.ToList());
        Assert.Contains("a fost închisă", _b.Vm.MeasuresStatus);
        Assert.Equal("Închisă de ofițer", shown[row]);
        Assert.Equal(at, _b.Vm.CorrectiveActionItems.IndexOf(row));
        // the column says who closed it, from the row itself
        var column = Regex.Match(Page("StationControlView.xaml"), "<DataGridTemplateColumn Header=\"Stare\".*?</DataGridTemplateColumn>", RegexOptions.Singleline).Value;
        Assert.Contains("<Setter Property=\"Text\" Value=\"Închisă de ofițer\"/>", column);
        Assert.Contains("<DataTrigger Binding=\"{Binding ClosedBy}\" Value=\"\"><Setter Property=\"Text\" Value=\"{Binding StateText}\"/></DataTrigger>", column);
    }

    [Fact]
    public void The_row_of_a_question_answered_otherwise_follows_the_answer()
    {
        _b.Finish();
        var question = Question(_b.Vm, "M02");
        question.IsNo = true;
        var row = Assert.Single(_b.Vm.CorrectiveActionItems);
        row.Measure = "Se scrie procedura";
        var shown = States();
        question.IsYes = true;
        Assert.Equal((CorrectiveState.Inchisa, "Închisă"), (row.State, shown[row]));
        question.IsNo = true;
        Assert.Equal("Deschisă", shown[row]);
    }

    [Fact]
    public void A_row_drawn_again_still_announces_one_change_once()
    {
        _b.Finish("P01");
        Question(_b.Vm, "M02").IsNo = true;
        var row = _b.Vm.CorrectiveActionItems.Single(a => a.CheckId == "M02");
        _b.Vm.AskCloseReason = (_, _) => "motiv";
        _b.Vm.CloseByOfficerCommand.Execute(new[] { row }.ToList());
        int told = 0;
        _b.Vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(_b.Vm.HasProposals)) told++; };
        row.Measure = "alt text";
        Assert.Equal(1, told);
    }

    // ---- T10-7: the marking line ----

    [Fact]
    public async Task The_marking_line_follows_the_confirmation_also_when_the_level_stays_the_same()
    {
        ReportMarking.Level = () => "SECRET DE SERVICIU";
        var vm = new StationControlViewModel();
        string line = vm.ReportMarkingLine, period = vm.PlannedPeriod;   // what the page shows: read again only when it is announced
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(vm.ReportMarkingLine)) line = vm.ReportMarkingLine;
            if (e.PropertyName == nameof(vm.PlannedPeriod)) period = vm.PlannedPeriod;
        };
        Assert.Contains("propus, până confirmați scopul", line);
        LiveCase.ScopePrompt = (_, _) => Scope("SECRET DE SERVICIU");
        await vm.FlowNextCommand.ExecuteAsync(null);
        Assert.Equal("Marcajul raportului: „SECRET DE SERVICIU”.", line);
        Assert.EndsWith(line, period);
    }

    [Fact]
    public void A_scope_confirmed_on_another_page_is_told_when_the_page_is_shown_and_the_audit_is_not_read_again_for_nothing()
    {
        ReportMarking.Level = () => "SECRET DE SERVICIU";
        var vm = new StationControlViewModel();
        var told = new List<string?>();
        vm.PropertyChanged += (_, e) => told.Add(e.PropertyName);
        vm.RefreshMarkingProposal();
        Assert.DoesNotContain(nameof(vm.PlannedPeriod), told);
        LiveCase.ScopePrompt = (_, _) => Scope("SECRET DE SERVICIU");
        Assert.True(LiveCase.EnsureScopeAtStart());
        vm.RefreshMarkingProposal();
        Assert.Contains(nameof(vm.ScopeLine), told);
        Assert.Contains(nameof(vm.ReportMarkingLine), told);
        Assert.Contains(nameof(vm.PlannedPeriod), told);
        told.Clear();
        vm.RefreshMarkingProposal();
        Assert.DoesNotContain(nameof(vm.PlannedPeriod), told);
    }

    private static CaseScope Scope(string marking) => new()
    {
        Purpose = "control periodic", Approver = "Director", SystemsInScope = ["LAB-PC"], AuthorizingAct = "Ordin 1", Marking = marking,
        PeriodFromUtc = DateTimeOffset.UtcNow.AddDays(-20), PeriodToUtc = DateTimeOffset.UtcNow.AddDays(10),
        LegalBasis = LegalBasis.Control, Network = NetworkCategory.AirGappedNetwork, Classification = ClassificationLevel.Classified,
    };

    // ---- T10-12, T12-9: the cursor ----

    [Fact]
    public void The_box_that_opens_in_a_cell_of_the_measures_takes_the_cursor()
    {
        var page = Page("StationControlView.xaml");
        var editing = Regex.Matches(page, "<DataGridTemplateColumn.CellEditingTemplate>.*?</DataGridTemplateColumn.CellEditingTemplate>", RegexOptions.Singleline);
        Assert.Equal(3, editing.Count);
        Assert.All(editing, m => Assert.Contains("Loaded=\"CellBox_Loaded\"", m.Value));
        Assert.Matches(@"void CellBox_Loaded\([^)]*\)\s*\{[^}]*box\.Focus\(\);", Page("StationControlView.xaml.cs"));
    }

    [Fact]
    public void After_the_proposals_are_accepted_the_cursor_goes_to_the_responsible()
    {
        Assert.Matches("<Button x:Name=\"AcceptProposalsButton\"[^>]*Click=\"AcceptProposals_Click\"", Page("StationControlView.xaml"));
        // Click is raised before the command runs, so the button is looked at only after it
        Assert.Matches(@"void AcceptProposals_Click\([^)]*\) =>\s*(//[^\n]*\n\s*)?Dispatcher\.BeginInvoke\([^;]*!AcceptProposalsButton\.IsEnabled\) ResponsibleForAllBox\.Focus\(\);", Page("StationControlView.xaml.cs"));
    }

    // ---- T11-13: the application is not the station ----

    [Fact]
    public void The_line_of_the_station_says_the_network_state_of_the_application_as_the_application_s()
    {
        var vm = new StationControlViewModel();
        foreach (var line in new[] { vm.StationLine, vm.StationLineSimple })
        {
            Assert.Matches("funcțiile de rețea ale aplicației: (oprite|pornite)$", line);
            Assert.DoesNotContain("izolată", line);
            Assert.DoesNotContain("· conectată", line);
        }
    }

    // ---- T10-16: where the saved report is ----

    [Fact]
    public void The_place_of_the_saved_report_is_said_beside_the_button_and_on_the_home_page()
    {
        _b.Finish();
        typeof(StationControlViewModel).GetMethod("GenerateReport", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(_b.Vm, null);
        var pdf = Assert.Single(_b.Reports);
        Assert.Equal("Raportul a fost salvat în caz: " + pdf, _b.Vm.Status);
        Assert.False(StationControlViewModel.IsAlert("Raportul a fost salvat în caz: x.pdf"));   // a confirmation, not a warning
        // the buttons open the file too; where nothing can open it (this test machine) they say that, with the place again
        _b.Vm.SaveReportCommand.Execute(null);
        Assert.Contains(_b.Reports[^1], _b.Vm.ReportAnswer);
        ((IStationQuickControl)_b.Vm).OpenReport();
        Assert.Contains(_b.Reports[^1], _b.Vm.HomeStatus);

        var page = Page("StationControlView.xaml");
        int button = page.IndexOf("Content=\"Raportul controlului (PDF)\" Command=\"{Binding SaveReportCommand}\"", StringComparison.Ordinal), place = page.IndexOf("{Binding SavedReportInfo, Mode=OneWay}", StringComparison.Ordinal);
        int open = page.IndexOf("Content=\"Deschide raportul\"", StringComparison.Ordinal), measures = page.IndexOf("x:Name=\"MeasuresSection\"", StringComparison.Ordinal);
        Assert.True(button > 0 && button < place && place < open && open < measures);
    }

    // ---- T10-27: an empty list of differences ----

    [Fact]
    public void An_empty_list_of_differences_says_why()
    {
        var vm = _b.Vm;
        _b.Finish("P01");
        Assert.Equal("Nu există un control anterior salvat cu care să se compare.", vm.ComparisonEmptyText);

        var checks = ((ControlReport)_b.Field("_report")!).Checks;
        var at = DateTimeOffset.UtcNow.AddDays(-30);
        _b.Set("_previousAtRun", new PreviousControl("folder", at, "LAB-PC", checks.ToList()));
        Assert.Contains("„Compară cu controlul anterior”", vm.ComparisonEmptyText);

        string shown = vm.ComparisonEmptyText;
        vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(vm.ComparisonEmptyText)) shown = vm.ComparisonEmptyText; };
        vm.CompareWithPreviousCommand.Execute(null);
        Assert.StartsWith($"Nicio diferență față de controlul din {ReportClock.Day(at)}", shown);
        Assert.False(vm.HasComparisonChanges);

        _b.Set("_previousAtRun", new PreviousControl("folder", at, "LAB-PC", []));
        vm.CompareWithPreviousCommand.Execute(null);
        Assert.True(vm.HasComparisonChanges);
        Assert.Equal("", shown);
        Assert.Contains("Text=\"{Binding ComparisonEmptyText}\"", Page("StationControlView.xaml"));
    }

    // ---- T10-21, T12-14: nothing is cut in the list of checks ----

    [Fact]
    public void The_result_the_code_and_the_name_of_a_check_have_room()
    {
        var page = Page("StationControlView.xaml");
        Assert.Contains("<DataGridTemplateColumn Header=\"Rezultat\" Width=\"Auto\" MinWidth=\"150\"", page);
        var checks = page[page.IndexOf("AutomationProperties.Name=\"Verificările controlului\"", StringComparison.Ordinal)..page.IndexOf("x:Name=\"CheckSheet\"", StringComparison.Ordinal)];
        double Of(string header, string what) => double.Parse(Regex.Match(checks, $"Header=\"{header}\"[^>]*\\s{what}=\"([0-9]+)\"").Groups[1].Value);
        Assert.True(Of("Cod", "Width") >= 60 && Of("Cod", "MinWidth") >= 60);
        Assert.True(Of("Verificare", "MinWidth") >= 180);
    }

    // ---- R18B-10: the same count everywhere ----

    [Fact]
    public void The_answers_NU_are_counted_beside_the_automatic_checks_on_the_page_and_on_the_home_page()
    {
        var vm = _b.Vm;
        _b.Finish("P01");
        Question(vm, "M02").IsYes = true;   // the line is worked out again at every answer
        Assert.Equal("o verificare automată: NECONFORM 1 · DE VERIFICAT 0 · NEDETERMINAT 0 · CONFORM 0", vm.Summary);
        Assert.Equal(["NECONFORM", "DE VERIFICAT", "NEDETERMINAT", "CONFORM"], vm.ResultCounts.Select(c => c.Label));

        IReadOnlyList<StatusCount> home = vm.ResultCounts;
        vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(vm.ResultCounts)) home = vm.ResultCounts; };
        Question(vm, "M02").IsNo = true;
        Assert.EndsWith("; 1 răspuns „NU” al dumneavoastră", vm.Summary);
        Question(vm, "M03").IsNo = true;
        Assert.EndsWith("; 2 răspunsuri „NU” ale dumneavoastră", vm.Summary);
        Assert.Equal((1, 2), (home.Single(c => c.Label == "NECONFORM").Count, home.Single(c => c.Label.Contains("„NU”")).Count));
        Assert.Contains("2 abateri constatate de controlor", vm.Result!.Headline);   // the same two in the title
        Question(vm, "M02").IsYes = true; Question(vm, "M03").IsCannot = true;
        Assert.DoesNotContain("„NU”", vm.Summary);
        Assert.DoesNotContain(home, c => c.Label.Contains("„NU”"));
    }

    // ---- T10-30, T10-24 ----

    [Fact]
    public void The_sentence_of_the_finished_control_stays_when_a_button_answers()
    {
        var vm = _b.Vm;
        _b.Finish();
        vm.Status = vm.FinishedLine = "Control finalizat: 95 de verificări automate, 62 de acțiuni în cronologie." + StationControlViewModel.DoubleClickHint;
        Assert.Contains("Un clic pe un rând îi arată detaliile.", vm.FinishedLine);
        Assert.Equal("", vm.ResultMessage);                                   // not said twice

        vm.SignReportFile = _ => throw new IOException("cardul a fost scos");
        vm.SignAsOfficerCommand.Execute(null);                                // the refusal is beside the button
        Assert.StartsWith("Raportul NU a fost semnat: ", vm.OfficerAnswer);
        Assert.StartsWith("Control finalizat: 95", vm.FinishedLine);
        Assert.Equal("", vm.ResultMessage);
        Assert.Equal("Control finalizat: 95 de verificări automate, 62 de acțiuni în cronologie.", vm.HomeStatus);

        ((IStationQuickControl)vm).SignAsOfficer();                           // asked on Acasă: answered on Acasă
        Assert.Equal(vm.OfficerAnswer, vm.HomeStatus);

        vm.OfficerAnswer = "";
        vm.Status = "Explicația a fost copiată.";                             // a button without a line of its own
        Assert.Equal("Explicația a fost copiată.", vm.ResultMessage);
        var headline = Regex.Match(Page("StationControlView.xaml"), "<StackPanel x:Name=\"ResultHeadline\".*?</StackPanel>", RegexOptions.Singleline).Value;
        Assert.Contains("Text=\"{Binding FinishedLine}\"", headline);
        Assert.Contains("Text=\"{Binding ResultMessage}\"", headline);
        Assert.DoesNotContain("{Binding Status}", headline);
    }

    [Fact]
    public async Task The_function_saved_in_the_header_after_the_page_was_made_is_proposed_at_step_4()
    {
        ReportHeaderProfile.Save(new ReportHeaderProfile { Unit = "U.M. 01234" }, StationControlViewModel.ReportHeaderPath);
        var vm = new StationControlViewModel();
        Assert.Equal("", vm.InspectorFunction);
        ReportHeaderProfile.Save(new ReportHeaderProfile { Unit = "U.M. 01234", InspectorFunction = "ofițer de securitate" }, StationControlViewModel.ReportHeaderPath);
        for (int i = 0; i < 3; i++) await vm.FlowNextCommand.ExecuteAsync(null);
        Assert.Equal((3, "ofițer de securitate"), (vm.FlowStepIndex, vm.InspectorFunction));

        vm.InspectorFunction = "administrator INFOSEC";   // typed: it stays
        vm.FlowBackCommand.Execute(null);
        await vm.FlowNextCommand.ExecuteAsync(null);
        Assert.Equal("administrator INFOSEC", vm.InspectorFunction);
    }

    [Fact]
    public void The_question_before_closing_a_measure_has_one_question_mark()
    {
        var text = StationControlViewModel.CloseQuestion(new CorrectiveAction { CheckId = "M10", Title = "Procedura este la ultima versiune?" }, "Ion Popescu");
        Assert.StartsWith("Închideți măsura M10 Procedura este la ultima versiune? Programul", text);
        Assert.DoesNotContain("??", text);
        Assert.Contains("Question.Text = LogAnalyzer.UI.ViewModels.StationControlViewModel.CloseQuestion(measure, name);", Page("OfficerCloseWindow.xaml.cs"));
    }
}
