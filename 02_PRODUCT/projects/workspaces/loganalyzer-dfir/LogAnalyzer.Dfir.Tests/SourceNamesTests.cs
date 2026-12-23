using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Windows.Investigation;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>The reader sees what a source is, not the name of the class that read it (customer run on Windows, 2026-12-22).</summary>
public sealed class SourceNamesTests
{
    [Fact]
    public void Every_collector_and_every_parser_of_the_pipeline_has_a_name_for_the_reader()
    {
        var ids = InvestigationPipeline.AllCollectors.Select(c => c.Name)
            .Concat(LogAnalyzer.Dfir.Windows.Parsers.WindowsParsers.Registry.Descriptors.Select(d => d.ParserId)).Distinct(StringComparer.Ordinal).ToList();
        Assert.True(ids.Count > 40, $"doar {ids.Count} surse: lista pipeline-ului nu a fost citită");
        var missing = ids.Where(id => !SourceNames.Knows(id)).ToList();
        Assert.True(missing.Count == 0, "Surse fără nume în SourceNames: " + string.Join(", ", missing));
        foreach (var id in ids)
        {
            Assert.DoesNotContain("Collector", SourceNames.Of(id), StringComparison.Ordinal);
            Assert.DoesNotContain("Parser", SourceNames.Of(id), StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("$MFT", "$MFT")]                       // an artifact name in a gap, not an id
    [InlineData("ViitorulColector", "ViitorulColector")]   // a case written by a newer version
    [InlineData(null, "")]
    public void An_unknown_id_is_shown_as_it_is(string? id, string expected)
    {
        Assert.Equal(expected, SourceNames.Of(id));
        Assert.Equal(expected, SourceNames.Title(id));
        Assert.Equal(expected, SourceNames.WithId(id));
    }

    [Fact]
    public void The_part_for_specialists_keeps_the_id_of_the_case_files()
    {
        Assert.Equal("Jurnalele Windows [EventLogCollector]", SourceNames.WithId("EventLogCollector"));
        Assert.Equal("jurnalele Windows", SourceNames.Of("EventLogCollector"));
        Assert.StartsWith("Evenimente inventate pentru demonstrație · cititor de probă", SourceNames.WithId("DemoSyntheticEventParser"));   // tester P3-21
    }
}
