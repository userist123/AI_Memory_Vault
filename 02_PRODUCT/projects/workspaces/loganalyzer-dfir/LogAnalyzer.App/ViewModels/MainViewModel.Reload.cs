using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Linq;
using System.Windows.Threading;
using LogAnalyzer.Core.Interfaces;
using LogAnalyzer.Core.Services;
using LogAnalyzer.Dfir.Language;

namespace LogAnalyzer.UI.ViewModels
{
    /// <summary>
    /// The pages over the working database (events, registry, timeline, the statistics) and the coverage of the rules ask here for what they show and get it from a background thread:
    /// a search of a large log never stops the window. The rows shown stay until the new ones are there; everything that depends on the filters is taken when the request is made.
    /// </summary>
    public partial class MainViewModel
    {
        private const string EventsPage = "events", RegistryPage = "registry", TimelinePage = "timeline", Statistics = "statistics", RuleCoverage = "rules", Compaction = "compaction";

        /// <summary>Said by a page whose read takes longer than <see cref="SlowRead"/>.</summary>
        internal const string SearchingText = "Se caută…";
        private const string TakingOver = "Baza de lucru trece la formatul acestei versiuni; rămase: ";
        private static readonly TimeSpan SlowRead = TimeSpan.FromMilliseconds(200);

        /// <summary>That the page is searching; or, once after an update, how many of the stored rows still change their layout before a page can show them.</summary>
        private string SlowText => _databaseService.RowsToTakeOver switch
        {
            (> 0 and var events, _) => TakingOver + RoText.Count(events, "eveniment", "evenimente") + ".",
            (_, > 0 and var rows) => TakingOver + RoText.Count(rows, "rând al cronologiei", "rânduri ale cronologiei") + ".",
            _ => SearchingText,
        };

        // the view model is made on the thread of the window
        private readonly Dispatcher _window = Dispatcher.CurrentDispatcher;
        private Action<Action>? _toWindow;
        private PageReader? _pageReader, _slowWork;
        private bool _showingRead;
        /// <summary>Goes up when an import or a case replaces the data the pages show.</summary>
        private int _dataSet;

        private Action<Action> ToWindow => _toWindow ??= action => _window.BeginInvoke(action);
        /// <summary>The reads of the working database, one at a time, the page in view first.</summary>
        private PageReader Pages => _pageReader ??= NewPageReader();
        /// <summary>Work that is no page of the database or does not stop half-way (the rule files, compacting the file): it never keeps a page waiting.</summary>
        private PageReader Besides => _slowWork ??= new PageReader(ToWindow, _ => 0, SlowRead);

        private PageReader NewPageReader()
        {
            // An import, a case that is opened or the events of an alert put their own rows on a page: what is still being read for it belongs to the data of before.
            void DropWhenReplaced(INotifyCollectionChanged rows, params string[] pages) =>
                rows.CollectionChanged += (_, _) => { if (!_showingRead) foreach (var page in pages) Pages.Drop(page); };
            DropWhenReplaced(Events, EventsPage);
            DropWhenReplaced(RegistryArtifacts, RegistryPage, Statistics);
            DropWhenReplaced(TimelineItems, TimelinePage);
            Events.CollectionChanged += (_, _) => { if (!(_eventsWereRead = _showingRead)) EvtxOrder = null; };   // a list somebody else puts there comes in the order of time
            RegistryArtifacts.CollectionChanged += (_, _) => { if (!_showingRead) { _dataSet++; ForgetSearch(); } };   // only an import and a case empty this list
            return new PageReader(ToWindow, Urgency, SlowRead);
        }

        private int Urgency(string page) => page switch
        {
            SearchPage => 4,   // somebody waits for the answer
            EventsPage => SelectedTabIndex == 1 ? 3 : 1,
            RegistryPage => SelectedTabIndex == 2 ? 3 : 1,
            TimelinePage => SelectedTabIndex == 4 ? 3 : 1,
            Compaction => 0,
            _ => 2,   // the statistics are short counts
        };

