using System.IO;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Windows.Investigation;
using LogAnalyzer.UI.Services;
using LogAnalyzer.UI.ViewModels;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>
/// Tester T8-1, T8-3, T8-20: evidence brought from another station is not mixed in silence with this one, the folder of the form takes what the assistant takes, the result card says how many
/// brought files were not read, and a new investigation does not start with the reason of the one before. Synthetic files only.
/// </summary>
[Collection(GlobalStateCollection.Name)]
public sealed class BroughtEvidenceTests : IDisposable
{
    private readonly GapsTestKit _k = new();
    private readonly List<string> _asked = [];

    public BroughtEvidenceTests()
    {
        LiveCase.ResetSessionScope(); LiveCase.ScopePrompt = null;
        LiveCase.RootForTests = Path.Combine(_k.Dir, "LIVE-TEST");
        ReportMarking.Level = () => "";
    }

    public void Dispose()
    {
        LiveCase.ResetSessionScope(); LiveCase.RootForTests = null; ReportMarking.Level = null;
        _k.Dispose();
    }

    private static InvestigationViewModel Filled(InvestigationViewModel inv)
    {
        inv.ScopePurpose = "incident"; inv.ScopeApprover = "Ion Popescu"; inv.ScopeSystems = "STATIE-B";
        inv.ScopeFrom = DateTime.UtcNow.AddDays(-1); inv.ScopeTo = DateTime.UtcNow;
        inv.LegalBasisIndex = 0; inv.NetworkIndex = 1; inv.ClassificationIndex = 1;
        return inv;
    }

    [Fact]
    public void Adding_brought_files_turns_the_collection_from_this_station_off_and_says_so()
    {
        var inv = new InvestigationViewModel { CollectFromThisStation = true };
        Assert.True(inv.CollectFromThisStation);
        Assert.Equal(1, inv.AddBrought([_k.File("adus/Security.evtx", "x")]));
        Assert.False(inv.CollectFromThisStation);
        Assert.Contains("„Colectează de pe această stație” a fost debifată", inv.RunNotice);
        Assert.Contains("ar amesteca două calculatoare", inv.RunNotice);

        // put back on purpose: a file that is already in the list does not take it off again
        inv.CollectFromThisStation = true;
        Assert.Equal(0, inv.AddBrought(inv.ImportFiles.ToList()));
        Assert.True(inv.CollectFromThisStation);
    }

    [Fact]
    public void The_folder_of_the_form_takes_every_file_the_assistant_takes_and_says_what_will_not_be_read()
    {
        _k.File("adus/hosts", "127.0.0.1 localhost"); _k.File("adus/securitate.csv", "Level"); _k.File("adus/sub/notite.xyz", "text");
        var folder = Path.Combine(_k.Dir, "adus");
        var inv = new InvestigationViewModel();
        inv.AddBroughtFolder(folder);
        Assert.Equal(IncomingEvidence.Scan(folder).Importable.Order(StringComparer.Ordinal), inv.ImportFiles.Order(StringComparer.Ordinal));
        Assert.Equal(3, inv.ImportFiles.Count);
        Assert.False(inv.CollectFromThisStation);
        Assert.Contains("Folder adăugat: 3 fișiere noi în lista de probe.", inv.Log);
        Assert.Contains("Nu vor fi citite: ", inv.Log);
        Assert.Contains("„securitate.csv”", inv.Log);
        Assert.Contains("Niciun fișier al folderului nu a fost lăsat deoparte.", inv.Log);
    }

    [Fact]
    public async Task Both_sources_at_once_are_asked_about_and_no_starts_nothing()
    {
        var inv = Filled(new InvestigationViewModel { AskTwoComputers = q => { _asked.Add(q); return false; } });
        inv.AddBrought([_k.File("adus/a.csv", "x"), _k.File("adus/b.csv", "x")]);
        inv.CollectFromThisStation = true;
        inv.ScopeSystems = "STATIE-B";
        await inv.RunCommand.ExecuteAsync(null);
        var question = Assert.Single(_asked);
        Assert.Contains("analiza a 2 fișiere aduse", question);
        Assert.Contains("va amesteca două calculatoare într-un singur caz", question);
        Assert.Null(inv.CurrentResult);
        Assert.False(inv.IsBusy);
        Assert.True(inv.FormOpen);
        Assert.Equal(InvestigationCasePage.TwoComputersRefused, inv.RunNotice);
    }

    [Fact]
    public void A_new_investigation_does_not_start_with_the_purpose_of_the_one_before()
    {
        var inv = Filled(new InvestigationViewModel());
        inv.ScopePurpose = "Clientul A: suspiciune de furt";
        inv.NewInvestigationCommand.Execute(null);
        Assert.Equal("", inv.ScopePurpose);
    }

    [Fact]
    public async Task The_marking_of_this_station_is_not_proposed_for_a_folder_of_another_one_and_it_is_said()
    {
        ReportMarking.Level = () => "SECRET";
        _k.File("adus/hosts", "127.0.0.1 localhost");
        var inv = new InvestigationViewModel { IntakeFolder = Path.Combine(_k.Dir, "adus") };
        await inv.IntakeNextCommand.ExecuteAsync(null);
        await inv.IntakeNextCommand.ExecuteAsync(null);
        Assert.Equal((2, ""), (inv.IntakeStepIndex, inv.ScopeMarking));
        Assert.Equal("Marcajul acestei stații („SECRET”) nu este propus, pentru că probele sunt de pe altă stație. Scrieți marcajul stației lor, dacă are unul.", inv.IntakeError);

        // one that a person wrote stays, and then there is nothing to say
        var written = new InvestigationViewModel { ScopeMarking = "SECRET DE SERVICIU" };
        written.AddBrought([_k.File("adus/hosts", "127.0.0.1 localhost")]);
        Assert.Equal("SECRET DE SERVICIU", written.ScopeMarking);
        Assert.DoesNotContain("Marcajul", written.RunNotice);
    }

    [Fact]
    public void The_card_says_how_many_brought_files_were_not_read_and_never_only_that_nothing_was_found()
    {
        var ws = _k.Case(_k.File("adus/securitate.csv", "Level"), _k.File("adus/hosts", "127.0.0.1 localhost"));
        var r = new InvestigationPipeline().Run(ws, LogAnalyzer.Dfir.Windows.Acquisition.CollectionProfile.Quick, collect: false);
        const string count = "1 din cele 2 fișiere aduse este în caz, dar nu a fost citit";
        Assert.StartsWith(count + ". Ce nu s-a putut citi", InvestigationCasePage.CouldNotReadLine(r.Gaps));
        Assert.Contains("„securitate.csv”: investigația citește jurnalele Windows ca .evtx", InvestigationCasePage.GapsText(r.Gaps));
        var nothing = InvestigationCasePage.SeverityLine([], r.Gaps);
        Assert.Contains("Nu se poate spune că nu s-a întâmplat nimic: " + count, nothing);
        Assert.Equal(InvestigationCasePage.SeverityLine([]), InvestigationCasePage.SeverityLine([], []));   // everything read: as before
    }
}
