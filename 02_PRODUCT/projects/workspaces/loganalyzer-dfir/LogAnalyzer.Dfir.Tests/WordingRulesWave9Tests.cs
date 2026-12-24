using LogAnalyzer.Dfir.Analysis;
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
        var text = PlainRuleSentences.Of(new Finding { FindingId = "F-1", Description = "", RuleId = rule, Title = "x: y.exe" })!.Value.Text;
        Assert.DoesNotContain("orice utilizator", text);
        Assert.Contains("în care se poate scrie fără drepturi de administrator", text);
    }

    /// <summary>No rule, contract or plain sentence uses the words this wave removed.</summary>
    [Fact]
    public void No_rule_text_uses_the_removed_words()
    {
        var words = new System.Text.RegularExpressions.Regex("orice utilizator poate scrie|air-gapped|a mediului|de 1 ori|copiile shadow|(stație|stația|postura) Standalone");
        var bad = RuleSources().Append(Path.Combine(Core(), "Analysis", "RuleContracts.cs")).Append(Path.Combine(Core(), "Language", "PlainRuleSentences.cs"))
            .SelectMany(f => File.ReadLines(f).Where(l => !l.TrimStart().StartsWith("//", StringComparison.Ordinal) && words.IsMatch(l)).Select(l => Path.GetFileName(f) + ": " + l.Trim()))
            .ToList();
        Assert.True(bad.Count == 0, string.Join("\n", bad));
    }

    [Fact]
    public void Contracts_and_sentences_have_no_empty_brackets_and_start_every_sentence_with_a_capital()
    {
        var texts = RuleContracts.All.SelectMany(c => new[] { c.Meaning }.Concat(c.Limitations).Concat(c.MissingEvidence).Concat(c.NextSteps))
            .Concat(RuleContracts.All.Select(c => PlainRuleSentences.Of(new Finding { FindingId = "F-1", Description = "", RuleId = c.RuleId, Title = "x" })?.Text ?? ""));
        var bad = new System.Text.RegularExpressions.Regex(@"\(\s*\)|(?<!\b(ex|nr|art|etc|str))\. [a-zăâîșț]");
        var found = texts.Where(t => bad.IsMatch(t)).ToList();
        Assert.True(found.Count == 0, string.Join("\n", found));
    }

    [Theory]
    [InlineData("HOSTS-SECURITY-DOMAIN")]
    [InlineData("HOSTS-REDIRECT")]
    public void A_hosts_entry_is_declared_as_the_observed_configuration_it_is(string rule) =>
        Assert.Equal(SemanticType.Configuration, RuleContracts.For(rule)!.Semantic(new Finding { FindingId = "F-1", Description = "", RuleId = rule, Title = "x" }));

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

    private static string Core()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "LogAnalyzer.slnx"))) dir = dir.Parent;
        return Path.Combine(dir!.FullName, "LogAnalyzer.Dfir.Core");
    }

    private static IEnumerable<string> RuleSources()
    {
        var core = Path.Combine(Core(), "Analysis");
        return Directory.GetFiles(core, "Wp1?Rules*.cs").Where(f => !f.Contains("Attribution") && !f.Contains("Timestomp"))
            .Append(Path.Combine(core, "EvtxCompleteness.cs")).Append(Path.Combine(core, "PolicyTimeline.cs"));
    }
}