        /// <summary>Puts a result on its page. The page number it corrects does not ask for another read.</summary>
        private void Show(Action rows)
        {
            _showingRead = true;
            try { rows(); }
            finally { _showingRead = false; }
            SayWhatAnOlderVersionDid();
        }

        private void ReloadEvtxFromDb()
        {
            if (_showingRead) return;
            var (rows, text) = RowsFor(_searchedEvents, SearchEventsText);
            var search = GetFilteredSearchText(text);
            var targetIds = SelectedProfile?.TargetEventIds ?? new List<int>();
            var page = EvtxCurrentPage;
            var order = EvtxOrder ?? EventOrder.NewestFirst;
            Pages.Read(EventsPage, stop =>
            {
                int count = rows.GetEventsCount(search, null!, targetIds, stop);
                int pages = GridPaging.TotalPages(count, PageSize), shown = GridPaging.Clamp(page, pages);
                return (Count: count, Pages: pages, Page: shown, Rows: order != EventOrder.NewestFirst && rows is ISortedEvents sorted
                    ? sorted.GetEvents(order, PageSize, (shown - 1) * PageSize, search, targetIds, stop).ToList()
                    : rows.GetEvents(PageSize, (shown - 1) * PageSize, search, null!, targetIds, stop).ToList());
            },
            read => Show(() =>
            {
                EvtxTotalPages = read.Pages;
                EvtxCurrentPage = read.Page;
                EvtxRowsText = GridPaging.RowsText(read.Page, PageSize, read.Count);
                Events.Clear();
                Events.AddRange(read.Rows);
                SelectSearchedEvent();
            }),
            ex => Show(() =>
            {
                Events.Clear();
                EvtxRowsText = "Evenimentele nu au putut fi citite din baza locală.";
                StatusMessage = $"Evenimentele nu au putut fi citite din baza locală: {ErrorText.Of(ex)}";
                AskAboutDamage(ex);
            }),
            () => EvtxRowsText = SlowText);
        }

        private void ReloadRegistryFromDb()
        {
            if (_showingRead) return;
            var (rows, text) = RowsFor(_searchedRegistry, SearchArtifactsText);
            var search = RegistrySearch(SelectedRegistryCategory, text);
            var all = string.IsNullOrEmpty(RegistrySearch(SelectedRegistryCategory, SearchArtifactsText));
            var page = RegistryCurrentPage;
            Pages.Read(RegistryPage, stop =>
            {
                int count = rows.GetRegistryArtifactsCount(search, stop);
                int pages = GridPaging.TotalPages(count, PageSize), shown = GridPaging.Clamp(page, pages);
                return (Count: count, Pages: pages, Page: shown, Rows: rows.GetRegistryArtifacts(PageSize, (shown - 1) * PageSize, search, stop).ToList());
            },
            read => Show(() =>
            {
                RegistryTotalPages = read.Pages;
                RegistryCurrentPage = read.Page;
                RegistryRowsText = GridPaging.RowsText(read.Page, PageSize, read.Count);
                IsRegistryEmpty = read.Count == 0;
                RegistryEmptyText = all ? (_workspaceCaseId.Length > 0 ? _caseRegistryEmptyText : NoRegistryLoaded) : NoRegistryMatch;
                RegistrySourceLine = _workspaceCaseId.Length > 0 && read.Count > 0 ? $"Rândurile vin din fișierele de registru ale cazului {_workspaceCaseId}, așa cum le-au citit parserele lui." : "";
                RegistryArtifacts.Clear();
                RegistryArtifacts.AddRange(read.Rows);
                SelectSearchedArtifact();
            }),
            ex => Show(() =>
            {
                RegistryArtifacts.Clear();
                RegistryRowsText = "Artefactele de registru nu au putut fi citite din baza locală.";
                IsRegistryEmpty = false;
                StatusMessage = $"Artefactele de registru nu au putut fi citite din baza locală: {ErrorText.Of(ex)}";
                AskAboutDamage(ex);
            }),
            () => RegistryRowsText = RegistryEmptyText = SearchingText);
        }

