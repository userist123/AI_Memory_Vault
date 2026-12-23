using System.IO;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using LogAnalyzer.Core.Models;
using LogAnalyzer.UI.Views;
using Xunit;
using static LogAnalyzer.App.Tests.UiFrameAndSidebarTests;

namespace LogAnalyzer.App.Tests;

/// <summary>A window opens because a row was opened (double click, Enter), never because it was selected: the right click selects too, and the window covered the table's menu.</summary>
public sealed class OpeningRowsTests
{
    private static XElement Table(string view, string items) => Xaml(view).Descendants().Single(e => e.Name.LocalName is "DataGrid" or "ListBox" && Attr(e, "ItemsSource") == "{Binding " + items + "}");

    [Theory]
    [InlineData("Views/AlertsAndRulesView.xaml", "IssuesView", "OpenIssueCommand")]
    [InlineData("Views/DashboardView.xaml", "IssuesView", "OpenIssueCommand")]
    [InlineData("Views/LiveSocView.xaml", "LiveAlerts", "OpenAlertModalCommand")]
    [InlineData("Views/LiveSocView.xaml", "LiveStreamingEvents", "OpenGenericDetailCommand")]
    [InlineData("Views/EventExplorerView.xaml", "Events", "OpenGenericDetailCommand")]
    [InlineData("Views/RegistryForensicsView.xaml", "RegistryArtifacts", "OpenGenericDetailCommand")]
    public void Double_click_and_enter_open_the_row_and_the_page_says_so(string view, string items, string command)
    {
        var bindings = Table(view, items).Elements().Single(e => e.Name.LocalName == "DataGrid.InputBindings").Elements().ToList();
        var mouse = Assert.Single(bindings, b => b.Name.LocalName == "MouseBinding");
        var key = Assert.Single(bindings, b => b.Name.LocalName == "KeyBinding");
        Assert.Equal(("LeftDoubleClick", "Enter"), (Attr(mouse, "MouseAction"), Attr(key, "Key")));
        foreach (var binding in bindings)
        {
            Assert.Equal("{Binding " + command + "}", Attr(binding, "Command"));
            Assert.Equal("{Binding SelectedItem, RelativeSource={RelativeSource AncestorType=DataGrid}}", Attr(binding, "CommandParameter"));
        }
        Assert.Contains(Xaml(view).Descendants(), e => e.Name.LocalName == "TextBlock" && Attr(e, "Text").Contains("Dublu clic sau Enter"));
    }

    [Fact]
    public void Selecting_a_row_opens_no_window()
    {
        var code = File.ReadAllText(Path.Combine(AppSource.Dir(), "ViewModels", "MainViewModel.cs"));
        static string Body(string code, int at)
        {
            int open = code.IndexOf('{', at), depth = 1, i = open + 1;
            for (; depth > 0; i++) depth += code[i] == '{' ? 1 : code[i] == '}' ? -1 : 0;
            return code[open..i];
        }
        var bodies = Regex.Matches(code, @"partial void OnSelected\w+Changed\(").Select(m => Body(code, m.Index)).Append(Body(code, code.IndexOf("public DetectedIssue? SelectedIssue", StringComparison.Ordinal))).ToList();
        Assert.True(bodies.Count > 4);
        Assert.All(bodies, b => Assert.DoesNotMatch(@"ShowDialog|DetailWindow|OpenAlertModal\(|OpenGenericDetail\(|OpenIssue\(", b));
    }

    [Theory]
    [InlineData("Views/AlertsAndRulesView.xaml")]
    [InlineData("Views/DashboardView.xaml")]
    public void The_menu_of_the_alerts_opens_the_alert_too(string view)
    {
        var entry = Assert.Single(Table(view, "IssuesView").Descendants(), e => e.Name.LocalName == "MenuItem");
        Assert.Equal(("Deschide alerta", "{Binding OpenIssueCommand}", "{Binding SelectedIssue}"), (Attr(entry, "Header"), Attr(entry, "Command"), Attr(entry, "CommandParameter")));
    }

