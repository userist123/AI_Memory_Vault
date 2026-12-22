using LogAnalyzer.UI.Views;

namespace LogAnalyzer.UI.ViewModels
{
    /// <summary>The tiles of „Conturi locale și USB”: 0 only when events were read and nothing was found; "—" (necitit) before that.</summary>
    public partial class MainViewModel
    {
        private bool _standaloneDataRead;
        public bool StandaloneDataRead => _standaloneDataRead;
        public string SamEventsTile => TileText.Count(AdEventsAnalyzedCount, StandaloneDataRead);
        public string SamAdminTile => TileText.Count(SamAdminGroupModificationsCount, StandaloneDataRead);
        public string SamUsbTile => TileText.Count(SamUsbStorageEventsCount, StandaloneDataRead);
        public string SamAuditTile => TileText.Count(SamAuditPolicyTamperingCount, StandaloneDataRead);
        public string SamPrivilegeTile => TileText.Count(SamHighPrivilegeAssignmentsCount, StandaloneDataRead);
        public string LolbasTile => TileText.Count(LolbasFindings.Count, StandaloneDataRead);

        /// <summary>Called after the analysis filled the counts.</summary>
        private void ShowStandaloneTiles(bool eventsWereRead)
        {
            _standaloneDataRead = eventsWereRead;
            foreach (var name in new[] { nameof(StandaloneDataRead), nameof(SamEventsTile), nameof(SamAdminTile), nameof(SamUsbTile), nameof(SamAuditTile), nameof(SamPrivilegeTile), nameof(LolbasTile) })
                OnPropertyChanged(name);
        }
    }
}
