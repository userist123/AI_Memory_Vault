using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;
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
}
