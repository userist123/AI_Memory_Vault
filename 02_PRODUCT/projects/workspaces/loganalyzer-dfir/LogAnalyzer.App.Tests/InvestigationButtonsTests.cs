using LogAnalyzer.Core.Services;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Windows.Investigation;
using LogAnalyzer.UI.Services;
using LogAnalyzer.UI.ViewModels;
using LogAnalyzer.UI.Views;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>Tester T1, 22.12.2026, findings 4, 11, 22, 28 and 34: the investigation page does what its buttons say.</summary>
[Collection("CollectAllState")]
public sealed class InvestigationButtonsTests : IDisposable
{
    private readonly GapsTestKit _k = new();
    public void Dispose() { CollectAllState.Instance.IsRunning = false; CollectAllState.Instance.Clear(); LiveCase.ResetSessionScope(); _k.Dispose(); }

    [Fact]
    public async Task A_run_without_a_scope_says_in_Romanian_that_nothing_was_collected_and_does_not_show_the_earlier_case_as_its_result()
    {
        LiveCase.ResetSessionScope();
        var ws = _k.Case(_k.File("a.bin", "alpha"));
        var vm = new InvestigationViewModel();
        vm.ShowLoaded(CaseLoader.OpenAsync(ws.Root).GetAwaiter().GetResult().Case!);
        var shown = vm.CurrentResult;
        Assert.True(vm.ShowSummary);
        vm.CollectFromThisStation = CollectAllState.Instance.IsRunning = true;   // as „Colectează tot” sets them

        await vm.RunCommand.ExecuteAsync(null);      // no prompt in a test: the same as „Mai târziu”

        Assert.Same(shown, vm.CurrentResult);
        Assert.False(vm.ShowSummary);                // the card „Rezultatul cazului …” is not the answer to this press
        Assert.StartsWith("Nu s-a colectat și nu s-a analizat nimic", vm.RunNotice);
        Assert.Contains("aprobatorul", vm.RunNotice);
        Assert.Contains("cazul deschis dinainte", vm.RunNotice);
        Assert.DoesNotContain("purpose", vm.RunNotice + vm.Log);
        Assert.Equal("Colectarea nu a produs date: " + vm.RunNotice, CollectAllState.Instance.Status);
    }

    [Fact]
    public void The_findings_are_listed_gravest_first_then_by_time()
    {
        static Finding F(string id, Severity s, int hour) => new() { FindingId = id, Severity = s, RuleId = "R", Title = id, Description = id, FirstSeenUtc = new DateTimeOffset(2026, 12, 1, hour, 0, 0, TimeSpan.Zero) };
        var order = InvestigationCasePage.BySeverity([F("a", Severity.Low, 1), F("b", Severity.High, 9), F("c", Severity.High, 3), F("d", Severity.Critical, 10)]);
        Assert.Equal(["d", "c", "b", "a"], order.Select(f => f.FindingId));
    }

    [Theory]
    [InlineData(AirGapAuthorization.Authorized, "da")]
    [InlineData(AirGapAuthorization.NotAuthorized, "nu")]
    [InlineData(AirGapAuthorization.Undefined, "nestabilit")]
    public void The_authorized_column_is_in_words(AirGapAuthorization value, string words) =>
        Assert.Equal(words, AirGapAuthorizedConverter.Instance.Convert(value, typeof(string), null!, System.Globalization.CultureInfo.InvariantCulture));

    [Fact]
    public void The_session_report_says_that_the_hashes_are_not_the_case_recheck()
    {
        var text = SessionReportText.Integrity("");
        Assert.Contains("fișierele încărcate în această sesiune", text);
        Assert.Contains("nu privește probele unui caz", text);
    }

    [Fact]
    public void The_export_of_the_case_timeline_takes_the_rows_the_filter_on_the_screen_lets_through()
    {
        var ws = _k.Case(_k.File("a.bin", "alpha"));
        var vm = new InvestigationViewModel();
        var loaded = CaseLoader.OpenAsync(ws.Root).GetAwaiter().GetResult().Case!;
        var result = loaded.Result;
        result.Timeline.Clear();
        result.Timeline.Add(new TimelineEvent { Source = "A", Summary = "unu", Time = new Timestamp(DateTimeOffset.UnixEpoch, "", "none"), EvidenceId = "E1" });
        result.Timeline.Add(new TimelineEvent { Source = "A", Summary = "doi", Time = new Timestamp(DateTimeOffset.UnixEpoch, "", "none"), EvidenceId = "E1" });
        vm.ShowLoaded(loaded);
        Assert.Equal(2, vm.CaseTimelineRows().Count);
        vm.TimelineFilter = "doi";
        Assert.Equal("doi", Assert.Single(vm.CaseTimelineRows()).Summary);
    }
}
