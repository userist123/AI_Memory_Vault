using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Tests.Demo;
using LogAnalyzer.Dfir.Windows.Investigation;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>
/// A deletions.json put by hand in the folder of a case whose custody has none was read and printed as the answer of the analysis, with a valid re-check and no word about it (2026-12-23). The same
/// for every file of Analysis that a case can do without.
/// </summary>
public sealed class PlantedAnalysisFilesTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ladfir_planted_" + Guid.NewGuid().ToString("N"));

    public void Dispose() => DemoFixture.Delete(_dir);

    private static readonly string[] Optional =
    [
        "deletions.json", "anti_forensics.json", "graph.json", "policy_timeline.json", "detections.json", "rules.json", "rules_not_checked.json", "pe_triage.json", "identity.json",
        "identity_graph.json", "user_activity.json", "verification.json", "run_state.json",
    ];

    [Fact]
    public void A_file_that_the_custody_does_not_have_is_named_and_not_read()
    {
        var ws = DemoPackage.Write(_dir).Case;
        var whole = CaseLoader.Open(ws.Root).Case!;
        Assert.Equal(RecheckVerdict.Valid, whole.Recheck!.Verdict);
        Assert.DoesNotContain(whole.Notes, n => n.Contains("nu a fost citit", StringComparison.Ordinal) || n.Contains("nu au fost citite", StringComparison.Ordinal));
        var r = whole.Result;
        Assert.True(r is { DeletedFiles: not null, AntiForensics.Count: > 0, Graph: not null, PolicyTimeline: not null, RulesUsed.Count: > 0, RulesNotCheckable: not null, Identity: not null,
            IdentityGraph: not null, Verification: not null, ActivityUnevaluable: "" });

        foreach (var name in Optional)
        {
            var path = Path.Combine(ws.Root, "Analysis", name);
            var text = File.ReadAllBytes(path);
            ws.WithdrawOutput("Analysis/" + name, "test", "1");   // the custody of a case that never had it
            File.WriteAllBytes(path, text);
        }

        var c = CaseLoader.Open(ws.Root).Case!;
        Assert.Equal(RecheckVerdict.Valid, c.Recheck!.Verdict);   // the re-check looks only for what the custody has
        var note = Assert.Single(c.Notes, n => n.Contains("custodia nu arată că sunt scrise de analiza acestui caz: nu au fost citite", StringComparison.Ordinal));
        Assert.All(Optional, name => Assert.Contains("Analysis/" + name, note));
        r = c.Result;
        Assert.True(r is { DeletedFiles: null, AntiForensics.Count: 0, Graph: null, PolicyTimeline: null, RulesUsed.Count: 0, Detections.Count: 0, RulesNotCheckable: null, PeTriage.Count: 0, Identity: null,
            IdentityGraph: null, Verification: null });
        // each section says that it was not read; none reads as „nothing found”
        Assert.Contains("nu se știe ce au găsit", r.AntiForensicsNotKept);
        Assert.Contains("nu se știe dacă au existat potriviri", r.DetectionsNotKept);
        Assert.Contains("nu se știe ce a arătat", r.PolicyTimelineNotKept);
        Assert.Contains("nu a fost citit", r.ActivityUnevaluable);
        Assert.Equal(OperationState.NotStarted, r.State);
        Assert.Contains("necunoscută", r.StateReason);
        Assert.Contains(c.Notes, n => n.Contains("este refăcut din cronologie", StringComparison.Ordinal));
        Assert.Contains(c.Notes, n => n.StartsWith("Verificarea automată este nedeterminată", StringComparison.Ordinal));
        Assert.Equal(whole.Result.Findings.Count, r.Findings.Count);
        Assert.Equal(whole.Result.Timeline.Count, r.Timeline.Count);
    }

    [Fact]
    public void A_file_changed_after_the_analysis_wrote_it_is_not_its_answer()
    {
        var ws = DemoPackage.Write(_dir).Case;
        File.AppendAllText(Path.Combine(ws.Root, "Analysis", "deletions.json"), "\n");
        var c = CaseLoader.Open(ws.Root).Case!;
        Assert.True(c.ReadOnly);
        Assert.Null(c.Result.DeletedFiles);
        Assert.Contains("Analysis/deletions.json s-a schimbat după ce a fost scris de analiză: nu a fost citit.", c.Notes);
        Assert.NotNull(c.Result.Graph);   // the others are still the ones of the analysis
    }

    [Fact]
    public void Findings_that_nobody_registered_are_shown_and_said_to_be_so()
    {
        var ws = InvestigationPipeline.NewCase(Path.Combine(_dir, "cases"), "neanalizat", TestScopes.Valid());
        Directory.CreateDirectory(Path.Combine(ws.Root, "Analysis"));
        File.WriteAllText(Path.Combine(ws.Root, "Analysis", "findings.json"), "{\"schema_version\":\"2.0\",\"Findings\":[],\"Gaps\":[],\"Collection\":[]}");
        Assert.Contains("Analysis/findings.json: custodia nu arată că este scris de analiza acestui caz.", CaseLoader.Open(ws.Root).Case!.Notes);
    }
}
