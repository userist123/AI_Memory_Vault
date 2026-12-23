using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using LogAnalyzer.UI.Views.Controls;

namespace LogAnalyzer.UI.Views
{
    /// <summary>The room of the tables (<see cref="CaseTableLayout"/>).</summary>
    public partial class InvestigationView
    {
        private ScrollViewer? _page;      // scrolls the whole view when the window is too low for it

        private void Sections_Loaded(object sender, RoutedEventArgs e)
        {
            if (_page is null && (_page = PageAround(this)) is not null) _page.SizeChanged += (_, _) => FitSections();
            FitSections();
        }

        private void FitSections()
        {
            if (_page is not { ActualHeight: > 0 } page) return;
            var height = CaseTableLayout.SectionsHeight(page.ActualHeight);
            if (Math.Abs(PageFill.GetMinHeight(ResultSections) - height) > 0.5) PageFill.SetMinHeight(ResultSections, height);
        }

        private void Findings_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (Fit(FindingsGrid, CaseTableLayout.Findings, FindingsHidden) is not { } hidden) return;
            FindingsText.Width = new DataGridLength(CaseTableLayout.TextWidth(CaseTableLayout.Findings, FindingsGrid.ActualWidth, hidden));
        }

        private void Timeline_SizeChanged(object sender, SizeChangedEventArgs e) => Fit(TimelineGrid, CaseTableLayout.Timeline, TimelineHidden);

        /// <summary>Hides what does not fit and says so under the table. A column the rows are ordered or filtered by stays: without it nobody would know why they stand so.</summary>
        private static IReadOnlyList<CaseTableLayout.Column>? Fit(DataGrid grid, IReadOnlyList<CaseTableLayout.Column> columns, TextBlock note)
        {
            if (grid.ActualWidth <= 0) return null;
            var kept = grid.Columns.Where(c => c.SortDirection is not null || c.Header?.ToString()?.StartsWith("Filtrat: ", StringComparison.Ordinal) == true).Select(c => c.SortMemberPath).ToList();
            var hidden = CaseTableLayout.Hidden(columns, grid.ActualWidth, kept);
            foreach (var column in grid.Columns)
                if (!string.IsNullOrEmpty(column.SortMemberPath)) column.Visibility = hidden.Any(h => h.Path == column.SortMemberPath) ? Visibility.Collapsed : Visibility.Visible;
            note.Text = CaseTableLayout.HiddenText(hidden);
            note.Visibility = hidden.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            return hidden;
        }

        private static ScrollViewer? PageAround(DependencyObject? from)
        {
            while (from is not null && (from = VisualTreeHelper.GetParent(from)) is not ScrollViewer) { }
            return from as ScrollViewer;
        }
    }
}
