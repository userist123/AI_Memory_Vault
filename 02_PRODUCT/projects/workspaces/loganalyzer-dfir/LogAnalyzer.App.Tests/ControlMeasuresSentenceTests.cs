using LogAnalyzer.Dfir.Windows.Audit;
using LogAnalyzer.UI.ViewModels;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>What the page says while the measures are filled in: one refusal that follows the table (T10-5), and steps that ask only what is still to do (T10-13).</summary>
[Collection("LicenseGate")]
public sealed class ControlMeasuresSentenceTests
{
    private static ManualCheckItem Q(ControlBench b, string id) => b.Vm.ManualItems.Single(x => x.Check.Id == id);
    private static void Fill(CorrectiveAction a) { a.Measure = "m"; a.Responsible = "r"; a.Deadline = "31.12.2099"; }
    private static void ShowResult(ControlBench b) => typeof(StationControlViewModel).GetMethod("BuildResult", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(b.Vm, null);

    [Fact]
    public void The_refused_report_is_said_once_and_the_sentence_follows_the_table_until_it_is_gone()
    {
        using var b = new ControlBench();
        b.Finish("P01", "P02");
        b.Vm.SaveReportCommand.Execute(null);
        Assert.Empty(b.Reports);
        Assert.StartsWith("Raportul nu poate fi făcut încă: 2 neconformități", b.Vm.CorrectiveActionsMissing);
        Assert.Equal("", b.Vm.ReportAnswer);                      // the same sentence stands under the buttons
        Assert.Equal(b.Vm.CorrectiveActionsMissing, b.Vm.Status);

        b.Vm.SignAsOfficerCommand.Execute(null);                  // refused for the same reason, beside its own button
        Assert.Equal((b.Vm.CorrectiveActionsMissing, true), (b.Vm.OfficerAnswer, b.Vm.OfficerAnswerIsAlert));

        Fill(b.Vm.CorrectiveActionItems[0]);
        Assert.StartsWith("Raportul nu poate fi făcut încă: o neconformitate", b.Vm.CorrectiveActionsMissing);
        Assert.Equal((b.Vm.CorrectiveActionsMissing, b.Vm.CorrectiveActionsMissing), (b.Vm.OfficerAnswer, b.Vm.Status));

        Fill(b.Vm.CorrectiveActionItems[1]);
        Assert.Equal(("", "", "", false), (b.Vm.CorrectiveActionsMissing, b.Vm.ReportAnswer, b.Vm.OfficerAnswer, b.Vm.OfficerAnswerIsAlert));
        Assert.Equal(StationControlViewModel.MeasuresCompleteStatus, b.Vm.Status);
        b.Vm.SaveReportCommand.Execute(null);
        Assert.Single(b.Reports);
        Assert.NotEqual("", b.Vm.ReportAnswer);
    }

    [Fact]
    public void What_is_next_on_the_page_no_longer_asks_for_a_measure_that_is_complete()
    {
        using var b = new ControlBench();
        b.Finish();
        ShowResult(b);
        Q(b, "M02").IsNo = true;
        Assert.Contains(b.Vm.ResultNextSteps, s => s.StartsWith("Scrieți măsura") && s.Contains("(M02)"));
        var row = Assert.Single(b.Vm.CorrectiveActionItems);
        Fill(row);
        Assert.DoesNotContain(b.Vm.ResultNextSteps, s => s.StartsWith("Scrieți măsura"));
        Q(b, "M05").IsYes = true;                                  // another answer builds the result again: the step does not come back
        Assert.DoesNotContain(b.Vm.ResultNextSteps, s => s.StartsWith("Scrieți măsura"));
        row.Deadline = "";
        Assert.Contains(b.Vm.ResultNextSteps, s => s.StartsWith("Scrieți măsura") && s.Contains("(M02)"));
    }
}
