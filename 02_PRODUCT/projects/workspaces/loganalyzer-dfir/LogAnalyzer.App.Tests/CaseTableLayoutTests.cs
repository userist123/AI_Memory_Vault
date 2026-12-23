using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using LogAnalyzer.UI.Views;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>Wave 15, T5-6 and T4-10: the tables of the case page show whole rows and whole short columns. The widths are those the testers' windows give a table (at 130 % the page has fewer units).</summary>
public sealed class CaseTableLayoutTests
{
    private const double Normal = 948, Laptop = 822, NormalLarge = 660, LaptopLarge = 563, Maximized = 1376;

    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";

    internal static XDocument Page() => XDocument.Load(Path.Combine(AppSource.Dir(), "Views", "InvestigationView.xaml"));

    internal static XElement Named(XDocument page, string name) => page.Descendants().Single(e => (string?)e.Attribute(X + "Name") == name);

    internal static string? Of(XElement element, string attribute) => element.Attributes().FirstOrDefault(a => a.Name.LocalName == attribute)?.Value;

    private static List<XElement> Columns(XElement grid) => grid.Descendants().Where(e => e.Name.LocalName == "DataGridTextColumn").ToList();

    [Theory]
    [InlineData(Maximized)]
    [InlineData(Normal)]
    [InlineData(Laptop)]
    [InlineData(NormalLarge)]
    [InlineData(LaptopLarge)]
    public void The_sentence_of_a_finding_and_its_state_fit_without_scrolling_sideways(double width)
    {
        var hidden = CaseTableLayout.Hidden(CaseTableLayout.Findings, width);
        var text = CaseTableLayout.TextWidth(CaseTableLayout.Findings, width, hidden);
        Assert.True(text >= CaseTableLayout.TextMinWidth, $"{width}: {text}");
        Assert.True(text + CaseTableLayout.Findings.Except(hidden).Sum(c => c.Width) <= width, $"{width}: scrolls sideways");
        Assert.DoesNotContain(hidden, c => c.Path is "Severity" or "Status");
    }

    [Fact]
    public void The_kind_and_the_time_of_a_finding_are_shown_on_the_normal_window_and_on_a_laptop()
    {
        foreach (var width in new[] { Normal, Laptop })
            Assert.DoesNotContain(CaseTableLayout.Hidden(CaseTableLayout.Findings, width), c => c.Path is "Classification" or "FirstSeenUtc");
        // the technical columns leave first, and the page says so
        Assert.Equal("Coloanele ascunse ca să încapă textul: Verificare, Tehnic: regulă, Tehnic: titlu, Tehnic: detalii. Se văd când tabelul este mai lat.",
            CaseTableLayout.HiddenText(CaseTableLayout.Hidden(CaseTableLayout.Findings, Normal)));
        Assert.Equal("", CaseTableLayout.HiddenText([]));
    }

    [Fact]
    public void A_column_the_rows_are_ordered_by_is_never_hidden()
    {
        var hidden = CaseTableLayout.Hidden(CaseTableLayout.Findings, Normal, ["RuleId"]);
        Assert.DoesNotContain(hidden, c => c.Path == "RuleId");
        Assert.Contains(hidden, c => c.Path == "Verification.State");
    }

    [Theory]
    [InlineData(770, 6)]   // the normal window, 1492x866
    [InlineData(672, 4)]   // 1366x768
    [InlineData(538, 4)]   // 1366x768 with the title bar and the task bar of Windows
    [InlineData(592, 4)]   // the normal window at 130 %
    [InlineData(517, 4)]   // 1366x768 at 130 %
    public void Whole_rows_of_three_lines_are_seen_above_the_sheet(double visible, int atLeast)
    {
        var sections = CaseTableLayout.SectionsHeight(visible);
        var rows = CaseTableLayout.WholeRows(CaseTableLayout.FindingsHeight(sections));
        Assert.True(rows >= atLeast, $"{visible}: {rows}");
        if (visible > CaseTableLayout.MinSections + 30) Assert.True(sections <= visible, "the table and its sheet are on the screen together");
    }

