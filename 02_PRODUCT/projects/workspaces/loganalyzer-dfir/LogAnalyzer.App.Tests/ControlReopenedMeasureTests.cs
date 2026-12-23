using LogAnalyzer.Dfir.Windows.Audit;
using LogAnalyzer.UI.ViewModels;
using Xunit;

namespace LogAnalyzer.App.Tests;

[Collection("LicenseGate")]
public sealed class ControlReopenedMeasureTests
{
    private static ManualCheckItem Q(ControlBench b, string id) => b.Vm.ManualItems.Single(x => x.Check.Id == id);

    private static void CloseByOfficer(ControlBench b, CorrectiveAction row) =>
        Assert.Null(CorrectiveActions.CloseByOfficer(row, [], "nu mai există imprimantă", "Ion Popescu", DateTimeOffset.UtcNow));

    private static PreviousControl Previous(params CorrectiveAction[] actions) =>
        new("x.json", DateTimeOffset.UtcNow.AddDays(-30), "LAB-PC", [], actions);

    private static void AssertDue(CorrectiveAction row)
    {
        Assert.Equal((CorrectiveState.Deschisa, "", null), (row.State, row.ClosedBy, row.ClosedUtc));
        Assert.StartsWith("Redeschisă: ", row.Note);
    }

    [Fact]
    public void A_carried_NU_closed_under_Nu_se_aplica_is_due_again_with_the_new_NU_and_at_the_next_control()
    {
        using var b = new ControlBench();
        b.Set("_previousAtRun", Previous(new CorrectiveAction { CheckId = "M12", Title = "t", OpenedUtc = DateTimeOffset.UtcNow.AddDays(-30) }));
        b.Finish();
        Q(b, "M12").IsNotApplicable = true;
        Q(b, "M12").Note = "nu avem imprimantă";
        CloseByOfficer(b, Assert.Single(b.Vm.CorrectiveActionItems));
        Q(b, "M12").IsNo = true;
        var row = Assert.Single(b.Vm.CorrectiveActionItems);
        AssertDue(row);
        Q(b, "M05").IsYes = true;   // another answer does not lose the note
        AssertDue(row);
        var next = CorrectiveActions.Plan([], DateTimeOffset.UtcNow, Previous(row));
        Assert.Equal(("M12", CorrectiveState.Deschisa), (Assert.Single(next).CheckId, next[0].State));
    }

    [Fact]
    public void NU_closed_stays_closed_until_the_answer_becomes_NU_again()
    {
        using var b = new ControlBench();
        b.Finish();
        Q(b, "M12").IsNo = true;
        var row = Assert.Single(b.Vm.CorrectiveActionItems);
        CloseByOfficer(b, row);
        Q(b, "M05").IsYes = true;
        Q(b, "M12").Note = "alt text";
        Assert.Equal((CorrectiveState.Inchisa, "Ion Popescu"), (row.State, row.ClosedBy));
        Q(b, "M12").IsYes = true;
        Assert.Equal(CorrectiveState.Inchisa, row.State);
        Q(b, "M12").IsNo = true;
        AssertDue(row);
        Q(b, "M05").IsNo = true;
        AssertDue(row);
    }

    [Fact]
    public void A_closing_kept_for_the_repeated_control_does_not_survive_a_new_NU()
    {
        using var b = new ControlBench();
        b.Finish();
        Q(b, "M12").IsNo = true;
        CloseByOfficer(b, Assert.Single(b.Vm.CorrectiveActionItems));
        b.Vm.AskAboutTyped = () => StationControlViewModel.TypedAnswer.Keep;
        b.Vm.FlowRestartCommand.Execute(null);
        Q(b, "M12").IsYes = true;
        var told = new List<string>();
        b.Vm.AuditMeasures = (ev, detail) => { told.Add(ev + " " + detail); return null; };
        Q(b, "M12").IsNo = true;
        Assert.StartsWith(StationControlViewModel.MeasureReopenedEvent + " check=M12; by=", Assert.Single(told));
        Assert.StartsWith("Măsura M12, închisă de Ion Popescu, este din nou deschisă", b.Vm.MeasuresStatus);
        b.Finish();
        var row = Assert.Single(b.Vm.CorrectiveActionItems);
        Assert.Equal((CorrectiveState.Deschisa, ""), (row.State, row.ClosedBy));
    }

