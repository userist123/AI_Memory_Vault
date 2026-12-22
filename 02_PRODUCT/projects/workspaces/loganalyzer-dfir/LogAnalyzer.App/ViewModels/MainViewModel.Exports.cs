using System.Collections.Generic;
using System.Linq;
using LogAnalyzer.Core.Models;

namespace LogAnalyzer.UI.ViewModels
{
    /// <summary>Exports of the main window (audit 2026-12-22): the sealed package is the archive of the open case, never a package made up from the session.</summary>
    public partial class MainViewModel
    {
        /// <summary>The alerts that are detections (the synthetic „test alert” is never reported).</summary>
        private List<DetectedIssue> ReportableIssues() => DetectedIssues.Where(i => !i.IsTestAlert).ToList();

        private string ReportHashes() => HashesForReport(WorkspaceSourceLine, _currentSessionHashes);

        /// <summary>
        /// The import hashes belong to the files loaded with „Încarcă jurnale”. When the pages show a case instead (or a case failed to load), they are
        /// not the hashes of the reported data and are not printed.
        /// </summary>
        internal static string HashesForReport(string sourceLine, string sessionHashes) => sourceLine == NoCaseSourceLine ? sessionHashes : "";

        internal const string NoOpenCaseForArchive =
            "Deschideți sau creați un caz în pagina Investigație, apoi sigilați pachetul. Nu s-a creat niciun fișier.";

        /// <summary>
        /// Archives the case that is open, through the command of the Investigation page (same destination dialog, export audit, signing and verification).
        /// With no case open nothing is written.
        /// </summary>
        internal static void SealOpenCase(InvestigationViewModel investigation, Action<string> status)
        {
            if (investigation.CurrentResult?.Case is null) { status(NoOpenCaseForArchive); return; }
            investigation.ReportStatus = "";
            investigation.ExportCaseArchiveCommand.Execute(null);
            if (investigation.ReportStatus.Length > 0) status(investigation.ReportStatus);   // empty: the operator closed the destination dialog
        }
    }
}
