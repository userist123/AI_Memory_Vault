using System.IO;
using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.Windows.Investigation;
using LogAnalyzer.UI.Services;
using LogAnalyzer.UI.ViewModels;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>Review Z2-3, Z2-5, Z2-10: a verdict about a case stands only beside that case.</summary>
[Collection("CollectAllState")]
public sealed class InvestigationCaseSwitchTests : IDisposable
{
    private readonly GapsTestKit _k = new();
    private readonly string _recent = Path.Combine(Path.GetTempPath(), "la-switch-" + Guid.NewGuid().ToString("N") + ".json");
    public void Dispose() { CollectAllState.Instance.Clear(); _k.Dispose(); File.Delete(_recent); }

    private HomeViewModel Home(InvestigationViewModel inv) => new(inv, null, new RecentCases(_recent), () => null);

    private static LoadedCase Load(string root) => CaseLoader.OpenAsync(root).GetAwaiter().GetResult().Case!;

    private CaseWorkspace Tampered()
    {
        var ws = _k.Case(_k.File("x.bin", "xray"));
        var raw = Directory.EnumerateFiles(Path.Combine(ws.Root, "Raw"), "*", SearchOption.AllDirectories).First();
        File.SetAttributes(raw, FileAttributes.Normal);
        File.AppendAllText(raw, "TAMPERED");
        return ws;
    }

    [Fact]
    public async Task No_case_is_opened_from_home_while_the_investigation_is_busy()
    {
        var other = _k.Case(_k.File("a.bin", "alpha"));
        var inv = new InvestigationViewModel { IsBusy = true };
        var home = Home(inv);
        await home.OpenFolder(other.Root);
        Assert.Null(inv.Loaded);
        Assert.Null(inv.CurrentResult);
        Assert.Contains("în curs", home.OpenStatus);
    }

    [Fact]
    public async Task A_case_whose_opening_ends_after_an_analysis_started_is_not_shown()
    {
        var other = _k.Case(_k.File("a.bin", "alpha"));
        var inv = new InvestigationViewModel();
        var home = Home(inv);
        var opening = home.OpenFolder(other.Root);
        inv.IsBusy = true;
        await opening;
        Assert.Null(inv.CurrentResult);
        Assert.Contains("în curs", home.OpenStatus);
    }

    [Fact]
    public async Task Opening_a_folder_refuses_before_and_after_the_wait()
    {
        var root = _k.Case(_k.File("a.bin", "alpha")).Root;
        var inv = new InvestigationViewModel { IsBusy = true };
        Assert.Equal(InvestigationViewModel.CaseOpenWhileBusy, await inv.OpenCaseFolderAsync(root, new RecentCases(_recent)));
        inv.IsBusy = false;
        var opening = inv.OpenCaseFolderAsync(root, new RecentCases(_recent));
        inv.IsBusy = true;
        Assert.Contains("în curs", await opening);
        Assert.Null(inv.CurrentResult);
    }

    [Fact]
    public void The_page_itself_refuses_a_loaded_case_while_busy()
    {
        var loaded = Load(_k.Case(_k.File("a.bin", "alpha")).Root);
        var inv = new InvestigationViewModel { IsBusy = true };
        inv.ShowLoaded(loaded);
        Assert.Null(inv.CurrentResult);
    }

    [Fact]
    public async Task A_new_analysis_stopped_during_its_recheck_keeps_nothing_of_the_read_only_case_shown_before()
    {
        var inv = new InvestigationViewModel();
        inv.ShowLoaded(Load(Tampered().Root));
        Assert.True(inv.IsReadOnlyCase);
        var before = inv.IntegrityLine;
        inv.TimelineFilter = "ceva din cazul vechi";
        inv.CollectFromThisStation = false;
        inv.ImportFiles.Add(_k.File("b.bin", "bravo"));
        inv.ScopePurpose = "test"; inv.ScopeApprover = "a"; inv.ScopeSystems = "H";
        inv.ScopeFrom = DateTime.UtcNow.AddDays(-1); inv.ScopeTo = DateTime.UtcNow;
        inv.LegalBasisIndex = 0; inv.NetworkIndex = 1; inv.ClassificationIndex = 1;
        var stateChanges = 0;
        inv.StateChanged += (_, _) => stateChanges++;
        inv.ResultChanged += (_, _) => inv.CancelCommand.Execute(null);   // „Oprește” during the re-check

        await inv.RunCommand.ExecuteAsync(null);

        Assert.Null(inv.Loaded);
        Assert.NotEqual(before, inv.IntegrityLine);
        Assert.Contains("nerulată", inv.IntegrityLine);
        Assert.False(inv.IsReadOnlyCase);
        Assert.Equal("", inv.ReadOnlyNotice);
        Assert.Equal("", inv.TimelineFilter);
        Assert.Equal(1, stateChanges);   // Home leaves the case shown before
    }

    [Fact]
    public async Task A_reanalysis_says_its_own_step_and_tells_the_other_pages_when_it_ends()
    {
        var inv = new InvestigationViewModel();
        inv.ShowLoaded(Load(_k.Case(_k.File("a.bin", "alpha")).Root));
        var stateChanges = 0;
        inv.StateChanged += (_, _) => stateChanges++;
        var run = inv.ReanalyzeCommand.ExecuteAsync(null);
        Assert.NotEqual("Se pregătește cazul", inv.ProgressStep);
        await run;
        Assert.Equal(1, stateChanges);
    }

    [Fact]
    public void The_integrity_line_of_the_page_is_never_the_one_of_the_station_live_case()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "LogAnalyzer.App", "MainWindow.xaml"))) dir = dir.Parent;
        var source = File.ReadAllText(Path.Combine(dir!.FullName, "LogAnalyzer.App", "ViewModels", "InvestigationViewModel.cs"));
        Assert.DoesNotContain("IntegrityLine = LogAnalyzer.UI.Services.LiveCase", source);
    }
}
