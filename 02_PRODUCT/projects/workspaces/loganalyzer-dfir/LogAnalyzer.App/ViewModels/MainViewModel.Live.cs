using System;

namespace LogAnalyzer.UI.ViewModels
{
    /// <summary>
    /// The state of page 11 as the sidebar says it: what really runs, not the network mode of the application. It names the Windows logs, because „supravegherea” of the page „Monitor
    /// dispozitive” is another one: with the same words the two seemed to contradict each other.
    /// </summary>
    public partial class MainViewModel
    {
        private string _liveCoverageNote = string.Empty;

        internal static string LiveBadge(bool active, bool partial) =>
            "Urmărirea jurnalelor Windows: " + (!active ? "oprită" : partial ? "activă parțial" : "activă");

        public string LiveMonitoringBadge => LiveBadge(IsLiveMonitoringActive, _liveCoverageNote.Length > 0);

        private readonly LogAnalyzer.Core.Services.Network.LiveAlertList _liveAlertList = new(LiveAlertRows);

        // the page shows the status line: what left the full list stays in it, whatever else is written there
        partial void OnLiveMonitoringStatusTextChanged(string value) => ShowRemovedAlerts();

        private void ShowRemovedAlerts()
        {
            if (LiveAlerts.Count > 0) LiveMonitoringStatusText = WithNote(LiveMonitoringStatusText, _liveAlertList.Note);
        }

        /// <summary>The status with the current note at its end, in place of an older one.</summary>
        internal static string WithNote(string status, string note)
        {
            if (note.Length == 0 || status.EndsWith(note, StringComparison.Ordinal)) return status;
            int old = status.IndexOf(LogAnalyzer.Core.Services.Network.LiveAlertList.NoteStart, StringComparison.Ordinal);
            return $"{(old < 0 ? status : status[..old]).TrimEnd()} {note}";
        }

        partial void OnIsLiveMonitoringActiveChanged(bool value) => OnPropertyChanged(nameof(LiveMonitoringBadge));
    }
}
