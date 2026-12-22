using System;
using System.IO;
using System.Linq;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Core.Services;
using LogAnalyzer.UI.ViewModels;
using Xunit;

namespace LogAnalyzer.App.Tests;

public sealed class MitreMatrixTests
{
    private static DetectedIssue I(string mitre) => new() { Title = mitre, MitreTechniqueId = mitre };

    private static MitreTechniqueCell Cell(MitreMatrixHeatmap m, string id) => m.Columns.SelectMany(c => c.Techniques).Single(t => t.TechniqueId == id);

    [Fact]
    public void Real_detections_mark_their_technique_and_none_is_dropped()
    {
        var m = new MitreMatrixCoverageEngine().GenerateHeatmap([I("T1059.001"), I("T1078"), I("T1140")]);
        Assert.Equal(1, Cell(m, "T1059").DetectedCount);
        Assert.Equal(1, Cell(m, "T1078").DetectedCount);
        Assert.Equal(0, Cell(m, "T1078.002").DetectedCount);
        Assert.Equal(1, Cell(m, "T1140").DetectedCount);
        Assert.Equal(3, m.TotalObservedTechniques);
    }

    [Fact]
    public void Coverage_is_only_what_the_loaded_rules_contain()
    {
        var none = new MitreMatrixCoverageEngine().GenerateHeatmap([]);
        Assert.Null(none.OverallVisibilityCoverage);
        Assert.All(none.Columns.SelectMany(c => c.Techniques), t => Assert.Null(t.IsCoveredByRules));

        var one = new MitreMatrixCoverageEngine().GenerateHeatmap([], ["T1059.001"]);
        Assert.Equal(1, one.CoveredTechniques);
        Assert.True(Cell(one, "T1059").IsCoveredByRules);
        Assert.False(Cell(one, "T1190").IsCoveredByRules);
    }

    [Fact]
    public void Catalog_is_read_from_the_shipped_rules_and_a_missing_folder_gives_no_percentage()
    {
        var shipped = Path.Combine(AppContext.BaseDirectory, "Rules");
        var catalog = RuleCatalogCoverage.Read([shipped], []);
        Assert.NotNull(catalog);
        Assert.True(catalog.Rules > 0);
        Assert.Null(RuleCatalogCoverage.Read([Path.Combine(shipped, "absent")], ["T1110"]));
        Assert.DoesNotContain("%", RuleCatalogCoverage.Describe(null, new MitreMatrixHeatmap()));
    }
}
