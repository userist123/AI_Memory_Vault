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

    private static string FlowLog(CaseWorkspace ws) => Path.Combine(ws.Root, "Logs", CaseWorkflow.FileName);

    private static string Plain(string line)
    {
        var o = System.Text.Json.Nodes.JsonNode.Parse(line)!.AsObject();
        foreach (var k in new[] { "seq", "prevHash", "hash" }) o.Remove(k);
        return o.ToJsonString();
    }

    [Theory]
    [InlineData("own hash")]
    [InlineData("no hash")]
    [InlineData("whole log without hashes")]
    [InlineData("own hash after a log without hashes")]
    public void A_reopening_written_by_hand_in_the_workflow_log_leaves_the_case_closed(string how)
    {
        var ws = Closed();
        var forged = new WorkflowEvent(DateTimeOffset.UtcNow, "ioana", "stage", CaseWorkflow.Label(CaseStage.Closed), nameof(CaseStage.Investigation), "probă nouă");
        var plain = Plain(System.Text.Json.JsonSerializer.Serialize(forged, LogAnalyzer.Dfir.IO.Json.Options).ReplaceLineEndings(" "));
        if (how == "own hash") new HashChain(FlowLog(ws)).Append(forged);
        else if (how == "no hash") File.AppendAllText(FlowLog(ws), plain + "\n");
        else
        {
            var stripped = File.ReadAllLines(FlowLog(ws)).Where(l => l.Length > 0).Select(Plain).ToList();
            File.WriteAllLines(FlowLog(ws), how == "whole log without hashes" ? [.. stripped, plain] : stripped);
            if (how != "whole log without hashes") new HashChain(FlowLog(ws)).Append(forged);
        }
        var flow = new CaseWorkflow(ws).Load();
        Assert.Equal(CaseStage.Investigation, flow.Stage);   // the log alone says that the case is open again
        if (how != "own hash") Assert.Equal(ChainStatus.Broken, flow.Chain!.Status);   // the application writes a hash on every line of this log

        var opened = CaseLoader.Open(ws.Root).Case!;
        Assert.Equal((CaseLifecycle.Sealed, true), (opened.Lifecycle, opened.ReadOnly));
        Assert.True(opened.Workspace.IsReadOnly);
        Assert.Contains("doar pentru citire", new CaseWorkflow(opened.Workspace).AddNote("ana", "o notă").Reason);
        // nobody is sent to a step that is refused
        Assert.False(opened.Workspace.IsReadOnlyBecauseClosed);
        Assert.Contains("nu poate fi redeschis: ", Assert.Single(opened.ReadOnlyReasons));
    }

    [Fact]
    public void A_closing_cut_out_of_the_audit_chain_leaves_the_case_closed_and_its_approver_still_reopens_it()
    {
        var ws = Closed();
        var lines = File.ReadAllLines(ws.AuditChainPath).ToList();
        int at = lines.FindIndex(l => l.Contains("\"action\":\"case.closed\"", StringComparison.Ordinal));
        File.WriteAllLines(ws.AuditChainPath, lines.Take(at));
        var opened = CaseLoader.Open(ws.Root).Case!;
        Assert.Equal((CaseLifecycle.Sealed, true, true), (opened.Lifecycle, opened.ReadOnly, opened.Workspace.IsReadOnlyBecauseClosed));
        Assert.True(new CaseWorkflow(opened.Workspace).Move("ioana", CaseStage.Investigation, "probă nouă").Ok);
        Assert.False(opened.Workspace.IsReadOnly);
    }

    [Fact]
    public void A_closed_case_says_who_closed_it_and_when_in_one_sentence()
    {
        var ws = Closed();
        var at = File.ReadLines(ws.AuditChainPath).Select(l => System.Text.Json.JsonDocument.Parse(l).RootElement).Last(e => e.GetProperty("action").GetString() == "case.closed")
            .GetProperty("timestampUtc").GetDateTimeOffset();
        var opened = CaseLoader.Open(ws.Root).Case!;
        Assert.Equal($"cazul a fost închis de ioana la {LogAnalyzer.Dfir.Language.CaseClock.At(at, LogAnalyzer.Dfir.Language.CaseClock.Of(ws.Info).Zone)}; nu i se mai schimbă probele, constatările și deciziile",
            Assert.Single(opened.ReadOnlyReasons));
        Assert.Equal(opened.ReadOnlyReasons[0], opened.Workspace.ReadOnlyReason);
    }

    private static string[] Codes(string? text) => text!.Split(Environment.NewLine).Where(l => l.StartsWith("Custodie:", StringComparison.Ordinal) || l.StartsWith("Audit:", StringComparison.Ordinal) || l.StartsWith("Flux:", StringComparison.Ordinal)).ToArray();

    /// <summary>T13-3: the codes of the closing were shown once. They are read again from the logs of the case, the same ones, also after later records.</summary>
    [Fact]
    public void The_codes_of_the_last_closing_are_read_again_from_the_logs()
    {
        var ws = Closed();
        var wf = new CaseWorkflow(ws);
        var first = Codes(wf.ClosingPrints().Text);
        Assert.True(wf.Move("ioana", CaseStage.Investigation, "probă nouă").Ok);
        Assert.Equal((null, "cazul nu este închis"), wf.ClosingPrints());
        Assert.True(wf.Move("ana", CaseStage.Review).Ok);
        var closure = wf.Close("ioana", []).Closure!;
        ws.Audit("report.pdf", "raport.pdf");   // a report made after the closing

        var opened = new CaseWorkflow(CaseLoader.Open(ws.Root).Case!.Workspace);
        var read = opened.ClosingPrints().Text!;
        Assert.Equal(3, Codes(read).Length);
        Assert.Equal(Codes(closure.RegisterText), Codes(read));
        Assert.NotEqual(first, Codes(read));
        Assert.Contains("Operator: ioana", read);
        Assert.StartsWith($"ÎNCHIDERE CAZ {ws.Info.CaseId} ({ws.Info.Name})", read);

        // the button of an older version closed without a step in the workflow log: two codes
        var old = InvestigationPipeline.NewCase(Path.Combine(_root, "cases"), "caz vechi", TestScopes.Valid());
        Assert.Equal((null, "cazul nu este închis"), new CaseWorkflow(old).ClosingPrints());
        Assert.Equal(Codes(CaseClosure.Close(old, "ana").RegisterText), Codes(new CaseWorkflow(old).ClosingPrints().Text));
    }

    /// <summary>A file brought by a remote package: the record of its import, and the one of its collection with the hour of the other station.</summary>
    private void FromAnotherStation(CaseWorkspace ws, string name, double hoursAhead)
    {
        var file = Path.Combine(_root, "in", name);
        File.WriteAllText(file, "o probă de pe altă stație: " + name);
        var item = ws.ImportFile(file, "pachet", "file", TemporalType.Historical, "Colectare la distanță", "1");
        ws.Custody(new CustodyEntry(DateTimeOffset.UtcNow.AddHours(hoursAhead), "user", "remote-collected", item.EvidenceId, "LAB-PC:files/" + name, item.StoredPath, item.Sha256, "Colectare la distanță", "1", "", "cererea 1"));
    }

    /// <summary>Review R20A, 2: the clock of the other station chose the codes of the closing; they were other ones, or none.</summary>
    [Theory]
    [InlineData(48, false)]
    [InlineData(48, true)]
    [InlineData(-48, false)]
    [InlineData(-48, true)]
    public void The_codes_of_a_closing_follow_the_order_of_the_custody_chain_not_the_clock_of_another_station(double hoursAhead, bool followed)
    {
        var ws = Closed();
        var wf = new CaseWorkflow(ws);
        Assert.True(wf.Move("ioana", CaseStage.Investigation, "probă nouă").Ok);
        FromAnotherStation(ws, "a.txt", hoursAhead);
        if (followed) FromAnotherStation(ws, "b.txt", 0);
        ws.Recheck();
        Assert.True(wf.Move("ana", CaseStage.Review).Ok);
        var closed = wf.Close("ioana", []);
        Assert.True(closed.Result.Ok, closed.Result.Reason);

        string[] logs = [ws.CustodyJsonlPath, ws.AuditChainPath, FlowLog(ws)];
        var before = logs.Select(File.ReadAllText).ToList();
        Assert.Equal(Codes(closed.Closure!.RegisterText), Codes(new CaseWorkflow(ws).ClosingPrints().Text));
        Assert.Equal(before, logs.Select(File.ReadAllText));   // nothing is written in the closed case
    }

    /// <summary>The button of an older version closed without closing the case to new evidence: what came later is not of the closing, whatever the hour of the other station.</summary>
    [Theory]
    [InlineData(48)]
    [InlineData(-48)]
    public void A_file_brought_after_the_closing_is_not_in_its_codes(double hoursAhead)
    {
        var ws = InvestigationPipeline.NewCase(Path.Combine(_root, "cases"), "caz vechi", TestScopes.Valid());
        Directory.CreateDirectory(Path.Combine(_root, "in"));
        FromAnotherStation(ws, "a.txt", hoursAhead);
        var codes = Codes(CaseClosure.Close(ws, "ana").RegisterText);
        FromAnotherStation(ws, "b.txt", hoursAhead);
        Assert.Equal(codes, Codes(new CaseWorkflow(ws).ClosingPrints().Text));
    }

    /// <summary>The clock of the station itself was set back between the import and the closing: its later hour does not say that the record came later.</summary>
    [Fact]
    public void No_codes_are_given_when_the_clock_of_the_station_was_set_back_before_the_closing()
    {
        var ws = InvestigationPipeline.NewCase(Path.Combine(_root, "cases"), "caz vechi", TestScopes.Valid());
        var ahead = DateTimeOffset.UtcNow.AddHours(3);
        ws.Custody(new CustodyEntry(ahead, "ana", "imported", "EV-0001", "nota.txt", "Evidence/nota.txt", "AA", "Import", "1", "", ""));
        new HashChain(ws.AuditChainPath).Append(new AuditEntry(ahead, "ana", "evidence.registered", "EV-0001"));
        CaseClosure.Close(CaseWorkspace.Open(ws.Root), "ana");
        var (text, reason) = new CaseWorkflow(CaseWorkspace.Open(ws.Root)).ClosingPrints();
        Assert.Null(text);
        Assert.Contains("nu sunt în ordine", reason);
    }

    [Fact]
    public void No_codes_are_given_from_a_log_that_is_not_intact()
    {
        var ws = Closed();
        File.WriteAllText(ws.AuditChainPath, File.ReadAllText(ws.AuditChainPath).Replace("by=ioana", "by=mihai", StringComparison.Ordinal));
        var (text, reason) = new CaseWorkflow(ws).ClosingPrints();
        Assert.Null(text);
        Assert.Contains("nu este intact", reason);
    }

    [Theory]
    [InlineData("outside", "nu a fost închis din „Flux de lucru”")]
    [InlineData("deleted", "jurnalul fluxului de lucru lipsește sau a fost modificat")]
    [InlineData("edited", "jurnalul fluxului de lucru lipsește sau a fost modificat")]
    public void The_way_through_the_workflow_is_offered_only_when_the_workflow_can_take_it(string how, string why)
    {
        CaseWorkspace ws;
        if (how == "outside")
        {
            ws = InvestigationPipeline.NewCase(Path.Combine(_root, "cases"), "caz vechi", TestScopes.Valid());
            CaseClosure.Close(ws, "ana");
        }
        else
        {
            ws = Closed();
            if (how == "deleted") File.Delete(FlowLog(ws));
            else File.WriteAllText(FlowLog(ws), File.ReadAllText(FlowLog(ws)).Replace("ioana", "mihai", StringComparison.Ordinal));
        }
        var opened = CaseLoader.Open(ws.Root).Case!;
        Assert.Equal((CaseLifecycle.Sealed, true, false), (opened.Lifecycle, opened.ReadOnly, opened.Workspace.IsReadOnlyBecauseClosed));
        Assert.EndsWith("; nu i se mai schimbă probele, constatările și deciziile și nu poate fi redeschis: " + why, Assert.Single(opened.ReadOnlyReasons));
        Assert.False(new CaseWorkflow(opened.Workspace).Move("ioana", CaseStage.Investigation, "probă nouă").Ok);
    }
}
