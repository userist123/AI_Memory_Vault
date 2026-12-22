namespace LogAnalyzer.UI.ViewModels
{
    /// <summary>Exports of the main window (audit 2026-12-22): the sealed package is the archive of the open case, never a package made up from the session.</summary>
    public partial class MainViewModel
    {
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
