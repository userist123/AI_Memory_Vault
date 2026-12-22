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
    public void The_pdf_and_the_storyline_button_say_what_they_are()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !Directory.Exists(Path.Combine(dir, "LogAnalyzer.Core"))) dir = Path.GetDirectoryName(dir);
        Assert.Contains("EventTimeText.Utc(item.Timestamp)", File.ReadAllText(Path.Combine(dir!, "LogAnalyzer.Core", "Services", "PdfReportService.cs")));
        Assert.Contains("Exportă raportul de lucru al sesiunii (PDF)", File.ReadAllText(Path.Combine(dir!, "LogAnalyzer.App", "Views", "AttackStorylineView.xaml")));
    }
}
