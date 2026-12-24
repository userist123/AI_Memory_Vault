using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace LogAnalyzer.UI.Views.Controls
{
    /// <summary>
    /// The mouse wheel on every page, window and dialog. A table that can still move in that direction moves itself; else the turn goes to what is around it, so the
    /// page moves (the scroll viewer inside a table keeps every turn, also at its end). A closed list never takes the wheel: WPF would change the chosen value
    /// without a word (T15-1). Any other zone that scrolls (a password box, a list of cards, a panel) hands the turn on where it ends (T15-4). What is inside an
    /// open drop-down stays as it is, and so does a text field: it moves its own text and gives the turn to the page by itself (T16-1, T17-1).
    /// </summary>
    internal static class TableWheel
    {
        private static bool _registered;

        /// <summary>Once for the process (the sign-in window comes before the first table).</summary>
        public static void Register()
        {
            if (_registered) return;
            _registered = true;
            EventManager.RegisterClassHandler(typeof(DataGrid), UIElement.PreviewMouseWheelEvent, new MouseWheelEventHandler(OnWheel));
            EventManager.RegisterClassHandler(typeof(ComboBox), UIElement.PreviewMouseWheelEvent, new MouseWheelEventHandler(OnListWheel));
            // the bubbling event: a class handler of ScrollViewer runs before its own OnMouseWheel, which keeps every turn
            EventManager.RegisterClassHandler(typeof(ScrollViewer), UIElement.MouseWheelEvent, new MouseWheelEventHandler(OnZoneWheel));
        }

        /// <summary>A list gives the wheel to the page while it is closed; open, it scrolls.</summary>
        internal static bool ListGivesWheelToPage(bool open) => !open;

        /// <summary>A zone that scrolls gives the wheel on where it has nothing more to show, unless it is inside an open drop-down.</summary>
        internal static bool ZoneGivesWheelToPage(bool inDropDown, int delta, double offset, double scrollable) => !inDropDown && PageWheel.AtItsEnd(delta, offset, scrollable);

        private static void OnListWheel(object sender, MouseWheelEventArgs e)
        {
            if (!e.Handled && sender is ComboBox list && ListGivesWheelToPage(list.IsDropDownOpen)) PassOn(list, e);
        }

        private static void OnZoneWheel(object sender, MouseWheelEventArgs e)
        {
            // The zone inside a text field is moved by the field, which sends it every turn that reaches the field: handed on from here, a turn came back without end and the
            // program stopped with a full stack.
            if (e.Handled || sender is not ScrollViewer { TemplatedParent: not TextBoxBase } zone) return;
            if (ZoneGivesWheelToPage(InDropDown(zone), e.Delta, zone.VerticalOffset, zone.ScrollableHeight)) PassOn(zone, e);
        }

        /// <summary>A drop-down is its own window: the root of what is inside it belongs to a Popup.</summary>
        private static bool InDropDown(DependencyObject at)
        {
            while (VisualTreeHelper.GetParent(at) is { } parent) at = parent;
            return at is FrameworkElement { Parent: Popup };
        }

        /// <summary>The zones that are handing a turn on right now (wheel events come only on the thread of the windows).</summary>
        private static readonly HashSet<UIElement> Passing = [];

        private static void PassOn(UIElement from, MouseWheelEventArgs e)
        {
            // Any other control that sends the turn back to a zone inside it: the zone keeps it the second time, so that no turn of the wheel can ever go round.
            if (VisualTreeHelper.GetParent(from) is not UIElement around || !Passing.Add(from)) return;
            e.Handled = true;
            try { around.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = UIElement.MouseWheelEvent, Source = from }); }
            finally { Passing.Remove(from); }
        }

        private static void OnWheel(object sender, MouseWheelEventArgs e)
        {
            if (e.Handled || sender is not DataGrid table) return;
            // the nearest scroll viewer between what is under the pointer and the table (the table's own one, or one inside a cell)
            var at = e.OriginalSource as DependencyObject;
            for (; at is not null && at != table; at = at is Visual ? VisualTreeHelper.GetParent(at) : LogicalTreeHelper.GetParent(at))
            {
                if (at is ScrollViewer inner && !PageWheel.AtItsEnd(e.Delta, inner.VerticalOffset, inner.ScrollableHeight)) return;
            }
            if (at is null) return;   // from a drop-down (its own window, not under the table in the tree): the list keeps the wheel
            PassOn(table, e);
        }
    }
}
