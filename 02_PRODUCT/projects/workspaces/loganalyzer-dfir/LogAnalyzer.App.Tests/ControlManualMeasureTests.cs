using LogAnalyzer.Dfir.Flow;
using LogAnalyzer.Dfir.Windows.Audit;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>A „NU” of the controller gets its measure; what the program cannot close is closed by a person, with a reason, a name and an audit entry (T7-2, T7-3).</summary>
[Collection("LicenseGate")]
public sealed class ControlManualMeasureTests
{
    [Fact]
    public void A_NU_answer_adds_a_measure_row_and_taking_it_back_removes_it()
    {
        using var b = new ControlBench();
        b.Finish("P01");
        var m = b.Vm.ManualItems.Single(x => x.Check.Id == "M02");
        m.IsNo = true;
        Assert.Contains(b.Vm.CorrectiveActionItems, a => a.CheckId == "M02" && a.State == CorrectiveState.Deschisa);
        Assert.Contains("2 neconformități", b.Vm.CorrectiveActionsMissing);
        m.IsYes = true;
        Assert.DoesNotContain(b.Vm.CorrectiveActionItems, a => a.CheckId == "M02");
    }

    [Fact]
    public void An_answer_given_before_the_rows_are_built_has_its_row_too()
    {
        using var b = new ControlBench();
        b.Vm.ManualItems.Single(x => x.Check.Id == "M02").IsNo = true;
        b.Finish();
        Assert.Equal("M02", Assert.Single(b.Vm.CorrectiveActionItems).CheckId);
    }

    [Fact]
    public void The_officer_closes_a_question_with_a_reason_and_the_report_section_says_so()
    {
        using var b = new ControlBench(audit: true);
        using var nobodyRequired = LogAnalyzer.Dfir.Auth.OperatorIdentity.Scope(null, false);
        b.Finish("P01");
        b.Vm.ManualItems.Single(x => x.Check.Id == "M02").IsNo = true;
        b.Vm.AskCloseReason = (_, _) => "Procedura nouă a fost aprobată";

        b.Vm.CloseByOfficerCommand.Execute(b.Vm.CorrectiveActionItems.Where(a => a.CheckId == "P01").ToList());
        Assert.Contains("nu poate fi închisă de mână", b.Vm.MeasuresStatus);   // NECONFORM: only a later control closes it

        var row = b.Vm.CorrectiveActionItems.Single(a => a.CheckId == "M02");
        b.Vm.CloseByOfficerCommand.Execute(new[] { row }.ToList());
        Assert.Equal(CorrectiveState.Inchisa, row.State);
        Assert.Contains("check=M02", Assert.Single(ControlBench.Audited("control.measure_closed_by_officer")));
        var lines = CorrectiveActions.SectionLines(b.Vm.CorrectiveActionItems.ToList(), new DateOnly(2026, 12, 23));
        Assert.Contains(lines, l => l.Text.Contains("ÎNCHISĂ DE OFIȚER") && l.Text.Contains("cu motivul: Procedura nouă a fost aprobată"));
    }

    [Fact]
    public void Giving_up_or_an_unwritable_audit_leaves_the_measure_open()
    {
        using var b = new ControlBench(audit: true);
        using var nobodyRequired = LogAnalyzer.Dfir.Auth.OperatorIdentity.Scope(null, false);
        b.Finish();
        b.Vm.ManualItems.Single(x => x.Check.Id == "M02").IsNo = true;
        var row = Assert.Single(b.Vm.CorrectiveActionItems);
        b.Vm.AskCloseReason = (_, _) => null;
        b.Vm.CloseByOfficerCommand.Execute(new[] { row }.ToList());
        Assert.Equal(CorrectiveState.Deschisa, row.State);
        b.Vm.AskCloseReason = (_, _) => "motiv";
        b.Vm.AuditMeasures = (_, _) => "disc plin";
        b.Vm.CloseByOfficerCommand.Execute(new[] { row }.ToList());
        Assert.Equal(CorrectiveState.Deschisa, row.State);
        Assert.Contains("nu a fost închisă", b.Vm.MeasuresStatus);
    }
}
