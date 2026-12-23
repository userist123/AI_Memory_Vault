using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using LogAnalyzer.UI.Services;
using LogAnalyzer.UI.ViewModels;

namespace LogAnalyzer.UI.Views.Controls
{
    /// <summary>
    /// The right-click menu of every table: copy, filter by a value, add to the notes. A table's own menu keeps its
    /// entries on top. The text is what the cell shows, so a masked value stays masked. The Menu key and Shift+F10 open it like any context menu.
    /// </summary>
    public static class TableMenu
    {
        private static bool _registered;

        /// <summary>
        /// Once for the process, for every <see cref="DataGrid"/>, also in windows opened later (like <see cref="TableCopyGuard"/>): the menu is put on
        /// a table the first time it is asked for, by the right button, the Menu key or Shift+F10.
        /// </summary>
        public static bool Register()
        {
            if (_registered) return true;
            _registered = true;
            TableWheel.Register();   // the wheel over a table moves the page where the table ends (T2-26)
            EventManager.RegisterClassHandler(typeof(DataGrid), UIElement.PreviewMouseRightButtonDownEvent, new MouseButtonEventHandler((s, _) => Attach((DataGrid)s)));
            EventManager.RegisterClassHandler(typeof(DataGrid), UIElement.PreviewKeyDownEvent, new KeyEventHandler((s, e) =>
            {
                if (e.Key == Key.Apps || e.SystemKey == Key.F10 && Keyboard.Modifiers == ModifierKeys.Shift || e.Key == Key.F10 && Keyboard.Modifiers == ModifierKeys.Shift)
                    Attach((DataGrid)s);
            }));
            return true;
        }

        /// <summary>For a table read page by page from the database: the search field of the page (two-way), which the filter entry fills.</summary>
        public static readonly DependencyProperty SearchTextProperty = DependencyProperty.RegisterAttached("SearchText", typeof(string), typeof(TableMenu),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));
        public static void SetSearchText(DataGrid grid, string? value) => grid.SetValue(SearchTextProperty, value);
        public static string? GetSearchText(DataGrid grid) => (string?)grid.GetValue(SearchTextProperty);

        /// <summary>The sort paths of the columns the database search looks into, separated by commas. Set only with <see cref="SearchTextProperty"/>.</summary>
        public static readonly DependencyProperty SearchColumnsProperty = DependencyProperty.RegisterAttached("SearchColumns", typeof(string), typeof(TableMenu));
        public static void SetSearchColumns(DataGrid grid, string? value) => grid.SetValue(SearchColumnsProperty, value);
        public static string? GetSearchColumns(DataGrid grid) => (string?)grid.GetValue(SearchColumnsProperty);

        private static readonly DependencyProperty StateProperty = DependencyProperty.RegisterAttached("State", typeof(State), typeof(TableMenu));
        private const string FilteredMark = "Filtrat: ";   // in front: a narrow column cuts the end

        private sealed class State
        {
            public object? Item;
            public DataGridColumn? Column;
            public MenuItem Cell = null!, Row = null!, Rows = null!, Only = null!, All = null!, Note = null!;
            public ICollectionView? View;
            public Predicate<object>? Previous;
            public DataGridColumn? Marked;
            public object? Header;
            public Binding? HeaderBinding;
            public bool Searched, HasOwnEntries;
        }

