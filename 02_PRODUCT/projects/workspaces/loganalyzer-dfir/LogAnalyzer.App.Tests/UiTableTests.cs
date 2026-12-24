using System.Globalization;
using System.Xml.Linq;
using Xunit;
using static LogAnalyzer.App.Tests.UiFrameAndSidebarTests;

namespace LogAnalyzer.App.Tests;

/// <summary>Appearance findings 5, 6, 7, 15 (column) and 18 (2026-12-22): tables. Source scans.</summary>
public sealed class UiTableTests
{
    [Fact]
    public void Table_cells_have_a_template_that_honours_the_theme_setters()
    {
        var style = Xaml("Themes/Components/DataGrids.xaml").Descendants().Single(e => e.Name.LocalName == "Style" && Attr(e, "TargetType") == "DataGridCell");
        var template = style.Descendants().Single(e => e.Name.LocalName == "ControlTemplate");
        var border = template.Elements().Single(e => e.Name.LocalName == "Border");
        foreach (var property in new[] { "Background", "BorderBrush", "BorderThickness", "Padding" })
            Assert.Equal("{TemplateBinding " + property + "}", Attr(border, property));
        Assert.Equal("{TemplateBinding VerticalContentAlignment}", Attr(border.Elements().Single(), "VerticalAlignment"));
    }

    [Fact]
    public void The_transfer_table_has_its_own_heading_and_the_medium_line_hides_without_a_medium()
    {
        var doc = Xaml("Views/TransferRegisterView.xaml");
        var all = doc.Descendants().ToList();
        var heading = all.FindIndex(e => Attr(e, "Text") == "Transferurile înregistrate");
        var table = all.FindIndex(e => e.Name.LocalName == "DataGrid" && Attr(e, "ItemsSource") == "{Binding Transfers}");
        Assert.InRange(heading, 0, table - 1);
        var line = all.Single(e => e.Name.LocalName == "TextBlock" && e.Elements().Any(r => Attr(r, "Text") == " · S/N "));
        Assert.Contains(line.Descendants(), e => e.Name.LocalName == "DataTrigger" && Attr(e, "Binding") == "{Binding MediumType}" && Attr(e, "Value") == "");
    }

    private static XElement Column(string view, string header) =>
        Xaml(view).Descendants().Single(e => e.Name.LocalName.StartsWith("DataGrid", StringComparison.Ordinal) && e.Name.LocalName.EndsWith("Column", StringComparison.Ordinal) && Attr(e, "Header") == header);
    private static double Min(XElement column) => double.Parse(Attr(column, "MinWidth"), CultureInfo.InvariantCulture);

    [Fact]
    public void The_role_column_has_room_for_administrator()
    {
        var rol = Xaml("Views/AuthView.xaml").Descendants().Single(e => Attr(e, "Header") == "Rol");
        Assert.True(Min(rol) >= 120);
    }

    [Fact]
    public void The_threat_queue_columns_fit_the_card_at_the_usual_window_size()
    {
        string[] headers = { "Severitate", "Ce s-a întâmplat", "Procedură și acțiune", "Tip alertă", "Tehnică" };
        Assert.True(headers.Sum(h => Min(Column("Views/DashboardView.xaml", h))) <= 640);
    }

    [Fact]
    public void The_suspect_connections_header_is_short_enough_to_be_read() =>
        Assert.True(Min(Column("Edition/Unclassified/ProcessContainmentView.xaml", "Conexiuni externe")) <= 130);
}
