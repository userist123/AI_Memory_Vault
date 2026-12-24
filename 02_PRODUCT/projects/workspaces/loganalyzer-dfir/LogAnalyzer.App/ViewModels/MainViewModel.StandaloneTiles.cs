using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LogAnalyzer.Core.Services;
using LogAnalyzer.UI.Views;

namespace LogAnalyzer.UI.ViewModels
{
    /// <summary>
    /// The tiles of „Conturi locale și USB” and of „Active Directory”: 0 only when the events that could show it were read and nothing was found; "—" before that.
    /// Accounts, groups, audit policy, privileges and logons are written in the Security log: without it they are not read, whatever else was loaded.
    /// </summary>
    public partial class MainViewModel
    {
        /// <summary>Event IDs only the Security log carries in quantity; one of them among the loaded events means that log was loaded.</summary>
        internal static readonly int[] SecurityLogEventIds = [1102, 4608, 4616, 4624, 4625, 4634, 4647, 4648, 4672, 4688, 4689, 4719, 4720, 4726, 4732, 4738, 4768, 4769, 4907, 5379];

        private bool _standaloneDataRead;
        private bool _securityLogRead;
        private bool _deviceSourceRead;
        private bool _newestWithoutSecurity;   // the logons are looked for only in the newest events, and the security log is among the older ones
        public bool StandaloneDataRead => _standaloneDataRead;
        public bool SecurityLogRead => _securityLogRead;
        public string SamEventsTile => TileText.Count(AdEventsAnalyzedCount, StandaloneDataRead);
        public string SamAdminTile => TileText.Count(SamAdminGroupModificationsCount, SecurityLogRead);
        public string SamUsbTile => TileText.Count(SamUsbStorageEventsCount, _deviceSourceRead || SamUsbStorageEventsCount > 0);
        public string SamAuditTile => TileText.Count(SamAuditPolicyTamperingCount, SecurityLogRead);
        public string SamPrivilegeTile => TileText.Count(SamHighPrivilegeAssignmentsCount, SecurityLogRead);
        public string LolbasTile => TileText.Count(LolbasFindings.Count, StandaloneDataRead);
        public string AdGroupTile => TileText.Count(AdPrivilegedGroupChangesCount, SecurityLogRead);
        public string AdKerberosTile => TileText.Count(AdKerberosAttacksCount, SecurityLogRead);
        public string AdPolicyTile => TileText.Count(AdGpoPolicyChangesCount, SecurityLogRead);
        public string AdLogonsTile => TileText.Count(UbaAnomalies.Count, !_newestWithoutSecurity && SecurityLogRead);

        /// <summary>The totals of the start page: null until the first ones were read (the tiles say „…”), false when they could not be read („—”). 0 is shown only when it was counted.</summary>
        private bool? _totalsRead;
        private string Total(int count) => _totalsRead is null ? TotalsComing : TileText.Count(count, _totalsRead.Value);
        internal const string TotalsComing = "…";
        public string TotalEventsTile => Total(TotalEventsCount);
        public string TotalRegistryTile => Total(TotalRegistryCount);
        public string TotalHostsTile => Total(TotalHostsCount);

        /// <summary>Called when the totals were read, and when that failed.</summary>
        private void ShowTotalTiles(bool read)
        {
            _totalsRead = read;
            foreach (var name in new[] { nameof(TotalEventsTile), nameof(TotalRegistryTile), nameof(TotalHostsTile) }) OnPropertyChanged(name);
        }

        // The two questions below read the database: the analysis asks them on its background thread and the tiles get the answers.
        private bool SecurityLogLoaded()
        {
            try { return _databaseService.GetEvents(1, 0, "", null!, SecurityLogEventIds.ToList()).Any(); }
            catch (Exception ex) when (ex is Microsoft.Data.Sqlite.SqliteException or IOException) { return false; }   // unknown is shown as not read, never as zero
        }

        /// <summary>A log that shows devices was loaded: only then „0 USB” is something the application looked for.</summary>
        private bool DeviceSourceLoaded()
        {
            try { return _databaseService.GetEvents(5000, 0, "", null!, [6416, 20001, 20003, 400, 410, 2003, 2100, 2102, 20110]).Any(AdReportScope.IsDeviceEvent); }
            catch (Exception ex) when (ex is Microsoft.Data.Sqlite.SqliteException or IOException) { return false; }
        }

        /// <summary>Called after the analysis filled the counts.</summary>
        private void ShowStandaloneTiles(bool eventsWereRead, bool securityRead, bool deviceSourceRead)
        {
            _deviceSourceRead = deviceSourceRead;
            _standaloneDataRead = eventsWereRead;
            _securityLogRead = securityRead;
            foreach (var name in new[] { nameof(StandaloneDataRead), nameof(SecurityLogRead), nameof(SamEventsTile), nameof(SamAdminTile), nameof(SamUsbTile), nameof(SamAuditTile),
                         nameof(SamPrivilegeTile), nameof(LolbasTile), nameof(AdGroupTile), nameof(AdKerberosTile), nameof(AdPolicyTile), nameof(AdLogonsTile) })
                OnPropertyChanged(name);
        }
    }
}
