using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>T12-3, T12-4, T12-6, T11-10: on a small screen (1366x708 at 125 %, 1280x672) a table keeps its rows and every section of the profile can be chosen; the page or the list scrolls.</summary>
public sealed class SmallScreenPagesTests
{
    internal static string Source(params string[] path)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(dir!.FullName, "LogAnalyzer.slnx"))) dir = dir.Parent;
        return File.ReadAllText(Path.Combine([dir.FullName, "LogAnalyzer.App", .. path]));
    }

    internal static XDocument Page(string name) => XDocument.Parse(Source("Views", name + ".xaml"));

    /// <summary>T10-28: the sentence after a save says „amprenta”, not „hash-ul”.</summary>
    [Theory]
    [InlineData("ProcedureProfileViewModel.cs")]
    [InlineData("RegisterViewModel.cs")]
    public void The_sentence_after_a_save_has_no_word_of_a_specialist(string file)
    {
        Assert.Contains("fiecare caz își păstrează o copie și amprenta ei în custodie", Source("ViewModels", file));
        Assert.DoesNotContain("hash-ul", Source("ViewModels", file));
    }

    [Theory]
    [InlineData("TransferRegisterView", "Transferurile înregistrate")]
    [InlineData("MediaCenterView", "Dispozitivele văzute de monitor")]
    public void The_table_of_the_page_asks_the_page_to_grow_before_it_loses_its_rows(string page, string table)
    {
        // one fill per page: two of them would each change the height the other one measures
        var fill = Assert.Single(Page(page).Descendants().Where(e => e.Attributes().Any(a => a.Name.LocalName == "PageFill.MinHeight")));
        Assert.Equal("DataGrid", fill.Name.LocalName);
        Assert.Contains(fill.Attributes(), a => a.Name.LocalName == "AutomationProperties.Name" && a.Value == table);
        // the header and at least four rows
        Assert.True(double.Parse(fill.Attributes().Single(a => a.Name.LocalName == "PageFill.MinHeight").Value, System.Globalization.CultureInfo.InvariantCulture) >= 200);
    }

    [Fact]
    public void The_list_of_the_sections_of_the_profile_scrolls()
    {
        var tabs = Page("ProcedureProfileView").Descendants().Single(e => e.Name.LocalName == "TabControl" && e.Attributes().Any(a => a.Name.LocalName == "Name" && a.Value == "ProfileTabs"));
        var list = tabs.Descendants().Single(e => (string?)e.Attribute("IsItemsHost") == "True");
        var scroll = list.Ancestors().TakeWhile(e => e != tabs).Single(e => e.Name.LocalName == "ScrollViewer");
        Assert.Equal("Auto", (string?)scroll.Attribute("VerticalScrollBarVisibility"));
        Assert.Contains(tabs.Descendants(), e => e.Name.LocalName == "ContentPresenter" && e.Attributes().Any(a => a.Name.LocalName == "Name" && a.Value == "PART_SelectedContentHost"));
    }
}