        private sealed class Marked(string mark) : IValueConverter
        {
            public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) => mark + value;
            public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) => Binding.DoNothing;
        }

        private static void Attach(DataGrid grid)
        {
            if (grid.GetValue(StateProperty) is State) return;
            // a filter never outlives the page that shows it: the same list may be on another page
            grid.Unloaded += (_, _) => ClearFilter(grid);
            grid.ContextMenuOpening += (_, args) => Prepare(grid, args.OriginalSource as DependencyObject);
            var state = new State();
            grid.SetValue(StateProperty, state);
            var menu = grid.ContextMenu;
            if (menu is null)
            {
                menu = new ContextMenu();
                if (grid.TryFindResource("Surface2Brush") is Brush back) menu.Background = back;
                if (grid.TryFindResource("BorderBrush") is Brush line) menu.BorderBrush = line;
                grid.ContextMenu = menu;
            }
            else { menu.Items.Add(new Separator()); state.HasOwnEntries = true; }

            MenuItem Add(string header, Action action)
            {
                var item = new MenuItem { Header = header };
                item.Click += (_, _) => action();
                menu.Items.Add(item);
                return item;
            }
            state.Cell = Add("Copiază celula", () => CopyCell(grid, state));
            state.Row = Add("Copiază rândul", () => CopyRows(grid, state.Item is { } item ? [item] : []));
            state.Rows = Add("Copiază rândurile selectate", () => CopyRows(grid, Selected(grid)));
            menu.Items.Add(new Separator());
            state.Only = Add("Arată numai rândurile cu această valoare", () => FilterByCell(grid, state));
            state.All = Add("Arată tot", () => ClearFilter(grid));
            menu.Items.Add(new Separator());
            state.Note = Add("Adaugă la notițe", () => AddToNotes(grid, state));
        }

        private static void Prepare(DataGrid grid, DependencyObject? source)
        {
            if (grid.GetValue(StateProperty) is not State state) return;
            var cell = Ancestor<DataGridCell>(source);
            state.Item = cell?.DataContext ?? Ancestor<DataGridRow>(source)?.Item ?? (grid.CurrentCell.IsValid ? grid.CurrentCell.Item : grid.SelectedItem);
            state.Column = cell?.Column ?? (grid.CurrentCell.IsValid ? grid.CurrentCell.Column : null);
            if (state.Item == CollectionView.NewItemPlaceholder) state.Item = null;
            // the table's own entries act on the selected row: a right click on another row selects it first
            if (cell is not null && state.Item is not null && grid.SelectionUnit == DataGridSelectionUnit.FullRow && state.HasOwnEntries
                && !grid.SelectedItems.Contains(state.Item))
                grid.SelectedItem = state.Item;

            var value = state.Item is null || state.Column is null ? null : Text(grid, state.Item, state.Column);
            var main = Main();
            state.Cell.IsEnabled = !string.IsNullOrEmpty(value);
            state.Row.IsEnabled = state.Item is not null;
            state.Rows.IsEnabled = Selected(grid).Count > 0;
            state.Note.IsEnabled = state.Item is not null;
            state.Note.Visibility = main is null ? Visibility.Collapsed : Visibility.Visible;

            var paged = BindingOperations.IsDataBound(grid, SearchTextProperty);
            state.Only.Header = paged ? "Caută această valoare (în toate paginile)" : "Arată numai rândurile cu această valoare";
            var searchable = paged && state.Column is { } column && (GetSearchColumns(grid) ?? "").Split(',').Contains(PathOf(column));
            state.Only.IsEnabled = !string.IsNullOrEmpty(value) && (paged ? searchable
                : grid.Items.CanFilter && grid.ItemsSource is not null && grid.Items is not IEditableCollectionView { IsEditingItem: true } and not IEditableCollectionView { IsAddingNew: true });
            state.All.Visibility = state.View is not null || state.Searched && !string.IsNullOrEmpty(GetSearchText(grid)) ? Visibility.Visible : Visibility.Collapsed;
        }

        private static void CopyCell(DataGrid grid, State state)
        {
            if (state.Item is null || state.Column is null) return;
            var text = Text(grid, state.Item, state.Column);
            Release(grid, 1, 1, () => ExportAudit.ClipboardSetter(text), "Celula a fost copiată.");
        }

        private static void CopyRows(DataGrid grid, IReadOnlyList<object> items)
        {
            if (items.Count == 0) return;
            var columns = Columns(grid);
            var rows = LogAnalyzer.Dfir.Language.RoText.Count(items.Count, "rând", "rânduri");
            Release(grid, items.Count * columns.Count, items.Count, () => ExportAudit.ClipboardSetter(Table(grid, items, columns)), items.Count == 1 ? "S-a copiat 1 rând, cu antetul." : $"S-au copiat {rows}, cu antetul.");
        }

        private static void AddToNotes(DataGrid grid, State state)
        {
            if (Main() is not { } main || state.Item is null) return;
            var selected = Selected(grid);
            IReadOnlyList<object> items = selected.Contains(state.Item) ? selected : [state.Item];
            var columns = Columns(grid);
            // a note can be selected and copied: rows go there under the same conditions as to the clipboard
            Release(grid, items.Count * columns.Count, items.Count, () => main.AddTableNote(Table(grid, items, columns)),
                NoteDone);
        }

        private static string Table(DataGrid grid, IReadOnlyList<object> items, IReadOnlyList<DataGridColumn> columns) =>
            TableText.Rows(columns.Select(Header), items.Select(item => (IReadOnlyList<string>)columns.Select(c => Text(grid, item, c)).ToList()));

        internal const string NoteDone = "Rândurile au fost puse în „Notițe”. Nota se păstrează numai după ce apăsați „Salvează” acolo.";

        /// <summary>The one way out for the text of rows, also for a list that is not a table (the timeline): the copy guard, the audit line, then the delivery.</summary>
        internal static void Release(FrameworkElement grid, int cells, int rows, Action deliver, string done)
        {
            var window = Window.GetWindow(grid);
            var main = Main();
            var refused = TableText.Release(cells, rows,
                () => TableCopyGuard.Refusal(AuthApp.Session is { Locked: false, Ended: false }, main?.TableCopyLoading()),
                n => ExportAudit.CopyRows(ExportAudit.LiveCaseId, window is GenericDetailWindow ? "detalii" : main?.TableCopyPage() ?? window?.GetType().Name ?? "necunoscută", n),
                deliver);
            Say(grid, refused ?? done);
        }

        private static void Say(FrameworkElement grid, string sentence)
        {
            if (Window.GetWindow(grid) is GenericDetailWindow detail) detail.ShowStatus(sentence);
            if (Main() is { } main) main.StatusMessage = sentence;
        }

        private static void FilterByCell(DataGrid grid, State state)
        {
            if (state.Item is null || state.Column is not { } column) return;
            var value = Text(grid, state.Item, column);
            if (BindingOperations.IsDataBound(grid, SearchTextProperty))
            {
                grid.SetCurrentValue(SearchTextProperty, value);
                state.Searched = true;
                Say(grid, "Valoarea a fost pusă în câmpul de căutare.");
                return;
            }
            ClearFilter(grid);
            var view = CollectionViewSource.GetDefaultView(grid.ItemsSource);
            if (view is null || !view.CanFilter) return;
            var previous = view.Filter;
            var total = view.Cast<object>().Count();
            view.Filter = item => (previous?.Invoke(item) ?? true) && Text(grid, item, column) == value;
            state.View = view;
            state.Previous = previous;
            // the table says it is filtered for as long as it is
            if (column.Header is string header)
            {
                state.Marked = column;
                state.Header = header;
                // a header bound to the clock of the tables stays bound, so it never names a clock the cells no longer show
                state.HeaderBinding = BindingOperations.GetBinding(column, DataGridColumn.HeaderProperty);
                if (state.HeaderBinding is { } bound)
                    BindingOperations.SetBinding(column, DataGridColumn.HeaderProperty, new Binding { Source = bound.Source, Path = bound.Path, Mode = BindingMode.OneWay, Converter = new Marked(FilteredMark) });
                else column.Header = FilteredMark + header;
            }
            DependencyPropertyDescriptor.FromProperty(ItemsControl.ItemsSourceProperty, typeof(DataGrid)).AddValueChanged(grid, OnSourceChanged);
            Say(grid, $"Tabelul arată {view.Cast<object>().Count()} din {total} rânduri. Clic dreapta, apoi „Arată tot”.");
        }

        private static void OnSourceChanged(object? sender, EventArgs e)
        {
            if (sender is DataGrid grid) ClearFilter(grid);
        }

        private static void ClearFilter(DataGrid grid)
        {
            if (grid.GetValue(StateProperty) is not State state) return;
            if (state.Searched)
            {
                if (!grid.IsLoaded) return;   // the search field of the page keeps its text, and shows it
                grid.SetCurrentValue(SearchTextProperty, string.Empty);
                state.Searched = false;
            }
            if (state.View is null) return;
            DependencyPropertyDescriptor.FromProperty(ItemsControl.ItemsSourceProperty, typeof(DataGrid)).RemoveValueChanged(grid, OnSourceChanged);
            state.View.Filter = state.Previous;
            if (state.Marked is not null)
            {
                if (state.HeaderBinding is { } bound) BindingOperations.SetBinding(state.Marked, DataGridColumn.HeaderProperty, bound);
                else state.Marked.Header = state.Header;
            }
            state.View = null;
            state.Previous = null;
            state.Marked = null;
        }

        private static MainViewModel? Main() => Application.Current?.MainWindow?.DataContext as MainViewModel;

        private static IReadOnlyList<DataGridColumn> Columns(DataGrid grid) =>
            grid.Columns.Where(c => c.Visibility == Visibility.Visible && Header(c).Length > 0).OrderBy(c => c.DisplayIndex).ToList();

        private static string Header(DataGridColumn column)
        {
            var header = column.Header?.ToString() ?? "";
            return header.StartsWith(FilteredMark, StringComparison.Ordinal) ? header[FilteredMark.Length..] : header;
        }

        /// <summary>The selected rows (or the rows of the selected cells), in the order of the table.</summary>
        private static IReadOnlyList<object> Selected(DataGrid grid)
        {
            var chosen = new HashSet<object>(ReferenceEqualityComparer.Instance);
            foreach (var item in grid.SelectionUnit == DataGridSelectionUnit.FullRow ? grid.SelectedItems.Cast<object>() : grid.SelectedCells.Select(c => c.Item))
                if (item != CollectionView.NewItemPlaceholder) chosen.Add(item);
            return chosen.Count == 0 ? [] : grid.Items.Cast<object>().Where(chosen.Contains).ToList();
        }

        private static string PathOf(DataGridColumn column) =>
            column.SortMemberPath is { Length: > 0 } path ? path : (column as DataGridBoundColumn)?.Binding is Binding binding ? binding.Path?.Path ?? "" : "";

        /// <summary>
        /// What the cell shows. A row that is not drawn (virtualised) is read through the column's own binding or template, with the same converters.
        /// Never the sort value: behind a masked cell it can be the text in clear.
        /// </summary>
        private static string Text(DataGrid grid, object item, DataGridColumn column)
        {
            if (grid.ItemContainerGenerator.ContainerFromItem(item) is DataGridRow row && column.GetCellContent(row) is { } shown)
                return Visible(shown);
            if (column is DataGridTemplateColumn { CellTemplate: { } template })
            {
                if (template.LoadContent() is not FrameworkElement built) return "";
                built.DataContext = item;
                built.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                built.UpdateLayout();
                return Visible(built);
            }
            return column.OnCopyingCellClipboardContent(item) switch { bool flag => flag ? "Da" : "Nu", { } value => value.ToString() ?? "", null => "" };
        }

        private static string Visible(DependencyObject element)
        {
            if (element is UIElement { Visibility: not Visibility.Visible }) return "";
            switch (element)
            {
                case TextBlock block: return new TextRange(block.ContentStart, block.ContentEnd).Text.Trim();
                case TextBox box: return box.Text;
                case CheckBox check: return check.IsChecked == true ? "Da" : "Nu";
                case ComboBox combo: return combo.SelectedItem?.ToString() ?? combo.Text;
                case ButtonBase: return "";
            }
            var parts = LogicalTreeHelper.GetChildren(element).OfType<DependencyObject>().ToList();
            if (parts.Count == 0)
                for (int i = 0; i < VisualTreeHelper.GetChildrenCount(element); i++) parts.Add(VisualTreeHelper.GetChild(element, i));
            return string.Join(" ", parts.Select(Visible).Where(t => t.Length > 0));
        }

        private static T? Ancestor<T>(DependencyObject? from) where T : DependencyObject
        {
            while (from is not null and not T)
                from = from is Visual ? VisualTreeHelper.GetParent(from) : LogicalTreeHelper.GetParent(from);
            return from as T;
        }
    }
}
