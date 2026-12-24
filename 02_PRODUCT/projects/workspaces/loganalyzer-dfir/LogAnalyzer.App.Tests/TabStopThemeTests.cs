using System.IO;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>Tab does not stop on a list that only shows something, and a table that is only read is one stop (T9-26).</summary>
public class TabStopThemeTests
{
    [Fact]
    public void The_theme_says_it_for_every_page()
    {
        var theme = File.ReadAllText(Path.Combine(DesignSweepTests.AppDir(), "Themes/Components/DataGrids.xaml")).Replace("\r\n", "\n");
        Assert.Contains("<Style TargetType=\"ItemsControl\">\n        <Setter Property=\"Focusable\" Value=\"False\"/>", theme);
        Assert.Contains("<Trigger Property=\"IsReadOnly\" Value=\"True\"><Setter Property=\"KeyboardNavigation.TabNavigation\" Value=\"Once\"/></Trigger>", theme);
    }
}
