using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Registers;
using LogAnalyzer.Dfir.Tests.Demo;
using LogAnalyzer.Dfir.Windows.Acquisition;
using LogAnalyzer.Dfir.Windows.Investigation;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>
/// The program is closed or the computer stops while a case is analysed: the case said „Completed”, with the findings of the analysis before and a valid re-check, and nothing about the one that
/// did not end (2026-12-23). The kill is the case folder copied as it is on the disk when the analysis reports a step.
/// </summary>
public sealed class CutOffAnalysisTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ladfir_cut_" + Guid.NewGuid().ToString("N"));

    public void Dispose() => DemoFixture.Delete(_dir);

    private sealed class AtStep(string step, Action then) : IProgress<string>
    {
        public bool Reached { get; private set; }
        public void Report(string value)
        {
            if (Reached || !value.StartsWith(step, StringComparison.Ordinal)) return;
            Reached = true;
            then();
        }
    }

    private void Import(CaseWorkspace ws, string name, string text)
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, name), text);
        InvestigationPipeline.Import(ws, [Path.Combine(_dir, name)]);
    }

    private CaseWorkspace Case()
    {
        var ws = InvestigationPipeline.NewCase(Path.Combine(_dir, "cases"), "oprit", TestScopes.Valid());
        Import(ws, "consola.txt", "whoami\n");
        return ws;
    }

    private static InvestigationResult Run(CaseWorkspace ws, IProgress<string>? progress = null, CancellationToken ct = default) =>
        new InvestigationPipeline().Run(ws, CollectionProfile.Standard, collect: false, progress, ct, mediaRegister: new MediaRegister(), usersRegister: new UsersRegister());

    /// <summary>What is on the disk when the program is killed at <paramref name="step"/>.</summary>
    private string KilledAt(CaseWorkspace ws, string step)
    {
        var copy = Path.Combine(_dir, "ramas");
        var kill = new AtStep(step, () =>
        {
            foreach (var f in Directory.EnumerateFiles(ws.Root, "*", SearchOption.AllDirectories))
            {
                var to = Path.Combine(copy, Path.GetRelativePath(ws.Root, f));
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                File.Copy(f, to);
            }
        });
        Run(ws, kill);
        Assert.True(kill.Reached, step);
        return copy;
    }

    [Theory]
    [InlineData("Scriere rezultate")]
    [InlineData("Detecție")]
    public void A_second_analysis_that_was_cut_off_is_said_and_the_findings_are_said_to_be_of_the_one_before(string step)
    {
        var ws = Case();
        var first = Run(ws);
        Import(ws, "hosts", "10.0.0.5 server.local\n");
        var root = KilledAt(ws, step);

        var c = CaseLoader.Open(root).Case!;
        Assert.Equal(OperationState.Failed, c.Result.State);   // not „Completed”, and not „under way” either
        Assert.StartsWith("Analiza a început la 20", c.Result.StateReason);
        Assert.Contains("și nu s-a încheiat: programul a fost închis sau calculatorul s-a oprit.", c.Result.StateReason);
        Assert.EndsWith(" Constatările arătate sunt ale analizei dinainte.", c.Result.StateReason);
        Assert.Contains(c.Notes, n => n == "Ultima analiză nu a ajuns la constatări. Constatările arătate sunt ale analizei dinainte.");
        Assert.Equal(first.Findings.Select(f => f.FindingId), c.Result.Findings.Select(f => f.FindingId));
        Assert.Equal(RecheckVerdict.Valid, c.Recheck!.Verdict);   // the state file is written twice and stays in the custody
        Assert.Contains("nu s-a încheiat", c.Home.AttentionLabel);

        // the same analysis, when it ends
        var whole = CaseLoader.Open(ws.Root).Case!;
        Assert.True(whole.Result.State is OperationState.Completed or OperationState.Partial, whole.Result.StateReason);
        Assert.DoesNotContain("dinainte", whole.Result.StateReason);
        Assert.Equal(RecheckVerdict.Valid, whole.Recheck!.Verdict);
    }

    [Fact]
    public void A_first_analysis_that_was_cut_off_is_not_said_to_have_never_run()
    {
        var c = CaseLoader.Open(KilledAt(Case(), "Scriere rezultate")).Case!;
        Assert.Equal(OperationState.Failed, c.Result.State);
        Assert.StartsWith("Analiza a început la 20", c.Result.StateReason);
        Assert.DoesNotContain("dinainte", c.Result.StateReason);
        Assert.Contains(c.Notes, n => n.Contains("ultima analiză nu a ajuns la constatări", StringComparison.Ordinal));
        Assert.DoesNotContain(c.Notes, n => n.Contains("nu a fost rulată", StringComparison.Ordinal));
        Assert.DoesNotContain("nu a fost rulată", c.Home.AttentionLabel);
        Assert.Equal(RecheckVerdict.Valid, c.Recheck!.Verdict);
    }

    [Fact]
    public void A_second_analysis_that_the_operator_stopped_does_not_pass_the_older_findings_for_its_own()
    {
        var ws = Case();
        Run(ws);
        using var stop = new CancellationTokenSource();
        Assert.ThrowsAny<OperationCanceledException>(() => Run(ws, new AtStep("Pregătire", stop.Cancel), stop.Token));
        var r = CaseLoader.Open(ws.Root).Case!.Result;
        Assert.Equal(OperationState.Cancelled, r.State);
        Assert.StartsWith("Oprit de operator", r.StateReason);
        Assert.EndsWith("Constatările arătate sunt ale analizei dinainte.", r.StateReason);
    }

    [Fact]
    public void Findings_that_were_taken_out_of_the_case_are_not_an_analysis_that_never_ran()
    {
        var ws = Case();
        Run(ws);
        File.Delete(Path.Combine(ws.Root, "Analysis", "findings.json"));
        var r = CaseLoader.Open(ws.Root).Case!.Result;
        Assert.Equal(OperationState.Failed, r.State);
        Assert.Contains("nu mai sunt în caz", r.StateReason);
    }

    [Fact]
    public void A_case_that_is_only_read_keeps_its_state_file()
    {
        var ws = Case();
        Run(ws);
        var state = Path.Combine(ws.Root, "Analysis", "run_state.json");
        var before = File.ReadAllText(state);
        ws.MarkReadOnly("cazul a fost închis");
        Assert.Contains("doar pentru citire", Assert.Throws<InvalidOperationException>(() => Run(ws)).Message);
        Assert.Equal(before, File.ReadAllText(state));
    }
}
