using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>Wave 14, T2-11, T2-26, T1-4 and L5: the selected row on every table, the wheel over a table (source scans: no window opens here), a refused press.</summary>
[Collection("CollectAllState")]
public sealed class Wave14TablesTests
{
    /// <summary>The banner of an empty page is not on screen when a page has data: a refused „Colectează tot” also goes to the status bar.</summary>
    [Fact]
    public async System.Threading.Tasks.Task A_refused_collect_all_press_is_said_on_the_status_bar()
    {
        var state = LogAnalyzer.UI.Services.CollectAllState.Instance;
        string? shown = null;
        void Bar(string line) => shown = line;
        var running = state.IsRunning;
        var handler = LogAnalyzer.UI.Services.CollectAllState.Handler;
        state.ActivityRecorded += Bar;
        try
        {
            LogAnalyzer.UI.Services.CollectAllState.Handler = null;
            await LogAnalyzer.UI.Services.CollectAllState.RunAsync();
            Assert.Equal(state.Status, shown);   // whichever refusal applies (licence or no handler), both places say it
            Assert.False(string.IsNullOrEmpty(shown));
        }
        finally
        {
            state.ActivityRecorded -= Bar;
            state.IsRunning = running;
            LogAnalyzer.UI.Services.CollectAllState.Handler = handler;
            state.Clear();
        }
    }

    private static string Source(string relative) => File.ReadAllText(Path.Combine(AppSource.Dir(), relative.Replace('/', Path.DirectorySeparatorChar)));

    /// <summary>The Fluent table style sets RowStyle to its own, so an implicit row style never reaches a table: the theme has to name it on the table.</summary>
    [Fact]
    public void Every_table_gets_the_row_style_of_the_theme()
    {
        var doc = XDocument.Parse(Source("Themes/Components/DataGrids.xaml"));
        var styles = doc.Root!.Elements().Where(e => e.Name.LocalName == "Style").ToList();
        int row = styles.FindIndex(e => (string?)e.Attribute("TargetType") == "DataGridRow");
        int grid = styles.FindIndex(e => (string?)e.Attribute("TargetType") == "DataGrid");
        Assert.InRange(row, 0, grid - 1);   // StaticResource: the row style has to be declared first
        var setter = styles[grid].Elements().Single(e => (string?)e.Attribute("Property") == "RowStyle");
        Assert.Equal("{StaticResource {x:Type DataGridRow}}", (string?)setter.Attribute("Value"));
        var selected = styles[row].Descendants().Single(e => e.Name.LocalName == "Trigger" && (string?)e.Attribute("Property") == "IsSelected");
        // the rail is what tells the selected row apart (the pale fill alone does not): accent against the white of the other rows
        Assert.Contains(selected.Elements(), e => (string?)e.Attribute("Property") == "BorderBrush" && (string?)e.Attribute("Value") == "{StaticResource PrimaryAccentBrush}");
        Assert.True(Contrast(Token("PrimaryAccentColor"), Token("Surface2Color")) >= 3.0);
    }

    [Fact]
    public void The_wheel_over_a_table_is_handled_for_every_table_of_the_application()
    {
        Assert.Contains("TableWheel.Register();", Source("Views/Controls/TableMenu.cs"));
        Assert.Contains("RegisterClassHandler(typeof(DataGrid), UIElement.PreviewMouseWheelEvent", Source("Views/Controls/TableWheel.cs"));
        Assert.Contains("TableMenu.Register()", Source("ViewModels/MainViewModel.TableCopy.cs"));
    }

    [Fact]
    public void Enter_opens_a_related_item_of_the_detail_window()
    {
        Assert.Contains("PreviewKeyDown=\"Related_KeyDown\"", Source("Views/GenericDetailWindow.xaml"));
        Assert.Contains("private void Related_KeyDown(", Source("Views/GenericDetailWindow.xaml.cs"));
    }

    private static string Token(string key) =>
        XDocument.Parse(Source("Themes/Tokens/ColorTokens.xaml")).Root!.Elements().Single(e => e.Attributes().Any(a => a.Name.LocalName == "Key" && a.Value == key)).Value.Trim();

    private static double Contrast(string a, string b)
    {
        static double Light(string hex)
        {
            var rgb = hex.TrimStart('#');
            rgb = rgb[(rgb.Length - 6)..];
            double Channel(int i)
            {
                var c = Convert.ToInt32(rgb.Substring(i, 2), 16) / 255.0;
                return c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
            }
            return 0.2126 * Channel(0) + 0.7152 * Channel(2) + 0.0722 * Channel(4);
        }
        var (x, y) = (Light(a), Light(b));
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }
}
