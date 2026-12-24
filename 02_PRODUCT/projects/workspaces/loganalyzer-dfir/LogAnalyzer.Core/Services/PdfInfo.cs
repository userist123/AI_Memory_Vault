using QuestPDF.Fluent;
using QuestPDF.Infrastructure;

namespace LogAnalyzer.Core.Services
{
    /// <summary>
    /// What a reader shows and says of a PDF instead of the name of its file: the title, and the language, from which a screen reader chooses its voice (EN 301 549, 10.2.4.2 and 10.3.1.1).
    /// </summary>
    public static class PdfInfo
    {
        private const int Longest = 200;

        public static Document Named(this Document document, string title) => document.WithMetadata(new DocumentMetadata
        {
            Title = Short(title),
            Creator = "LogAnalyzer DFIR",
            Language = "ro-RO",
        });

        /// <summary>A title that fits at the top of a page: one made of a text of the evidence has any length.</summary>
        public static string Short(string title) => title.Length > Longest ? title[..Longest] + "…" : title;
    }
}
