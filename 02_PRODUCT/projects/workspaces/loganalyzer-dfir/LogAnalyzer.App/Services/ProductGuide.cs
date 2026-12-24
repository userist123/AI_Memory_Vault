using System;

namespace LogAnalyzer.UI.Services
{
    /// <summary>The user guide shipped with the package (docs\GHID_DE_UTILIZARE.html). A development build or a copy without docs has none.</summary>
    public static class ProductGuide
    {
        public const string FileName = "GHID_DE_UTILIZARE.html";

        /// <summary>True when the guide of this installation can be opened.</summary>
        public static bool Exists => ExistsIn(AppContext.BaseDirectory);

        internal static bool ExistsIn(string baseDirectory) => ShellOpen.ProductDocumentProblem(FileName, baseDirectory, out _) is null;

        /// <summary>Opens the guide; null, or the reason why it was not opened.</summary>
        public static string? Open() => ShellOpen.OpenProductDocument(FileName);
    }
}
