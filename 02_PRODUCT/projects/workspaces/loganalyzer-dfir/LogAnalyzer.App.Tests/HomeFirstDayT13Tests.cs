using System.IO;
using LogAnalyzer.Core.Services.Edition;
using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.Windows.Investigation;
using LogAnalyzer.UI.Services;
using LogAnalyzer.UI.ViewModels;
using LogAnalyzer.UI.Views;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>Tester T13: what Home and the status bar say after another page changed something, and the first day of a new account.</summary>
[Collection("CollectAllState")]
public sealed class HomeFirstDayT13Tests : IDisposable
{
    private readonly GapsTestKit _k = new();
    public void Dispose() { CollectAllState.Instance.Clear(); _k.Dispose(); }

    private static string Src(params string[] parts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "LogAnalyzer.App", "Views"))) dir = dir.Parent;
        return File.ReadAllText(Path.Combine(new[] { dir!.FullName, "LogAnalyzer.App" }.Concat(parts).ToArray()));
    }

    [Fact]
    public async Task Closing_and_reopening_replace_the_old_state_on_home_and_on_the_status_bar()
    {
        var ws = _k.Case(_k.File("a.bin", "alpha"));
        ws.Recheck();
        var page = new InvestigationViewModel();
        var home = new HomeViewModel(page, null, new RecentCases(Path.Combine(_k.Dir, "recent.json")), () => null);
        var shown = 0;
        home.CaseShown += () => shown++;
        await home.OpenFolder(Path.Combine(_k.Dir, "no-such-case"));
        Assert.Equal(0, shown);
        await home.OpenFolder(ws.Root);
        Assert.Equal(1, shown);

        foreach (var role in new[] { CaseRole.Investigator, CaseRole.Approver }) { page.NewParticipantRole = (int)role; page.WorkflowAddParticipantCommand.Execute(null); }
        foreach (var to in new[] { CaseStage.Triage, CaseStage.Investigation, CaseStage.Review }) { page.SelectedNextStage = CaseWorkflow.Label(to); page.WorkflowMoveCommand.Execute(null); }
        var bar = "";
        void Listen(string line) => bar = line;
        CollectAllState.Instance.ActivityRecorded += Listen;
        try
        {
            page.WorkflowCloseCommand.Execute(null);
            Assert.StartsWith("Cazul a fost închis", home.OpenStatus);
            Assert.StartsWith("Caz închis, arătat pentru citire: ", bar);

            // after a restart the closed case is opened, then reopened
            page = new InvestigationViewModel();
            home = new HomeViewModel(page, null, new RecentCases(Path.Combine(_k.Dir, "recent.json")), () => null);
            await home.OpenFolder(ws.Root);
            Assert.StartsWith("Caz deschis doar pentru citire", home.OpenStatus);
            page.WorkflowReason = "probă nouă adusă";
            page.SelectedNextStage = CaseWorkflow.Label(CaseStage.Investigation);
            page.WorkflowMoveCommand.Execute(null);
            Assert.StartsWith("Cazul a fost redeschis", home.OpenStatus);
            Assert.StartsWith("Caz redeschis: ", bar);
            Assert.Equal(bar, CollectAllState.Instance.LastActivity);
        }
        finally { CollectAllState.Instance.ActivityRecorded -= Listen; }
    }

    [Fact]
    public void Home_asks_for_the_marking_when_shown_and_goes_to_the_opened_case()
    {
        var code = Src("Views", "HomeView.xaml.cs");
        Assert.Contains("IsVisibleChanged", code);
        Assert.Contains("OnShown()", code);
        Assert.Contains("CaseShown += ShowOpenedCase", code);
        Assert.Contains("OpenedCaseLine.BringIntoView()", code);
        Assert.Contains("x:Name=\"OpenedCaseLine\"", Src("Views", "HomeView.xaml"));
        Assert.Contains("RefreshMarkingProposal()", Src("ViewModels", "HomeViewModel.cs").Split("public void OnShown()")[1].Split('\n')[0]);
    }

    [Fact]
    public void The_isolated_edition_does_not_offer_a_connected_station()
    {
        Assert.DoesNotContain("Conectat", ScopeNetworkChoices.For(StationPosture.Standalone));
        Assert.Equal(2, ScopeNetworkChoices.For(StationPosture.Standalone).Length);
        Assert.Contains("Conectat", ScopeNetworkChoices.For(StationPosture.Internet));
        Assert.Contains("Conectat", ScopeNetworkChoices.For(StationPosture.IsolatedNetwork));
        Assert.Contains("ScopeNetworkChoices.For(", Src("Views", "ScopeDialog.xaml.cs"));
    }

    [Fact]
    public void A_new_account_is_told_its_next_step_with_the_names_on_the_page()
    {
        var vm = Src("ViewModels", "AuthViewModel.cs");
        var xaml = Src("Views", "AuthView.xaml");
        Assert.Contains("Pasul următor:", vm);
        foreach (var button in new[] { "Detectează cardul", "Înregistrează cardul ales (secțiunea de sus) pentru persoana selectată" })
        {
            Assert.Contains($"„{button}”", vm);
            Assert.Contains($"Content=\"{button}\"", xaml);
        }
        Assert.Contains("Contul (ex. ion.popescu)", xaml);
    }
}

/// <summary>T13-1, the part that runs without a window: the line the status bar is given, and Home asking for it.</summary>
[Collection("CollectAllState")]
public sealed class LifecycleLineT13Tests : IDisposable
{
    private readonly GapsTestKit _k = new();
    public void Dispose() { CollectAllState.Instance.Clear(); _k.Dispose(); }

    [Fact]
    public void The_status_bar_is_given_the_new_state_of_the_case()
    {
        var ws = _k.Case(_k.File("a.bin", "alpha"));
        ws.Recheck();
        var result = CaseLoader.OpenAsync(ws.Root).GetAwaiter().GetResult().Case!.Result;
        var bar = "";
        void Listen(string line) => bar = line;
        CollectAllState.Instance.ActivityRecorded += Listen;
        try
        {
            CollectAllState.Instance.RecordLifecycle(result, closed: true);
            Assert.StartsWith("Caz închis, arătat pentru citire: ", bar);
            CollectAllState.Instance.RecordLifecycle(result, closed: false);
            Assert.StartsWith("Caz redeschis: ", bar);
            Assert.Equal(bar, CollectAllState.Instance.LastActivity);
        }
        finally { CollectAllState.Instance.ActivityRecorded -= Listen; }

        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "LogAnalyzer.App", "Views"))) dir = dir.Parent;
        var home = File.ReadAllText(Path.Combine(dir!.FullName, "LogAnalyzer.App", "ViewModels", "HomeViewModel.cs"));
        Assert.Contains("LifecycleChanged += (_, state) => OnLifecycleChanged(state);", home);
        Assert.Contains("CollectAllState.Instance.RecordLifecycle(r, closed);", home);
    }
}
