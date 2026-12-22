using System.IO;
using LogAnalyzer.Dfir.Flow;
using LogAnalyzer.UI.ViewModels;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>
/// An inspector does not lose what was typed: only a control whose report was saved takes its answers with it (review R11B, M3). Until then a repeated run
/// keeps them and „Control nou” asks.
/// </summary>
[Collection("LicenseGate")]
public sealed class ControlTypedAnswersTests : IDisposable
{
    private readonly ControlBench _b = new();
    private int _asked;

    public void Dispose() => _b.Dispose();

    private StationControlViewModel Typed()
    {
        var vm = _b.Vm;
        vm.AskAboutTyped = () => { _asked++; return StationControlViewModel.TypedAnswer.Cancel; };
        _b.Finish("P01", "P07");
        vm.ManualItems[0].Answer = ManualAnswer.Yes;
        vm.ManualItems[0].Note = "sigiliu 12";
        vm.Notes = "observație";
        vm.RegistrationNumber = "15/2026";
        vm.MarkingLevel = "SECRET DE SERVICIU";
        foreach (var a in vm.CorrectiveActionItems) { a.Measure = "măsura " + a.CheckId; a.Responsible = "responsabil"; a.Deadline = "31.12.2099"; }
        return vm;
    }

    private static void AssertKept(StationControlViewModel vm)
    {
        Assert.Equal((ManualAnswer.Yes, "sigiliu 12"), (vm.ManualItems[0].Answer, vm.ManualItems[0].Note));
        Assert.Equal(("observație", "15/2026", "SECRET DE SERVICIU"), (vm.Notes, vm.RegistrationNumber, vm.MarkingLevel));
    }

    private static void AssertGone(StationControlViewModel vm)
    {
        Assert.All(vm.ManualItems, m => Assert.Equal((ManualAnswer.NotAnswered, ""), (m.Answer, m.Note)));
        Assert.Equal(("", "", ""), (vm.Notes, vm.RegistrationNumber, vm.MarkingLevel));
    }

    [Fact]
    public async Task A_control_that_was_only_run_is_repeated_with_its_answers()
    {
        var vm = Typed();
        vm.RunStarting = () => throw new IOException("registrul nu poate fi citit");
        await vm.RunCommand.ExecuteAsync(null);
        Assert.False(_b.HasControl);           // the control itself is gone, no button acts on it
        Assert.Empty(vm.CorrectiveActionItems);
        AssertKept(vm);
        Assert.True((bool)_b.Field("_answersKept")!, "the next control does not say that they stayed");

        // the repeated control: P07 was repaired, P01 was not
        _b.Finish("P01", "P02");
        AssertKept(vm);
        Assert.Equal(["măsura P01", ""], vm.CorrectiveActionItems.Select(a => a.Measure));
        Assert.Equal(("responsabil", "31.12.2099"), (vm.CorrectiveActionItems[0].Responsible, vm.CorrectiveActionItems[0].Deadline));
        Assert.Equal(0, _asked);               // nothing was thrown away, so nothing is asked
    }

    [Fact]
    public async Task A_saved_control_takes_its_answers_with_it()
    {
        var vm = Typed();
        vm.SaveReportCommand.Execute(null);
        Assert.Single(_b.Reports);
        vm.RunStarting = () => throw new IOException("oprit");
        await vm.RunCommand.ExecuteAsync(null);
        AssertGone(vm);
        Assert.True((bool)_b.Field("_answersDropped")!);
        _b.Finish("P01");
        Assert.Equal("", vm.CorrectiveActionItems[0].Measure);   // the measures of a saved control come from its report, not from the screen
        Assert.Equal(0, _asked);
    }

    [Fact]
    public async Task An_answer_changed_after_the_save_is_kept()
    {
        var vm = Typed();
        vm.SaveReportCommand.Execute(null);
        vm.Notes = "observație completată după salvare";
        vm.RunStarting = () => throw new IOException("oprit");
        await vm.RunCommand.ExecuteAsync(null);
        Assert.Equal("observație completată după salvare", vm.Notes);
        Assert.Equal("15/2026", vm.RegistrationNumber);
    }

    [Fact]
    public void Control_nou_asks_and_every_answer_does_what_it_says()
    {
        var vm = Typed();
        vm.FlowRestartCommand.Execute(null);                    // Cancel
        Assert.Equal(1, _asked);
        Assert.True(_b.HasControl);
        Assert.Equal("Controlul de pe ecran a rămas neschimbat.", vm.Status);
        Assert.Equal("măsura P01", vm.CorrectiveActionItems[0].Measure);
        AssertKept(vm);

        vm.AskAboutTyped = () => StationControlViewModel.TypedAnswer.Keep;
        vm.FlowRestartCommand.Execute(null);
        Assert.False(_b.HasControl);
        AssertKept(vm);
        _b.Finish("P07");
        Assert.Equal("măsura P07", vm.CorrectiveActionItems[0].Measure);

        vm.AskAboutTyped = () => StationControlViewModel.TypedAnswer.Clear;
        vm.FlowRestartCommand.Execute(null);
        Assert.False(_b.HasControl);
        AssertGone(vm);
        _b.Finish("P07");
        Assert.Equal("", vm.CorrectiveActionItems[0].Measure);
    }

    [Fact]
    public void Control_nou_does_not_ask_after_a_save_nor_when_nothing_was_typed()
    {
        var vm = Typed();
        vm.SaveReportCommand.Execute(null);
        vm.FlowRestartCommand.Execute(null);
        AssertGone(vm);
        Assert.Equal(0, _asked);

        _b.Finish("P01");                                       // run, nothing typed
        vm.FlowRestartCommand.Execute(null);
        Assert.False(_b.HasControl);
        Assert.Equal(0, _asked);
    }

    [Fact]
    public void A_report_that_could_not_be_saved_does_not_count_as_saved()
    {
        var vm = Typed();
        vm.SaveReportFiles = (_, _, _, _, _, _, _, _, _) => throw new IOException("discul este plin");
        vm.SaveReportCommand.Execute(null);
        Assert.StartsWith("Raportul NU a fost salvat", vm.Status);
        vm.FlowRestartCommand.Execute(null);
        Assert.Equal(1, _asked);
        AssertKept(vm);
    }
}
