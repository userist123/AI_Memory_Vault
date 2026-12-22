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
