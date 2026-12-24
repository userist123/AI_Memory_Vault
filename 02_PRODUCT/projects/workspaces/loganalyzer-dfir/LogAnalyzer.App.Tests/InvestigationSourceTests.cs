using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using LogAnalyzer.UI.Services;
using LogAnalyzer.UI.ViewModels;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>
/// Tester T14-2: in Expert, „Pornește investigația” of the lower form investigated the examiner's own computer although „Un folder adus de la stația afectată” was chosen in step 1. The source is one
/// choice: a chosen folder is read before the start, or nothing starts. Every case is read back from what a real run wrote; synthetic files only.
/// </summary>
[Collection(GlobalStateCollection.Name)]
public sealed class InvestigationSourceTests : IDisposable
{
    private readonly GapsTestKit _k = new();
    private readonly List<string> _made = [], _asked = [];

    public InvestigationSourceTests()
    {
        LiveCase.ResetSessionScope(); LiveCase.ScopePrompt = null;
        LiveCase.RootForTests = Path.Combine(_k.Dir, "LIVE-TEST");
        ReportMarking.Level = () => "";
    }

    public void Dispose()
    {
        LiveCase.ResetSessionScope(); LiveCase.RootForTests = null; ReportMarking.Level = null;
        foreach (var root in _made.Where(Directory.Exists))
        {
            foreach (var f in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(root, true);
        }
        _k.Dispose();
    }

    private InvestigationViewModel Form() => Scoped(new InvestigationViewModel { ProfileIndex = 0, AskTwoComputers = q => { _asked.Add(q); return false; } });

    private static InvestigationViewModel Scoped(InvestigationViewModel inv)
    {
        inv.ScopePurpose = "incident"; inv.ScopeApprover = "Ion Popescu"; inv.ScopeSystems = "STATIE-B";
        inv.ScopeFrom = DateTime.UtcNow.AddDays(-1); inv.ScopeTo = DateTime.UtcNow;
        inv.LegalBasisIndex = 0; inv.NetworkIndex = 1; inv.ClassificationIndex = 1;
        return inv;
    }

    private string Brought(string folder, params string[] files)
    {
        foreach (var f in files) _k.File(Path.Combine(folder, f), "127.0.0.1 localhost " + folder);
        return Path.Combine(_k.Dir, folder);
    }

    /// <summary>„Pornește investigația”: the names of the files in the case it made, null when nothing started. The case never holds anything of this computer.</summary>
    private async Task<string?> Start(InvestigationViewModel inv)
    {
        var before = inv.CurrentResult;
        await inv.RunCommand.ExecuteAsync(null);
        if (inv.CurrentResult is not { } made || ReferenceEquals(made, before)) return null;
        _made.Add(made.Case.Root);
        Assert.Contains("collect=False", Assert.Single(File.ReadLines(made.Case.AuditChainPath), l => l.Contains("\"investigation.start\"", StringComparison.Ordinal)));
        return string.Join(", ", made.Case.LoadEvidence().Select(e => e.OriginalName).Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_folder_sent_by_the_import_is_what_the_lower_form_investigates(bool thisStationChosenBefore)
    {
        var folder = Brought("adus", "hosts", "SYSTEM");
        var inv = Form();
        if (thisStationChosenBefore) inv.IntakeFromThisStation = true;
        else inv.AddBrought([_k.File("altul/nota.txt", "x")]);   // evidence chosen for another investigation does not join the folder
        var vm = (MainViewModel)RuntimeHelpers.GetUninitializedObject(typeof(MainViewModel));
        void Set(string field, object value) => typeof(MainViewModel).GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(vm, value);
        Set("<Investigation>k__BackingField", inv); Set("_licenseRights", MainViewModel.RightsFrom(null)); Set("_statusMessage", ""); Set("_pageNotice", "");
        vm.Ask = (_, _) => true;
        var files = Directory.GetFiles(folder);
        Assert.True(vm.TakesTheFolderToTheCase(folder, files, MainViewModel.OnlyForTheCase(files)));

        Assert.Equal((true, folder, false), (inv.IntakeFromFolder, inv.IntakeFolder, inv.CollectFromThisStation));
        Assert.Equal("Fișiere de importat: 0. Folderul ales mai sus nu este încă în listă: „Pornește investigația” îl citește întâi.", inv.ImportLine);
        Assert.Equal("SYSTEM, hosts", await Start(inv));
        Assert.StartsWith("Investigație probe importate ", inv.CurrentResult!.Case.Info.Name);
        Assert.Equal("Fișiere de importat: 2", inv.ImportLine);
        Assert.Empty(_asked);
    }

    [Fact]
    public async Task A_folder_chosen_in_the_assistant_and_not_read_yet_is_read_by_the_start()
    {
        var inv = Form();
        Assert.True(inv.IntakeFromFolder);
        inv.IntakeFolder = Brought("adus", "hosts");
        Assert.Equal("hosts", await Start(inv));
    }

    [Fact]
    public async Task Another_folder_takes_the_place_of_the_one_read_before_and_the_files_added_by_hand_stay()
    {
        var inv = Form();
        inv.IntakeFolder = Brought("unu", "hosts");
        await inv.IntakeNextCommand.ExecuteAsync(null);
        inv.AddBrought([_k.File("separat/nota.txt", "x")]);
        inv.IntakeBackCommand.Execute(null);
        inv.IntakeFolder = Brought("doi", "SOFTWARE");
        Assert.Equal("SOFTWARE, nota.txt", await Start(inv));
    }

    [Fact]
    public async Task The_box_of_the_lower_form_follows_the_choice_there_and_back()
    {
        var inv = Form();
        inv.IntakeFolder = Brought("adus", "hosts");
        await inv.IntakeNextCommand.ExecuteAsync(null);
        inv.IntakeBackCommand.Execute(null);
        inv.IntakeFromThisStation = true;
        Assert.Equal((true, 0, 0), (inv.CollectFromThisStation, inv.ImportFiles.Count, inv.IntakeStepIndex));   // nothing of the folder goes into a case of this station
        inv.IntakeFromFolder = true;
        Assert.False(inv.CollectFromThisStation);
        Assert.Equal("hosts", await Start(inv));

        // the same from the box, with nothing brought: there is one source
        var other = Form();
        other.CollectFromThisStation = true;
        Assert.True(other.IntakeFromThisStation);
        other.CollectFromThisStation = false;
        Assert.True(other.IntakeFromFolder);
        Assert.Null(await Start(other));
        Assert.Equal("Alegeți colectarea de pe această stație sau adăugați probe de importat.", other.RunNotice);
    }

    [Fact]
    public async Task This_station_ticked_beside_a_chosen_folder_is_asked_about_before_anything_starts()
    {
        var inv = Form();
        inv.IntakeFolder = Brought("adus", "hosts");
        inv.CollectFromThisStation = true;
        Assert.True(inv.IntakeFromFolder);
        Assert.Null(await Start(inv));
        Assert.Contains("va amesteca două calculatoare într-un singur caz", Assert.Single(_asked));
        Assert.Equal(InvestigationCasePage.TwoComputersRefused, inv.RunNotice);
    }

    [Theory]
    [InlineData(false, false, "folderul nu există sau nu poate fi citit")]
    [InlineData(true, false, "nu conține fișiere")]
    [InlineData(true, true, "nu conține fișiere")]
    public async Task A_folder_with_nothing_to_read_starts_nothing_and_the_way_out_is_said(bool exists, bool nextPressed, string why)
    {
        var folder = Path.Combine(_k.Dir, "gol");
        if (exists) Directory.CreateDirectory(folder);
        var inv = Form();
        inv.IntakeFolder = folder;
        if (nextPressed) await inv.IntakeNextCommand.ExecuteAsync(null);
        inv.FormOpen = false;
        Assert.Null(await Start(inv));
        Assert.Equal($"Nu s-a pornit nimic: din folderul ales, „{folder}”, nu s-a putut lua nicio probă ({why}). Alegeți alt folder la „De unde vin probele?”; pentru calculatorul acesta, alegeți acolo "
            + "„Această stație”.", inv.RunNotice);
        Assert.True(inv.FormOpen);
    }

    [Fact]
    public async Task An_emptied_list_and_a_new_investigation_forget_the_folder()
    {
        var inv = Form();
        inv.IntakeFolder = Brought("unu", "hosts");
        await inv.IntakeNextCommand.ExecuteAsync(null);
        inv.ClearFilesCommand.Execute(null);
        Assert.Equal(("", 0, "Fișiere de importat: 0"), (inv.IntakeFolder, inv.IntakeStepIndex, inv.ImportLine));
        inv.AddBroughtFolder(Brought("doi", "SOFTWARE"));
        Assert.Equal("SOFTWARE", await Start(inv));

        inv.IntakeFolder = Brought("trei", "nota.txt");
        inv.NewInvestigationCommand.Execute(null);
        Assert.Null(await Start(Scoped(inv)));   // the next client: nothing is chosen yet
        Assert.Equal("Alegeți colectarea de pe această stație sau adăugați probe de importat.", inv.RunNotice);

        // a folder left from before this station was chosen does not come back with files added by hand
        inv.IntakeFolder = Brought("trei", "nota.txt");
        inv.IntakeFromThisStation = true;
        inv.AddBrought([_k.File("patru/NTUSER.DAT", "x")]);
        Assert.Equal("NTUSER.DAT", await Start(Scoped(inv)));   // the answers used for the other source are asked again
    }
}
