using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>Wave 9 (A6): the sentences of the rules say no more than the rule checks, in one Romanian word for one thing.</summary>
public class WordingRulesWave9Tests
{
    [Theory]
    [InlineData("PERSIST-SERVICE-USERPATH")]
    [InlineData("PERSIST-TASK")]
    [InlineData("PERSIST-RUNKEY-USERPATH")]
    [InlineData("EXEC-USERPATH")]
    [InlineData("LIVE-UNSIGNED-USERPATH")]
    public void A_user_writable_folder_is_not_said_to_be_writable_by_every_user(string rule)
    {
        var text = PlainRuleSentences.Of(new Finding { RuleId = rule, Title = "x: y.exe" })!.Value.Text;
        Assert.DoesNotContain("orice utilizator", text);
        Assert.Contains("în care se poate scrie fără drepturi de administrator", text);
    }

    [Fact]
    public void A_period_whose_ends_print_the_same_is_said_once()
    {
        var a = new DateTimeOffset(2026, 11, 11, 8, 43, 5, TimeSpan.Zero);
        using var _ = CaseClock.Use(TimeZoneInfo.Utc);
        Assert.Equal("la 2026-11-11 08:43 UTC", CaseClock.Between(a, a.AddSeconds(30)));
        Assert.Equal("între 2026-11-11 08:43 UTC și 2026-11-11 08:44 UTC", CaseClock.Between(a, a.AddMinutes(1)));
    }

    /// <summary>No rule writes the two ends of a period by hand: every one goes through CaseClock.Span / Between.</summary>
    [Fact]
    public void No_rule_writes_a_period_by_hand()
    {
        var byHand = new System.Text.RegularExpressions.Regex(@"\{Time\(.*( – | și |până la ).*Time\(|UtcIso\} – ");
        var bad = RuleSources().SelectMany(f => File.ReadLines(f).Where(l => byHand.IsMatch(l)).Select(l => Path.GetFileName(f) + ": " + l.Trim())).ToList();
        Assert.True(bad.Count == 0, string.Join("\n", bad));
    }

    private static IEnumerable<string> RuleSources()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "LogAnalyzer.slnx"))) dir = dir.Parent;
        var core = Path.Combine(dir!.FullName, "LogAnalyzer.Dfir.Core", "Analysis");
        return Directory.GetFiles(core, "Wp1?Rules*.cs").Where(f => !f.Contains("Attribution") && !f.Contains("Timestomp"))
            .Append(Path.Combine(core, "EvtxCompleteness.cs")).Append(Path.Combine(core, "PolicyTimeline.cs"));
    }
}
