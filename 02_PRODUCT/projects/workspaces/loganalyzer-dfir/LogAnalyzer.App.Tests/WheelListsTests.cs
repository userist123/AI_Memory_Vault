using LogAnalyzer.UI.Views.Controls;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>T15-1, T15-4: the wheel changed the chosen value of a closed list without a word, and did nothing over zones that scroll by themselves.</summary>
public sealed class WheelListsTests
{
    [Fact]
    public void Every_list_and_every_zone_of_the_application_is_handled()
    {
        var wheel = SmallScreenPagesTests.Source("Views", "Controls/TableWheel.cs");
        Assert.Contains("RegisterClassHandler(typeof(ComboBox), UIElement.PreviewMouseWheelEvent", wheel);
        Assert.Contains("RegisterClassHandler(typeof(ScrollViewer), UIElement.MouseWheelEvent", wheel);
        Assert.Contains("TableWheel.Register();", SmallScreenPagesTests.Source("Views", "SignInWindow.xaml.cs"));
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void A_closed_list_gives_the_wheel_to_the_page_and_an_open_one_scrolls(bool open, bool page) =>
        Assert.Equal(page, TableWheel.ListGivesWheelToPage(open));

    [Theory]
    [InlineData(false, -120, 0, 0, true)]      // a password box: nothing to scroll
    [InlineData(false, -120, 40, 40, true)]    // at the bottom
    [InlineData(false, -120, 10, 40, false)]
    [InlineData(false, 120, 0, 40, true)]      // at the top, turned up
    [InlineData(false, 120, 40, 40, false)]
    [InlineData(true, -120, 40, 40, false)]    // an open list keeps the wheel also at its end
    public void A_zone_gives_the_wheel_on_only_where_it_ends(bool dropDown, int delta, double offset, double scrollable, bool page) =>
        Assert.Equal(page, TableWheel.ZoneGivesWheelToPage(dropDown, delta, offset, scrollable));
}
