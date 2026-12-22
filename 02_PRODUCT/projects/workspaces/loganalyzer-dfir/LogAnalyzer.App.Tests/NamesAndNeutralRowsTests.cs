using System.IO;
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

    private static string View(string name)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "LogAnalyzer.App", "MainWindow.xaml"))) dir = dir.Parent;
        return File.ReadAllText(Path.Combine(dir!.FullName, "LogAnalyzer.App", "Views", name));
    }
}
