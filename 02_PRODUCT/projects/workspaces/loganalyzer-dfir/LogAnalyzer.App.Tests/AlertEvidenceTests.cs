using System;
using System.Linq;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Core.Services;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Infrastructure;
using LogAnalyzer.Infrastructure.Engines;
using LogAnalyzer.UI.ViewModels;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>An alert holds the events it came from and their time, never the clock of the analysis.</summary>
public class AlertEvidenceTests
{
    private static readonly DateTime T0 = new(2026, 3, 1, 8, 0, 0, DateTimeKind.Utc);

    private static ParsedEvent Ev(int id, DateTime time, string message = "") => new() { EventId = id, TimeCreated = time, MachineName = "LAB-PC", Message = message };

    [Fact]
    public void A_built_in_rule_alert_holds_the_event_that_matched_and_its_time()
    {
        var other = Ev(4624, T0);
        var failed = Ev(4625, T0.AddMinutes(5));
        // one mistyped password is an information, not a brute force attack (wave 6): the alert is found by the event it holds
        var issue = new AnalysisEngine().AnalyzeEvents([other, failed]).Single(i => i.RelatedEvents.Contains(failed));
        Assert.Same(failed, Assert.Single(issue.RelatedEvents));
        Assert.Equal(T0.AddMinutes(5), issue.CreatedAt);
        Assert.Equal(1, issue.MatchCount);
    }

    [Fact]
    public void A_sigma_alert_holds_at_most_the_cap_with_the_first_and_last_in_time_and_states_the_total()
    {
        // newest first, as the database returns them
        var events = Enumerable.Range(0, 1000).Reverse().Select(i => Ev(1102, T0.AddSeconds(i))).Append(Ev(4624, T0.AddDays(-1))).ToList();
        var issue = new SigmaRuleEngine().EvaluateEvents(events).Single();
        Assert.Equal(EventMatches.Cap, issue.RelatedEvents.Count);
        Assert.Equal(1000, issue.MatchCount);
        Assert.All(issue.RelatedEvents, e => Assert.Equal(1102, e.EventId));
        Assert.Equal(T0, issue.RelatedEvents[0].TimeCreated);
        Assert.Equal(T0.AddSeconds(999), issue.RelatedEvents[^1].TimeCreated);
        Assert.Equal(T0, issue.CreatedAt);
        Assert.Contains("200 din 1.000 potrivite", issue.Explanation);
    }

    [Fact]
    public void An_alert_without_a_time_has_no_time_and_the_storyline_puts_it_last()
    {
        var undated = new AnalysisEngine().AnalyzeEvents([Ev(4720, default)]).Single(i => i.MitreTechniqueId == "T1136.001");
        Assert.Equal(0, undated.CreatedAt.Ticks);
        _ = (DateTimeOffset)undated.CreatedAt;   // consumers convert it: must not throw east of Greenwich
        Assert.Equal(0, new DetectedIssue().CreatedAt.Ticks);
        Assert.Equal("fără oră", EventTimeText.Utc(undated.CreatedAt));
        undated.Severity = "High";   // the storyline groups only serious alerts, and a new account is a medium one
        var dated = new AnalysisEngine().AnalyzeEvents([Ev(4688, T0, "Process Command Line:\tvssadmin.exe delete shadows /all /quiet")]).Single(i => i.MitreTechniqueId == "T1490");
        var nodes = new AttackStorylineEngine().GenerateStoryline([undated, dated]).Nodes;
        Assert.Equal("fără oră", nodes[^1].TimeText);
        Assert.Equal("2026-03-01 08:00:00 UTC", nodes[0].TimeText);
    }

    [Fact]
    public void A_case_finding_alert_holds_only_the_records_its_evidence_names()
    {
        static TimelineEvent Row(string locator, DateTime utc) => new()
        {
            Time = Timestamp.FromUtc(utc, utc.ToString("o"), "test"), Source = "EventLog:Security", EvidenceId = "E1", Locator = locator,
            EventId = "4625", Host = "LAB-PC", Summary = locator,
        };
        var named = new Finding
        {
            FindingId = "F-1", RuleId = "R", Title = "t", Description = "d", Severity = Severity.High,
            SupportingEvidence = [new EvidenceRef("E1", "EventRecordID=2", "x")],
        };
        var bare = new Finding { FindingId = "F-2", RuleId = "R", Title = "t", Description = "d", Severity = Severity.High };
        var issues = MainViewModel.IssuesFromFindings([named, bare], [Row("EventRecordID=1", T0), Row("EventRecordID=2", T0.AddHours(1))]);
        Assert.Equal("EventRecordID=2", Assert.Single(issues[0].RelatedEvents).Message);
        Assert.Equal(T0.AddHours(1), issues[0].CreatedAt);
        Assert.Empty(issues[1].RelatedEvents);
        Assert.Equal(0, issues[1].CreatedAt.Ticks);
    }
}
