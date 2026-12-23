using System;
using System.Text.RegularExpressions;

namespace LogAnalyzer.Core.Models
{
    /// <summary>What the tables of alerts show and order by. An alert made from files has often no plain sentence: then its explanation is read from the start.</summary>
    public partial class DetectedIssue
    {
        private static readonly Regex SentenceEnd = new(@"(?<=[.!?])\s+(?=[\p{Lu}„])|\r?\n", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

        private string[] Parts => SentenceEnd.Split((Explanation ?? "").Trim(), 2);

        /// <summary>„Ce s-a întâmplat”: the plain sentence, else the first sentence of the explanation, else the title.</summary>
        public string Happened => Plain.Length > 0 ? Plain : Parts[0].Length > 0 ? Parts[0].Trim() : Title;

        /// <summary>„Procedură și acțiune”: the explanation, without the sentence the column before already says.</summary>
        public string Procedure => Plain.Length > 0 ? Explanation : Parts.Length > 1 ? Parts[1].Trim() : Parts[0].Length > 0 ? "Deschideți alerta pentru detalii." : "";

        /// <summary>Critical 4, High 3, Medium 2, Low 1, informative or unknown 0.</summary>
        public int SeverityRank => (Severity ?? "").Trim().ToUpperInvariant() switch { "CRITICAL" => 4, "HIGH" => 3, "MEDIUM" => 2, "LOW" => 1, _ => 0 };

        /// <summary>The time the alerts are ordered by; one without a time comes after the dated ones.</summary>
        public DateTime SortTime => CreatedAt == default ? DateTime.MaxValue : CreatedAt;
    }
}
