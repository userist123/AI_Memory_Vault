using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using LogAnalyzer.UI.ViewModels;

namespace LogAnalyzer.UI.Views.Controls
{
    /// <summary>The list under the search box of the window: what was found, group by group; each line opens the place where it is.</summary>
    public partial class SearchResultsPanel : UserControl
    {
        /// <summary>The list of sections in <see cref="InvestigationView"/>.</summary>
        internal const string CaseSections = "ResultSections";

        private Window? _window;

        public SearchResultsPanel()
        {
            InitializeComponent();
            Loaded += (_, _) =>
            {
                Serve(DataContext as MainViewModel);
                if (_window is not null || (_window = Window.GetWindow(this)) is null) return;
                _window.PreviewKeyDown += FromTheBoxToTheList;
            };
            DataContextChanged += (_, e) => Serve(e.NewValue as MainViewModel);
            Groups.TargetUpdated += (_, _) => Results.ScrollToTop();   // another answer is read from its first line, not from where the last one was left
            Backdrop.MouseLeftButtonDown += (_, e) => { if (ReferenceEquals(e.OriginalSource, Backdrop)) (DataContext as MainViewModel)?.CloseSearchCommand.Execute(null); };   // a click beside the list
            // a narrow window: the text is written here
            Backdrop.IsVisibleChanged += (_, e) =>
            {
                if (e.NewValue is true) Dispatcher.BeginInvoke(DispatcherPriority.Input, () => { if (NarrowBox.IsVisible) { NarrowBox.Focus(); Keyboard.Focus(NarrowBox); } });
            };
        }

        private void Serve(MainViewModel? main)
        {
            if (main is not null) (main.OpenCaseSection, main.ShowFoundRow) = (SelectSection, ShowRow);
        }

        /// <summary>The list never takes the keyboard by itself: somebody may still be typing. The arrow down goes from the box to the first line.</summary>
        private void FromTheBoxToTheList(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Down || !Backdrop.IsVisible || Keyboard.FocusedElement is not TextBox box || BindingOperations.GetBinding(box, TextBox.TextProperty)?.Path?.Path != nameof(MainViewModel.SearchText)) return;
            if (Below(Groups).OfType<ButtonBase>().FirstOrDefault() is not { } first) return;
            first.Focus();
            e.Handled = true;
        }

        /// <summary>The section of „Investigație completă” with this title. The page may be built only now, so it is looked for after the window has drawn it.</summary>
        private void SelectSection(string title) => Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, () =>
        {
            if (_window is null) return;
            var sections = Below(_window).OfType<TabControl>().FirstOrDefault(t => t.Name == CaseSections && t.IsVisible);
            if (sections?.Items.OfType<TabItem>().FirstOrDefault(i => i.Header is string header && header == title) is not { } section) return;   // the status line says where to look
            section.IsSelected = true;
            sections.BringIntoView();   // the page is higher than the window: the section, not only its name
            section.BringIntoView();
        });

        /// <summary>
        /// The row of a finding or of an alert, in the table of the page that was opened for it (asked for after the section, so it finds the section open): chosen, scrolled to, with the
        /// keyboard on it. The page used to stay at its first row, with the keyboard on a button.
        /// </summary>
        private void ShowRow(object item) => Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, () =>
        {
            if (_window is null) return;
            _window.UpdateLayout();
            if (Below(_window).OfType<DataGrid>().FirstOrDefault(t => t.IsVisible && t.Items.Contains(item)) is not { } table) return;
            table.SelectedItem = item;   // a table built only now takes its list after the choice and forgets it
            var column = table.Columns.Where(c => c.Visibility == Visibility.Visible).MinBy(c => c.DisplayIndex);
            table.ScrollIntoView(item, column);
            table.UpdateLayout();
            if (column is not null && table.ItemContainerGenerator.ContainerFromItem(item) is DataGridRow row && column.GetCellContent(row)?.Parent is DataGridCell cell)
            {
                table.CurrentCell = new DataGridCellInfo(cell);
                cell.Focus();
            }
            else table.Focus();
        });

        private static IEnumerable<DependencyObject> Below(DependencyObject root)
        {
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                yield return child;
                foreach (var below in Below(child)) yield return below;
            }
        }
    }
}
