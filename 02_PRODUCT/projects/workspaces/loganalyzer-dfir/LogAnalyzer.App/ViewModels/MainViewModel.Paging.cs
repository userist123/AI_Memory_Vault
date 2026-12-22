using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Infrastructure.Services;

namespace LogAnalyzer.UI.ViewModels
{
    /// <summary>What the paged grids (events, timeline, registry) say about the page shown.</summary>
    public partial class MainViewModel
    {
        [ObservableProperty] private string _evtxRowsText = GridPaging.NoRows;
        [ObservableProperty] private string _timelineRowsText = GridPaging.NoRows;
        [ObservableProperty] private string _registryRowsText = GridPaging.NoRows;
        [ObservableProperty] private string _timelineFilterNote = "";
        [ObservableProperty] private bool _isRegistryEmpty = true;
        [ObservableProperty] private string _registryEmptyText = NoRegistryLoaded;

        internal const string NoRegistryLoaded =
            "Niciun artefact de registru încărcat. Folosiți „Încarcă un folder de probe” sau „Încarcă jurnale Windows” și alegeți fișiere de registru (.reg, .dat, NTUSER.DAT).";
        internal const string NoRegistryMatch = "Niciun artefact de registru nu corespunde filtrului.";

        /// <summary>The side panel of the timeline page, computed from the events shown, with their times in UTC like the list.</summary>
        public TimelineSummary TimelinePageSummary => TimelineSummary.From(TimelineItems.Select(i => new TimelineItem { Timestamp = StoredTime.ToUtc(i.Timestamp), Severity = i.Severity }));

        [RelayCommand] private void FirstEvtxPage() => EvtxCurrentPage = 1;
        [RelayCommand] private void LastEvtxPage() => EvtxCurrentPage = EvtxTotalPages;
        [RelayCommand] private void FirstRegistryPage() => RegistryCurrentPage = 1;
        [RelayCommand] private void LastRegistryPage() => RegistryCurrentPage = RegistryTotalPages;
        [RelayCommand] private void FirstTimelinePage() => TimelineCurrentPage = 1;
        [RelayCommand] private void LastTimelinePage() => TimelineCurrentPage = TimelineTotalPages;
    }
}
