using LogAnalyzer.Dfir.Flow;
using LogAnalyzer.Dfir.Windows.Audit;
using LogAnalyzer.UI.ViewModels;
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

    /// <summary>R20B-4, T17-3: „a fost închisă” stayed on the page above a measure opened again, and the audit had only its closing.</summary>
    [Fact]
    public void A_new_NU_after_the_closing_is_told_on_the_page_and_written_in_the_audit()
    {
        using var b = new ControlBench(audit: true);
        using var nobodyRequired = LogAnalyzer.Dfir.Auth.OperatorIdentity.Scope(null, false);
        b.Finish("P01");
        var m = b.Vm.ManualItems.Single(x => x.Check.Id == "M02");
        m.IsNo = true;
        b.Vm.AskCloseReason = (_, _) => "Procedura nouă a fost aprobată";
        var row = b.Vm.CorrectiveActionItems.Single(a => a.CheckId == "M02");
        void Close() => b.Vm.CloseByOfficerCommand.Execute(new[] { row }.ToList());
        Close();
        var closedBy = row.ClosedBy;
        Assert.StartsWith("Măsura M02 a fost închisă de", b.Vm.MeasuresStatus);
        m.IsYes = true;                                                         // the closing stands: nothing to tell
        Assert.StartsWith("Măsura M02 a fost închisă de", b.Vm.MeasuresStatus);
        Assert.Empty(ControlBench.Audited(StationControlViewModel.MeasureReopenedEvent));

        m.IsNo = true;
        Assert.Equal(CorrectiveState.Deschisa, row.State);
        Assert.Equal($"Măsura M02, închisă de {closedBy}, este din nou deschisă, pentru că la întrebarea ei s-a răspuns iar „NU”; redeschiderea este trecută în jurnalul de audit și apare în raport.", b.Vm.MeasuresStatus);
        var audited = Assert.Single(ControlBench.Audited(StationControlViewModel.MeasureReopenedEvent));
        Assert.StartsWith("check=M02; by=", audited);
        Assert.Contains($"; closed_by={closedBy};", audited);

        Close();
        m.IsYes = true;
        b.Vm.AuditMeasures = (_, _) => "disc plin";
        m.IsNo = true;                                                          // the answer counts also when the audit cannot be written, and the page says that
        Assert.Equal(CorrectiveState.Deschisa, row.State);
        Assert.EndsWith("nu a putut fi trecută în jurnalul de audit (disc plin).", b.Vm.MeasuresStatus);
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
