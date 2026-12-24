using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.UI.ViewModels;
using LogAnalyzer.UI.Views;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>Wave 19, the page of a case: what the testers T10, T11 and T12 could not reach, read or understand on it. The page itself opens only on Windows, so its source is read.</summary>
public sealed class CasePageWave19Tests
{
    private static readonly XDocument Page = CaseTableLayoutTests.Page();

    private static string? Of(XElement element, string attribute) => CaseTableLayoutTests.Of(element, attribute);

    private static string Source(params string[] path) => File.ReadAllText(Path.Combine([AppSource.Dir(), .. path]));

    /// <summary>The page of the list at the left with this title.</summary>
    private static XElement Section(string title) => Page.Descendants().Single(e => e.Name.LocalName == "TabItem" && Of(e, "Header") == title);

    // ---- T12-5

    /// <summary>„Vezi constatările” scrolled the page down and left the keyboard on the button: Tab went back up, Down and Enter pressed „Investigație nouă”.</summary>
    [Fact]
    public void The_way_to_the_findings_takes_the_keyboard_to_the_first_row()
    {
        var button = Page.Descendants().Single(e => Of(e, "AutomationProperties.AutomationId") == "InvestigationShowFindings");
        Assert.Equal("OnShowResults", Of(button, "Click"));
        Assert.Matches(@"void OnShowResults\([^)]*\)\s*\{[^}]*BringIntoView\(\);[^}]*FocusFirstFinding\(\);", Source("Views", "InvestigationView.xaml.cs"));

        var focus = Regex.Match(Source("Views", "InvestigationView.Tables.cs"), @"private void FocusFirstFinding\(\).*?\n        \}\);", RegexOptions.Singleline).Value;
        Assert.Contains("DispatcherPriority.ContextIdle", focus);          // after the command has selected the section and the page has drawn it
        Assert.Contains("FindingsGrid.Items[0]", focus);
        Assert.Contains("FindingsGrid.SelectedItem = first", focus);       // Enter opens the sheet of the chosen row
        Assert.Contains("cell.Focus();", focus);
        Assert.True(focus.IndexOf("UpdateLayout", StringComparison.Ordinal) < focus.IndexOf("GetCellContent", StringComparison.Ordinal), "the row has no cell before it is drawn");
        Assert.Equal("Findings_KeyDown", Of(CaseTableLayoutTests.Named(Page, "FindingsGrid"), "PreviewKeyDown"));
    }

    // ---- T10-17

