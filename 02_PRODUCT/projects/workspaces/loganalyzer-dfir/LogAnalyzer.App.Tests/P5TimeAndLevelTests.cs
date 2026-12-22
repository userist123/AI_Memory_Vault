using System.IO;
using System.Linq;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Core.Services;
using LogAnalyzer.Core.Services.Details;
using LogAnalyzer.Core.Services.Network;
using LogAnalyzer.UI.ViewModels;
using LogAnalyzer.UI.Views;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>Event times carry their zone, an alert carries its event's time, and levels read the same everywhere.</summary>
public sealed class P5TimeAndLevelTests
{
    private static readonly DateTime At = new(2026, 3, 1, 10, 11, 12, DateTimeKind.Utc);

    [Fact]
    public void The_timeline_csv_says_utc_in_the_header_and_on_every_row()
    {
        var rows = new[] { new TimelineItem { Timestamp = At, Description = "d" }, new TimelineItem { Description = "fara" } };
        var w = new StringWriter();
        MainViewModel.WriteTimelineCsv(w, (limit, offset) => rows.Skip(offset).Take(limit).ToList());
        var lines = w.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.StartsWith("Data și ora (UTC),", lines[0]);
        Assert.StartsWith("2026-03-01 10:11:12 UTC,", lines[1]);
        Assert.StartsWith(EventTimeText.Unknown + ",", lines[2]);
    }

    [Fact]
    public void A_live_alert_has_the_time_of_its_event()
    {
        var engine = new LiveSecurityMonitoringEngine();
        var alert = engine.EvaluateLiveEvent(new ParsedEvent { EventId = 1102, TimeCreated = At, ProviderName = "Microsoft-Windows-Eventlog", MachineName = "LAB-PC", Message = "The audit log was cleared." });
        Assert.NotNull(alert);
        Assert.Equal(At, alert!.CreatedAt);
    }

    [Fact]
    public void Levels_are_shown_in_romanian_as_in_the_grids()
    {
        foreach (var level in new[] { "Critical", "Error", "Warning", "Information", "Verbose" })
            Assert.Equal(LiveLevelLabelConverter.Label(level), EventLevelText.Romanian(level));
        var ev = new ParsedEvent { EventId = 424242, TimeCreated = At, Level = "Warning", ProviderName = "p", MachineName = "LAB-PC" };
        Assert.Contains(DetailSheetBuilder.Build(ev).Fields, f => f.Name == "Nivel" && f.Value == "Avertisment");
        var a = ForensicEventKnowledgeService.GetAssessment(ev);
        Assert.Equal("Avertisment", a.SeverityRo);
        Assert.Contains("Nivel: Avertisment", a.ForensicDetailsRo);
        Assert.Contains("2026-03-01 10:11:12 UTC", a.ForensicDetailsRo);
    }

    [Fact]
    public void The_live_watcher_takes_the_level_from_the_number()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var f = Path.Combine(dir.FullName, "LogAnalyzer.Connectors", "Network", "LiveEventLogWatcherService.cs");
            if (!File.Exists(f)) continue;
            var text = File.ReadAllText(f);
            Assert.Contains("EventLevels.FromNumber(", text);
            Assert.DoesNotContain("LevelDisplayName", text);
            return;
        }
        Assert.Fail("watcher source not found");
    }
}
