using System.Linq;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Core.Services;
using LogAnalyzer.Dfir.Analysis;
using Xunit;

namespace LogAnalyzer.App.Tests;

public sealed class AttackNumbersTests
{
    [Theory]
    [InlineData("T1562", "T1685")]
    [InlineData("T1562.001", "T1685")]
    [InlineData("T1562.002", "T1685.001")]
    [InlineData("T1562.004", "T1686")]
    [InlineData("T1070.001", "T1685.005")]
    [InlineData("t1574.002", "T1574.001")]
    public void A_revoked_number_has_the_number_of_today(string old, string today) => Assert.Equal(today, AttackNumbers.Current(old));

    [Fact]
    public void The_page_of_techniques_names_the_number_of_today()
    {
        var cells = new MitreMatrixCoverageEngine().GenerateHeatmap([new DetectedIssue { MitreTechniqueId = "T1070.001 / T1562.004" }]).Columns.SelectMany(c => c.Techniques).ToList();
        Assert.Contains("T1070.001 este azi T1685.005", cells.Single(c => c.TechniqueId == "T1070").TechniqueName);
        Assert.Contains("T1562.004 este azi T1686", cells.Single(c => c.TechniqueId == "T1562.004").TechniqueName);
        Assert.DoesNotContain("retrase", cells.Single(c => c.TechniqueId == "T1110").TechniqueName);
    }
}
