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

    [Fact]
    public void An_actor_appears_only_with_a_shared_technique_and_its_public_source_and_without_a_score()
    {
        var engine = new AptAttributionEngine();
        Assert.Empty(engine.EvaluateAttribution([]));
        Assert.Empty(engine.EvaluateAttribution([Issue("T1621", test: true)]));
        // a parent technique observed does not prove a sub-technique
        Assert.Empty(engine.EvaluateAttribution([Issue("T1059")]));
        var rows = engine.EvaluateAttribution([Issue("T1621")]);
        var row = Assert.Single(rows);
        Assert.StartsWith("https://attack.mitre.org/groups/G", row.SourceUrl);
        Assert.Contains("T1621", row.TechniquesText);
        Assert.StartsWith("Tehnici raportate public și pentru", row.TechniquesText);
        Assert.DoesNotContain("%", row.ToString());
    }

    [Fact]
    public void Two_different_inputs_give_two_different_actor_lists()
    {
        var engine = new AptAttributionEngine();
        Assert.NotEqual(engine.EvaluateAttribution([Issue("T1621")])[0].ActorName, engine.EvaluateAttribution([Issue("T1110")])[0].ActorName);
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
