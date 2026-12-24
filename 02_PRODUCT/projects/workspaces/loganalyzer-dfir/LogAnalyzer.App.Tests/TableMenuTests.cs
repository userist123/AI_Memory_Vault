using System.IO;
using LogAnalyzer.UI.Views.Controls;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>The right-click menu of the tables: what it copies, and that rows leave only as the copy guard of the tables allows.</summary>
public sealed class TableMenuTests
{
    [Fact]
    public void Rows_are_tab_separated_with_the_header_and_nothing_breaks_a_line_or_runs_as_a_formula()
    {
        var text = TableText.Rows(["Sursă", "Mesaj"], [["a\tb", "=cmd|' /c calc'!A1"], ["-5", "x\r\ny"], ["x;=1+1", "@SUM(1)"]]);
        Assert.Equal("Sursă\tMesaj\r\na b\t'=cmd|' /c calc'!A1\r\n-5\tx y\r\nx;'=1+1\t'@SUM(1)", text);
    }

    [Theory]
    [InlineData("fără licență", null)]
    [InlineData(null, "jurnalul nu poate fi scris")]
    public void Refused_rows_go_nowhere(string? refusal, string? auditError)
    {
        var delivered = false;
        var said = TableText.Release(6, 3, () => refusal, _ => auditError, () => delivered = true);
        Assert.Equal(refusal ?? auditError, said);
        Assert.False(delivered);
    }

    [Fact]
    public void Allowed_rows_are_audited_before_they_leave()
    {
        var order = new List<string>();
        Assert.Null(TableText.Release(6, 3, () => null, rows => { order.Add("audit " + rows); return null; }, () => order.Add("copy")));
        Assert.Equal(["audit 3", "copy"], order);
    }

    [Fact]
    public void The_menu_is_set_for_every_table_and_releases_text_only_through_the_guard()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "LogAnalyzer.App", "Themes"))) root = root.Parent;
        var app = Path.Combine(root!.FullName, "LogAnalyzer.App");
        Assert.Contains("TableMenu.Register()", File.ReadAllText(Path.Combine(app, "ViewModels", "MainViewModel.TableCopy.cs")));
        var code = File.ReadAllText(Path.Combine(app, "Views", "Controls", "TableMenu.cs"));
        // the only clipboard writes and the only note are inside a Release(…) call
        foreach (var line in code.Split('\n').Where(l => l.Contains("ClipboardSetter(") || l.Contains("AddTableNote(")))
            Assert.Contains("Release(grid,", code[..code.IndexOf(line, StringComparison.Ordinal)].Split("private static").Last() + line);
        Assert.DoesNotContain("Clipboard.Set", code);
    }
}
