namespace LogAnalyzer.UI.ViewModels
{
    /// <summary>The state of live monitoring as the sidebar says it: what really runs, not the network mode of the application.</summary>
    public partial class MainViewModel
    {
        private string _liveCoverageNote = string.Empty;

        internal static string LiveBadge(bool active, bool partial) =>
            !active ? "Monitorizare în timp real: oprită" : partial ? "Monitorizare în timp real: activă parțial" : "Monitorizare în timp real: activă";

        public string LiveMonitoringBadge => LiveBadge(IsLiveMonitoringActive, _liveCoverageNote.Length > 0);

        partial void OnIsLiveMonitoringActiveChanged(bool value) => OnPropertyChanged(nameof(LiveMonitoringBadge));
    }
}
