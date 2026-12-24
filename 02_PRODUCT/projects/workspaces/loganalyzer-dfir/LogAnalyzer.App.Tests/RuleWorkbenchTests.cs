using System;
using System.IO;
using System.Linq;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Dfir.Detection;
using LogAnalyzer.UI.ViewModels;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>The rule page runs the real engine: an invalid rule never matches, zero matches says on how many events.</summary>
public sealed class RuleWorkbenchTests
{
    private const string Rule = "title: Cont nou\nlogsource:\n  product: windows\n  service: security\ndetection:\n  sel:\n    EventID: 4720\n    TargetUserName: intrus\n  condition: sel\n";

    private static ParsedEvent Event(int id, string user) => new()
    {
        EventId = id, TimeCreated = new DateTime(2026, 3, 2, 8, 0, 0, DateTimeKind.Utc), Message = "powershell -enc",
        XmlData = "<Event xmlns='http://schemas.microsoft.com/win/2004/08/events/event'><System><Channel>Security</Channel></System>"
            + $"<EventData><Data Name='TargetUserName'>{user}</Data></EventData></Event>",
    };

    private static WorkbenchResult Run(string text, params ParsedEvent[] events) =>
        RuleWorkbench.Run(RuleLabKind.Sigma, "test", text, RuleWorkbench.ToTimeline(events), [], _ => [], "Date testate.", fromCase: false);

    [Fact]
    public void A_session_event_is_matched_by_its_channel_and_fields()
    {
        var r = Run(Rule, Event(4720, "intrus"), Event(4720, "user"), Event(4624, "intrus"));
        Assert.False(r.Problem);
        Assert.StartsWith("Test: 1 potrivire în 3 evenimente", r.Status);
        Assert.Contains("2026-03-02 08:00:00 UTC", r.Details);
    }

    [Fact]
    public void Zero_matches_says_zero_and_how_many_events_were_tested()
    {
        var r = Run(Rule, Event(4624, "user"), Event(4624, "user"));
        Assert.Contains("0 potriviri în 2 evenimente", r.Status);
    }

    [Theory]
    [InlineData("powershell")]                                 // the old page matched this word
    [InlineData("title: x\ndetection:\n  keywords:\n    - powershell\n  condition: keywords")]
    [InlineData("title: x\nlogsource:\n  service: security\ndetection:\n  sel:\n    ? [a]\n    : b\n  condition: sel")]
    [InlineData("title: [")]
    public void An_invalid_rule_is_refused_with_no_match(string text)
    {
        var r = Run(text, Event(4720, "intrus"));
        Assert.True(r.Problem);
        Assert.StartsWith("Refuzat: ", r.Status);
        Assert.DoesNotContain("rândul", r.Details);
    }

    [Fact]
    public void Oversized_and_deeply_nested_text_is_refused_before_parsing()
    {
        Assert.NotNull(RuleWorkbench.Refuse(new string('a', RuleWorkbench.MaxRuleChars + 1)));
        Assert.NotNull(RuleWorkbench.Refuse(new string('[', 30_000)));
        Assert.NotNull(RuleWorkbench.Refuse(string.Concat(Enumerable.Repeat("- ", 30_000))));
        Assert.Null(RuleWorkbench.Refuse(Rule));
    }

    [Fact]
    public void The_picker_holds_the_shipped_rules_with_their_names()
    {
        var rules = RuleWorkbench.Catalog([Path.Combine(AppContext.BaseDirectory, "Rules")]);
        Assert.Contains(rules, r => r.KindIndex == 0);
        Assert.All(rules, r => Assert.False(string.IsNullOrWhiteSpace(r.RuleName)));
        Assert.All(rules, r => Assert.Null(RuleWorkbench.Refuse(r.Text)));
    }

    [Fact]
    public void The_page_has_no_conversion_button_and_binds_the_rule_name()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(dir.FullName, "LogAnalyzer.App", "MainWindow.xaml"))) dir = dir.Parent!;
        var page = File.ReadAllText(Path.Combine(dir.FullName, "LogAnalyzer.App", "Views", "AlertsAndRulesView.xaml"));
        Assert.DoesNotContain("KQL", page);
        Assert.Contains("DisplayMemberPath=\"RuleName\"", page);
        Assert.Contains("{Binding WorkbenchCompileResult", page);
    }
}
