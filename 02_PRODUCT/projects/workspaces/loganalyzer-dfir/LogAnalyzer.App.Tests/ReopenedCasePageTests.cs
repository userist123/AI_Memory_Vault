using System.IO;
using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.Windows.Investigation;
using LogAnalyzer.UI.ViewModels;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>Tester T8-5: after a case was closed from „Flux de lucru”, the page and Home still said that it was open, and after a restart its approver could no longer reopen it.</summary>
[Collection("CollectAllState")]
public sealed class ReopenedCasePageTests : IDisposable
{
    private readonly GapsTestKit _k = new();
    public void Dispose() { LogAnalyzer.UI.Services.CollectAllState.Instance.Clear(); _k.Dispose(); }

    private (InvestigationViewModel Page, HomeViewModel Home) Open(string root)
    {
        var page = new InvestigationViewModel();
        var home = new HomeViewModel(page, null, new RecentCases(Path.Combine(_k.Dir, "recent.json")), () => null);
        page.ShowLoaded(CaseLoader.OpenAsync(root).GetAwaiter().GetResult().Case!);
        return (page, home);
    }

    private static void Step(InvestigationViewModel page, CaseStage to, string reason = "")
    {
        page.WorkflowReason = reason;
        page.SelectedNextStage = CaseWorkflow.Label(to);
        page.WorkflowMoveCommand.Execute(null);
    }

    [Fact]
    public void Closing_and_reopening_are_said_at_once_here_and_after_a_restart()
    {
        var ws = _k.Case(_k.File("a.bin", "alpha"));
        ws.Recheck();
        var (page, home) = Open(ws.Root);
        foreach (var role in new[] { CaseRole.Investigator, CaseRole.Approver }) { page.NewParticipantRole = (int)role; page.WorkflowAddParticipantCommand.Execute(null); }
        foreach (var to in new[] { CaseStage.Triage, CaseStage.Investigation, CaseStage.Review }) Step(page, to);
        Assert.Contains("stare: activ", page.Summary);
        Assert.False(home.IsReadOnly);

        page.WorkflowCloseCommand.Execute(null);
        Assert.StartsWith("Cazul este închis.", page.WorkflowStatus);
        AssertClosed(page, home);
        Assert.Equal("sigilat (închis)", home.RecentList[0].DisplayState);

        // the program is closed and started again: the case is opened from its folder
        (page, home) = Open(ws.Root);
        AssertClosed(page, home);
        Step(page, CaseStage.Investigation);
        Assert.Contains("redeschiderea cere un motiv", page.WorkflowStatus);
        Assert.True(page.IsReadOnlyCase);
        Step(page, CaseStage.Investigation, "probă nouă adusă");
        Assert.StartsWith("Cazul este redeschis, în etapa ", page.WorkflowStatus);
        Assert.EndsWith("stare: activ", page.Summary);
        Assert.Equal((false, ""), (page.IsReadOnlyCase, page.ReadOnlyNotice));
        Assert.False(home.IsReadOnly);
        Assert.StartsWith("Caz deschis: ", home.OpenCaseLine);
        Assert.Equal("activ", home.RecentList[0].DisplayState);

        (page, home) = Open(ws.Root);
        Assert.False(page.IsReadOnlyCase);
        Assert.False(home.IsReadOnly);
    }

    private static void AssertClosed(InvestigationViewModel page, HomeViewModel home)
    {
        Assert.EndsWith("stare: sigilat (închis)", page.Summary);
        Assert.True(page.IsReadOnlyCase);
        Assert.Contains("„Flux de lucru”, cu motiv", page.ReadOnlyNotice);
        Assert.True(home.IsReadOnly);
        Assert.Contains("închis", home.ReadOnlyNotice);
        Assert.StartsWith("Cazul arătat: ", home.OpenCaseLine);   // T10-6: it was „Caz deschis: …”
        Assert.Contains(", închis la ", home.OpenCaseLine);
        Assert.StartsWith("Cazul este închis: ", Assert.Single(home.NextSteps));
    }

    /// <summary>R18B-7: each control told the list that the case of the station is active, also after it was closed.</summary>
    [Fact]
    public void A_control_does_not_list_the_closed_case_of_the_station_as_active()
    {
        var ws = _k.Case();
        var home = new HomeViewModel(new InvestigationViewModel(), null, new RecentCases(Path.Combine(_k.Dir, "recent.json")), () => null) { LiveCaseRoot = ws.Root };
        home.NoteLiveCaseUsed();
        Assert.Equal("activ", Assert.Single(home.RecentList).DisplayState);
        CaseClosure.Close(ws, "ioana");
        home.NoteLiveCaseUsed();
        Assert.Equal("sigilat (închis)", Assert.Single(home.RecentList).DisplayState);
    }
}
