using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using LogAnalyzer.Core.Interfaces;
using LogAnalyzer.UI.ViewModels;

namespace LogAnalyzer.UI.Views
{
    public partial class EventExplorerView : UserControl
    {
        private MainViewModel? _main;
        private ScrollViewer? _page;      // scrolls the whole view when the window is too low for it
        private bool _low;
        private double _openFiltersHeight;   // as last seen unfolded: folded filters say nothing about the room they need
        private GridLength _detailsWidth = new(1, GridUnitType.Star);

        public EventExplorerView()
        {
            InitializeComponent();
            PageWheel.Attach(LeftPane);
            EventsGrid.Sorting += SortAllRows;
            EventsGrid.SizeChanged += (_, _) => FitColumns();
            EventsGrid.SelectionChanged += (_, e) => { if (e.AddedItems.Count > 0) EventsGrid.ScrollIntoView(e.AddedItems[0]); };   // a row chosen by the search of the window
            FiltersToggle.Click += (_, _) => FitPage();
            DetailsToggle.Click += (_, _) => FitPage();
            SizeChanged += (_, _) => FitPage();
            FilterCard.SizeChanged += (_, _) => { if (!_low) FitPage(); };
            DataContextChanged += (_, _) => Follow(DataContext as MainViewModel);
            Loaded += (_, _) =>
            {
                if (_page is null && (_page = PageAround(this)) is not null) _page.SizeChanged += (_, _) => FitPage();
                Follow(DataContext as MainViewModel);
                ShowOrder();              // the table forgets the arrows when it gets its list
                FitPage();
            };
        }

        private void Follow(MainViewModel? main)
        {
            if (ReferenceEquals(main, _main)) return;
            if (_main is not null) _main.PropertyChanged -= OnMainChanged;
            _main = main;
            if (_main is not null) _main.PropertyChanged += OnMainChanged;
            ShowOrder();
        }

        private void OnMainChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(MainViewModel.EvtxOrder)) ShowOrder();
            else if (e.PropertyName == nameof(MainViewModel.EventFiltersHideRows)) FitPage();
        }

        // ---- the order of all the rows

        private static EventColumn? ColumnOf(DataGridColumn column) => column.SortMemberPath switch
        {
            "TimeCreated" => EventColumn.Time,
            "EventId" => EventColumn.EventId,
            "Level" => EventColumn.Level,
            "ProviderName" => EventColumn.Provider,
            "MachineName" => EventColumn.Station,
            _ => null,
        };

        /// <summary>The table holds one page: left alone, it would put only those 100 rows in order and look as if the whole log were.</summary>
        private void SortAllRows(object sender, DataGridSortingEventArgs e)
        {
            e.Handled = true;
            if (ColumnOf(e.Column) is { } column) _main?.SortEvents(column);
        }

        /// <summary>The arrow stands on the header all the rows are ordered by.</summary>
        private void ShowOrder()
        {
            var order = _main?.EvtxOrder ?? EventOrder.NewestFirst;
            foreach (var column in EventsGrid.Columns)
                column.SortDirection = ColumnOf(column) != order.Column ? null : order.Descending ? ListSortDirection.Descending : ListSortDirection.Ascending;
            FitColumns();
        }

        // ---- the room (EventTableLayout)

        private void FitColumns()
        {
            if (EventsGrid.ActualWidth <= 0) return;
            var hidden = EventTableLayout.Hidden(EventsGrid.ActualWidth, (_main?.EvtxOrder ?? EventOrder.NewestFirst).Column);
            foreach (var column in EventsGrid.Columns)
                column.Visibility = ColumnOf(column) is { } known && hidden.Contains(known) ? Visibility.Collapsed : Visibility.Visible;
            // the table keeps the old width of the message when columns go: asked again, it takes the room they freed
            MessageColumn.Width = 0;
            MessageColumn.Width = new DataGridLength(1, DataGridLengthUnitType.Star);
            HiddenColumns.Text = EventTableLayout.HiddenText(hidden);
            HiddenColumns.Visibility = hidden.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void FitPage()
        {
            var visible = _page is { ActualHeight: > 0 } ? _page.ActualHeight : ActualHeight;
            if (visible <= 0) return;
            if (!_low) _openFiltersHeight = FilterCard.ActualHeight;
            var low = EventTableLayout.IsLow(visible, _openFiltersHeight);
            if (low && !_low) _detailsWidth = DetailsColumn.Width;     // as the user left it
            var folded = low ? Visibility.Collapsed : Visibility.Visible;
            var toggles = low ? Visibility.Visible : Visibility.Collapsed;
            (Lead.Visibility, Rule.Visibility) = (folded, folded);
            (FiltersToggle.Visibility, DetailsToggle.Visibility) = (toggles, toggles);
            PageRoot.Margin = low ? new Thickness(12, 6, 8, 6) : new Thickness(20);
            FilterCard.Padding = new Thickness(low ? 8 : 14);
            FilterCard.Margin = new Thickness(0, 0, 0, low ? 6 : 12);
            // a filter that hides rows is never folded away
            MoreFilters.Visibility = !low || FiltersToggle.IsChecked == true || _main?.EventFiltersHideRows == true ? Visibility.Visible : Visibility.Collapsed;
            var details = !low || DetailsToggle.IsChecked == true;
            (Details.Visibility, Splitter.Visibility) = details ? (Visibility.Visible, Visibility.Visible) : (Visibility.Collapsed, Visibility.Collapsed);
            if (low != _low || low)
            {
                DetailsColumn.Width = details ? _detailsWidth : new GridLength(0);
                SplitterColumn.Width = new GridLength(details ? 4 : 0);
            }
            TableRow.Height = low ? new GridLength(EventTableLayout.TableHeight(visible)) : new GridLength(1, GridUnitType.Star);
            if (low != _low) MessageColumn.ElementStyle = (Style)Resources[low ? "EventTextOneLineStyle" : "EventTextStyle"];
            _low = low;
        }

        private static ScrollViewer? PageAround(DependencyObject? from)
        {
            while (from is not null && (from = VisualTreeHelper.GetParent(from)) is not ScrollViewer) { }
            return from as ScrollViewer;
        }
    }
}
