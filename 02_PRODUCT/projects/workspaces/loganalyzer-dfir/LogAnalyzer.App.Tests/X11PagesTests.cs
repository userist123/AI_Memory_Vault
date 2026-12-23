using System;
using System.Collections.Generic;
using System.Linq;
using System.Xml.Linq;
using LogAnalyzer.UI.ViewModels;
using Xunit;
using static LogAnalyzer.App.Tests.UiFrameAndSidebarTests;

namespace LogAnalyzer.App.Tests;

/// <summary>T11-25, T11-26: no empty table without a sentence, no cell that cuts its text in the middle of a letter, the refusal of a page above its tables.</summary>
public sealed class X11PagesTests
{
    private const string Live = "Views/LiveSocView.xaml", Isolation = "Edition/Unclassified/ProcessContainmentView.xaml", DomainPage = "Edition/Unclassified/DomainInvestigationView.xaml";

    private static IEnumerable<XElement> Named(string page, string name) => Xaml(page).Descendants().Where(e => e.Name.LocalName == name);

    /// <summary>The style of an element: the key it names, or the key its local style is based on.</summary>
    private static string StyleOf(XElement e) => Attr(e, "Style") + string.Concat(e.Elements().Where(x => x.Name.LocalName.EndsWith(".Style", StringComparison.Ordinal))
        .Elements().Select(s => Attr(s, "BasedOn")));

    [Theory]
    [InlineData(Live, 2)]
    [InlineData(Isolation, 2)]
    [InlineData(DomainPage, 4)]
    public void Every_table_that_can_be_empty_says_why_and_what_to_do(string page, int tables)
    {
        var grids = Named(page, "DataGrid").ToList();
        Assert.Equal(tables, grids.Count);
        foreach (var rows in grids.Select(g => Attr(g, "ItemsSource")))
        {
            var hint = Named(page, "TextBlock").SingleOrDefault(t => Attr(t, "Tag") == rows.Replace("}", ".Count}"));
            Assert.True(hint is not null, $"{page}: {rows} is empty without a word");
            Assert.Contains("EmptyTableHintStyle", StyleOf(hint!));
            var words = Attr(hint!, "Text") + string.Concat(hint!.Descendants().Where(s => Attr(s, "Property") == "Text").Select(s => Attr(s, "Value")));
            Assert.True(words.StartsWith("{Binding ", StringComparison.Ordinal) || words.Contains('.'), $"{page}: {rows}: „{words}”");
        }
    }

    [Theory]
    [InlineData(Live)]
    [InlineData(Isolation)]
    [InlineData(DomainPage)]
    public void No_cell_cuts_a_letter_in_half(string page) => Assert.Empty(Named(page, "DataGridTextColumn").Where(c =>
        !(Attr(c, "ElementStyle").Length > 0 || c.Descendants().Any(s => Attr(s, "Property") is "TextWrapping" or "TextTrimming"))).Select(c => page + ": " + Attr(c, "Header")));

    [Theory]
    [InlineData(Isolation)]
    [InlineData(DomainPage)]
    public void The_answer_of_the_last_button_stands_above_the_tables(string page)
    {
        var all = Xaml(page).Descendants().ToList();
        var answer = all.Single(e => e.Name.LocalName == "TextBlock" && Attr(e, "Text") == "{Binding Status}");
        Assert.True(all.IndexOf(answer) < all.FindIndex(e => e.Name.LocalName == "DataGrid"), page);
        Assert.Equal("14", Attr(answer, "FontSize"));
        Assert.True(Attr(answer, "TextWrapping") == "Wrap" || Attr(answer, "Style").Contains("EmptyHintStyle"), page);   // that style wraps and hides an empty line
        Assert.Equal("Polite", Attr(answer, "AutomationProperties.LiveSetting"));
        // it stands in its own row of the page, not in the row of the tables
        string Row(XElement e) => Attr(e.AncestorsAndSelf().First(a => Attr(a, "Grid.Row").Length > 0 && a.Parent!.Parent!.Name.LocalName == "UserControl"), "Grid.Row");
        Assert.NotEqual(Row(all.First(e => e.Name.LocalName == "DataGrid")), Row(answer));
    }

    [Fact]
    public void An_empty_isolation_table_tells_not_searched_from_nothing_found()
    {
        Assert.StartsWith("Nu s-a căutat încă.", ContainmentViewModel.NotSearchedHint);
        var after = ContainmentViewModel.NothingFoundHint(new DateTimeOffset(2026, 12, 23, 10, 0, 0, TimeSpan.Zero));
        Assert.Contains("23.12.2026", after);
        Assert.Contains("nu a găsit niciun program de verificat", after);
        Assert.Contains("S-au văzut numai programele pornite în acel moment", after);   // a clean search proves nothing about the hours before it
    }

    [Fact]
    public void The_domain_page_names_the_field_instead_of_a_place_on_the_screen()
    {
        // the answer stands above the tabs now: „mai sus” would point at nothing
        var line = DomainInvestigationViewModel.NoDomainLine(false, "")!;
        Assert.DoesNotContain("mai sus", line);
        Assert.Contains("câmpul „Controler de domeniu”", line);
        Assert.Contains(Named(DomainPage, "TextBox"), t => Attr(t, "AutomationProperties.Name") == "Controler de domeniu");
        Assert.Contains("Investighează utilizatorul", DomainInvestigationViewModel.NoUserYetHint);
    }
}
