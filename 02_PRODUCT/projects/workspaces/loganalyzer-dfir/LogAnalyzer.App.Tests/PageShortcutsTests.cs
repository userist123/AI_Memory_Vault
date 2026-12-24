using System.IO;
using System.Text.RegularExpressions;
using LogAnalyzer.UI.Views.Controls;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>F5 and Ctrl+F find the reload button and the filter field of a page by what the page already says.</summary>
public sealed class PageShortcutsTests
{
    private static string Views()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "LogAnalyzer.App", "Views"))) root = root.Parent;
        return Path.Combine(root!.FullName, "LogAnalyzer.App", "Views");
    }

    [Theory]
    [InlineData("ChainOfCustodyView")]
    [InlineData("RegisterView")]
    public void The_pages_that_name_F5_have_a_reload_button_it_finds(string view)
    {
        var xaml = File.ReadAllText(Path.Combine(Views(), view + ".xaml"));
        var buttons = Regex.Matches(xaml, "<Button Content=\"([^\"]*)\"[^>]*tasta F5");
        Assert.NotEmpty(buttons);
        Assert.All(buttons, b => Assert.True(PageShortcuts.IsReload(b.Groups[1].Value)));
    }

    [Theory]
    [InlineData("EventExplorerView")]
    [InlineData("RegistryForensicsView")]
    public void The_pages_that_name_CtrlF_have_a_filter_field_it_finds(string view)
    {
        var box = Regex.Match(File.ReadAllText(Path.Combine(Views(), view + ".xaml")), "<TextBox [^>]*Ctrl\\+F[^>]*/>");
        Assert.True(box.Success);
        Assert.True(PageShortcuts.IsPageFilter(Regex.Match(box.Value, "AutomationProperties.Name=\"([^\"]*)\"").Groups[1].Value));
    }

    [Fact]
    public void The_global_search_is_not_taken_for_a_page_filter() => Assert.False(PageShortcuts.IsPageFilter("Căutare"));
}
