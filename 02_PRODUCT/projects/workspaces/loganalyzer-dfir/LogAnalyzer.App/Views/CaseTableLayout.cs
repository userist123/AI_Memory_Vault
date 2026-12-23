using System;
using System.Collections.Generic;
using System.Linq;

namespace LogAnalyzer.UI.Views
{
    /// <summary>
    /// What the tables of „Investigație completă (caz)” show in the room they have, in units of the page (at 130 % text size the normal window of 1492x866 gives the table about 660 of
    /// them, not 948). The sentence that says what happened comes first: a column that says less is hidden before the sentence, the state or the time is cut. No WPF here.
    /// </summary>
    public static class CaseTableLayout
    {
        /// <summary>A column beside the text. <paramref name="Path"/> is its sort path. It is shown only while the text keeps <paramref name="TextAtLeast"/>; 0 = it is never hidden.</summary>
        public sealed record Column(string Path, string Title, double Width, double TextAtLeast = 0);

        // in both lists the first is hidden first; the widths hold their longest value on two lines at most
        public static IReadOnlyList<Column> Findings { get; } =
        [
            new("Description", "Tehnic: detalii", 320, 480), new("Title", "Tehnic: titlu", 260, 480), new("RuleId", "Tehnic: regulă", 170, 480), new("Verification.State", "Verificare", 120, 420),
            new("Classification", "Tipul probei", 130, 280), new("FirstSeenUtc", "Prima", 135, 260), new("Status", "Stare", 130), new("Severity", "Severitate", 110),
        ];

        public static IReadOnlyList<Column> Timeline { get; } =
        [
            new("Process", "Proces", 130, 380), new("EvidenceId", "Probă", 90, 240), new("User", "Utilizator", 110, 240),
            new("EventId", "ID", 95), new("Source", "Sursă", 125), new("Time.Utc", "Ora", 155), new("", "Marcaj", 34),
        ];

        /// <summary>The narrowest text; a table with less room than this scrolls sideways.</summary>
        public const double TextMinWidth = 260;

        // the border of the table and its scroll bar
        private const double Edge = 20;

        /// <summary>The sort paths of the columns that do not fit in a table of this width beside the text; never one of <paramref name="kept"/> (the rows are ordered or filtered by it).</summary>
        public static IReadOnlyList<Column> Hidden(IReadOnlyList<Column> columns, double tableWidth, IReadOnlyCollection<string>? kept = null)
        {
            var hidden = new List<Column>();
            var text = tableWidth - Edge - columns.Sum(c => c.Width);
            foreach (var column in columns)
            {
                if (text >= column.TextAtLeast || column.TextAtLeast <= 0) break;
                if (kept?.Contains(column.Path) == true) continue;
                hidden.Add(column);
                text += column.Width;
            }
            return hidden;
        }

        /// <summary>All the room the shown columns leave.</summary>
        public static double TextWidth(IReadOnlyList<Column> columns, double tableWidth, IReadOnlyList<Column> hidden) =>
            Math.Max(TextMinWidth, Math.Floor(tableWidth - Edge - columns.Except(hidden).Sum(c => c.Width)));

        /// <summary>The names of the hidden columns, for the line under the table; "" when all are shown.</summary>
        public static string HiddenText(IReadOnlyList<Column> hidden) => hidden.Count == 0 ? ""
            : (hidden.Count == 1 ? "Coloana ascunsă ca să încapă textul: " : "Coloanele ascunse ca să încapă textul: ") + string.Join(", ", hidden.Reverse().Select(c => c.Title))
              + (hidden.Count == 1 ? ". Se vede" : ". Se văd") + " când tabelul este mai lat.";

        // ---- the height

        /// <summary>A row shows at most this many lines of the sentence; the whole of it is in the sheet under the table and in the tooltip.</summary>
        public const int Lines = 3;
        /// <summary>The height of that many lines at the 13 px of the tables (17.3 each), and not of one more.</summary>
        public const double TextMaxHeight = 53;
        // of the theme: what a cell adds around its text (padding, focus ring, line of the table), the header
        internal const double CellExtra = 9, HeaderHeight = 34;
        /// <summary>The line under the table that names the hidden columns.</summary>
        internal const double NoteHeight = 20;

        /// <summary>The least the sections of the page get, whatever the window (the page then scrolls), and the least of the table of findings.</summary>
        public const double MinSections = 560, MinFindings = 330;
        // the margin of the page under the sections
        private const double Under = 28;
        // inside the sections: their border and margin, the splitter
        private const double Inside = 18, Splitter = 8;

        /// <summary>The height of the sections: all that the window shows of the page at once, so the rows and the sheet under them are seen together.</summary>
        public static double SectionsHeight(double visible) => Math.Max(MinSections, Math.Floor(visible - Under));

        /// <summary>The height of the table of findings in sections this high: five parts, and three for the sheet under it.</summary>
        internal static double FindingsHeight(double sections) => Math.Max(MinFindings, (sections - Inside - Splitter) * 5 / 8);

        /// <summary>How many whole rows of <see cref="Lines"/> lines a table this high shows, with the line under it.</summary>
        internal static int WholeRows(double tableHeight) => (int)((tableHeight - NoteHeight - HeaderHeight) / (TextMaxHeight - 1 + CellExtra));
    }
}
