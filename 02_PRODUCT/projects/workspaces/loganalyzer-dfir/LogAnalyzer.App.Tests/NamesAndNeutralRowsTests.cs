using System.IO;
using System.Linq;
using System.Xml.Linq;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.Language;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>Wave 9, A2 finding 9: class names, the colour of a row without severity, the empty tables of a case without .evtx.</summary>
public sealed class NamesAndNeutralRowsTests
{
    [Fact]
    public void A_row_without_a_severity_is_not_painted_as_in_order()
    {
        foreach (var severity in new[] { null, "", "nestabilită", "Informativ" })
            Assert.Equal("#61676E", new TimelineItem { Severity = severity }.SeverityColor);
        Assert.Equal("#A3201C", new TimelineItem { Severity = "Critical" }.SeverityColor);
    }

    [Fact]
    public void The_collector_column_shows_the_romanian_name()
    {
        var row = new AcquisitionCollectorRow("LiveStateCollector", "1", "colectată", 1, "ab", "");
        Assert.Equal(SourceNames.Title("LiveStateCollector"), row.GetType().GetProperty("Title")!.GetValue(row));
        Assert.Contains("Binding=\"{Binding Title", View("InvestigationView.xaml"));
    }

    [Fact]
    public void The_empty_tables_of_local_accounts_follow_the_case()
    {
        var view = View("KerberosAndLateralMovementView.xaml");
        Assert.DoesNotContain("Tabelul se completează din analiza evenimentelor încărcate", view);
        Assert.Contains("{Binding StandaloneTableHint}", view);
    }

    /// <summary>A screen reader says the name of a table; without one, only that it is a table (docs/utilizare/DECLARATIE_DE_ACCESIBILITATE.md).</summary>
    [Fact]
    public void Every_table_and_list_has_a_name_for_a_screen_reader()
    {
        var unnamed = Directory.EnumerateFiles(AppFolder(), "*.xaml", SearchOption.AllDirectories)
            .Where(f => !Path.GetRelativePath(AppFolder(), f).Split(Path.DirectorySeparatorChar).Any(part => part is "bin" or "obj"))
            .SelectMany(f => XDocument.Load(f).Descendants()
                .Where(e => e.Name.LocalName is "DataGrid" or "ListView" or "ListBox" or "TreeView")
                .Where(e => !e.Attributes().Any(a => a.Name.LocalName is "AutomationProperties.Name" or "AutomationProperties.LabeledBy"))
                .Select(e => $"{Path.GetFileName(f)}: {e.Name.LocalName} {e.Attribute("ItemsSource")?.Value}"));
        Assert.Empty(unnamed);
    }

    private static string View(string name) => File.ReadAllText(Path.Combine(AppFolder(), "Views", name));

    private static string AppFolder()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "LogAnalyzer.App", "MainWindow.xaml"))) dir = dir.Parent;
        return Path.Combine(dir!.FullName, "LogAnalyzer.App");
    }
}
