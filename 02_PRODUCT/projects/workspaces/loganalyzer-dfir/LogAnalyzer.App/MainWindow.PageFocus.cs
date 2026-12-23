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
                // later: the list that made the jump has closed and the page exists
                Dispatcher.BeginInvoke(new System.Action(() =>
                {
                    if (!IsActive) return;
                    var focused = Keyboard.FocusedElement;
                    bool inMenu = focused is RadioButton { GroupName: SidebarGroup };
                    bool inBox = focused is System.Windows.Controls.Primitives.TextBoxBase { IsVisible: true } or PasswordBox { IsVisible: true };
                    if (EntersPage(inMenu, inBox)) FocusPage();
                }), System.Windows.Threading.DispatcherPriority.Background);
            };
            PreviewKeyDown += (_, e) => { if (e.Key == Key.F6 && Keyboard.Modifiers == ModifierKeys.None) e.Handled = FocusPage(); };
        }

        private bool FocusPage() =>
            PageHost.SelectedContent is LazyPage { View: { } view } && view.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
    }
}
