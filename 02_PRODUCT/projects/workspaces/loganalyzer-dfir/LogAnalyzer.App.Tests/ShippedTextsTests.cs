using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Core.Services;
using LogAnalyzer.Core.Services.Details;
using Xunit;

namespace LogAnalyzer.App.Tests;

public sealed class ShippedTextsTests
{
    private static string Workspace()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "LogAnalyzer.App", "MainWindow.xaml"))) return dir.FullName;
        throw new DirectoryNotFoundException("LogAnalyzer.App");
    }

    [Fact]
    public void No_shipped_data_file_holds_the_copied_web_site_or_an_email_address()
    {
        var files = new[] { "LogAnalyzer.App/Categories", "LogAnalyzer.Dfir.Core/Rules", "LogAnalyzer.Dfir.Core/Analysis/Data", "LogAnalyzer.Infrastructure/Data" }
            .SelectMany(d => Directory.EnumerateFiles(Path.Combine(Workspace(), d), "*", SearchOption.AllDirectories)).ToList();
        Assert.True(files.Count > 60, files.Count.ToString());
        var bad = new Regex(@"ultimate\s*windows|ultimatewindowssecurity|monterey|randy\s*franklin|[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}", RegexOptions.IgnoreCase);
        Assert.Empty(files.Where(f => bad.IsMatch(File.ReadAllText(f))).Select(Path.GetFileName));
        Assert.Empty(files.Where(f => Regex.IsMatch(File.ReadAllText(f), "\"(ExtendedDescription|EventExample|ReferenceUrl)\"")).Select(Path.GetFileName));
    }

    [Theory]
    [InlineData(4624)]
    [InlineData(4625)]
    [InlineData(4688)]
    [InlineData(4720)]
    [InlineData(1102)]
    [InlineData(4673)]
    [InlineData(5158)]
    public void A_frequent_Security_event_has_a_Romanian_explanation(int id)
    {
        var lines = new List<string>();
        EventMeaning.Explain(id, "Microsoft-Windows-Security-Auditing", new Dictionary<string, string>(), lines);
        Assert.NotEmpty(lines);
    }

    [Fact]
    public void A_text_added_for_the_Security_log_is_not_told_about_another_source()
    {
        var lines = new List<string>();
        EventMeaning.Explain(5024, "SomeOtherService", new Dictionary<string, string>(), lines);
        Assert.Empty(lines);
    }

    [Fact]
    public void The_copied_text_of_an_old_working_database_is_not_shown()
    {
        var old = new ParsedEvent
        {
            EventId = 4673, ProviderName = "Microsoft-Windows-Security-Auditing", OfficialDescription = "COPIED SENTENCE",
            ReferenceUrl = "https://www.ultimatewindowssecurity.com/securitylog/encyclopedia/event.aspx?eventid=4673",
        };
        var sheet = string.Join("\n", DetailSheetBuilder.Build(old).Meaning);
        var card = ForensicEventKnowledgeService.GetAssessment(old);
        foreach (var text in new[] { sheet, card.ThreatScenarioRo })
        {
            Assert.DoesNotContain("COPIED SENTENCE", text);
            Assert.DoesNotContain("ultimatewindows", text);
        }
        Assert.Contains("privilegiu", sheet);
    }
}