    [Fact]
    public void A_stage_of_the_attack_opens_from_the_keyboard_too()
    {
        var stage = Assert.Single(Xaml("Views/AttackStorylineView.xaml").Descendants(), e => Attr(e, "Command").Contains("PivotStorylineStageCommand"));
        Assert.Equal(("Button", "{Binding Title}"), (stage.Name.LocalName, Attr(stage, "AutomationProperties.Name")));
    }

    /// <summary>1366x768 with a case open: a page taller than the window scrolls; its last table was cut, with nothing to scroll.</summary>
    [Theory]
    [InlineData("Views/EventExplorerView.xaml", "LeftPane")]
    [InlineData("Views/RiskAnalysisView.xaml", "PageScroll")]
    public void A_page_with_tables_scrolls_on_a_low_window(string view, string name)
    {
        var scroll = Assert.Single(Xaml(view).Descendants(), e => e.Name.LocalName == "ScrollViewer" && Attr(e, "Name") == name);
        var page = Assert.Single(scroll.Elements());
        Assert.Equal("{Binding ViewportHeight, ElementName=" + name + "}", Attr(page, "Height"));   // a height of its own, or the tables would grow to all their rows
        Assert.True(Attr(page, "MinHeight") != "" || page.Descendants().Any(e => e.Name.LocalName == "Setter" && Attr(e, "Property") == "MinHeight"));
        Assert.Contains("PageWheel.Attach(" + name + ");", File.ReadAllText(Path.Combine(AppSource.Dir(), view.Replace('/', Path.DirectorySeparatorChar) + ".cs")));
    }

    /// <summary>The table keeps the wheel while it has rows to show; at its first or last row, or with all rows in view, the wheel moves the page.</summary>
    [Theory]
    [InlineData(-120, 0, 0, true)]      // all rows in view
    [InlineData(120, 0, 0, true)]
    [InlineData(-120, 0, 40, false)]    // at the first row, down: the table moves
    [InlineData(120, 0, 40, true)]      // at the first row, up: the page moves
    [InlineData(-120, 40, 40, true)]    // at the last row, down: the page moves
    [InlineData(120, 40, 40, false)]
    [InlineData(-120, 39, 40, false)]   // one row left
    public void The_wheel_moves_the_page_only_where_the_table_ends(int delta, double offset, double scrollable, bool page) =>
        Assert.Equal(page, PageWheel.AtItsEnd(delta, offset, scrollable));

    // ---------------------------------------------------------------- the alert window

    [Fact]
    public void The_alert_window_has_no_colour_of_a_good_result()
    {
        var xaml = File.ReadAllText(Path.Combine(AppSource.Dir(), "Views", "AlertDetailWindow.xaml"));
        var code = File.ReadAllText(Path.Combine(AppSource.Dir(), "Views", "AlertDetailWindow.xaml.cs"));
        Assert.DoesNotContain("SuccessBrush", xaml);
        Assert.DoesNotContain("Color.FromRgb", code);
        // what is not known is not shown (tester T9-20): no word stands in its place
        Assert.Contains("Show(MitreBlock, alert.MitreTechniqueId);", code);
        Assert.Contains("cell.Visibility = Visibility.Collapsed", code);
        Assert.True(xaml.IndexOf("Ce s-a întâmplat", StringComparison.Ordinal) is > 0 and var what && xaml.IndexOf("Ce faceți", StringComparison.Ordinal) is var steps && steps > what
            && xaml.IndexOf("x:Name=\"DetailsTextBox\"", StringComparison.Ordinal) > steps);
    }

    [Theory]
    [InlineData("High", "▲ Ridicată", true)]
    [InlineData("critical", "◆ Critică", true)]
    [InlineData("Informational", "○ Informativă", true)]
    [InlineData("", "severitate necunoscută", false)]
    [InlineData(null, "severitate necunoscută", false)]
    [InlineData("Altceva", "Altceva", false)]
    [InlineData("7", "7", false)]
    public void A_severity_is_said_in_words_and_an_unknown_one_is_marked_so(string? severity, string text, bool known) => Assert.Equal((text, known), SeverityTextConverter.Said(severity));

    // ---------------------------------------------------------------- the level of an event

