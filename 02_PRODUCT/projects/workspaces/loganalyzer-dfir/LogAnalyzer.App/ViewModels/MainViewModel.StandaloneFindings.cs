using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Core.Services;
using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Profile;

namespace LogAnalyzer.UI.ViewModels
{
    /// <summary>
    /// The two tables of „Conturi locale și USB”: the storage devices in one, everything about accounts, audit and rights in the other. <see cref="StandaloneSamFindings"/>
    /// keeps the whole list for the reports.
    /// </summary>
    public partial class MainViewModel
    {
        public LogAnalyzer.UI.Services.RangeObservableCollection<StandaloneSamFinding> LocalAccountFindings { get; } = new();
        public LogAnalyzer.UI.Services.RangeObservableCollection<StandaloneSamFinding> StorageMediaFindings { get; } = new();
        public string LocalAccountFindingsText => RoText.Count(LocalAccountFindings.Count, "rând", "rânduri");
        public string StorageMediaFindingsText => $"{RoText.Count(StorageMediaFindings.Count, "dispozitiv", "dispozitive")}, din care {SamUsbStorageEventsCount} pe USB";

        internal static bool IsStorageRow(StandaloneSamFinding f) => f.Category == StandaloneSamAuditEngine.StorageCategory;

        /// <summary>Called after the analysis filled the whole list and the counts.</summary>
        private void ShowStandaloneFindings()
        {
            LocalAccountFindings.Clear();
            StorageMediaFindings.Clear();
            var rows = StandaloneSamFindings.ToLookup(IsStorageRow);
            StorageMediaFindings.AddRange(rows[true]);
            LocalAccountFindings.AddRange(rows[false]);
            OnPropertyChanged(nameof(LocalAccountFindingsText));
            OnPropertyChanged(nameof(StorageMediaFindingsText));
        }

        /// <summary>The approved accounts and maintenance windows of the procedure profile, for the days on which the log was cleared or the audit policy changed; null = no profile.</summary>
        private static LogMaintenancePolicy? StationMaintenancePolicy(IEnumerable<ParsedEvent> events) =>
            ProfileProvider.Shared.MaintenancePolicyFor(events.Where(e => e.EventId is 1102 or 4719 && e.TimeCreated.Ticks > 0).Select(e => new DateTimeOffset(EventTimeText.ToUtc(e.TimeCreated))));
    }
}
