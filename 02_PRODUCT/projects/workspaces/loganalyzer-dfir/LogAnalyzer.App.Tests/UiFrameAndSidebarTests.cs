using System.IO;
using System.Xml.Linq;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>Appearance findings 1, 2, 8 and 14 (2026-12-22): the dark frame. Source scans: no window can be opened on every build host.</summary>
public sealed class UiFrameAndSidebarTests
{
    internal static string AppDir()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "LogAnalyzer.App", "MainWindow.xaml"))) return Path.Combine(dir.FullName, "LogAnalyzer.App");
        throw new DirectoryNotFoundException("LogAnalyzer.App");
    }

    internal static XDocument Xaml(string relative) => XDocument.Load(Path.Combine(AppDir(), relative));
    internal static string Attr(XElement e, string name) => e.Attributes().FirstOrDefault(a => a.Name.LocalName == name)?.Value ?? "";

    [Theory]
    [InlineData("LoadFolderCommand")]
    [InlineData("LoadFilesCommand")]
    [InlineData("ExportCsvCommand")]
    public void Sidebar_quick_actions_use_the_frame_button(string command)
    {
        var button = Xaml("MainWindow.xaml").Descendants().Single(e => e.Name.LocalName == "Button" && Attr(e, "Command") == "{Binding " + command + "}");
        Assert.Equal("{StaticResource FrameButtonStyle}", Attr(button, "Style"));
    }

    [Fact]
    public void Header_search_box_has_the_frame_style_and_a_hint_that_is_not_its_value()
    {
        var box = Xaml("MainWindow.xaml").Descendants().Single(e => e.Name.LocalName == "TextBox" && Attr(e, "Text").Contains("SearchText"));
        Assert.Equal("{StaticResource FrameSearchBoxStyle}", Attr(box, "Style"));
        Assert.Equal("Caută în evenimente, reguli și artefacte", Attr(box, "Tag"));
        Assert.Equal("Căutare", Attr(box, "Name"));
        var style = Xaml("Themes/Components/Frame.xaml").Descendants().Single(e => e.Name.LocalName == "Style" && Attr(e, "Key") == "FrameSearchBoxStyle");
        Assert.Contains(style.Descendants(), e => e.Name.LocalName == "TextBlock" && Attr(e, "Text") == "{TemplateBinding Tag}");
        Assert.Contains(style.Descendants(), e => e.Name.LocalName == "Trigger" && Attr(e, "Property") == "Text" && Attr(e, "Value") == "");
    }

    [Fact]
    public void Home_is_not_preceded_by_a_group_label_of_the_same_name()
    {
        var doc = Xaml("MainWindow.xaml");
        Assert.DoesNotContain(doc.Descendants(), e => e.Name.LocalName == "TextBlock" && Attr(e, "Text") == "Acasă");
        Assert.Single(doc.Descendants(), e => e.Name.LocalName == "RadioButton" && Attr(e, "Content") == "Acasă");
    }

    [Fact]
    public void Quick_actions_keep_their_room_while_the_page_list_is_open()
    {
        var doc = Xaml("MainWindow.xaml");
        var panel = doc.Descendants().Single(e => e.Name.LocalName == "StackPanel" && Attr(e, "AutomationProperties.Name") == "Acțiunile tabelului de evenimente");
        var triggers = panel.Descendants().Where(e => e.Name.LocalName == "DataTrigger")
            .Select(t => (Attr(t, "Binding"), Attr(t.Elements().Single(), "Value"))).ToList();
        // the last matching trigger wins: Visible must come after Hidden
        Assert.Equal(new[] { ("{Binding AdvancedPagesOpen}", "Hidden"), ("{Binding ShowEventTableButtons}", "Visible") }, triggers);
    }
}
