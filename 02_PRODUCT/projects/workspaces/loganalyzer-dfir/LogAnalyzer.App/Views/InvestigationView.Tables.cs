using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.UI.ViewModels;
using LogAnalyzer.UI.Views.Controls;

namespace LogAnalyzer.UI.Views
{
    /// <summary>The room of the tables (<see cref="CaseTableLayout"/>) and the way from a row to the sheet of its finding.</summary>
    public partial class InvestigationView
    {
        private ScrollViewer? _page;      // scrolls the whole view when the window is too low for it
        // how much of the sections a low window misses, the sheet it gets, and what stands around the table and the sheet (border, margin, splitter)
        private const double LowWindow = 60, LowWindowSheet = 340, SectionsEdge = 26;

        private void Sections_Loaded(object sender, RoutedEventArgs e)
        {
            if (_page is null && (_page = PageAround(this)) is not null) _page.SizeChanged += (_, _) => FitSections();
            FitSections();
        }

        private void FitSections()
        {
            if (_page is not { ActualHeight: > 0 } page) return;
            var height = CaseTableLayout.SectionsHeight(page.ActualHeight);
            // tester T12-15: a window this low (1366x768 at 125 %) never shows the table and the sheet together, so the sheet need not be squeezed under the table: it gets room for its text
            var low = height - page.ActualHeight > LowWindow;
            if (low) height = Math.Max(height, CaseTableLayout.MinFindings + LowWindowSheet + SectionsEdge);
            SheetRow.MinHeight = low ? LowWindowSheet : 120;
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

        // ---- from a row to the sheet

        /// <summary>Enter on a finding, before the table takes the key to move one row down.</summary>
        private void Findings_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter || Keyboard.Modifiers != ModifierKeys.None || (sender as DataGrid)?.SelectedItem is not Finding finding) return;
            e.Handled = true;
            ShowSheetOf(finding);
        }

        /// <summary>The page of the case around a table, null on another page.</summary>
        internal static InvestigationView? Around(DependencyObject? from)
        {
            while (from is not null and not InvestigationView) from = VisualTreeHelper.GetParent(from);
            return from as InvestigationView;
        }

        /// <summary>„Constatări” with this finding chosen, its sheet on the screen and the keyboard on it (the arrows then move the sheet).</summary>
        internal void ShowSheetOf(Finding finding)
        {
            if (DataContext is not InvestigationViewModel page) return;
            page.ShowSheetOf(finding);
            // the section may be drawn only now
            Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, () =>
            {
                if (!FindingSheet.IsVisible) return;
                FindingsGrid.ScrollIntoView(finding);
                FindingSheet.ScrollToTop();
                FindingSheet.BringIntoView();
                FindingSheet.Focus();
            });
        }

        /// <summary>
        /// The keyboard on the first row of „Constatări”, so the arrows and Enter act there. Left on „Vezi constatările”, at the top of the page, Tab went back up and Enter pressed
        /// „Investigație nouă” (tester T12-5). A list with no row leaves the keyboard on its section.
        /// </summary>
        private void FocusFirstFinding() => Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, () =>   // the command selects the section after the click, and it may be drawn only then
        {
            if (!FindingsGrid.IsVisible) return;
            var column = FindingsGrid.Columns.Where(c => c.Visibility == Visibility.Visible).MinBy(c => c.DisplayIndex);
            if (FindingsGrid.Items.Count == 0 || column is null) { (ResultSections.SelectedItem as TabItem)?.Focus(); return; }
            var first = FindingsGrid.Items[0];
            FindingsGrid.SelectedItem = first;
            FindingsGrid.ScrollIntoView(first, column);
            FindingsGrid.UpdateLayout();      // the row is made when it is drawn; only then is there a cell to take the keyboard
            if (column.GetCellContent(first)?.Parent is not DataGridCell cell) { FindingsGrid.Focus(); return; }
            FindingsGrid.CurrentCell = new DataGridCellInfo(cell);
            cell.Focus();
        });

        /// <summary>„Arată dovezile” and the buttons beside it open their part directly under their row: the row goes to the top of the sheet, so the part is on the screen at once.</summary>
        private void FindingSheet_Click(object sender, RoutedEventArgs e)
        {
            if (e.OriginalSource is not Button button || VisualTreeHelper.GetParent(button) is not WrapPanel row) return;
            Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, () =>
            {
                if (row.IsVisible && row.IsDescendantOf(FindingSheet)) FindingSheet.ScrollToVerticalOffset(FindingSheet.VerticalOffset + row.TranslatePoint(new Point(), FindingSheet).Y);
            });
        }

        private static ScrollViewer? PageAround(DependencyObject? from)
        {
            while (from is not null && (from = VisualTreeHelper.GetParent(from)) is not ScrollViewer) { }
            return from as ScrollViewer;
        }
    }

    /// <summary>
    /// „Proces” names a program. A shortcut, a Jump List and a download keep there the name of the file that was opened or brought: a document stands in „Rezumat”, not in this column.
    /// </summary>
    public sealed class TimelineProgramConverter : System.Windows.Data.IValueConverter
    {
        public static readonly TimelineProgramConverter Instance = new();

        private static readonly string[] FileSources = ["LNK", "JumpList", "BrowserDownload"];
        private static readonly string[] Programs = [".exe", ".com", ".scr", ".bat", ".cmd", ".ps1", ".vbs", ".js", ".wsf", ".hta", ".msi", ".pif", ".cpl", ".jar", ".dll"];

        internal static string Of(TimelineEvent e) =>
            FileSources.Contains(e.Source) && !Programs.Any(x => e.Process.EndsWith(x, StringComparison.OrdinalIgnoreCase)) ? "" : e.Process;

        public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) => value is TimelineEvent e ? LogAnalyzer.Dfir.Language.ReportText.InPlace(Of(e)) : "";
        public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) => System.Windows.Data.Binding.DoNothing;
    }

    /// <summary>
    /// „Sursă” in the timeline and in its filter says what the source is (tester T11-29: „EventLog:Security”, „Artifact:AnyDeskConnectionTrace”). The events, the saved views and the
    /// exported file keep the id.
    /// </summary>
    public sealed class TimelineSourceConverter : System.Windows.Data.IValueConverter
    {
        public static readonly TimelineSourceConverter Instance = new();

        public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) => LogAnalyzer.Dfir.Language.ReportText.InPlace(LogAnalyzer.Dfir.Language.TimelineSourceNames.Title(value as string));
        public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) => System.Windows.Data.Binding.DoNothing;
    }
}
