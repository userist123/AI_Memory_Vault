using System.IO;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Core.Services;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>No actor percentage, origin or attribution; no risk verdict that says more than the fixed points it adds.</summary>
public sealed class P5AttributionHonestyTests
{
    private static DetectedIssue Issue(string technique, string severity = "High", bool test = false) =>
        new() { Title = "t-" + technique, Severity = severity, MitreTechniqueId = technique, IsTestAlert = test };

    private static DetectedIssue[] Issues(params string[] techniques) => techniques.Select(t => Issue(t)).ToArray();

    [Fact]
    public void An_actor_appears_only_with_three_shared_techniques_and_its_public_source_and_without_a_score()
    {
        var engine = new AptAttributionEngine();
        Assert.Empty(engine.EvaluateAttribution([]));
        // one or two techniques are common to almost every incident
        Assert.Empty(engine.EvaluateAttribution(Issues("T1621")));
        Assert.Empty(engine.EvaluateAttribution(Issues("T1621", "T1078.004", "T1621")));
        Assert.Empty(engine.EvaluateAttribution([Issue("T1621", test: true), Issue("T1078.004", test: true), Issue("T1556.006", test: true)]));
        // a parent technique observed does not prove a sub-technique
        Assert.Empty(engine.EvaluateAttribution(Issues("T1059", "T1003", "T1070", "T1110")));
        var row = Assert.Single(engine.EvaluateAttribution(Issues("T1621", "T1078.004", "T1556.006")));
        Assert.StartsWith("MITRE ATT&CK, pagina grupului G", row.Source);
        Assert.Contains("T1621", row.TechniquesText);
        Assert.StartsWith("Tehnici raportate public și pentru", row.TechniquesText);
        Assert.Contains("multe alte grupuri", row.TechniquesText);
        Assert.Contains("nu arată cine a făcut", row.TechniquesText);
        Assert.DoesNotContain("%", row.ToString());
    }

    [Fact]
    public void Two_different_inputs_give_two_different_actor_lists()
    {
        var engine = new AptAttributionEngine();
        Assert.NotEqual(engine.EvaluateAttribution(Issues("T1621", "T1078.004", "T1556.006"))[0].ActorName, engine.EvaluateAttribution(Issues("T1110.003", "T1003.001", "T1070.001"))[0].ActorName);
    }

    [Fact]
    public void Everyday_observations_are_not_compared_with_any_group()
    {
        // a coded command of an administration program, a log cleared without a procedure profile, a forgotten password
        string[] everyday = ["T1059.001", "T1070.001", "T1110.001", "T1562.001", "T1003.001"];
        Assert.Empty(new AptAttributionEngine().EvaluateAttribution(everyday.Select(t => Issue(t, "Medium")).ToArray()));
        Assert.Empty(new AptAttributionEngine().EvaluateAttribution([.. everyday.Select(t => Issue(t, "Low")), Issue("T1059.001", "Critical")]));
        Assert.NotEmpty(new AptAttributionEngine().EvaluateAttribution([.. everyday.Select(t => Issue(t, "Medium")), Issue("T1059.001", "High")]));
    }

    /// <summary>
    /// The pairs published in MITRE ATT&amp;CK 20.1 for the group or for a campaign attributed to it, looked up on 2026-12-22. Whoever adds a pair must look it up there first:
    /// eleven of the earlier pairs were in no page of their group.
    /// </summary>
    [Fact]
    public void The_table_of_groups_holds_only_the_pairs_that_were_looked_up()
    {
        string[] checkedPairs =
        [
            "G0007 APT28: T1003.001 T1059.001 T1070.001 T1110", "G0016 APT29: T1027 T1053.005 T1059.001 T1547.001 T1562.001", "G0034 Sandworm Team: T1003.001 T1059.001 T1490 T1562.001",
            "G1015 Scattered Spider: T1059.001 T1078.004 T1556 T1562.001 T1621", "G1017 Volt Typhoon: T1003.001 T1021 T1059.001 T1078",
        ];
        Assert.Equal(checkedPairs, AptAttributionEngine.KnownActors.Select(a => $"{a.Id} {a.Name}: {string.Join(' ', a.Techniques.Split(' ').Order(StringComparer.Ordinal))}").Order(StringComparer.Ordinal));
        // a group that can never reach the least number of techniques would be a dead row
        Assert.All(AptAttributionEngine.KnownActors, a => Assert.True(a.Techniques.Split(' ').Distinct().Count() >= AptAttributionEngine.LeastTechniques));
    }

    [Fact]
    public void The_risk_score_says_what_it_adds_and_what_it_left_out()
    {
        var engine = new ExplainableAiRiskEngine();
        var none = engine.Evaluate([], 0, 0, 0, 0);
        Assert.DoesNotContain("limitele normale", none.ExecutiveSummaryRo);
        Assert.DoesNotContain("Normal", none.Level);
        var many = engine.Evaluate(Enumerable.Range(0, 8).Select(i => Issue("T" + i, i == 7 ? "Critical" : "Low")).Append(Issue("x", test: true)).ToList(), 0, 0, 0, 2);
        Assert.Contains(many.Factors, f => f.Description == "t-T7");   // the most severe are counted, not the first five
        Assert.Contains(many.Factors, f => f.Description.Contains("3 alerte") && f.WeightPoints == 0);
        var all = string.Join(" ", many.Factors.Select(f => f.Description + f.LegalJustification)) + many.ExecutiveSummaryRo + many.Level;
        foreach (var banned in new[] { "Iminentă", "independente", "probează", "Cobalt", "EDR" }) Assert.DoesNotContain(banned, all);
    }
}