        private void ReloadTimelineFromDb()
        {
            if (_showingRead) return;
            var (rows, text) = RowsFor(_searchedEvents, SearchEventsText);
            var search = GetFilteredSearchText(text);
            var all = GetFilteredSearchText(SearchEventsText).Length == 0;
            var page = TimelineCurrentPage;
            var note = TimelineNoteNow();
            Pages.Read(TimelinePage, stop =>
            {
                int count = rows.GetTimelineCount(search, stop);
                int pages = GridPaging.TotalPages(count, PageSize), shown = GridPaging.Clamp(page, pages);
                return (Count: count, Pages: pages, Page: shown, Rows: rows.GetTimeline(PageSize, (shown - 1) * PageSize, search, stop).ToList());
            },
            read => Show(() =>
            {
                TimelineTotalPages = read.Pages;
                TimelineCurrentPage = read.Page;
                TimelineRowsText = GridPaging.RowsText(read.Page, PageSize, read.Count);
                TimelineFilterNote = note;
                TimelineEmptyText = !all ? "Niciun eveniment nu trece căutarea și filtrele de pe pagina „Jurnale Windows”."
                    : _workspaceCaseId.Length == 0 && _databaseService.KnownTotals is { Events: > 0 } ? "Rândurile încărcate nu au oră în fișier, deci nu au loc în cronologie. Ele sunt în „Jurnale Windows (EVTX)”."
                    : _workspaceCaseId.Length > 0 ? $"Cazul {_workspaceCaseId} nu are niciun eveniment în cronologie și nici citit din copii EVTX. Ce nu s-a putut citi este în „Investigație completă”, secțiunea „Surse lipsă sau incomplete”."
                    : "Nu este niciun eveniment în listă. Cronologia se completează din jurnalele încărcate în paginile avansate („Încarcă jurnale Windows” sau „Încarcă un folder de probe”, jos în bara din stânga).";
                TimelineItems.Clear();
                TimelineItems.AddRange(read.Rows);
            }),
            ex => Show(() =>
            {
                // Nothing loaded: the timeline stays empty (no sample data is ever shown as evidence), and the page says why.
                TimelineItems.Clear();
                TimelineRowsText = TimelineEmptyText = "Cronologia nu a putut fi citită din baza locală.";
                StatusMessage = $"Cronologia nu a putut fi citită din baza locală: {ErrorText.Of(ex)}";
                AskAboutDamage(ex);
            }),
            () => TimelineRowsText = TimelineEmptyText = SlowText);
        }

        private void ReloadDashboardStats()
        {
            // The alerts are in memory; only the totals are read. After an import they are known before that, and its closing message states them at once.
            try
            {
                if (_databaseService.KnownTotals is { } known) ShowTotals(known);
                Pages.Read(Statistics,
                    stop => new DatabaseTotals(_databaseService.GetEventsCount(null!, null!, null!, stop), _databaseService.GetRegistryArtifactsCount(null!, stop), _databaseService.GetUniqueHostsCount(stop)),
                    ShowTotals, TotalsFailed, SayThatTheTotalsComeLater);
                var distribution = SeverityDistribution.Count(DetectedIssues);
                TotalAlertsCount = distribution.Total;
                CriticalAlertsCount = distribution.Critical;
                HighAlertsCount = distribution.High;
                MediumAlertsCount = distribution.Medium;
                LowAlertsCount = distribution.LowOrInfo;
                LoadedAlertTechniques = DetectedIssues
                    .Where(i => !i.IsTestAlert && !string.IsNullOrWhiteSpace(i.MitreTechniqueId))
                    .GroupBy(i => i.MitreTechniqueId.Trim(), StringComparer.OrdinalIgnoreCase)
                    .Select(g => new AlertTechniqueCount(g.Key, g.Count()))
                    .OrderByDescending(t => t.Count).ThenBy(t => t.TechId, StringComparer.OrdinalIgnoreCase)
                    .ToList();

                PopulateMitreMatrix();
            }
            catch (Exception ex) { StatisticsFailed(ex); }
        }

