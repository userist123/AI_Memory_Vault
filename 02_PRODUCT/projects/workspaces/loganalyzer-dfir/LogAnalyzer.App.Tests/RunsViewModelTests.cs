using System;
using System.Linq;
using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Windows.Investigation;
using LogAnalyzer.UI.Services;
using Xunit;
namespace LogAnalyzer.App.Tests;

/// <summary>Master plan 6.16, „Rulări și diferențe” tab: the recorded runs of an opened case and the comparison of the last two.</summary>
[Collection("CollectAllState")]
public sealed class RunsViewModelTests : IDisposable
{
    private readonly GapsTestKit _k = new();
    public void Dispose() { CollectAllState.Instance.Clear(); _k.Dispose(); }

    private static Finding F(string id, Severity s) => new() { FindingId = id, RuleId = "R1", Title = "t", Severity = s, Description = "d", SupportingEvidence = [new EvidenceRef("EV-000001", "rec 1", "x")] };

    [Fact]
    public void An_opened_case_lists_its_runs_and_compares_the_last_two()
    {
        var ws = _k.Case(_k.File("a.bin", "alpha"));
        AnalysisRuns.Record(ws, AnalysisRuns.Build(ws, DateTimeOffset.UtcNow, [F("F-0001", Severity.High)], [], [], 1, "COMPLETE", "1.0"));
        AnalysisRuns.Record(ws, AnalysisRuns.Build(ws, DateTimeOffset.UtcNow, [F("F-0007", Severity.Critical)], [], [], 1, "COMPLETE", "1.0"));

        var vm = new LogAnalyzer.UI.ViewModels.InvestigationViewModel();
        vm.ShowLoaded(CaseLoader.OpenAsync(ws.Root).GetAwaiter().GetResult().Case!);
        Assert.Equal(2, vm.AnalysisRunRows.Count);
        Assert.Equal("2 rulări, toate intacte", vm.RunsLine);
        Assert.Contains("NEEXPLICATĂ", vm.RunDiffSummary);   // same evidence, same tools, the severity moved: for review
        Assert.True(vm.RunDiffNeedsReview);
        Assert.Contains(vm.RunDiffLines, l => l.StartsWith("~ modificată: F-0001→F-0007", StringComparison.Ordinal) && l.Contains("severitate High → Critical"));
    }

    /// <summary>R31-2: the same finding resting on other records is one changed line on the screen, never one gone and one new; the numbers are those of the sentence and of the file kept with the case.</summary>
    [Fact]
    public void A_finding_that_cites_other_records_is_one_changed_line()
    {
        static Finding Stick(string id, params string[] at) => new()
        {
            FindingId = id, RuleId = "MEDIA-UNKNOWN", Title = "Suport de stocare amovibil DEMO0001: nu se poate compara cu registrul", Severity = Severity.Info, Description = "d", Host = "LAB-WS02",
            FirstSeenUtc = DateTimeOffset.UnixEpoch, LastSeenUtc = DateTimeOffset.UnixEpoch.AddHours(1), SupportingEvidence = [.. at.Select(l => new EvidenceRef("EV-000001", l, "x"))],
        };
        var ws = _k.Case(_k.File("a.bin", "alpha"));
        AnalysisRuns.Record(ws, AnalysisRuns.Build(ws, DateTimeOffset.UtcNow, [Stick("F-0001", "rec 1")], [], [], 1, "COMPLETE", "1.0"));
        AnalysisRuns.Record(ws, AnalysisRuns.Build(ws, DateTimeOffset.UtcNow, [Stick("F-0002", "rec 1", "rec 2"), F("F-0003", Severity.High)], [], [], 1, "COMPLETE", "1.0"));

        var vm = new LogAnalyzer.UI.ViewModels.InvestigationViewModel();
        vm.ShowLoaded(CaseLoader.OpenAsync(ws.Root).GetAwaiter().GetResult().Case!);
        Assert.Contains("1 noi, 0 dispărute, 1 modificate, 0 neschimbate", vm.RunDiffSummary);
        Assert.Equal(["+ nouă: F-0003 t [High]",
            "~ modificată: F-0001→F-0002 Suport de stocare amovibil DEMO0001: nu se poate compara cu registrul: probele citate 1 înregistrare → 2 înregistrări, nu toate aceleași"], vm.RunDiffLines);
    }

    [Fact]
    public void A_case_without_runs_says_so()
    {
        var ws = _k.Case(_k.File("a.bin", "alpha"));
        var vm = new LogAnalyzer.UI.ViewModels.InvestigationViewModel();
        vm.ShowLoaded(CaseLoader.OpenAsync(ws.Root).GetAwaiter().GetResult().Case!);
        Assert.StartsWith("Nicio rulare înregistrată", vm.RunsLine);
        Assert.Equal("Comparația cere cel puțin două rulări.", vm.RunDiffSummary);
    }
}
