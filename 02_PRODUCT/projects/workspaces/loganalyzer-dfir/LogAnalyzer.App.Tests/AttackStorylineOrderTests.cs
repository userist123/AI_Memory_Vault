using System;
using System.Linq;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Core.Services;
using Xunit;

namespace LogAnalyzer.App.Tests;

public sealed class AttackStorylineOrderTests
{
    private static DetectedIssue I(string mitre, params DateTime[] times) => new()
    {
        Title = "alerta " + mitre, Severity = "High", MitreTechniqueId = mitre,
        RelatedEvents = times.Select(t => new ParsedEvent { TimeCreated = t }).ToList(),
    };

    private static DateTime T(int day, int hour) => new(2026, 3, day, hour, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Stages_are_ordered_by_their_first_event_and_undated_ones_go_last()
    {
        var s = new AttackStorylineEngine().GenerateStoryline([I("T1110", T(5, 9)), I("T1059.001", T(2, 9)), I("T1547"), I("T1070.001", T(1, 9))]);
        Assert.Equal(new[] { "T1070.001", "T1059.001", "T1110", "T1547" }, s.Nodes.Select(n => n.TechniqueId).ToArray());
        Assert.Equal("fără oră", s.Nodes[^1].TimeText);   // never the time of the analysis
        Assert.StartsWith("1. ", s.Nodes[0].StageName);
        Assert.Equal("2026-03-01 09:00:00 UTC", s.Nodes[0].TimeText);
    }

    [Fact]
    public void Alerts_days_apart_in_one_stage_show_the_interval_and_the_count()
    {
        var n = Assert.Single(new AttackStorylineEngine().GenerateStoryline([I("T1059.001", T(9, 1)), I("T1059.003", T(2, 1))]).Nodes);
        Assert.Equal("2026-03-02 01:00:00 – 2026-03-09 01:00:00 UTC", n.TimeText);
        Assert.Equal("T1059.003", n.TechniqueId);
        Assert.Equal(2, n.Issues.Count);
        Assert.Contains("2 alerte", n.CountText);
    }
}
