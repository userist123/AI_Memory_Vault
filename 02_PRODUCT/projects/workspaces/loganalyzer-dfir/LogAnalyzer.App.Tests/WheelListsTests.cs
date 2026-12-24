using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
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

    // ---------------------------------------------------------------- T16-1, T17-1: a real turn of the wheel over a real field. Handed on from the zone inside a text field, the
    // turn came back to it without end and the whole program stopped; the checks above read only the source and the calculation, and nobody had turned the wheel.

    /// <summary>A page of 300 with one control at the top and a lot of empty space under it.</summary>
    private static ScrollViewer Page(FrameworkElement top)
    {
        TableWheel.Register();
        var page = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = new StackPanel { Children = { top, new Border { Height = 2000 } } } };
        Lay(page);
        return page;
    }

    private static void Lay(ScrollViewer page)
    {
        page.Measure(new Size(400, 300));
        page.Arrange(new Rect(0, 0, 400, 300));
        page.UpdateLayout();
    }

    /// <summary>One turn over the deepest element of the control, as the mouse gives it: first the tunnelling event, then, if nobody took it, the bubbling one.</summary>
    private static void Turn(DependencyObject over, int delta)
    {
        var at = over;
        while (at is not null && VisualTreeHelper.GetChildrenCount(at) > 0 && VisualTreeHelper.GetChild(at, 0) is UIElement next) at = next;
        var target = Assert.IsAssignableFrom<UIElement>(at);
        var preview = new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, delta) { RoutedEvent = UIElement.PreviewMouseWheelEvent };
        target.RaiseEvent(preview);
        if (!preview.Handled) target.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, delta) { RoutedEvent = UIElement.MouseWheelEvent });
    }

    private static FrameworkElement Field(string kind) => kind switch
    {
        "one line" => new TextBox { Text = "căutare" },
        "read only" => new TextBox { Text = "jurnal", IsReadOnly = true, AcceptsReturn = true, Height = 80, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
        "password" => new PasswordBox(),
        "list one can write in" => new ComboBox { IsEditable = true, ItemsSource = new[] { "a", "b" }, SelectedIndex = 0 },
        "closed list" => new ComboBox { ItemsSource = new[] { "a", "b" }, SelectedIndex = 0 },
        _ => new RichTextBox(),
    };

    [Theory]
    [InlineData("one line")]
    [InlineData("read only")]
    [InlineData("password")]
    [InlineData("list one can write in")]
    [InlineData("closed list")]
    [InlineData("rich text")]
    public void A_turn_over_a_field_moves_the_page_and_changes_nothing_in_the_field(string kind)
    {
        var (down, up, choice) = Wp18AccessibilityTests.OnSta(() =>
        {
            var field = Field(kind);
            var page = Page(field);
            Turn(field, -120);
            Lay(page);
            var lower = page.VerticalOffset;
            Turn(field, 120);
            Lay(page);
            return (lower, page.VerticalOffset, (field as ComboBox)?.SelectedIndex ?? 0);
        });
        Assert.True(down > 0, $"the page did not move: {down}");
        Assert.Equal(0, up);
        Assert.Equal(0, choice);
    }

    [Fact]
    public void A_long_text_moves_first_and_the_page_only_where_the_text_ends()
    {
        var (text, page, textAtEnd, pageAtEnd) = Wp18AccessibilityTests.OnSta(() =>
        {
            var box = new TextBox { AcceptsReturn = true, Height = 80, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Text = string.Join("\n", Enumerable.Range(1, 60)) };
            var around = Page(box);
            Turn(box, -120);
            Lay(around);
            var first = (box.VerticalOffset, around.VerticalOffset);
            box.ScrollToEnd();
            Lay(around);
            var end = box.VerticalOffset;
            Turn(box, -120);
            Lay(around);
            return (first.Item1, first.Item2, box.VerticalOffset - end, around.VerticalOffset);
        });
        Assert.True(text > 0, "the text did not move");
        Assert.Equal(0, page);
        Assert.Equal(0, textAtEnd);
        Assert.True(pageAtEnd > 0, "the page did not move where the text ends");
    }

    /// <summary>A control that sends every turn that reaches it back to the zone inside it, as a text field does.</summary>
    private sealed class SendsBack : ContentControl
    {
        public int Turns;

        protected override void OnMouseWheel(MouseWheelEventArgs e)
        {
            if (++Turns > 50) throw new InvalidOperationException("the turn goes round");
            ((UIElement)Content).RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = MouseWheelEvent });
        }
    }

    [Fact]
    public void A_turn_never_goes_round_whatever_the_control_does_with_it()
    {
        var turns = Wp18AccessibilityTests.OnSta(() =>
        {
            var control = new SendsBack { Content = new ScrollViewer { Height = 40, Content = new Border { Height = 10 } } };
            Page(control);
            Turn(control, -120);
            return control.Turns;
        });
        Assert.InRange(turns, 1, 3);
    }
}
