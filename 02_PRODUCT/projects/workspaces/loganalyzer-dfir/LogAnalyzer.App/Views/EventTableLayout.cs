using System.Collections.Generic;
using System.Linq;
using LogAnalyzer.Core.Interfaces;

namespace LogAnalyzer.UI.Views
{
    /// <summary>
    /// What „Jurnale Windows” shows in the room it has, in units of the page (at 130 % text size a 1366x768 screen gives it about 850 x 460). The message comes first: columns that say
    /// less are hidden before it is pushed off the screen, and on a low screen the filters and the details fold away so that rows are seen. No WPF here.
    /// </summary>
    public static class EventTableLayout
    {
        /// <summary>The table shows at least this many rows on the screen, whatever its size.</summary>
        public const int Rows = 8;
        /// <summary>Heights of the theme: a row of one line, the header of the table.</summary>
        internal const double RowHeight = 30, HeaderHeight = 34;
        // the title with the filter line above the table, the line of the page buttons under it
        private const double Above = 100, Below = 60;
        private const double TimeWidth = 180, IdWidth = 60, ScrollBar = 18;

        /// <summary>The narrowest message that still says what happened.</summary>
        public const double MessageWidth = 240;

        // the first is hidden first
        private static readonly (EventColumn Column, double Width)[] LessImportant = [(EventColumn.Provider, 140), (EventColumn.Station, 110), (EventColumn.Level, 100)];

        /// <summary>The columns that do not fit in a table of this width beside the message, never the one the rows are ordered by.</summary>
        public static IReadOnlyList<EventColumn> Hidden(double tableWidth, EventColumn orderedBy)
        {
            var hidden = new List<EventColumn>();
            var needed = TimeWidth + IdWidth + LessImportant.Sum(c => c.Width) + MessageWidth + ScrollBar;
            foreach (var (column, width) in LessImportant)
            {
                if (needed <= tableWidth) break;
                if (column == orderedBy) continue;
                hidden.Add(column);
                needed -= width;
            }
            return hidden;
        }

        /// <summary>So little of the page is on the screen at once that the filters and the details are folded.</summary>
        public static bool IsLow(double visibleHeight) => visibleHeight < 500;

        // under this much room beside the open filters fewer than six rows are seen
        private const double BesideFilters = 400;

        /// <summary>The same, when the height of the open filters is known: at a large text size they wrap into several lines and leave only a few rows.</summary>
        public static bool IsLow(double visibleHeight, double openFiltersHeight) => IsLow(visibleHeight) || (openFiltersHeight > 0 && visibleHeight - openFiltersHeight < BesideFilters);

        /// <summary>The height of the table on a low screen: the rows, and the page buttons still under them when there is room.</summary>
        public static double TableHeight(double visibleHeight) => System.Math.Max(HeaderHeight + Rows * RowHeight, visibleHeight - Above - Below);

        /// <summary>The names of the hidden columns, for the line under the table; "" when all are shown.</summary>
        public static string HiddenText(IReadOnlyList<EventColumn> hidden) => hidden.Count == 0 ? ""
            : (hidden.Count == 1 ? "Coloana ascunsă ca să încapă mesajul: " : "Coloanele ascunse ca să încapă mesajul: ")
              + string.Join(", ", hidden.Select(c => c switch { EventColumn.Provider => "Sursă", EventColumn.Station => "Stație", _ => "Nivel" })) + (hidden.Count == 1 ? ". Se vede" : ". Se văd") + " când tabelul este mai lat.";
    }
}