        // the status line while the totals wait for rows of an older version: what it said before, and what it says about them
        private string? _statusBefore, _statusOfTotals;

        /// <summary>The totals are „…” on their page until they are read. When that takes long because the rows change their layout the status line says so, until something else is said there.</summary>
        private void SayThatTheTotalsComeLater()
        {
            if (SlowText is var text && text == SearchingText) return;
            if (_statusOfTotals is null) _statusBefore = StatusMessage;
            else if (StatusMessage != _statusOfTotals) return;
            StatusMessage = _statusOfTotals = ActivityStatusLine(text + " Totalurile apar după aceea.", AuditHealth.HasWarning ? AuditHealth.Warning : null);
        }

        private void ShowTotals(DatabaseTotals totals)
        {
            if (_statusOfTotals is not null && StatusMessage == _statusOfTotals) StatusMessage = _statusBefore!;
            _statusOfTotals = null;
            TotalEventsCount = totals.Events;
            TotalRegistryCount = totals.RegistryValues;
            TotalHostsCount = _timelineHosts ?? totals.Hosts;
            ShowTotalTiles(read: true);
            SayWhatAnOlderVersionDid();
        }

        private void TotalsFailed(Exception ex)
        {
            ShowTotalTiles(read: false);
            StatisticsFailed(ex);
            AskAboutDamage(ex);
        }

        private void StatisticsFailed(Exception ex)
        {
            _statusOfTotals = null;
            StatusMessage = $"Statisticile nu au putut fi calculate: {ErrorText.Of(ex)}";
        }

        /// <summary>Gives the empty part of the database file back to the disk, once every page has what it shows.</summary>
        private void CompactDatabaseAfterThePages() => Pages.Read(Compaction, _ => 0, _ => Besides.Read(Compaction, _ => _databaseService.CompactIfWasteful(), freed =>
        {
            if (freed <= 0) return;
            StatusMessage = $"Baza locală a fost compactată: {freed / (1024 * 1024)} MB eliberați pe disc.";
            UpdateDatabaseSize();
        }, CompactionFailed), CompactionFailed);

        /// <summary>A file that stays larger than it has to be is no failure of the pages: the next start tries again.</summary>
        private void CompactionFailed(Exception ex)
        {
            if (ex is not (Microsoft.Data.Sqlite.SqliteException or System.IO.IOException)) StatusMessage = $"Baza locală nu a putut fi compactată: {ErrorText.Of(ex)}";
        }

        private RuleCatalog? _ruleCatalog;
        private bool _ruleCatalogRead;
        private string _ruleCatalogOf = "";

        /// <summary>The alerts on the matrix at once (they are in memory), then the coverage, when the rule files have been read.</summary>
        private void ShowMitreMatrix(IReadOnlyList<string> ruleFolders, IReadOnlyList<string> builtIn)
        {
            var of = string.Join("|", ruleFolders);
            if (of != _ruleCatalogOf) (_ruleCatalogOf, _ruleCatalog, _ruleCatalogRead) = (of, null, false);   // the coverage of other folders is not the coverage of these
            FillMitreMatrix();
            Besides.Read(RuleCoverage, _ => RuleCatalogCoverage.Read(ruleFolders, builtIn), catalog =>
            {
                (_ruleCatalog, _ruleCatalogRead) = (catalog, true);
                FillMitreMatrix();
            }, StatisticsFailed);
        }

        private void FillMitreMatrix()
        {
            MitreHeatmap = _mitreMatrixEngine.GenerateHeatmap(DetectedIssues, _ruleCatalog?.Techniques);
            MitreTacticColumns.Clear();
            foreach (var col in MitreHeatmap.Columns) MitreTacticColumns.Add(col);
            MitreCoverageText = _ruleCatalogRead ? RuleCatalogCoverage.Describe(_ruleCatalog, MitreHeatmap) : "Se citesc fișierele de reguli…";
        }
    }
}
