using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace LogAnalyzer.UI.Views.Controls
{
    /// <summary>
    /// The mouse wheel over a table, on every page: a table that can still move in that direction moves itself; else the turn goes to what is around it, so the
    /// page moves (the scroll viewer inside a table keeps every turn, also at its end). Lists inside a drop-down are not tables and stay as they are.
    /// </summary>
    internal static class TableWheel
    {
        public static void Register() => EventManager.RegisterClassHandler(typeof(DataGrid), UIElement.PreviewMouseWheelEvent, new MouseWheelEventHandler(OnWheel));

        private static void OnWheel(object sender, MouseWheelEventArgs e)
        {
            if (e.Handled || sender is not DataGrid table || VisualTreeHelper.GetParent(table) is not UIElement around) return;
            // the nearest scroll viewer between what is under the pointer and the table (the table's own one, or one inside a cell)
            var at = e.OriginalSource as DependencyObject;
            for (; at is not null && at != table; at = at is Visual ? VisualTreeHelper.GetParent(at) : LogicalTreeHelper.GetParent(at))
            {
                if (at is ScrollViewer inner && !PageWheel.AtItsEnd(e.Delta, inner.VerticalOffset, inner.ScrollableHeight)) return;
            }
            if (at is null) return;   // from a drop-down (its own window, not under the table in the tree): the list keeps the wheel
            e.Handled = true;
            around.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = UIElement.MouseWheelEvent, Source = table });
        }
    }
}
