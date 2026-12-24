using System.IO;
using System.Threading;
using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.IO;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.UI.Services;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>
/// Review R18B-7 (23.12.2026): the case of the station was opened without a look at its closing, so the next control wrote its report and its scope into a closed case. The case is in a temporary
/// folder, like the sealed audit.
/// </summary>
[Collection(GlobalStateCollection.Name)]
public sealed class ClosedLiveCaseTests : IDisposable
{
    private readonly ControlBench _b = new(audit: true);
    private int _asked;

    public ClosedLiveCaseTests()
    {
        LiveCase.ResetSessionScope();
        LiveCase.ScopePrompt = null;
        LiveCase.RootForTests = Path.Combine(_b.Dir, "LIVE-TEST");
        ReportMarking.Level = () => "";
        _b.Vm.ReportCase = LiveCase.GetConfirmed;
    }

    public void Dispose()
    {
        CloseProgram();
        LiveCase.ScopePrompt = null; LiveCase.RootForTests = null; ReportMarking.Level = null;
        CollectAllState.Instance.Clear();
        _b.Dispose();
    }

    private static CaseScope Scope(string act) => new()
    {
        Purpose = "control periodic", Approver = "Director", SystemsInScope = ["STATIE-A"], AuthorizingAct = act,
        PeriodFromUtc = new DateTimeOffset(2026, 10, 1, 0, 0, 0, TimeSpan.Zero), PeriodToUtc = new DateTimeOffset(2026, 10, 31, 0, 0, 0, TimeSpan.Zero),
        LegalBasis = LegalBasis.Control, Network = NetworkCategory.AirGappedNetwork, Classification = ClassificationLevel.Classified,
    };

    private void Answer(string act) => LiveCase.ScopePrompt = (_, _) => { _asked++; return Scope(act); };

    /// <summary>The program is closed: only the case on disk is left. The re-check of the case that was opened ends first.</summary>
    private static void CloseProgram()
    {
        SpinWait.SpinUntil(() => LiveCase.IntegrityLine is null || !LiveCase.IntegrityLine.Contains("în curs"), TimeSpan.FromSeconds(20));
        LiveCase.ResetSessionScope();
    }

    private static string CaseFile => Path.Combine(LiveCase.Root, "case.json");
    private static string Chain => Path.Combine(LiveCase.Root, "Logs", "audit_chain.jsonl");
    private static string Act() => Json.Read<CaseInfo>(CaseFile).Scope.AuthorizingAct;

    private void Control() { _b.Finish(); _b.Vm.SaveReportCommand.Execute(null); }

    /// <summary>What „Flux de lucru” does with the case of the station.</summary>
    private static void CloseCase()
    {
        var wf = new CaseWorkflow(LiveCase.GetConfirmed()!);
        Assert.True(wf.AddParticipant("ana", "ana", CaseRole.Investigator).Ok);
        Assert.True(wf.AddParticipant("ana", "ioana", CaseRole.Approver).Ok);
        foreach (var to in new[] { CaseStage.Triage, CaseStage.Investigation, CaseStage.Review }) Assert.True(wf.Move("ana", to).Ok);
        var r = wf.Close("ioana", []).Result;
        Assert.True(r.Ok, r.Reason);
    }

    [Fact]
    public void A_control_after_the_closing_writes_nothing_in_the_closed_case_and_says_what_to_do()
    {
        Answer("Ordin 1");
        Control();
        Assert.Single(_b.Reports);
        Assert.Equal("", LiveCase.ClosedNotice);
        CloseCase();
        CloseProgram();
        var (info, chain) = (File.ReadAllBytes(CaseFile), File.ReadAllBytes(Chain));

        Answer("Ordin 2");
        _asked = 0;
        Assert.Null(LiveCase.GetConfirmed());
        Assert.Equal(0, _asked);                          // no scope is asked for a case that cannot take it
        Assert.True(LiveCase.EnsureScopeAtStart());       // the start of a control asks for it, as always
        Assert.Matches(@"^Cazul stației a fost închis la \d\d\.\d\d\.\d{4} .* de ioana, iar într-un caz închis nu se mai scriu", LiveCase.ClosedNotice);
        Assert.Contains("aprobatorul cazului îl redeschide din „Flux de lucru”, cu motiv", LiveCase.ClosedNotice);
        Assert.Equal(LiveCase.ClosedNotice, _b.Vm.ScopeLine);
        Control();
        Assert.Single(_b.Reports);
        Assert.StartsWith("Raportul nu s-a generat. " + LiveCase.ClosedNotice, _b.Vm.Status);
        Assert.Equal("Nu s-a salvat nimic. " + LiveCase.ClosedNotice, LiveCase.ScopeRequiredMessage);
        Assert.Equal(info, File.ReadAllBytes(CaseFile));
        Assert.Equal(chain, File.ReadAllBytes(Chain));

        // the approver reopens it while the program runs: the same report button works, with the act of today
        var reopened = new CaseWorkflow(CaseWorkspace.Open(LiveCase.Root, recheck: false)).Move("ioana", CaseStage.Investigation, "control nou");
        Assert.True(reopened.Ok, reopened.Reason);
        Assert.Equal("", LiveCase.ClosedNotice);
        _b.Vm.SaveReportCommand.Execute(null);
        Assert.Equal(2, _b.Reports.Count);
        Assert.Equal("Ordin 2", Act());
    }

    [Fact]
    public void An_emergency_still_leaves_its_trace_in_the_closed_case_and_changes_nothing_else_in_it()
    {
        Answer("Ordin 1");
        CloseCase();
        CloseProgram();
        LiveCase.Configure(Scope("Ordin 2"));
        LiveCase.Get().Audit("containment.test", "x");
        Assert.Contains("containment.test", File.ReadAllText(Chain));
        Assert.Equal("Ordin 1", Act());
        Assert.NotEqual("", LiveCase.ClosedNotice);
        Assert.Null(LiveCase.GetConfirmed());
    }
}
