using System.IO;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>Tester T6-11: in a table that can be written the double click edits the cell; the sheet of the row opens only in tables that cannot be edited.</summary>
public sealed class RowSheetOnlyOnReadOnlyTablesTests
{
    private static string App([CallerFilePath] string me = "") => Path.Combine(Path.GetDirectoryName(me)!, "..", "LogAnalyzer.App");

    [Fact]
    public void The_handler_leaves_every_writable_table_alone_before_it_takes_the_click()
    {
        var code = File.ReadAllText(Path.Combine(App(), "App.xaml.cs"));
        var handler = code[code.IndexOf("void OnGridRowDoubleClick", StringComparison.Ordinal)..];
        int guard = handler.IndexOf("if (!grid.IsReadOnly) return;", StringComparison.Ordinal);
        Assert.InRange(guard, 0, handler.IndexOf("e.Handled = true;", StringComparison.Ordinal));
    }

    /// <summary>What the guard reads is the grid of the XAML: a table is writable unless it says IsReadOnly="True". The list is the tables a person types in.</summary>
    [Fact]
    public void Only_the_tables_a_person_types_in_are_writable()
    {
        var writable = Directory.EnumerateFiles(Path.Combine(App(), "Views"), "*.xaml", SearchOption.AllDirectories)
            .SelectMany(f => XDocument.Load(f).Descendants().Where(e => e.Name.LocalName == "DataGrid" && (string?)e.Attribute("IsReadOnly") != "True")
                .Select(_ => Path.GetFileName(f)))
            .Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(["MediaCenterView.xaml", "MediaCenterView.xaml", "ProcedureProfileView.xaml", "RegisterView.xaml", "StationControlView.xaml"], writable);
    }
}
