using System;
using System.Collections.Generic;
using System.IO;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Core.Services;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>Reports and screen-reader names write times in UTC with their zone, and „fără oră” when there is none.</summary>
public class ReportTimeTests
{
    private static readonly DateTime Utc = new(2026, 3, 1, 23, 30, 0, DateTimeKind.Utc);

    [Fact]
    public void Screen_reader_names_carry_utc()
    {
        Assert.StartsWith("2026-03-01 23:30:00 UTC · ", new ParsedEvent { TimeCreated = Utc.ToLocalTime() }.ToString());
        Assert.StartsWith("01.03.2026 23:30:00 UTC · ", new TimelineItem { Timestamp = Utc.ToLocalTime() }.ToString());
        Assert.StartsWith("fără oră · ", new TimelineItem().ToString());
    }

    [Fact]
    public void The_html_timeline_writes_utc()
    {
        var path = Path.Combine(Path.GetTempPath(), "la-l-" + Guid.NewGuid().ToString("N") + ".html");
        try
        {
            HtmlReportService.GenerateReport(path, new List<DetectedIssue>(), [new TimelineItem { Timestamp = Utc.ToLocalTime() }, new TimelineItem()], "", 2, 0, 0, "op");
            var html = File.ReadAllText(path);
            Assert.Contains(">2026-03-01 23:30:00 UTC<", html);
            Assert.Contains(">fără oră<", System.Net.WebUtility.HtmlDecode(html));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void The_nis2_draft_never_prints_an_empty_stage_time()
    {
        var story = new AttackStoryline { Nodes = [new AttackStorylineNode { StageName = "1. Execuție", Title = "t" }] };
        var text = new Nis2NotificationService().GenerateDnscDraft(Nis2Stage.Notification_72h, new Nis2Entity(), "", "T", "", null, story, 1, 1);
        Assert.Contains("Prima activitate observată în probe: fără oră", text);
        Assert.Contains("• fără oră — 1. Execuție: t", text);
    }

    [Fact]
    public void The_pdf_and_the_storyline_button_say_what_they_are()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !Directory.Exists(Path.Combine(dir, "LogAnalyzer.Core"))) dir = Path.GetDirectoryName(dir);
        Assert.Contains("EventTimeText.Utc(item.Timestamp)", File.ReadAllText(Path.Combine(dir!, "LogAnalyzer.Core", "Services", "PdfReportService.cs")));
        Assert.Contains("Exportă raportul de lucru al sesiunii (PDF)", File.ReadAllText(Path.Combine(dir!, "LogAnalyzer.App", "Views", "AttackStorylineView.xaml")));
    }
}
