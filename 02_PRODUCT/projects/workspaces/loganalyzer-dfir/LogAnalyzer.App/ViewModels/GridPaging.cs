using System;
using LogAnalyzer.Dfir.Language;

namespace LogAnalyzer.UI.ViewModels
{
    /// <summary>The arithmetic and the words of a paged grid: a page is never below 1 or past the last one.</summary>
    public static class GridPaging
    {
        public const string NoRows = "Niciun rând de afișat (0 din 0)";

        public static int TotalPages(int total, int size) => Math.Max(1, (int)(((long)Math.Max(0, total) + size - 1) / size));

        public static int Clamp(int page, int totalPages) => Math.Clamp(page, 1, Math.Max(1, totalPages));

        /// <summary>"Rândurile 101-200 din 250" for a page already clamped.</summary>
        public static string RowsText(int page, int size, int total)
        {
            if (total <= 0) return NoRows;
            long first = (long)(page - 1) * size + 1;
            return $"Rândurile {RoText.Number(first)}-{RoText.Number(Math.Min((long)page * size, total))} din {RoText.Number(total)}";
        }
    }
}
