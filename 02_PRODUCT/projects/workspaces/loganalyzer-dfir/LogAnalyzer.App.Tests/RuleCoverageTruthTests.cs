using LogAnalyzer.Core.Services.Details;
using LogAnalyzer.UI.ViewModels;
using Xunit;

namespace LogAnalyzer.App.Tests;

public sealed class RuleCoverageTruthTests
{
    [Fact]
    public void A_technique_only_an_always_undetermined_check_names_is_not_counted_as_covered()
    {
        Assert.DoesNotContain("T1564.004", RuleCatalogCoverage.Markable);
        Assert.Equal(LogAnalyzer.Dfir.Analysis.InvestigationTechniques.All.Count - 1, RuleCatalogCoverage.Markable.Count);
    }

    [Theory]
    [InlineData("T1056")]
    [InlineData("T1056.001")]
    [InlineData("T1552")]
    [InlineData("T1552.001")]
    [InlineData("T1552.006")]
    public void The_techniques_of_the_shipped_rules_have_their_own_description(string id)
    {
        var text = ItemMeaning.Technique(id);
        Assert.DoesNotContain("nu are încă o descriere", text);
        Assert.DoesNotContain("(o variantă a ei)", text);
    }
}
