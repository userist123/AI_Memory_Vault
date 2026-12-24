using System.Text.Json;
using LogAnalyzer.Dfir.Auth;
using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Registers;
using LogAnalyzer.Dfir.Tests.Demo;
using LogAnalyzer.Dfir.Windows.Acquisition;
using LogAnalyzer.Dfir.Windows.Investigation;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>Review r17a, 4: a step the investigation went on without is said when the case is opened again, and nothing of an earlier run is shown as its result.</summary>
public sealed class StepsNotEndedTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ladfir_steps_" + Guid.NewGuid().ToString("N"));

    public void Dispose() => DemoFixture.Delete(_dir);

    private CaseWorkspace Case()
    {
        using var nobody = OperatorIdentity.Scope(null, authenticationRequired: true);
        var ws = InvestigationPipeline.NewCase(Path.Combine(_dir, "cases"), "n", DemoCase.Scope);
        var log = Path.Combine(_dir, "consola.txt");
        File.WriteAllText(log, "whoami\n");
        InvestigationPipeline.Import(ws, [log]);
        return ws;
    }

    private static InvestigationResult Run(CaseWorkspace ws)
    {
        using var nobody = OperatorIdentity.Scope(null, authenticationRequired: true);
        return new InvestigationPipeline().Run(ws, CollectionProfile.Standard, collect: false, mediaRegister: new MediaRegister(), usersRegister: new UsersRegister());
    }

    private static string Analysis(CaseWorkspace ws, string file) => Path.Combine(ws.Root, "Analysis", file);

    [Fact]
    public void A_step_that_fails_after_a_good_run_is_told_in_the_reopened_case_and_the_older_result_is_gone()
    {
        var ws = Case();
        Assert.Empty(Run(ws).StepsNotEnded);
        Assert.True(File.Exists(Analysis(ws, "anti_forensics.json")));

        // the second run cannot write the file of the step: a folder stands in its place once the older file was taken out
        File.Delete(Analysis(ws, "anti_forensics.json"));
        Directory.CreateDirectory(Analysis(ws, "anti_forensics.json"));
        var second = Run(ws);
        Assert.Equal(OperationState.Partial, second.State);
        Assert.Equal(["Urme de ascundere"], second.StepsNotEnded);
        Assert.Contains("Urme de ascundere", second.StateReason);

        var opened = CaseLoader.Open(ws.Root).Case!;
        Assert.Contains(opened.Result.Gaps, g => g.Artifact == "Urme de ascundere" && g.Status == EvidenceStatus.Failed);
        Assert.Contains("nu s-au încheiat la ultima analiză", opened.Result.AntiForensicsNotKept);
        Assert.Empty(opened.Result.AntiForensics);
        Assert.Equal(OperationState.Partial, opened.Result.State);
        Assert.Contains("Urme de ascundere", opened.Result.StateReason);
    }

    [Fact]
    public void What_an_earlier_run_wrote_leaves_the_case_before_its_step_runs_again_and_the_recheck_does_not_look_for_it()
    {
        var ws = Case();
        Directory.CreateDirectory(Path.Combine(ws.Root, "Analysis"));
        File.WriteAllText(Analysis(ws, "x.json"), "{\"old\":true}");
        ws.RecordOutput("Analysis/x.json", "test", "1", []);
        var r = new InvestigationResult { Case = ws };
        InvestigationPipeline.Optional(r, ws, "Pas", "ce lipsește", () => throw new InvalidDataException("x"), "Analysis/x.json");
        Assert.False(File.Exists(Analysis(ws, "x.json")));
        Assert.Equal(["Pas"], r.StepsNotEnded);
        Assert.DoesNotContain(ws.Recheck().Outputs, o => o.Path == "Analysis/x.json");
        var line = Assert.Single(File.ReadAllLines(ws.CustodyJsonlPath).Select(l => JsonDocument.Parse(l).RootElement), e => e.GetProperty("action").GetString() == "output.withdrawn");
        Assert.Equal("Analysis/x.json", line.GetProperty("from").GetString());
        // written again, it is looked for again
        InvestigationPipeline.Optional(r, ws, "Pas", "ce lipsește", () => { File.WriteAllText(Analysis(ws, "x.json"), "{}"); ws.RecordOutput("Analysis/x.json", "test", "1", []); }, "Analysis/x.json");
        Assert.Contains(ws.Recheck().Outputs, o => o.Path == "Analysis/x.json");
    }

    [Fact]
    public void The_state_names_the_steps_that_did_not_end_and_keeps_the_reason_it_had()
    {
        Assert.Equal((OperationState.Completed, "gata"), InvestigationPipeline.LimitBySteps(OperationState.Completed, "gata", []));
        var (state, reason) = InvestigationPipeline.LimitBySteps(OperationState.Completed, "gata", ["A", "B"]);
        Assert.Equal(OperationState.Partial, state);
        Assert.Contains("fără pașii: A; B", reason);
        Assert.Equal((OperationState.Partial, "surse necitite. Pași neîncheiați: A."), InvestigationPipeline.LimitBySteps(OperationState.Partial, "surse necitite.", ["A"]));
    }

    [Fact]
    public void A_step_whose_file_is_not_written_leaves_no_result_that_its_gap_says_was_not_made()
    {
        var ws = Case();
        Assert.NotEmpty(Run(ws).AntiForensics);
        foreach (var f in new[] { "anti_forensics.json", "identity.json", "graph.json" })
        {
            File.Delete(Analysis(ws, f));
            Directory.CreateDirectory(Analysis(ws, f));
        }
        var r = Run(ws);
        Assert.Equal(["Graful de probe", "Identități și sesiuni", "Urme de ascundere"], r.StepsNotEnded.Order(StringComparer.Ordinal));
        Assert.Contains(r.Gaps, g => g.Artifact == "Urme de ascundere" && g.Impact == "Verificările de ascundere a urmelor nu au fost făcute");
        Assert.Empty(r.AntiForensics);
        Assert.Null(r.Identity);
        Assert.Null(r.IdentityGraph);
        Assert.Null(r.Graph);
    }

    [Fact]
    public void The_rules_without_anything_to_check_are_counted_in_plain_Romanian()
    {
        var r = Run(Case());
        Assert.True(r.RulesUsed.Count >= 20 && r.RulesNotCheckable!.Count > 1, $"{r.RulesNotCheckable!.Count} / {r.RulesUsed.Count}");
        var gap = Assert.Single(r.Gaps, g => g.Artifact == "Reguli de detecție fără ce verifica");
        Assert.StartsWith($"{r.RulesNotCheckable.Count} din {LogAnalyzer.Dfir.Language.RoText.Count(r.RulesUsed.Count, "regulă încărcată", "reguli încărcate")} nu au avut ce verifica: ", gap.Reason);
    }
}
