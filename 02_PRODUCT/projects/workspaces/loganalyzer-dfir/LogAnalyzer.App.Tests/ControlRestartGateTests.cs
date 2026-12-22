using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using LogAnalyzer.Dfir.Windows.Audit;
using LogAnalyzer.UI.ViewModels;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>„Control nou” and a failed run leave no report that a button could still save, sign or export (review Z2-1).</summary>
public sealed class ControlRestartGateTests
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    private static ControlReport Report()
    {
        var r = new ControlReport { Facts = new StationFacts { Host = "LAB-PC", CollectedUtc = DateTimeOffset.UtcNow, PeriodStartUtc = DateTimeOffset.UtcNow.AddDays(-30) } };
        r.Checks.Add(new ControlCheck("P01", "Parole", "Lungimea parolei", ControlStatus.Neconform, "prea scurtă", [], ""));
        return r;
    }

    private static StationControlViewModel WithControl()
    {
        var vm = new StationControlViewModel();
        typeof(StationControlViewModel).GetField("_report", Private)!.SetValue(vm, Report());
        typeof(StationControlViewModel).GetMethod("RebuildCorrectiveActions", Private)!.Invoke(vm, null);
        typeof(StationControlViewModel).GetField("_lastReportPdf", Private)!.SetValue(vm, Path.Combine(Path.GetTempPath(), "Raport_control_LAB-PC.pdf"));
        vm.SavedReportInfo = "Raportul a fost salvat.";
        vm.Summary = "NECONFORM 1";
        return vm;
    }

    private static object? Report(StationControlViewModel vm) => typeof(StationControlViewModel).GetField("_report", Private)!.GetValue(vm);

    /// <summary>Every command of the page, the home page and the shortcuts (which go through the home page) that acts on the control of this run.</summary>
    private static IEnumerable<(string Name, Action<StationControlViewModel> Run)> Commands() =>
    [
        ("SaveReport", vm => vm.SaveReportCommand.Execute(null)),
        ("SaveReportCopy", vm => vm.SaveReportCopyCommand.Execute(null)),
        ("SignAsOfficer", vm => vm.SignAsOfficerCommand.Execute(null)),
        ("ExportForOfficer", vm => vm.ExportForOfficerCommand.Execute(null)),
        ("ExportMediaHistory", vm => vm.ExportMediaHistoryCommand.Execute(null)),
        ("CopyAnchorCode", vm => vm.CopyAnchorCodeCommand.Execute(null)),
        ("CompareWithPrevious", vm => vm.CompareWithPreviousCommand.Execute(null)),
        ("ProposeMeasures", vm => vm.ProposeMeasuresCommand.Execute(null)),
        ("PrintWorkList", vm => vm.PrintWorkListCommand.Execute(null)),
        ("Home.OpenReport (Ctrl+O)", vm => ((IStationQuickControl)vm).OpenReport()),
        ("Home.SignAsOfficer (Ctrl+Shift+S)", vm => ((IStationQuickControl)vm).SignAsOfficer()),
        ("Home.ExportForOfficer (Ctrl+E)", vm => ((IStationQuickControl)vm).ExportForOfficer()),
        ("Home.ExportSignedMediaHistory", vm => ((IStationQuickControl)vm).ExportSignedMediaHistory()),
    ];

    [Fact]
    public void After_control_nou_every_command_asks_for_a_control_first()
    {
        var wrong = new List<string>();
        foreach (var (name, run) in Commands())
        {
            var vm = WithControl();
            vm.FlowRestartCommand.Execute(null);
            vm.Status = ""; vm.MeasuresStatus = "";
            run(vm);
            var said = vm.Status + " | " + vm.MeasuresStatus;
            if (Report(vm) is not null || !said.Contains("Rulați întâi controlul", StringComparison.Ordinal)) wrong.Add($"{name}: {said}");
            Assert.False(vm.HasSavedReport);
            Assert.Equal("", vm.Summary);
        }
        Assert.True(wrong.Count == 0, string.Join(Environment.NewLine, wrong));
    }

    [Fact]
    public async Task A_failed_new_run_keeps_nothing_of_the_previous_control()
    {
        var vm = WithControl();
        vm.RunStarting = () => throw new IOException("sursa nu poate fi citită");
        await vm.RunCommand.ExecuteAsync(null);
        Assert.Null(Report(vm));
        Assert.Empty(vm.CorrectiveActionItems);
        Assert.False(vm.HasSavedReport);
        vm.SaveReportCommand.Execute(null);
        Assert.Contains("Rulați întâi controlul", vm.Status);
    }

    [Fact]
    public void A_report_is_refused_when_the_list_lost_the_measure_of_a_neconform_check()
    {
        var vm = WithControl();
        vm.CorrectiveActionItems.Clear();   // whatever emptied it
        vm.SaveReportCommand.Execute(null);
        Assert.Contains("nu are măsură pentru o verificare NECONFORMĂ (P01)", vm.Status);
    }
}

/// <summary>The previous control is fixed at the run: the run's own saved report never becomes it (review Z2-2).</summary>
public sealed class ControlPreviousFixedTests
{
    private const System.Reflection.BindingFlags Private = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;

