using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using LogAnalyzer.UI.ViewModels;

namespace LogAnalyzer.UI.Views
{
    /// <summary>„Setări”: every option of the application, by sections.</summary>
    public partial class SettingsView : UserControl
    {
        public SettingsView()
        {
            InitializeComponent();
            // the page is loaded each time it is opened: what it shows is read again
            Loaded += (_, _) => Refresh();
        }

        private void Refresh()
        {
            if (DataContext is SettingsViewModel vm) _ = vm.RefreshAsync();
        }

        /// <summary>A link of the first line brings its card to the top of the page.</summary>
        private void Section_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button { CommandParameter: FrameworkElement card })
                PageScroll.ScrollToVerticalOffset(card.TranslatePoint(new Point(0, 0), PageContent).Y + PageContent.Margin.Top - 12);
        }

        /// <summary>The wheel scrolls the page; over a closed list that still has the focus it would change the choice instead.</summary>
        private void List_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (sender is not ComboBox { IsDropDownOpen: false }) return;
            e.Handled = true;
            PageScroll.ScrollToVerticalOffset(PageScroll.VerticalOffset - e.Delta);
        }

        private void About_Click(object sender, RoutedEventArgs e)
        {
            if (Window.GetWindow(this) is not MainWindow window) return;
            window.ShowAbout();
            Refresh();
        }
    }
}
