using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace LogAnalyzer.UI.Services
{
    /// <summary>
    /// Copying rows out of a table (Ctrl+C, Ctrl+Insert, the Copy command) is a way out of the application like the CSV export: it needs the same licence
    /// right and it is written to the sealed audit (page and number of rows, never the content) before anything reaches the clipboard. A single cell, or
    /// text selected inside a cell, stays free. One class handler covers every <see cref="DataGrid"/>, also in windows opened later.
    /// </summary>
    public static class TableCopyGuard
    {
        /// <summary>What happens to one copy from a table: let through (with or without an audit line) or refused with a sentence.</summary>
        internal sealed record Decision(bool Allowed, string? Refusal = null);

        /// <summary>
        /// The pure decision. One cell (or nothing, or text inside a cell) passes without a trace. More than one cell is the table leaving: every
        /// condition of an export is asked (<paramref name="refusal"/>), then the audit line is written (<paramref name="audit"/>: rows), and only then
        /// the copy passes.
        /// </summary>
        internal static Decision Decide(bool insideText, int selectedCells, Func<int> selectedRows, Func<string?> refusal, Func<int, string?> audit)
        {
            if (insideText || selectedCells <= 1) return new(true);
            if (refusal() is { } no) return new(false, no);
            return audit(selectedRows()) is { } unwritten ? new(false, unwritten) : new(true);
        }

        /// <summary>Why nothing may be copied now; null when the conditions of the CSV export hold.</summary>
        internal static string? Refusal(bool signedIn, string? loading)
        {
            if (!signedIn) return "Copierea nu s-a făcut: nu există o sesiune deschisă (sau sesiunea este blocată).";
            if (!LogAnalyzer.Core.Services.LicenseGate.Require(LogAnalyzer.Core.Services.LicenseFeatures.ReportPv, out var licence)) return "Copierea nu s-a făcut. " + licence;
            return loading is null ? null : "Încărcarea datelor nu s-a terminat. Copiați după terminare.";
        }

        private static bool _registered;

        /// <summary>Registered once for the whole process; further calls do nothing.</summary>
        public static bool Register()
        {
            if (_registered) return true;
            _registered = true;
            EventManager.RegisterClassHandler(typeof(DataGrid), CommandManager.PreviewExecutedEvent, new ExecutedRoutedEventHandler(OnCopy));
            return true;
        }

        private static void OnCopy(object sender, ExecutedRoutedEventArgs e)
        {
            if (e.Command != ApplicationCommands.Copy || sender is not DataGrid grid) return;
            var window = Window.GetWindow(grid);
            var main = Application.Current?.MainWindow?.DataContext as LogAnalyzer.UI.ViewModels.MainViewModel;
            var cells = grid.SelectedCells;
            var decision = Decide(e.OriginalSource is TextBoxBase, cells.Count, () => cells.Select(c => c.Item).Distinct().Count(),
                () => Refusal(AuthApp.Session is { Locked: false, Ended: false }, main?.TableCopyLoading()),
                rows => ExportAudit.CopyRows(ExportAudit.LiveCaseId, window is Views.GenericDetailWindow ? "detalii" : main?.TableCopyPage() ?? window?.GetType().Name ?? "necunoscută", rows));
            if (decision.Allowed) return;
            e.Handled = true;   // the grid's own copy is not run: nothing reaches the clipboard
            if (window is Views.GenericDetailWindow detail) detail.ShowStatus(decision.Refusal!);
            if (main is not null) main.StatusMessage = decision.Refusal!;
        }
    }
}
