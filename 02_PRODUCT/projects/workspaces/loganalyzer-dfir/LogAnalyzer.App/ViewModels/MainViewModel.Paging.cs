using System.Linq;
using LogAnalyzer.Core.Interfaces;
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

        /// <summary>The order of ALL the events of „Jurnale Windows”, chosen by the header of a column; null = the newest first.</summary>
        [ObservableProperty, NotifyPropertyChangedFor(nameof(EvtxOrderText))] private EventOrder? _evtxOrder;

        // the rows on the page were read from the database; false = somebody else put a whole list there (the events of the chosen alerts)
        private bool _eventsWereRead;

        /// <summary>Said under the table: what the order is and what a click on a header does.</summary>
        public string EvtxOrderText
        {
            get
            {
                var order = EvtxOrder ?? EventOrder.NewestFirst;
                string by(string column, string up, string down) => $"{column}, {(order.Descending ? down : up)}; la valori egale, întâi cele mai noi";
                return "100 pe pagină, " + order.Column switch
                {
                    EventColumn.EventId => by("după EID", "crescător", "descrescător"),
                    EventColumn.Level => by("după nivel", "întâi cele mai puțin grave", "întâi cele mai grave"),
                    EventColumn.Provider => by("după sursă", "de la A la Z", "de la Z la A"),
                    EventColumn.Station => by("după stație", "de la A la Z", "de la Z la A"),
                    _ => order.Descending ? "de la cele mai noi" : "de la cele mai vechi",
                } + ". Un clic pe antetul unei coloane ordonează toate rândurile, nu numai pagina.";
            }
        }

        /// <summary>A check box under the filter field of „Jurnale Windows” leaves rows out: a low screen, which folds them, keeps them in view then.</summary>
        public bool EventFiltersHideRows => !(FilterCritical && FilterHigh && FilterMedium && FilterInfo) || FilterFailedLogins || FilterPrivEsc;

        /// <summary>A click on a header: all the rows by that column, the same column again the other way round. Times begin with the newest, levels with the most serious.</summary>
        internal void SortEvents(EventColumn column)
        {
            var now = EvtxOrder ?? EventOrder.NewestFirst;
            var order = now.Column == column ? now with { Descending = !now.Descending } : new EventOrder(column, column is EventColumn.Time or EventColumn.Level);
            if (!_eventsWereRead && Events.Count > 0)
            {
                var rows = order.Sort(Events);      // the whole list is on the page: a read would bring the rows of the log instead
                Events.Clear();
                Events.AddRange(rows);
                EvtxOrder = order;
                return;
            }
            EvtxOrder = order;
            if (EvtxCurrentPage != 1) EvtxCurrentPage = 1; else ReloadEvtxFromDb();
        }

        [RelayCommand] private void FirstEvtxPage() => EvtxCurrentPage = 1;
        [RelayCommand] private void LastEvtxPage() => EvtxCurrentPage = EvtxTotalPages;
        [RelayCommand] private void FirstRegistryPage() => RegistryCurrentPage = 1;
        [RelayCommand] private void LastRegistryPage() => RegistryCurrentPage = RegistryTotalPages;
        [RelayCommand] private void FirstTimelinePage() => TimelineCurrentPage = 1;
        [RelayCommand] private void LastTimelinePage() => TimelineCurrentPage = TimelineTotalPages;
    }
}