    private static double Luminance((double R, double G, double B) c)
    {
        static double Linear(double v) => v / 255 is var x && x <= 0.04045 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4);
        return 0.2126 * Linear(c.R) + 0.7152 * Linear(c.G) + 0.0722 * Linear(c.B);
    }

    /// <summary>The contrast of a colour of the theme, laid with this opacity over the white of the page, against that white.</summary>
    private static double OnWhite(string colorKey, double opacity)
    {
        var hex = Regex.Match(Source("Themes", "Tokens", "ColorTokens.xaml"), $"<Color x:Key=\"{colorKey}\">#([0-9A-Fa-f]{{6}})</Color>").Groups[1].Value;
        double Part(int at) => 255 * (1 - opacity) + opacity * int.Parse(hex.AsSpan(at, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        return 1.05 / (Luminance((Part(0), Part(2), Part(4))) + 0.05);
    }

    /// <summary>A day with records and an empty one were 1.12 to 1 apart (measured on the picture): the map could not be read.</summary>
    [Fact]
    public void A_day_with_records_is_clearly_darker_than_an_empty_one_and_has_a_sign()
    {
        var day = Page.Descendants().Single(e => e.Name.LocalName == "Style" && e.Attributes().Any(a => a.Value == "CoverageDayStyle"));
        Assert.Equal("{StaticResource Surface2Brush}", Of(day.Elements().Single(e => Of(e, "Property") == "Background"), "Value"));   // white, outlined by the border
        var levels = day.Descendants().Where(e => e.Name.LocalName == "DataTrigger" && Of(e, "Binding") == "{Binding Level}").ToDictionary(e => Of(e, "Value")!,
            e => e.Descendants().SingleOrDefault(b => b.Name.LocalName == "SolidColorBrush") is { } brush ? double.Parse(Of(brush, "Opacity")!, CultureInfo.InvariantCulture) : 1);
        Assert.Equal(["1", "2", "3", "4"], levels.Keys.Order());
        Assert.All(levels, l => Assert.True(OnWhite("EvidenceAccentColor", l.Value) >= 3, $"level {l.Key}: {OnWhite("EvidenceAccentColor", l.Value):0.00}:1"));
        Assert.Equal(levels.Values.Order(), levels.OrderBy(l => l.Key).Select(l => l.Value));      // more records, darker

        Assert.Equal(["", "•", "•", "?"], new[] { new CoverageCell("", 0, false), new CoverageCell("", 1, false), new CoverageCell("", 4, false), new CoverageCell("", 0, true) }.Select(c => c.Mark));
        var map = Section("Acoperire în timp");
        Assert.Contains(map.Descendants(), e => Of(e, "Text") == "{Binding Mark}");
        Assert.Contains(map.Descendants(), e => Of(e, "Text") == "{Binding CoverageGapTitle}");
    }

    /// <summary>„USN”, „MountPoints2”, „RunKey”: every source a parser writes has a name, so a new one cannot reach the page as an id.</summary>
    [Fact]
    public void Every_source_a_parser_writes_into_the_timeline_has_a_name()
    {
        var root = Path.GetDirectoryName(AppSource.Dir().TrimEnd(Path.DirectorySeparatorChar))!;
        var ids = new[] { "LogAnalyzer.Dfir.Core", "LogAnalyzer.Dfir.Windows" }.SelectMany(p => Directory.EnumerateFiles(Path.Combine(root, p), "*.cs", SearchOption.AllDirectories))
            .Where(f => !Regex.IsMatch(f, @"[\\/](obj|bin)[\\/]")).Select(File.ReadAllText).Where(t => t.Contains("TimelineEvent", StringComparison.Ordinal))
            .SelectMany(t => Regex.Matches(t, "\\bSource = \"([^\"\n]+)\"|const string EventSource = \"([^\"\n]+)\"").Select(m => m.Groups[1].Value + m.Groups[2].Value))
            .Where(id => !id.EndsWith(':')).Distinct().ToList();
        Assert.True(ids.Count > 30, "the scan found only " + ids.Count);
        Assert.Empty(ids.Where(id => TimelineSourceNames.Of(id) == id));
    }

    // ---- T11-21

    /// <summary>„Cu” had 40 px on the graph („S…”, „U…”): the page did not say with whom the link is.</summary>
    [Fact]
    public void The_graph_says_with_whom_each_link_is()
    {
        var links = Page.Descendants().Single(e => Of(e, "AutomationProperties.Name") == "Legăturile entității alese");
        Assert.Equal("Auto", Of(links, "HorizontalScrollBarVisibility"));      // the columns that do not fit are reached sideways, none is squeezed
        var with = links.Descendants().Single(e => Of(e, "Header") == "Cu");
        Assert.True(double.Parse(Of(with, "MinWidth")!, CultureInfo.InvariantCulture) >= 200);
        Assert.Equal("{StaticResource OneLineCellTextStyle}", Of(with, "ElementStyle"));     // a longer name ends in „…” and is whole in the tooltip
    }

    // ---- T11-26

    /// <summary>Three tables of the case stood empty without a word, two of them above an empty grey box.</summary>
    [Theory]
    [InlineData("Colectări", "Fișele colectării", "{Binding AcquisitionRuns}", "{Binding AcquisitionRuns.Count}")]
    [InlineData("Secvențe", "Constatări de tip secvență", "{Binding SequenceFindings}", "{Binding SequenceFindings.Count}")]
    [InlineData("Executabile", "Executabilele dintre probe", "{Binding PeRows}", "{Binding PeRows.Count}")]
    public void An_empty_table_of_the_case_says_what_is_missing(string section, string table, string items, string count)
    {
        var grid = Section(section).Descendants().Single(e => e.Name.LocalName == "DataGrid" && Of(e, "AutomationProperties.Name") == table);
        Assert.Equal(items, Of(grid, "ItemsSource"));
        var hint = grid.Parent!.Elements().Single(e => Of(e, "Style") == "{StaticResource EmptyTableHintStyle}");
        Assert.Equal("Grid", grid.Parent!.Name.LocalName);                    // laid over the table, not beside it
        Assert.Equal(Of(grid, "Grid.Row"), Of(hint, "Grid.Row"));
        Assert.Equal(count, Of(hint, "Tag"));
        Assert.True(Of(hint, "Text")!.Length > 40, "the sentence says what the table shows and when");
    }

    [Theory]
    [InlineData("Secvențe", "Pașii secvențelor", "{Binding SequenceFindings.Count}")]
    [InlineData("Executabile", "Fișa executabilului ales", "{Binding PeRows.Count}")]
    public void The_box_under_an_empty_table_is_not_shown(string section, string box, string count)
    {
        var element = Section(section).Descendants().Single(e => Of(e, "AutomationProperties.Name") == box);
        Assert.Contains(element.AncestorsAndSelf().Take(2).SelectMany(e => e.Elements().Where(c => c.Name.LocalName.EndsWith(".Style", StringComparison.Ordinal))).SelectMany(e => e.Descendants()),
            e => e.Name.LocalName == "DataTrigger" && Of(e, "Binding") == count && Of(e, "Value") == "0" && Of(e.Elements().Single(), "Value") == "Collapsed");
    }

    // ---- T11-25

    /// <summary>The names, the paths and the SIDs of the two tables were cut in the middle of a letter. A cell takes two lines, ends in „…” and has its whole text in the tooltip.</summary>
    [Theory]
    [InlineData("Identități", "Identitățile din caz", "Cont", "Nume în timp", "SID")]
    [InlineData("Activitatea utilizatorului", "Activitatea utilizatorului", "Relevanță", "Sursă", "Cale", "Ora", "Ce înseamnă ora", "Utilizator / SID", "Detalii")]
    public void A_long_text_takes_two_lines_and_is_whole_in_its_tooltip(string section, string table, params string[] columns)
    {
        var grid = Section(section).Descendants().Single(e => e.Name.LocalName == "DataGrid" && Of(e, "AutomationProperties.Name") == table);
        Assert.Equal("Auto", Of(grid, "HorizontalScrollBarVisibility"));
        foreach (var header in columns)
        {
            var column = grid.Descendants().Single(e => Of(e, "Header") == header);
            Assert.Equal("{StaticResource TwoLineCellTextStyle}", Of(column, "ElementStyle"));
            Assert.True(double.Parse(Of(column, "MinWidth")!, CultureInfo.InvariantCulture) >= 110, header);
        }
    }

    // ---- T14, row 25

    /// <summary>„EXEC-FROM-REMOVABLE”, „transcrierea PowerShe”: nine columns had no style, so the text ended in the middle of a letter. The rows have three lines already.</summary>
    [Fact]
    public void No_cell_of_the_air_gap_table_is_cut_in_the_middle_of_a_letter()
    {
        var grid = Section("Integritate air-gap").Descendants().Single(e => e.Name.LocalName == "DataGrid");
        Assert.Equal("{StaticResource TipCellStyle}", Of(grid, "CellStyle"));      // the whole text is in the tooltip of the cell
        var columns = grid.Descendants().Where(e => e.Name.LocalName == "DataGridTextColumn").ToList();
        Assert.Equal(15, columns.Count);
        Assert.All(columns, c => Assert.Equal(Of(c, "Header") == "Severitate" ? "{StaticResource SeverityCellStyle}" : "{StaticResource ThreeLineTextStyle}", Of(c, "ElementStyle")));
    }

    // ---- T14-5

    /// <summary>The map left out four of the 71 events of the case and said „0” for a source that has two: both numbers come from the class that counts all of them.</summary>
    [Fact]
    public void The_map_of_the_coverage_says_every_event_and_has_room_for_it()
    {
        var code = Source("ViewModels", "InvestigationViewModel.Coverage.cs");
        Assert.Contains("c.EventsLine(_result.Timeline.Count, MaxCoverageSources)", code);
        Assert.Contains("c.Rows.Take(MaxCoverageSources)", code);
        Assert.Contains("c.TotalText(r), cells)", code);
        var number = Section("Acoperire în timp").Descendants().Single(e => Of(e, "Text") == "{Binding Totals}");
        Assert.True(double.Parse(Of(number, "Width")!, CultureInfo.InvariantCulture) >= 180, "„0 în perioadă, 2 în afara ei” needs about 160");
        Assert.Equal(("CharacterEllipsis", "{Binding Totals}"), (Of(number, "TextTrimming"), Of(number, "ToolTip")));
    }

    // ---- T12-15

    /// <summary>At 1366x768 and 125 % the line of the result lost its end (the state of the case) and the sheet of a finding had 200 units of the page: its title and one row.</summary>
    [Fact]
    public void On_a_low_window_the_result_line_wraps_and_the_sheet_of_a_finding_has_room()
    {
        Assert.Equal("Wrap", Of(Section("Lanțul incidentului").Descendants().Single(e => Of(e, "Text") == "{Binding Summary}"), "TextWrapping"));

        var code = Source("Views", "InvestigationView.Tables.cs");
        double Number(string name) => double.Parse(Regex.Match(code, $@"\b{name} = (\d+)[,;]").Groups[1].Value, CultureInfo.InvariantCulture);
        bool Low(double visible) => CaseTableLayout.SectionsHeight(visible) - visible > Number("LowWindow");
        Assert.True(Low(436), "1366x768 at 125 %");
        Assert.All(new double[] { 770, 672, 538 }, visible => Assert.False(Low(visible), $"{visible}: the table and the sheet are seen together there"));
        Assert.InRange(Number("LowWindowSheet"), 300, 436 - 28);      // more of the sheet than before, and all of it on the screen at once
        Assert.Contains("SheetRow.MinHeight = low ? LowWindowSheet : 120;", code);
        Assert.Contains("CaseTableLayout.MinFindings + LowWindowSheet + SectionsEdge", code);      // the table keeps its rows
        var rows = CaseTableLayoutTests.Named(Page, "FindingsGrid").Ancestors().First(e => e.Name.LocalName == "Grid").Descendants().Where(e => e.Name.LocalName == "RowDefinition").Take(3).ToList();
        Assert.Equal("SheetRow", Of(rows[2], "Name"));
        Assert.Equal(CaseTableLayout.MinFindings, double.Parse(Of(rows[0], "MinHeight")!, CultureInfo.InvariantCulture));
    }

    // ---- T10-28

    /// <summary>The first sentence of the page said „le parsează … corelează”: words of a programmer, at „Simplu” too.</summary>
    [Fact]
    public void The_page_has_no_word_of_a_programmer()
    {
        var texts = Page.Descendants().SelectMany(e => e.Attributes()).Where(a => a.Name.LocalName is "Text" or "Content" or "Header" or "ToolTip" or "AutomationProperties.Name" or "AutomationProperties.HelpText"
            && !a.Value.StartsWith('{')).Select(a => a.Value).ToList();
        Assert.True(texts.Count > 100, "the scan found only " + texts.Count);
        Assert.Empty(texts.Where(t => Regex.IsMatch(t, @"\bparse|\bcorelea|timeline\.csv", RegexOptions.IgnoreCase)));
        Assert.Contains(texts, t => t.StartsWith("Adună probele (de pe stație sau din fișiere), le citește, le așază în ordinea timpului", StringComparison.Ordinal));
    }

    // ---- T11-29

    /// <summary>„EventLog:Security”, „Artifact:AnyDeskConnectionTrace” in the timeline and in its filter: a page shows the name, the events and the saved views keep the id.</summary>
    [Fact]
    public void The_timeline_names_its_sources_in_words()
    {
        const string name = "{Binding Converter={x:Static local:TimelineSourceConverter.Instance}}";
        var column = CaseTableLayoutTests.Named(Page, "TimelineGrid").Descendants().Single(e => Of(e, "Header") == "Sursă");
        Assert.Equal("{Binding Source, Converter={x:Static local:TimelineSourceConverter.Instance}}", Of(column, "Binding"));
        var filter = Page.Descendants().Single(e => Of(e, "AutomationProperties.Name") == "Sursa evenimentelor");
        Assert.Equal("{Binding SelectedTimelineSource}", Of(filter, "SelectedItem"));                                  // the chosen value stays the id
        Assert.Equal(name, Of(filter.Descendants().Single(e => e.Name.LocalName == "TextBlock"), "Text"));
        Assert.Equal(name, Of(filter.Descendants().Single(e => Of(e, "Property") == "AutomationProperties.Name"), "Value"));       // what a screen reader says for a line of the list
        // no other column or list of the page shows the id of a source
        Assert.DoesNotContain(Page.Descendants().SelectMany(e => e.Attributes()), a => a.Name.LocalName is "Binding" or "Text" && a.Value == "{Binding Source}" && a.Parent!.Ancestors().All(p => Of(p, "ItemsSource") != "{Binding CoverageRows}"));
    }

    // ---- T10-30

    /// <summary>„1 fișiere de importat”, „1 eșuate”, „100 reguli”: a number stands before a noun only through RoText, which knows „un fișier”, „2 fișiere”, „20 de fișiere”.</summary>
    [Fact]
    public void A_number_on_the_page_has_its_noun_in_the_right_form()
    {
        Assert.Empty(Page.Descendants().SelectMany(e => e.Attributes()).Where(a => Regex.IsMatch(a.Value, @"StringFormat='?(\{\})?\{0[^}]*\} \p{Ll}")).Select(a => a.Value));
        string[] mine = ["InvestigationCasePage", "InvestigationViewModel.CaseState", "InvestigationViewModel.Coverage", "InvestigationViewModel.Executables", "InvestigationViewModel.Identities",
            "InvestigationViewModel.Memory", "InvestigationViewModel.Page", "InvestigationViewModel.Reports", "InvestigationViewModel.RuleLab", "InvestigationViewModel.Runs",
            "InvestigationViewModel.StationScope", "InvestigationViewModel.Timeline"];
        var bare = mine.SelectMany(f => Regex.Matches(Source("ViewModels", f + ".cs"), @"\{[^{}""]*\b(Count|Logons|FailedLogons|DuplicatesDropped|Sum\(\)|FileCount|Size:N0|Total:N0|n:N0)\b[^{}""]*\} (?!\w+=)\p{Ll}{3,}")
            .Select(m => f + ": " + m.Value)).Where(t => !t.Contains(" is {", StringComparison.Ordinal) && !t.Contains("{ Count:", StringComparison.Ordinal)).ToList();
        Assert.Empty(bare);
    }
}
