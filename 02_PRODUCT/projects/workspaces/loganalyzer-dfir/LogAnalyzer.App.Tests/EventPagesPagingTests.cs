using System.IO;
using LogAnalyzer.UI.ViewModels;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>The timeline stopped at its first 100 rows: the paging commands existed and no page bound all of them.</summary>
public sealed class EventPagesPagingTests
{
    [Theory]
    [InlineData(0, 100, 1)]
    [InlineData(100, 100, 1)]
    [InlineData(101, 100, 2)]
    [InlineData(250, 100, 3)]
    public void The_page_count_covers_every_row(int total, int size, int pages) => Assert.Equal(pages, GridPaging.TotalPages(total, size));

    [Fact]
    public void A_page_is_never_zero_negative_or_past_the_last()
    {
        Assert.Equal(1, GridPaging.Clamp(0, 3));
        Assert.Equal(1, GridPaging.Clamp(-7, 3));
        Assert.Equal(3, GridPaging.Clamp(9, 3));
        Assert.Equal(1, GridPaging.Clamp(2, 0));
    }

    [Fact]
    public void The_bar_says_which_rows_of_how_many_are_shown()
    {
        Assert.Equal("Rândurile 1-100 din 250", GridPaging.RowsText(1, 100, 250));
        Assert.Equal("Rândurile 201-250 din 250", GridPaging.RowsText(3, 100, 250));
        Assert.Equal(GridPaging.NoRows, GridPaging.RowsText(1, 100, 0));
        Assert.Equal("Rândurile 60.001-60.079 din 60.079", GridPaging.RowsText(601, 100, 60_079));
    }

    [Theory]
    [InlineData("EventExplorerView.xaml", "Evtx")]
    [InlineData("IncidentTimelineView.xaml", "Timeline")]
    [InlineData("RegistryForensicsView.xaml", "Registry")]
    public void Every_paged_page_has_first_previous_next_last_with_names_and_the_row_range(string view, string kind)
    {
        var xaml = File.ReadAllText(Path.Combine(AppSource.Dir(), "Views", view));
        foreach (var (command, name) in new[] { ("First", "Prima pagină"), ("Prev", "Pagina anterioară"), ("Next", "Pagina următoare"), ("Last", "Ultima pagină") })
            Assert.Contains($"AutomationProperties.Name=\"{name}\" ToolTip=\"{name}\" Command=\"{{Binding {command}{kind}PageCommand}}\"", xaml);
        Assert.Contains($"{{Binding {kind}RowsText}}", xaml);
    }

    [Fact]
    public void The_empty_registry_page_offers_the_local_loads()
    {
        var xaml = File.ReadAllText(Path.Combine(AppSource.Dir(), "Views", "RegistryForensicsView.xaml"));
        Assert.Contains("{Binding IsRegistryEmpty", xaml);
        Assert.Contains("{Binding LoadFolderCommand}", xaml);
        Assert.Contains("{Binding LoadFilesCommand}", xaml);
    }
}

/// <summary>Arhipelag and Continent could not load files: the two load buttons were inside the block shown only to the isolated station.</summary>
public sealed class SidebarIntakeTests
{
    [Fact]
    public void Loading_local_files_is_offered_whatever_the_posture_and_the_table_export_once()
    {
        var doc = System.Xml.Linq.XDocument.Load(Path.Combine(AppSource.Dir(), "MainWindow.xaml"));
        foreach (var command in new[] { "{Binding LoadFolderCommand}", "{Binding LoadFilesCommand}", "{Binding ExportCsvCommand}" })
        {
            var button = Assert.Single(doc.Descendants(), e => e.Name.LocalName == "Button" && (string?)e.Attribute("Command") == command);
            Assert.DoesNotContain(button.AncestorsAndSelf(), a => ((string?)a.Attribute("Visibility") ?? "") is var v && (v.Contains("IsAirGappedMode") || v.Contains("IsNetworkMode")));
        }
        Assert.DoesNotContain("Exportă raportul", doc.ToString());
    }
}
