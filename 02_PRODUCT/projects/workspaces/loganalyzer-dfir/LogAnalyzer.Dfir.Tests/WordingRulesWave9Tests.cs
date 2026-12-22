using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;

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
}
