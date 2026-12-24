using System.IO;
using System.Threading;
using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.IO;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.UI.Services;
using LogAnalyzer.UI.ViewModels;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>R15B F1, F2, F4: the case.json of an investigation carries the act the person confirmed. Every case is read back from the file a real run wrote.</summary>
[Collection(GlobalStateCollection.Name)]
public sealed class StationScopeFormTests : IDisposable
{
    private readonly GapsTestKit _k = new();
    private readonly List<string> _made = [];
    private readonly string _live = Path.Combine(Path.GetTempPath(), "scope-form-" + Guid.NewGuid().ToString("N"));
    private CaseScope? _answer;

    public StationScopeFormTests()
    {
        LiveCase.ResetSessionScope();
        LiveCase.RootForTests = _live;
        ReportMarking.Level = () => "";
        LiveCase.ScopePrompt = (_, _) => _answer;
    }

    public void Dispose()
    {
        LiveCase.ResetSessionScope(); LiveCase.ScopePrompt = null; LiveCase.RootForTests = null; ReportMarking.Level = null;
        foreach (var root in _made.Append(_live).Where(Directory.Exists))
        {
            foreach (var f in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(root, true);
        }
        _k.Dispose();
    }

    private static CaseScope Scope(string approver, string act, string marking) => new()
    {
        Purpose = "control periodic", Approver = approver, SystemsInScope = ["STATIE-A"], AuthorizingAct = act, Marking = marking,
        PeriodFromUtc = new DateTimeOffset(2026, 10, 1, 0, 0, 0, TimeSpan.Zero), PeriodToUtc = new DateTimeOffset(2026, 10, 31, 0, 0, 0, TimeSpan.Zero).AddDays(1).AddTicks(-1),
        LegalBasis = LegalBasis.Control, Network = NetworkCategory.AirGappedNetwork, Classification = ClassificationLevel.Classified,
    };

    /// <summary>A run of this station that imports one file and collects nothing here: <see cref="InvestigationViewModel.CollectFromThisStation"/> stays true only until the run starts in the tests that need Windows.</summary>
    private async Task<CaseScope?> Press(InvestigationViewModel inv)
    {
        var before = inv.CurrentResult;
        await inv.RunCommand.ExecuteAsync(null);
        if (inv.CurrentResult is not { } made || ReferenceEquals(made, before)) return null;
        _made.Add(made.Case.Root);
        return Json.Read<CaseInfo>(Path.Combine(made.Case.Root, "case.json")).Scope;
    }

    [Fact]
    public async Task One_missing_field_is_filled_what_was_typed_stays_and_the_run_waits_for_a_second_press()
    {
        _answer = Scope("Director", "Ordin 1", "SECRET");
        var inv = new InvestigationViewModel
        {
            CollectFromThisStation = true, ScopeAct = "Ordin 5", ScopeApprover = "Comandant nou", ScopePurpose = "incident 5", LegalBasisIndex = 0, NetworkIndex = 1, ClassificationIndex = 1,
            ScopeFrom = new DateTime(2026, 11, 1), ScopeTo = new DateTime(2026, 11, 30), ScopeMarking = "SECRET DE SERVICIU",
        };
        Assert.Null(await Press(inv));
        Assert.Equal(("Ordin 5", "Comandant nou", "incident 5", "STATIE-A", 0, "SECRET DE SERVICIU"),
            (inv.ScopeAct, inv.ScopeApprover, inv.ScopePurpose, inv.ScopeSystems, inv.LegalBasisIndex, inv.ScopeMarking));
        Assert.True(inv.FormOpen);
        Assert.Contains("numai câmpurile goale: sistemele în scop.", inv.RunNotice);
        Assert.Contains("fereastra „Scopul cazului stației”", inv.RunNotice);
    }

    /// <summary>The second press on this station, stopped at once: <c>case.json</c> is written before anything is collected, and the notice names the folder.</summary>
    private async Task<CaseScope> PressAndStop(InvestigationViewModel inv)
    {
        var run = inv.RunCommand.ExecuteAsync(null);
        inv.CancelCommand.Execute(null);
        await run;
        var root = inv.CurrentResult?.Case.Root ?? System.Text.RegularExpressions.Regex.Match(inv.RunNotice, @"pe disc \((.+?)\), cu ce").Groups[1].Value;
        Assert.True(Directory.Exists(root), inv.RunNotice);
        _made.Add(root);
        return Json.Read<CaseInfo>(Path.Combine(root, "case.json")).Scope;
    }

    [Fact]
    public async Task The_second_press_writes_the_new_act_of_this_station_into_case_json()
    {
        _answer = Scope("Director", "Ordin 1", "SECRET");
        var inv = new InvestigationViewModel { CollectFromThisStation = true, ProfileIndex = 0 };
        Assert.True(inv.AskScopeAtStart());
        _answer = Scope("Comandant", "Ordin 2", "STRICT SECRET");
        Assert.True(LiveCase.ChangeScope());
        Assert.Null(await Press(inv));
        var stored = await PressAndStop(inv);
        Assert.Equal(("Ordin 2", "Comandant", "STRICT SECRET"), (stored.AuthorizingAct, stored.Approver, stored.Marking));
    }

    [Fact]
    public async Task An_empty_form_filled_from_the_window_confirmed_by_the_same_press_runs_at_once()
    {
        _answer = Scope("Director", "Ordin 1", "SECRET");
        var stored = await PressAndStop(new InvestigationViewModel { CollectFromThisStation = true, ProfileIndex = 0 });
        Assert.Equal(("Ordin 1", "Director", "SECRET"), (stored.AuthorizingAct, stored.Approver, stored.Marking));
    }

    [Fact]
    public async Task An_empty_form_filled_from_a_window_confirmed_earlier_is_shown_first()
    {
        _answer = Scope("Director", "Ordin 1", "SECRET");
        Assert.True(LiveCase.EnsureScopeAtStart());
        var inv = new InvestigationViewModel { CollectFromThisStation = true };
        Assert.Null(await Press(inv));
        Assert.Contains("Am completat din scopul stației", inv.RunNotice);
        Assert.StartsWith("nepornit", inv.OperationStatus);
    }

    [Fact]
    public async Task A_scope_changed_on_the_control_page_reaches_an_untouched_form_and_its_case()
    {
        _answer = Scope("Director", "Ordin 1", "SECRET");
        var inv = new InvestigationViewModel { CollectFromThisStation = true };
        Assert.True(inv.AskScopeAtStart());
        _answer = Scope("Comandant", "Ordin 2", "STRICT SECRET");
        Assert.True(LiveCase.ChangeScope());

        Assert.Null(await Press(inv));   // the form changed: shown first
        Assert.Contains("Scopul stației s-a schimbat", inv.RunNotice);
        Assert.Equal(("Ordin 2", "Comandant", "STRICT SECRET"), (inv.ScopeAct, inv.ScopeApprover, inv.ScopeMarking));

        // the second press runs: the source is a file, so the test needs no Windows; the form is not the copied one any more only where the person writes
        inv.ImportFiles.Add(_k.File("a.bin", "x"));
        Assert.True(inv.AskScopeAtStart());
        Assert.Equal("Ordin 2", inv.ScopeAct);
    }

    [Fact]
    public async Task A_form_the_person_changed_is_kept_and_the_other_scope_of_the_station_is_said_once()
    {
        _answer = Scope("Director", "Ordin 1", "SECRET");
        var inv = new InvestigationViewModel { CollectFromThisStation = true };
        Assert.True(inv.AskScopeAtStart());
        inv.ScopeApprover = "Ion Popescu";
        _answer = Scope("Comandant", "Ordin 2", "SECRET");
        Assert.True(LiveCase.ChangeScope());

        Assert.Null(await Press(inv));
        Assert.Contains("Scopul stației este altul", inv.RunNotice);
        Assert.Contains("„Ordin 1” → „Ordin 2”", inv.RunNotice);
        Assert.Equal(("Ordin 1", "Ion Popescu"), (inv.ScopeAct, inv.ScopeApprover));
    }

    [Fact]
    public async Task A_complete_form_written_before_another_scope_of_the_station_was_confirmed_waits_once()
    {
        var inv = new InvestigationViewModel
        {
            CollectFromThisStation = true, ProfileIndex = 0, ScopeAct = "Ordin 5", ScopeApprover = "Comandant nou", ScopePurpose = "incident 5", ScopeSystems = "STATIE-A", LegalBasisIndex = 0, NetworkIndex = 1, ClassificationIndex = 1,
            ScopeFrom = new DateTime(2026, 11, 1), ScopeTo = new DateTime(2026, 11, 30), ScopeMarking = "SECRET DE SERVICIU",
        };
        _answer = Scope("Director", "Ordin 1", "SECRET");
        Assert.True(LiveCase.EnsureScopeAtStart());   // on another page, in the same session

        Assert.Null(await Press(inv));
        Assert.Contains("formularul a fost scris separat", inv.RunNotice);
        Assert.Contains("„Ordin 5” → „Ordin 1”", inv.RunNotice);
        Assert.DoesNotContain("Am completat", inv.RunNotice);

        var stored = await PressAndStop(inv);         // said once: the second press runs with what the person wrote
        Assert.Equal(("Ordin 5", "Comandant nou", "SECRET DE SERVICIU"), (stored.AuthorizingAct, stored.Approver, stored.Marking));
    }

    [Fact]
    public async Task The_assistant_going_back_to_another_folder_takes_nothing_of_this_station_into_the_case()
    {
        _answer = Scope("Director A", "Ordin A", "SECRET");
        var folder = Path.GetDirectoryName(_k.File("adus/Security.evtx", "x"))!;
        var inv = new InvestigationViewModel { IntakeFromThisStation = true };
        await inv.IntakeNextCommand.ExecuteAsync(null);
        Assert.Equal("Ordin A", inv.ScopeAct);
        inv.IntakeBackCommand.Execute(null);
        inv.ScopePurpose = "incident la B";   // typed by the person: stays
        inv.IntakeFromFolder = true;
        inv.IntakeFolder = folder;
        await inv.IntakeNextCommand.ExecuteAsync(null);

        Assert.Equal(("", "", "", "incident la B"), (inv.ScopeAct, inv.ScopeApprover, inv.ScopeSystems, inv.ScopePurpose));
        Assert.Equal((null, -1, -1, -1), (inv.ScopeFrom, inv.LegalBasisIndex, inv.NetworkIndex, inv.ClassificationIndex));

        // the person writes the scope of the other station: that and nothing else is in case.json
        inv.ScopeApprover = "Director B"; inv.ScopeSystems = "STATIE-B"; inv.ScopeFrom = new DateTime(2026, 11, 1); inv.ScopeTo = new DateTime(2026, 11, 30);
        inv.LegalBasisIndex = 0; inv.NetworkIndex = 1; inv.ClassificationIndex = 1;
        var stored = await Press(inv);
        Assert.NotNull(stored);
        Assert.Equal(("Director B", "", "incident la B"), (stored.Approver, stored.AuthorizingAct, stored.Purpose));
        Assert.Equal(["STATIE-B"], stored.SystemsInScope);
    }
}