    [Fact]
    public void An_event_without_a_level_says_so_in_the_column()
    {
        Assert.Equal("necunoscut", LiveLevelLabelConverter.Label(null));
        Assert.Equal("necunoscut", LiveLevelLabelConverter.Instance.Convert(null!, typeof(string), null!, System.Globalization.CultureInfo.InvariantCulture));
        // what the page gets for a case that has a timeline and no .evtx file
        var row = LogAnalyzer.UI.ViewModels.AdvancedCaseData.EventRecord(new LogAnalyzer.Dfir.Model.TimelineEvent
        {
            Time = LogAnalyzer.Dfir.Model.Timestamp.FromUtc(new DateTime(2026, 3, 1, 10, 0, 0, DateTimeKind.Utc), "", "test"), Source = "EventLog:Security", EvidenceId = "E1", EventId = "4624", Summary = "autentificare",
        })!;
        Assert.Equal("necunoscut", LiveLevelLabelConverter.Label(row.Level));
        var level = Table("Views/EventExplorerView.xaml", "Events").Descendants().Single(e => e.Name.LocalName == "DataGridTextColumn" && Attr(e, "Header") == "Nivel");
        Assert.Contains(level.Descendants(), e => e.Name.LocalName == "Setter" && Attr(e, "Property") == "ToolTip" && Attr(e, "Value").StartsWith("Nivelul nu este în datele din care s-a citit evenimentul."));
    }

    [Fact]
    public void The_whole_message_is_of_the_selected_event() =>
        Assert.Contains(Xaml("Views/EventExplorerView.xaml").Descendants(), e => e.Name.LocalName == "TextBox" && Attr(e, "Text").StartsWith("{Binding SelectedEvent.Message, Mode=OneWay"));

    // ---------------------------------------------------------------- the timeline

    [Fact]
    public void The_timeline_is_a_list_with_open_copy_notes_and_export()
    {
        var list = Table("Views/IncidentTimelineView.xaml", "TimelineItems");
        Assert.Equal(("ListBox", "Extended"), (list.Name.LocalName, Attr(list, "SelectionMode")));
        Assert.Equal(["Deschide evenimentul", "Copiază evenimentele selectate", "Copiază toate evenimentele din pagină", "Adaugă la notițe", "Exportă cronologia, toate paginile (CSV)"],
            list.Descendants().Where(e => e.Name.LocalName == "MenuItem").Select(e => Attr(e, "Header")));
        Assert.Contains(list.Descendants(), e => e.Name.LocalName == "KeyBinding" && Attr(e, "Key") == "Enter" && Attr(e, "Command") == "{Binding OpenGenericDetailCommand}");
        Assert.Contains(list.Descendants(), e => e.Name.LocalName == "CommandBinding" && Attr(e, "Command") == "ApplicationCommands.Copy");

        // rows leave the page only through the guard of the tables
        var code = File.ReadAllText(Path.Combine(AppSource.Dir(), "Views", "IncidentTimelineView.xaml.cs"));
        foreach (var line in code.Split('\n').Where(l => l.Contains("ClipboardSetter(") || l.Contains("AddTableNote("))) Assert.Contains("TableMenu.Release(Cards, ", line);
        Assert.DoesNotContain("Clipboard.Set", code);
    }

    [Fact]
    public void What_is_copied_from_the_timeline_has_the_header_and_one_line_for_an_event()
    {
        var text = TimelineTable.Text([new TimelineItem { Timestamp = new DateTime(2026, 3, 1, 10, 0, 0, DateTimeKind.Utc), Title = "Jurnal Windows: Security", Source = "EVTX", Category = "EID 4624", Severity = "High", UserOrHost = "LAB-PC", Description = "două\r\nrânduri" }]);
        var lines = text.Split("\r\n");
        Assert.Equal(2, lines.Length);
        Assert.Equal(string.Join('\t', TimelineTable.Columns), lines[0]);
        Assert.Equal("2026-03-01 10:00:00 UTC\tJurnal Windows: Security\tEVTX\tEID 4624\tRidicată\t\tLAB-PC\tdouă rânduri", lines[1]);
    }
}