    [Fact]
    public void A_saved_copy_of_this_control_is_never_compared_with_itself()
    {
        var now = DateTimeOffset.UtcNow;
        var report = new ControlReport { Facts = new StationFacts { Host = "LAB-PC", CollectedUtc = now, PeriodStartUtc = now.AddDays(-30) } };
        report.Checks.Add(new ControlCheck("P01", "Parole", "Lungimea parolei", ControlStatus.Neconform, "prea scurtă", [], ""));
        var earlier = new PreviousControl("earlier", now.AddDays(-30), "LAB-PC", [report.Checks[0] with { Status = ControlStatus.Conform }]);
        var itself = new PreviousControl("this", now, "LAB-PC", report.Checks.ToList());

        var vm = new StationControlViewModel();
        typeof(StationControlViewModel).GetField("_report", Private)!.SetValue(vm, report);
        typeof(StationControlViewModel).GetField("_previousAtRun", Private)!.SetValue(vm, earlier);
        vm.PreviousControls.Clear();
        vm.PreviousControls.Add(itself);
        vm.SelectedPrevious = itself;
        vm.CompareWithPreviousCommand.Execute(null);

        Assert.Equal(earlier.CollectedUtc, vm.Comparison!.PreviousUtc);
        Assert.Single(vm.Comparison.Worse);
    }

    [Fact]
    public void An_unreadable_officer_list_is_said_and_nothing_is_signed()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, "{ nu e json");
            var vm = new StationControlViewModel { OfficerList = new LogAnalyzer.Dfir.Reporting.OfficerStore(path) };
            typeof(StationControlViewModel).GetField("_report", Private)!.SetValue(vm,
                new ControlReport { Facts = new StationFacts { Host = "LAB-PC", CollectedUtc = DateTimeOffset.UtcNow } });
            vm.ExportMediaHistoryCommand.Execute(null);
            Assert.StartsWith("Istoricul mediilor NU a fost exportat.", vm.Status);
            Assert.Contains(UnreadControlInputs.Sentence(UnreadControlInputs.Officers, "x").Split('(')[0], vm.Status);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Only_the_signed_copies_of_the_same_version_go_to_the_officer()
    {
        var dir = Directory.CreateTempSubdirectory("la-signed-").FullName;
        try
        {
            foreach (var n in new[] { "R_20261222.pdf", "R_20261222_semnat_ofiter_1.pdf", "R_20261222_2.pdf", "R_20261222_2_semnat_ofiter_2.pdf" }) File.WriteAllText(Path.Combine(dir, n), "");
            Assert.Equal(["R_20261222_semnat_ofiter_1.pdf"], StationControlViewModel.SignedReportsOf(Path.Combine(dir, "R_20261222.pdf")).Select(Path.GetFileName));
            Assert.Equal(["R_20261222_2_semnat_ofiter_2.pdf"], StationControlViewModel.SignedReportsOf(Path.Combine(dir, "R_20261222_2.pdf")).Select(Path.GetFileName));
        }
        finally { Directory.Delete(dir, true); }
    }
}

/// <summary>What a person typed for a finished control never goes into the next one; what was typed before the first run stays.</summary>
public sealed class ControlManualAnswersTests
{
    private const System.Reflection.BindingFlags Private = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;

    private static StationControlViewModel Typed(bool finished)
    {
        var vm = new StationControlViewModel();
        vm.ManualItems[0].Answer = LogAnalyzer.Dfir.Flow.ManualAnswer.Yes;
        vm.ManualItems[0].Note = "sigiliu 12";
        vm.Notes = "observație";
        vm.RegistrationNumber = "15/2026";
        if (finished)
        {
            // finished = its report was saved with these answers in it (ControlTypedAnswersTests saves for real)
            var report = new ControlReport { Facts = new StationFacts { Host = "LAB-PC", CollectedUtc = DateTimeOffset.UtcNow } };
            typeof(StationControlViewModel).GetField("_report", Private)!.SetValue(vm, report);
            typeof(StationControlViewModel).GetField("_lastReportPdf", Private)!.SetValue(vm, "Raport_control_LAB-PC.pdf");
            typeof(StationControlViewModel).GetField("_typedUnsaved", Private)!.SetValue(vm, false);
            vm.SavedReportInfo = "Raportul a fost salvat din nou (versiunea 2).";
        }
        return vm;
    }

    private static void Discard(StationControlViewModel vm) => typeof(StationControlViewModel).GetMethod("DiscardControl", Private)!.Invoke(vm, null);

    [Fact]
    public void A_finished_control_takes_its_answers_and_saved_report_with_it()
    {
        var vm = Typed(finished: true);
        Discard(vm);
        Assert.All(vm.ManualItems, m => { Assert.Equal(LogAnalyzer.Dfir.Flow.ManualAnswer.NotAnswered, m.Answer); Assert.Equal("", m.Note); });
        Assert.Equal("", vm.Notes);
        Assert.Equal("", vm.RegistrationNumber);
        Assert.False(vm.HasSavedReport);
        Assert.Null(typeof(StationControlViewModel).GetField("_lastReportPdf", Private)!.GetValue(vm));
    }

    [Fact]
    public void Answers_given_before_the_first_run_stay()
    {
        var vm = Typed(finished: false);
        Discard(vm);
        Assert.Equal(LogAnalyzer.Dfir.Flow.ManualAnswer.Yes, vm.ManualItems[0].Answer);
        Assert.Equal("observație", vm.Notes);
        Assert.Equal("15/2026", vm.RegistrationNumber);
    }

    [Fact]
    public async Task A_new_run_over_a_finished_control_does_not_keep_its_answers()
    {
        var vm = Typed(finished: true);
        vm.RunStarting = () => throw new IOException("oprit");
        await vm.RunCommand.ExecuteAsync(null);
        Assert.Equal(LogAnalyzer.Dfir.Flow.ManualAnswer.NotAnswered, vm.ManualItems[0].Answer);
    }
}
