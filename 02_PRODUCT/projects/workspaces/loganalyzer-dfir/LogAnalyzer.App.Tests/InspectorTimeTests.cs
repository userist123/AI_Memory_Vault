using System;
using System.IO;
using System.Linq;
using LogAnalyzer.Core.Models;
using LogAnalyzer.UI.ViewModels;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>The inspector and the alert window show the evidence's time (UTC, or „fără oră”) and computer, never the analyst's.</summary>
public class InspectorTimeTests
{
    [Fact]
    public void Times_are_utc_with_their_zone_and_a_missing_time_says_so()
    {
        var t = new DateTime(2026, 12, 22, 0, 15, 30, DateTimeKind.Utc);
        Assert.Equal("22.12.2026 00:15:30 UTC", MainViewModel.EvidenceTime(t.ToLocalTime()));
        Assert.Equal("fără oră", MainViewModel.EvidenceTime(default));
    }

    [Fact]
    public void An_alert_without_events_has_an_unknown_computer_and_indicators_come_from_the_shared_extraction()
    {
        Assert.Equal("necunoscut", MainViewModel.MachineOf(new DetectedIssue()));
        Assert.Equal("LAB-PC", MainViewModel.MachineOf(new DetectedIssue { RelatedEvents = [new ParsedEvent { MachineName = "LAB-PC" }] }));
        Assert.Equal(["192.0.2.7"], MainViewModel.InspectorIndicators("de la 192.0.2.7 și 999.1.1.1").Select(i => i.Value));
    }

    [Fact]
    public void The_view_model_does_not_write_local_time_or_the_analyst_computer_for_evidence()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !Directory.Exists(Path.Combine(dir, "LogAnalyzer.App", "ViewModels"))) dir = Path.GetDirectoryName(dir);
        var code = File.ReadAllText(Path.Combine(dir!, "LogAnalyzer.App", "ViewModels", "MainViewModel.cs"));
        Assert.DoesNotContain("\"TargetHost\"", code);
        Assert.DoesNotContain("?.MachineName ?? Environment.MachineName);", code);
        foreach (var local in new[] { "TimeCreated.ToString(\"yyyy", "Timestamp.ToString(\"", "CreatedAt.ToString(\"yyyy", "DateTime.Now.ToString(\"yyyy-MM-dd HH:mm:ss\"), $\"Cheie" })
            Assert.DoesNotContain(local, code);
        Assert.Contains("InspectorIndicators(message)", code);
    }
}
