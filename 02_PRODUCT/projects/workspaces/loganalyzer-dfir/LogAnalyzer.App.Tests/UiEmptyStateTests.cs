using System.Xml.Linq;
using Xunit;
using static LogAnalyzer.App.Tests.UiFrameAndSidebarTests;

namespace LogAnalyzer.App.Tests;

/// <summary>Appearance findings 3, 4, 9, 12 and 15 (2026-12-22): no unexplained empty rectangle and no unlabeled box. Source scans.</summary>
public sealed class UiEmptyStateTests
{
    [Theory]
    [InlineData("Views/EventExplorerView.xaml", "SearchEventsText")]
    [InlineData("Views/RegistryForensicsView.xaml", "SearchArtifactsText")]
    [InlineData("Edition/Unclassified/ProcessContainmentView.xaml", "ManualProgramPath")]
    public void An_unlabeled_box_has_a_hint_that_is_not_its_value_and_a_name_for_screen_readers(string view, string property)
    {
        var doc = Xaml(view);
        var box = doc.Descendants().Single(e => e.Name.LocalName == "TextBox" && Attr(e, "Text").Contains(property));
        Assert.NotEqual("", Attr(box, "AutomationProperties.Name"));
        var name = box.Attributes().Single(a => a.Name.LocalName == "Name" && a.Name.NamespaceName != "").Value;
        var hint = doc.Descendants().Single(e => e.Name.LocalName == "TextBlock" && Attr(e, "Tag") == "{Binding Text, ElementName=" + name + "}");
        Assert.Equal("{StaticResource InputHintStyle}", Attr(hint, "Style"));
    }

    [Theory]
    [InlineData("Views/IncidentTimelineView.xaml", "TimelineItems")]
    [InlineData("Views/MediaCenterView.xaml", "Rows")]
    [InlineData("Views/ThreatIntelView.xaml", "AptAttributionProfiles")]
    [InlineData("Views/ThreatIntelView.xaml", "CurrentIocs")]
    [InlineData("Views/DashboardView.xaml", "IssuesView")]
    [InlineData("Views/ActiveDirectoryAuditView.xaml", "KerberosFindings")]
    [InlineData("Views/ActiveDirectoryAuditView.xaml", "AdAttributeDeltas")]
    [InlineData("Views/ActiveDirectoryAuditView.xaml", "FileServerFindings")]
    [InlineData("Views/ActiveDirectoryAuditView.xaml", "DnsFindings")]
    [InlineData("Views/ActiveDirectoryAuditView.xaml", "UbaAnomalies")]
    [InlineData("Views/ActiveDirectoryAuditView.xaml", "ComplianceResults")]
    public void An_empty_list_says_what_is_missing(string view, string list)
    {
        var hint = Xaml(view).Descendants().Single(e => e.Name.LocalName == "TextBlock" && Attr(e, "Tag") == "{Binding " + list + ".Count}");
        Assert.Equal("{StaticResource EmptyTableHintStyle}", Attr(hint, "Style"));
        // the timeline's sentence depends on what was looked for (no case, a case without EVTX, a filter): it is bound, the view model says it
        if (list == "TimelineItems") Assert.Equal("{Binding TimelineEmptyText}", Attr(hint, "Text"));
        else Assert.True(Attr(hint, "Text").Length > 40);
    }

    [Fact]
    public void The_event_details_headings_hide_without_a_selected_event()
    {
        var doc = Xaml("Views/EventExplorerView.xaml");
        var heading = doc.Descendants().Single(e => Attr(e, "Text") == "Ce ar putea însemna");
        Assert.Equal("{StaticResource OnlyWithSelectedEventStyle}", Attr(heading.Parent!, "Style"));
        var card = doc.Descendants().Single(e => Attr(e, "Text") == "Ce faceți").Ancestors().First(e => e.Name.LocalName == "Border");
        Assert.Contains(card.Descendants(), e => e.Name.LocalName == "DataTrigger" && Attr(e, "Binding") == "{Binding SelectedEvent}" && Attr(e, "Value") == "{x:Null}");
    }

    [Theory]
    [InlineData("Views/ActivationWindow.xaml")]
    [InlineData("Views/SignInWindow.xaml")]
    public void The_scrolled_cards_keep_room_for_the_scroll_bar(string view)
    {
        var scroll = Xaml(view).Descendants().Single(e => e.Name.LocalName == "ScrollViewer" && Attr(e, "VerticalScrollBarVisibility") == "Auto");
        Assert.Equal("0,0,16,0", Attr(scroll.Elements().Single(), "Margin"));
    }
}

/// <summary>Found by the walk through the pages (finding 20).</summary>
public sealed class UiWalkTests
{
    [Fact]
    public void The_quick_jump_panel_covers_the_window_and_not_only_the_header_row()
    {
        var palette = Xaml("MainWindow.xaml").Descendants().Single(e => e.Name.LocalName == "CommandPalette");
        Assert.Equal("3", Attr(palette, "Grid.RowSpan"));
    }

    [Theory]
    [InlineData("Views/EventExplorerView.xaml", "Modificări de conturi (4720/4732)")]
    [InlineData("Edition/Unclassified/ProcessContainmentView.xaml", "E de încredere")]
    public void The_controls_that_were_cut_off_wrap(string view, string content)
    {
        var control = Xaml(view).Descendants().Single(e => Attr(e, "Content") == content);
        Assert.Equal("WrapPanel", control.Parent!.Name.LocalName);
    }
}
