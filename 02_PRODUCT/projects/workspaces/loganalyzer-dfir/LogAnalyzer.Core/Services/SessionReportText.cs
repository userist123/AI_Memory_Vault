using System;
using System.Globalization;

namespace LogAnalyzer.Core.Services
{
    /// <summary>
    /// The wording of the two working reports of an analysis session (PDF and HTML). A report states only what this run established: nothing here
    /// says that integrity was confirmed, because neither report reads the evidence again.
    /// </summary>
    public static class SessionReportText
    {
        public const string Title = "Raport de lucru al sesiunii de analiză (DFIR)";

        public const string Scope =
            "Raport de lucru al sesiunii curente de analiză. Nu este raportul cazului din pagina Investigație, care reverifică probele.";

        public const string IntegrityHeading = "1. Integritatea datelor";

        public const string NoHashes =
            "Neverificat: pentru fișierele încărcate în această sesiune nu este disponibil niciun hash, deci integritatea lor nu a fost verificată. " +
            "Fraza nu privește probele unui caz: reverificarea lor este cea din pagina Investigație.";

        public const string HashesPreamble = "SHA-256 calculate la import. Nu au fost verificate din nou pentru acest raport.";

        public const string NoAlerts =
            "Nicio alertă în această sesiune. Aceasta nu dovedește absența unui incident.";

        /// <summary>The line of an open case („Cazul …”) speaks for itself: nothing was hashed at an import then, so the sentence about the import would be false.</summary>
        public static string Integrity(string? sessionHashes) =>
            string.IsNullOrWhiteSpace(sessionHashes) ? NoHashes
            : sessionHashes.StartsWith("Cazul ", StringComparison.Ordinal) ? sessionHashes.TrimEnd()
            : HashesPreamble + "\n" + sessionHashes.TrimEnd();

        /// <summary>The line printed under a list that holds fewer rows than exist; null when every row is shown.</summary>
        public static string? CutNotice(int shown, int total) => total > shown
            ? string.Format(CultureInfo.InvariantCulture, "Lista este trunchiată: sunt afișate {0} din {1} rânduri din cronologie (cele mai recente).", shown, total)
            : null;
    }
}
