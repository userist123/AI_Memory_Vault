using Xunit;
using LogAnalyzer.Core.Services.Edition;
using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Windows.Audit;
using LogAnalyzer.Dfir.Windows.Investigation;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>A log that was not read gives no zero and no „nothing found”; the sentence names that log.</summary>
public sealed class ControlUnreadLogsTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    private static StationFacts Facts(params string[] readable)
    {
        var f = new StationFacts { CollectedUtc = Now, PeriodStartUtc = Now.AddDays(-30), PeriodEndUtc = Now, Posture = StationPosture.Standalone, IsAdministrator = true };
        foreach (var c in new[] { "Security", "System", "Application" })
            f.Coverage.Add(new ChannelCoverage(c, Now.AddDays(-60), 1, readable.Contains(c), readable.Contains(c) ? "" : "acces refuzat"));
        return f;
    }

    private static ControlCheck Run(StationFacts f, string id) => ControlEvaluator.Evaluate(f).Checks.Single(c => c.Id == id);

    [Theory]
    [InlineData("Security", "System")]
    [InlineData("System", "Security")]
    public void A05_needs_both_logs(string read, string unread)
    {
        var c = Run(Facts(read), "A05");
        Assert.Equal(ControlStatus.Nedeterminat, c.Status);
        Assert.Contains($"jurnalul {unread} nu a putut fi citit", c.Detail);
        Assert.Equal(ControlStatus.Conform, Run(Facts("Security", "System"), "A05").Status);
    }

    [Fact]
    public void A05_a_clear_that_was_read_stays_NECONFORM_with_the_other_log_unread()
    {
        var f = Facts("System");
        f.Logs.Add(new LogFact("System", 104, Now.AddDays(-1), 1, "", new Dictionary<string, string>()));
        var c = Run(f, "A05");
        Assert.Equal(ControlStatus.Neconform, c.Status);
        Assert.Contains("jurnalul Security nu a putut fi citit", c.Detail);
    }

    [Fact]
    public void S02_says_necitit_and_names_the_log()
    {
        var c = Run(Facts(), "S02");
        Assert.Equal(ControlStatus.Nedeterminat, c.Status);
        Assert.Contains("necitit (jurnalul System", c.Detail);
        Assert.Contains("necitit (jurnalul Security", c.Detail);
        Assert.DoesNotContain("0 ", c.Detail);
        Assert.Contains("0 servicii noi", Run(Facts("System"), "S02").Detail);
    }

    [Fact]
    public void S01_names_the_Application_log() =>
        Assert.Contains("jurnalul Application", Run(Facts("Security", "System"), "S01").Detail);

    [Theory]
    [InlineData("ProfessionalEducation")]
    [InlineData("ProfessionalEducationN")]
    public void Pro_Education_follows_the_Home_and_Pro_dates(string edition) =>
        Assert.Equal(WindowsLifecycle.Evaluate(22631, "Professional", Now).EndOfServicing, WindowsLifecycle.Evaluate(22631, edition, Now).EndOfServicing);

    [Fact]
    public void The_zone_sentence_names_the_summer_offset_too()
    {
        var zone = TimeZoneInfo.CreateCustomTimeZone("t", TimeSpan.FromHours(2), "t", "t", "t",
            [TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(new DateTime(2000, 1, 1), new DateTime(2099, 12, 31), TimeSpan.FromHours(1),
                TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 3, 0, 0), 3, 5, DayOfWeek.Sunday),
                TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 4, 0, 0), 10, 5, DayOfWeek.Sunday))]);
        using (CaseClock.Use(zone))
        {
            var sentence = ReportClock.ZoneSentence(Now);
            Assert.Contains("UTC+2 la data controlului", sentence);
            Assert.Contains("UTC+3 vara, UTC+2 iarna", sentence);
        }
        using (CaseClock.Use(TimeZoneInfo.Utc)) Assert.DoesNotContain("vara", ReportClock.ZoneSentence(Now));
    }

    [Fact]
    public void A_saved_clock_jump_with_the_impossible_delta_is_refused_not_thrown()
    {
        CaseLoader.SavedPolicyTimeline Saved(TimeSpan delta) => new()
        {
            ExpectedNote = "", ApplicationsTotal = 0, Changes = [], Applications = [], Chains = [], Levels = [], Gaps = [], TimeWindows = [], ZoneChanges = [], RecordOrderInversions = [], Limitations = [],
            ClockJumps = [new ClockJump("EventLog:System", "1", Now, null, null, delta, "înapoi", "", "", false, "", null!)],
        };
        Assert.False(CaseLoader.Complete(Saved(TimeSpan.MinValue)));
        Assert.True(CaseLoader.Complete(Saved(TimeSpan.FromHours(-1))));
    }
}