    [Fact]
    public void Proposals_never_let_the_page_say_the_report_can_be_made()
    {
        using var b = new ControlBench();
        b.Finish("P01");
        var row = Assert.Single(b.Vm.CorrectiveActionItems);
        row.Responsible = "r"; row.Deadline = "31.12.2099";
        b.Vm.SaveReportCommand.Execute(null);
        var seen = new List<bool>();
        row.PropertyChanged += (_, _) => seen.Add(row.IsIncomplete);
        CorrectiveActions.Propose([row], [new ControlCheck("P01", "Parole", "t", ControlStatus.Neconform, "", [], "Impuneți parole")]);
        Assert.Equal([true], seen);
        Assert.Contains("doar propusă", b.Vm.Status);
        Assert.NotEqual(StationControlViewModel.MeasuresCompleteStatus, b.Vm.Status);
    }

    [Fact]
    public void Nu_se_aplica_asks_for_its_reason_and_the_remark_comes_back_with_the_old_answer()
    {
        using var b = new ControlBench();
        b.Finish();
        var m = Q(b, "M12");
        m.IsNo = true;
        m.Note = "3 documente nemarcate";
        m.IsNotApplicable = true;
        Assert.Equal("", m.Note);
        Assert.StartsWith("Scrieți motivul", m.ReasonMissing);
        Assert.Equal(LogAnalyzer.Dfir.Flow.ManualAnswer.NotAnswered, m.ToResult().Answer);
        m.Note = "nu avem imprimantă";
        m.IsNo = true;
        Assert.Equal("3 documente nemarcate", m.Note);
        m.IsNotApplicable = true;
        Assert.Equal("nu avem imprimantă", m.Note);
        m.Clear();
        m.IsNotApplicable = true;
        Assert.Equal("", m.Note);
    }

    /// <summary>R20B-5: written before the answer, the reason went out of the box and was asked for again.</summary>
    [Fact]
    public void The_reason_written_before_Nu_se_aplica_stays_in_the_box()
    {
        using var b = new ControlBench();
        b.Finish();
        var m = Q(b, "M12");
        m.Note = "nu avem imprimantă";
        m.IsNotApplicable = true;
        Assert.Equal(("nu avem imprimantă", ""), (m.Note, m.ReasonMissing));
        Assert.Equal(LogAnalyzer.Dfir.Flow.ManualAnswer.NotApplicable, m.ToResult().Answer);
        m.IsNo = true;                                                          // a reason is not the remark of a „NU”
        Assert.Equal("", m.Note);
        m.Note = "3 documente nemarcate";
        m.IsNotApplicable = true;
        Assert.Equal("nu avem imprimantă", m.Note);
        m.Clear();
        Assert.Equal("", m.Note);
        m.IsNotApplicable = true;
        Assert.Equal("", m.Note);
    }

    [Fact]
    public void Control_nou_reads_the_earlier_controls_again()
    {
        using var b = new ControlBench();
        b.Finish();
        b.Vm.PreviousNote = "vechi";
        b.Vm.FlowRestartCommand.Execute(null);
        Assert.NotEqual("vechi", b.Vm.PreviousNote);
    }

    [Fact]
    public void The_saved_report_is_not_asked_for_again_until_something_changes()
    {
        using var b = new ControlBench();
        b.Finish();
        b.Vm.Result = new ControlResultScreen("t", "p", "s", "i", "f", [ControlResultScreen.SaveStep], "c", true);
        Assert.Contains(ControlResultScreen.SaveStep, b.Vm.ResultNextSteps);
        b.Vm.SaveReportCommand.Execute(null);
        Assert.Single(b.Reports);
        Assert.DoesNotContain(ControlResultScreen.SaveStep, b.Vm.ResultNextSteps);
        b.Vm.Notes = "altă observație";
        Assert.Contains(ControlResultScreen.SaveStep, b.Vm.ResultNextSteps);
    }

    [Fact]
    public void The_planned_period_of_the_scope_is_not_said_twice()
    {
        var vm = new StationControlViewModel();
        var scope = new LogAnalyzer.Dfir.Model.CaseScope { Purpose = "test", PeriodFromUtc = new DateTimeOffset(2026, 11, 1, 10, 0, 0, TimeSpan.Zero), PeriodToUtc = DateTimeOffset.UtcNow.AddDays(1) };
        vm.OfferScopePeriod(scope, DateTimeOffset.UtcNow);
        Assert.StartsWith("Perioada controlului: de la 01.11.2026", vm.PlannedPeriod);
        Assert.DoesNotContain("Perioada din scopul", vm.PlannedPeriod);
    }
}
