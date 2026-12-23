using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Windows.Investigation;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>
/// The approver may reopen a closed case with a reason, but a case opened from its folder was read-only for good: the step was offered and refused, and a case reopened before the program was
/// closed read as sealed again (2026-12-23).
/// </summary>
public sealed class ReopenClosedCaseTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"ladfir_reopen_{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (!Directory.Exists(_root)) return;
        foreach (var f in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
        Directory.Delete(_root, true);
    }

    private CaseWorkspace Closed()
    {
        var file = Path.Combine(_root, "in", "nota.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, "o probă");
        var ws = InvestigationPipeline.NewCase(Path.Combine(_root, "cases"), "caz închis", TestScopes.Valid());
        InvestigationPipeline.Import(ws, [file]);
        ws.Recheck();
        var wf = new CaseWorkflow(ws);
        Assert.True(wf.AddParticipant("ana", "ana", CaseRole.Investigator).Ok);
        Assert.True(wf.AddParticipant("ana", "ioana", CaseRole.Approver).Ok);
        foreach (var to in new[] { CaseStage.Triage, CaseStage.Investigation, CaseStage.Review }) Assert.True(wf.Move("ana", to).Ok);
        var r = wf.Close("ioana", []).Result;
        Assert.True(r.Ok, r.Reason);
        return ws;
    }

    [Fact]
    public void Only_the_approver_reopens_a_closed_case_opened_from_its_folder_and_it_stays_open()
    {
        var root = Closed().Root;
        var opened = CaseLoader.Open(root).Case!;
        Assert.Equal((CaseLifecycle.Sealed, true, true), (opened.Lifecycle, opened.ReadOnly, opened.Workspace.IsReadOnlyBecauseClosed));
        var wf = new CaseWorkflow(opened.Workspace);
        Assert.Contains("doar pentru citire", wf.AddNote("ioana", "o notă").Reason);
        Assert.Contains("nu are rolul de aprobator", wf.Move("ana", CaseStage.Investigation, "probă nouă").Reason);
        Assert.Contains("redeschiderea cere un motiv", wf.Move("ioana", CaseStage.Investigation).Reason);
        Assert.True(opened.Workspace.IsReadOnly);

        Assert.True(wf.Move("ioana", CaseStage.Investigation, "probă nouă adusă").Ok);
        Assert.False(opened.Workspace.IsReadOnly);
        Assert.True(wf.AddNote("ioana", "o notă").Ok);

        var again = CaseLoader.Open(root).Case!;
        Assert.Equal((CaseLifecycle.Active, false), (again.Lifecycle, again.ReadOnly));
    }

    [Fact]
    public void A_closed_case_with_changed_evidence_is_not_reopened()
    {
        var ws = Closed();
        var stored = ws.FullPath(ws.LoadEvidence()[0].StoredPath);
        File.SetAttributes(stored, FileAttributes.Normal);
        File.WriteAllText(stored, "altceva");
        var opened = CaseLoader.Open(ws.Root).Case!;
        Assert.False(opened.Workspace.IsReadOnlyBecauseClosed);
        Assert.Contains("doar pentru citire", new CaseWorkflow(opened.Workspace).Move("ioana", CaseStage.Investigation, "probă nouă").Reason);
        Assert.True(opened.Workspace.IsReadOnly);
    }

    [Fact]
    public void A_case_closed_outside_the_workflow_is_not_opened_by_an_ordinary_step()
    {
        var ws = InvestigationPipeline.NewCase(Path.Combine(_root, "cases"), "caz vechi", TestScopes.Valid());
        var wf = new CaseWorkflow(ws);
        Assert.True(wf.AddParticipant("ana", "ana", CaseRole.Investigator).Ok);
        Assert.True(wf.Move("ana", CaseStage.Triage).Ok);
        CaseClosure.Close(ws, "ana");   // what the button of an older version did
        var opened = CaseLoader.Open(ws.Root).Case!;
        Assert.True(opened.ReadOnly);
        Assert.Contains("doar pentru citire", new CaseWorkflow(opened.Workspace).Move("ana", CaseStage.Investigation, "motiv").Reason);
        Assert.True(opened.Workspace.IsReadOnly);
    }
}
