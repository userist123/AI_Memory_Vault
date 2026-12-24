using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using LogAnalyzer.UI.ViewModels;
using LogAnalyzer.UI.Views.Controls;

namespace LogAnalyzer.UI.Views
{
    /// <summary>
    /// Keyboard only (tester T1, 22.12.2026): after a jump to a page the focus stayed in the header or the menu. A jump now puts it on the first control
    /// of the page, and F6 goes there from anywhere. The menu (arrow keys move through it) and a box the person is typing in keep their focus.
    /// </summary>
    public partial class MainWindow
    {
        internal static bool EntersPage(bool focusInMenu, bool focusInVisibleBox) => !focusInMenu && !focusInVisibleBox;

        private void AttachPageFocus(MainViewModel viewModel)
        {
            viewModel.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName != nameof(MainViewModel.SelectedTabIndex)) return;
                ScrollPageToTop(viewModel.SelectedTabIndex);   // now, so a „Arată …” that follows still goes to its place (it scrolls later)
                // later: the list that made the jump has closed and the page exists
                Dispatcher.BeginInvoke(new System.Action(() =>
                {
                    if (!IsActive) return;
                    var focused = Keyboard.FocusedElement;
                    bool inMenu = focused is RadioButton { GroupName: SidebarGroup };
                    bool inBox = focused is System.Windows.Controls.Primitives.TextBoxBase { IsVisible: true } or PasswordBox { IsVisible: true };
                    if (EntersPage(inMenu, inBox)) FocusTitle();
                }), System.Windows.Threading.DispatcherPriority.Background);
            };
            PreviewKeyDown += (_, e) => { if (e.Key == Key.F6 && Keyboard.Modifiers == ModifierKeys.None) e.Handled = FocusPage(); };
        }

        /// <summary>A page seen before would open where it was left, without its title (T9-9).</summary>
        private void ScrollPageToTop(int tab)
        {
            if (tab < 0 || tab >= PageHost.Items.Count || (PageHost.Items[tab] as TabItem)?.Content is not LazyPage { Host: { } host, View: { } view }) return;
            host.ScrollToTop();
            ScrollInnerToTop(view);
        }

        /// <summary>The page's own scroll areas, never a list or a table inside them.</summary>
        private static void ScrollInnerToTop(DependencyObject root)
        {
            for (int i = 0, n = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i < n; i++)
            {
                var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
                if (child is ScrollViewer own) own.ScrollToTop();
                else if (child is not ItemsControl) ScrollInnerToTop(child);
            }
        }

        /// <summary>The focus goes to the title, not to the first button: a button that takes the focus opens its explanation over the result (T9-9).</summary>
        private void FocusTitle()
        {
            if (PageHost.SelectedContent is not LazyPage { View: { } view }) return;
            var target = PageTitle(view) ?? view;
            target.Focusable = true;
            target.Focus();
        }

        private static FrameworkElement? PageTitle(DependencyObject root)
        {
            for (int i = 0, n = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i < n; i++)
            {
                var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
                if (child is UIElement { IsVisible: false }) continue;
                if (child is TextBlock { FontSize: >= 20 } title) return title;
                if (PageTitle(child) is { } found) return found;
            }
            return null;
        }

        private bool FocusPage() =>
            PageHost.SelectedContent is LazyPage { View: { } view } && view.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
    }
}
