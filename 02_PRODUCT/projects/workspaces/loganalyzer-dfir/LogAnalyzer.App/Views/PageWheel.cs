using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace LogAnalyzer.UI.Views;

/// <summary>
/// Over a table that has nothing more to show in that direction, the mouse wheel moves the page. The scroll viewer inside a table keeps every turn of the wheel,
/// also when it cannot scroll, so a page with tables stopped as soon as one of them came under the pointer.
/// </summary>
internal static class PageWheel
{
    public static void Attach(ScrollViewer page) => page.PreviewMouseWheel += (_, e) =>
    {
        if (Inner(e.OriginalSource as DependencyObject, page) is not { } table || !AtItsEnd(e.Delta, table.VerticalOffset, table.ScrollableHeight)) return;
        e.Handled = true;
        page.ScrollToVerticalOffset(page.VerticalOffset - e.Delta);
    };

    /// <summary>What is under the pointer cannot move further in the direction of the wheel (<paramref name="delta"/> above zero = up).</summary>
    internal static bool AtItsEnd(int delta, double offset, double scrollable) => delta > 0 ? offset < 0.5 : offset > scrollable - 0.5;

    private static ScrollViewer? Inner(DependencyObject? from, ScrollViewer page)
    {
        for (var at = from; at is not null && at != page; at = at is Visual ? VisualTreeHelper.GetParent(at) : LogicalTreeHelper.GetParent(at))
            if (at is ScrollViewer inner) return inner;
        return null;
    }
}
