using System;
using System.Collections.Generic;
using System.Linq;
using LogAnalyzer.Dfir.Language;

namespace LogAnalyzer.Core.Services
{
    /// <summary>
    /// The rows of a table that a PDF or HTML report holds. A log made with hundreds of thousands of names gives as many rows: a PDF of them does not fit in the memory of a station and nobody reads
    /// it. The CSV report holds all of them.
    /// </summary>
    public static class ReportRows
    {
        public const int Limit = 1_000;

        /// <summary>All the rows or, when they are too many, the gravest first and, of the same severity, the newest first.</summary>
        /// <param name="left">The sentence that says how many there are; "" when the report holds all of them.</param>
        /// <param name="all">Where all of them are, in a sentence.</param>
        public static IReadOnlyList<T> Of<T>(IReadOnlyList<T> rows, Func<T, string> severity, Func<T, DateTime> time, out string left, string all = "Fișierul făcut cu „Exportă CSV” le conține pe toate.")
        {
            left = "";
            if (rows.Count <= Limit) return rows;
            left = $"În tabel sunt {RoText.Number(Limit)} din {RoText.Count(rows.Count, "rând", "rânduri")}: cele mai grave, iar la aceeași severitate cele mai noi. {all}";
            return rows.OrderByDescending(r => Rank(severity(r))).ThenByDescending(time).Take(Limit).ToList();
        }

        /// <summary>The gravest first; rows of the same severity keep their order. A grave sign among thousands of observations stood on page 152 of a report (T19).</summary>
        public static List<T> GravestFirst<T>(IEnumerable<T> rows, Func<T, string> severity) => rows.OrderByDescending(r => Rank(severity(r))).ToList();

        private static int Rank(string severity) => severity switch { "Critical" => 4, "High" => 3, "Medium" => 2, "Low" => 1, _ => 0 };
    }
}
