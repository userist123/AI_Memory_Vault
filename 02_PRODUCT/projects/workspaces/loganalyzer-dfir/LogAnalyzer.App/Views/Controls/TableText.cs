using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using LogAnalyzer.UI.Services;

namespace LogAnalyzer.UI.Views.Controls
{
    /// <summary>The text of the table menu: what is copied, and the one way it may leave (<see cref="TableCopyGuard"/>). No window needed.</summary>
    internal static class TableText
    {
        /// <summary>One value as one cell of a tab separated line: no break inside, and nothing a spreadsheet would run as a formula.</summary>
        internal static string Cell(string? value)
        {
            var flat = Regex.Replace(value ?? "", "\r\n|[\r\n\t\v\f\u0085\u2028\u2029]", " ");
            var start = flat.TrimStart();
            var formula = start.Length > 0 && (start[0] is '=' or '@' || start[0] is '+' or '-' && start.Length > 1 && !double.TryParse(start, out _));
            // „;” splits a pasted line on a spreadsheet set to it, so a formula after it is neutralised like one at the start
            flat = Regex.Replace(flat, "(; *)(?=[=+\\-@])", "$1'");
            return formula ? "'" + flat : flat;
        }

        /// <summary>Header line and one line per row, tab separated.</summary>
        internal static string Rows(IEnumerable<string> headers, IEnumerable<IReadOnlyList<string>> rows) =>
            string.Join("\r\n", new[] { string.Join("\t", headers.Select(Cell)) }.Concat(rows.Select(r => string.Join("\t", r.Select(Cell)))));

        /// <summary>
        /// Lets table text out (clipboard or notes) only as <see cref="TableCopyGuard.Decide"/> allows: one cell is free, more is licensed and audited
        /// before <paramref name="deliver"/> runs. Returns null when delivered, otherwise the refusal sentence.
        /// </summary>
        internal static string? Release(int cells, int rows, Func<string?> refusal, Func<int, string?> audit, Action deliver)
        {
            var decision = TableCopyGuard.Decide(false, cells, () => rows, refusal, audit);
            if (!decision.Allowed) return decision.Refusal;
            deliver();
            return null;
        }
    }
}