    [Theory]
    [InlineData(Maximized)]
    [InlineData(Normal)]
    [InlineData(Laptop)]
    [InlineData(NormalLarge)]
    public void The_timeline_keeps_the_hour_the_source_and_the_number_whole(double width)
    {
        var hidden = CaseTableLayout.Hidden(CaseTableLayout.Timeline, width);
        Assert.DoesNotContain(hidden, c => c.Path is "Time.Utc" or "Source" or "EventId" or "");
        Assert.True(width - CaseTableLayout.Timeline.Except(hidden).Sum(c => c.Width) >= 200, $"{width}: no room for the summary");
    }

    [Theory]
    [InlineData("FindingsGrid")]
    [InlineData("TimelineGrid")]
    public void The_columns_of_the_page_are_those_of_the_layout(string name)
    {
        var columns = Columns(Named(Page(), name));
        foreach (var column in name == "FindingsGrid" ? CaseTableLayout.Findings : CaseTableLayout.Timeline)
        {
            if (column.Path.Length == 0) continue;
            var drawn = columns.Single(c => Of(c, "SortMemberPath") == column.Path);
            if (name == "FindingsGrid" || column.Path is "Time.Utc" or "EvidenceId") Assert.Equal(column.Width.ToString(CultureInfo.InvariantCulture), Of(drawn, "Width"));
            else Assert.Equal("Auto", Of(drawn, "Width"));   // as wide as what it holds, not a share of the table
        }
    }

    [Fact]
    public void A_sentence_takes_three_lines_at_most_and_the_wheel_moves_by_lines()
    {
        var page = Page();
        var styles = page.Descendants().Where(e => e.Name.LocalName == "Style" && Of(e, "Key") is "ThreeLineTextStyle" or "TwoLineTextStyle").ToDictionary(e => Of(e, "Key")!);
        string Setter(string style, string property) => Of(styles[style].Elements().Single(s => Of(s, "Property") == property), "Value")!;
        Assert.Equal(CaseTableLayout.TextMaxHeight.ToString(CultureInfo.InvariantCulture), Setter("ThreeLineTextStyle", "MaxHeight"));
        Assert.Equal("CharacterEllipsis", Setter("ThreeLineTextStyle", "TextTrimming"));
        Assert.Equal("Wrap", Setter("ThreeLineTextStyle", "TextWrapping"));

        var grids = page.Descendants().Where(e => e.Name.LocalName == "DataGrid"
            && Of(e, "AutomationProperties.Name") is "Constatări" or "Cronologie" or "Constatări de tip secvență" or "Constatări de integritate air-gap" or "Verificări anti-forensics").ToList();
        Assert.Equal(5, grids.Count);
        foreach (var grid in grids)
        {
            var name = Of(grid, "AutomationProperties.Name");
            Assert.True(Of(grid, "VirtualizingPanel.ScrollUnit") == "Pixel", name + ": the wheel jumps over whole rows");
            Assert.True(Of(grid, "CellStyle") == "{StaticResource TipCellStyle}", name + ": a cut text has no tooltip");
            // no column of these tables wraps without a limit
            Assert.DoesNotContain(grid.Descendants(), e => e.Name.LocalName == "Setter" && Of(e, "Property") == "TextWrapping");
            Assert.Contains(Columns(grid), c => Of(c, "ElementStyle") is "{StaticResource ThreeLineTextStyle}" or "{StaticResource TwoLineTextStyle}");
        }
    }

    /// <summary>T5-6: after „Arată dovezile” only its first line was on the screen, the evidence stood below the edge of the sheet.</summary>
    [Fact]
    public void The_part_opened_in_the_sheet_comes_on_the_screen()
    {
        Assert.Equal("FindingSheet_Click", Of(Named(Page(), "FindingSheet"), "ButtonBase.Click"));
        // the click brings the row of the four buttons to the top; the four parts stand directly under it, so nothing may come between
        var card = XDocument.Load(Path.Combine(AppSource.Dir(), "Views", "Controls", "FindingCard.xaml"));
        var row = card.Descendants().Single(e => Of(e, "Command") == "{Binding ShowEvidenceCommand}").Parent!;
        Assert.Equal("WrapPanel", row.Name.LocalName);
        Assert.All(row.Elements(), e => Assert.Equal("Button", e.Name.LocalName));
        Assert.Equal(["IsWhyOpen", "IsEvidenceOpen", "IsVerifyOpen", "IsTodoOpen"],
            row.ElementsAfterSelf().Take(4).Select(e => (Of(e, "Visibility") ?? "").Replace("{Binding ", "").Split(',')[0]));
    }
}
