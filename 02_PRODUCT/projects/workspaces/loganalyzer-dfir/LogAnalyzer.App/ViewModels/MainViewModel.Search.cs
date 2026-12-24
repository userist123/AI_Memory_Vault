using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LogAnalyzer.Core.Interfaces;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Core.Services.Edition;
using LogAnalyzer.Dfir.Identity;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;

namespace LogAnalyzer.UI.ViewModels
{
    /// <summary>
    /// The search box of the window. Enter opens a list of what was found, group by group; a line opens the place where it is. Typing changes no page: a page is filtered only when a line
    /// is opened, it then says so and has a button that takes the filter away.
    /// </summary>
    public partial class MainViewModel
    {
        private const string SearchPage = "search";

        /// <summary>Under an answer whose alerts were not loaded when it was asked for and are loaded by now.</summary>
        internal const string AlertsCameLater = "Când ați cerut căutarea, alertele nu erau încărcate, deci nu s-a căutat în ele. Acum sunt: căutați din nou.";

        /// <summary>The results are on the screen, or are being looked for.</summary>
        [ObservableProperty] private bool _isSearchOpen;
        [ObservableProperty] private SearchAnswer? _searchAnswer;

        // the text the search put into the filter of the event pages and of the registry page; the filter is the user's own again when it is changed there
        private string? _searchedEvents, _searchedRegistry;
        private string _searched = "";                  // what the list answers; the box may say something else by the time a line is opened
        private ParsedEvent? _eventToSelect;
        private RegistryArtifact? _artifactToSelect;

        /// <summary>Selects a section of „Investigație completă” by its title, once the page is built. Set by the view.</summary>
        internal Action<string>? OpenCaseSection { get; set; }

        /// <summary>Brings the row of this finding or alert into view in the table of its page and puts the keyboard on it, once the page is built. Set by the view.</summary>
        internal Action<object>? ShowFoundRow { get; set; }

        private bool _boxIsInTheList;

        /// <summary>An emptied box closes its list, unless it is the box of the list itself.</summary>
        partial void OnSearchTextChanged(string value)
        {
            if (string.IsNullOrEmpty(value) && !_boxIsInTheList) CloseSearch();
        }

        /// <summary>Ctrl+K has the pages; a narrow window has no room for the box, so its button opens the list with a box of its own.</summary>
        [RelayCommand]
        private void OpenSearch()
        {
            _boxIsInTheList = true;
            if (!string.IsNullOrWhiteSpace(SearchText)) { Search(); return; }
            SearchAnswer = new SearchAnswer("Scrieți ce căutați, apoi apăsați Enter.", [], "Se caută în evenimentele din jurnalele Windows, în alerte, artefacte de registru, pagini și reguli" + (Investigation.CurrentResult is null ? ". Nu este deschis niciun caz." : " și în cazul deschis."));
            IsSearchOpen = true;
        }

        [RelayCommand]
        private void Search()
        {
            var text = (SearchText ?? "").Trim();
            if (text.Length == 0) { if (!_boxIsInTheList) CloseSearch(); return; }
            _searched = text;
            var rules = _workbenchRules;
            var alertsSearched = AlertsLoaded;   // of the alerts copied here: the rules may finish before the answer comes, and the alerts they bring were not searched
            var source = new SearchSource(text, Investigation.CurrentResult, DetectedIssues.ToList(), RoleProfile is null ? [] : PalettePages().ToList(),
                () => rules ??= RuleWorkbench.Catalog([Path.Combine(AppContext.BaseDirectory, "Rules")]), RowsFrom());
            SearchAnswer = new SearchAnswer(SearchingText, [], "");
            IsSearchOpen = true;
            Pages.Read(SearchPage, stop => GlobalSearch.Find(source, _databaseService, stop),
                answer =>
                {
                    _workbenchRules ??= rules;   // read once, away from the window
                    SearchAnswer = alertsSearched ? answer : answer with { Note = $"{answer.Note} {(AlertsLoaded ? AlertsCameLater : AlertsNotLoaded)}".Trim() };
                },
                ex =>
                {
                    SearchAnswer = new SearchAnswer("Căutarea nu a putut fi făcută: " + ErrorText.Of(ex), [], "");
                    AskAboutDamage(ex);
                },
                () => SearchAnswer = new SearchAnswer(SlowText, [], ""));
        }

        /// <summary>What the events, the alerts and the registry of the advanced pages come from when a case is open and they are not its own; "" = nothing to mix up.</summary>
        private string RowsFrom()
        {
            if (OpenCaseId.Length == 0) return "";
            var stored = _workspaceCaseId.Length > 0 ? _workspaceCaseId : _databaseService.Origin?.CaseId ?? "";
            return stored == OpenCaseId ? "" : stored.Length > 0 ? $"din cazul {stored}, nu din cel deschis" : "din fișierele încărcate, nu din caz";
        }

        [RelayCommand]
        private void CloseSearch()
        {
            _pageReader?.Drop(SearchPage);
            IsSearchOpen = _boxIsInTheList = false;
            SearchAnswer = null;
        }

        /// <summary>Opens the place of a result. The list closes; the text stays in the box, so Enter there brings it back.</summary>
        [RelayCommand]
        private void OpenSearchResult(SearchHit? hit)
        {
            if (hit is null) return;
            var text = _searched;
            CloseSearch();
            switch (hit.Place)
            {
                case SearchPlace.Event or SearchPlace.AllEvents:
                    if (OpenWherever(1)) ShowSearchedEvents(text, hit.Target as ParsedEvent);
                    break;
                case SearchPlace.Registry or SearchPlace.AllRegistry:
                    if (OpenWherever(2)) ShowSearchedRegistry(text, hit.Target as RegistryArtifact);
                    break;
                case SearchPlace.Finding when hit.Target is Finding finding:
                    if (OpenInCase("Constatări", () => Investigation.SelectedFinding = finding)) ShowFoundRow?.Invoke(finding);
                    break;
                case SearchPlace.Stick when hit.Target is string serial:
                    // every record of the device: another filter left there would hide some
                    (Investigation.TimelineFromText, Investigation.TimelineToText, Investigation.TimelineOnlyBookmarked) = ("", "", false);
                    Investigation.SelectedTimelineSource = InvestigationViewModel.AllSources;
                    if (Investigation.TimelineFilter == serial) Investigation.ApplyTimelineFilterCommand.Execute(null); else Investigation.TimelineFilter = serial;
                    OpenInCase("Cronologie", () => { });
                    break;
                case SearchPlace.Timeline when hit.Target is string found:
                    (Investigation.TimelineFromText, Investigation.TimelineToText, Investigation.TimelineOnlyBookmarked) = ("", "", false);
                    Investigation.SelectedTimelineSource = InvestigationViewModel.AllSources;
                    if (Investigation.TimelineFilter == found) Investigation.ApplyTimelineFilterCommand.Execute(null); else Investigation.TimelineFilter = found;
                    OpenInCase("Cronologie", () => { });
                    break;
                case SearchPlace.Account when hit.Target is IdentityRecord account:
                    Investigation.IdentityPrivilegedOnly = false;
                    OpenInCase("Identități", () => Investigation.SelectedIdentity = account);
                    break;
                case SearchPlace.Alert when hit.Target is DetectedIssue alert:
                    if (!OpenWherever(3)) break;
                    if (alert.IsVerified) HideVerifiedAlerts = false;
                    ShowFoundRow?.Invoke(alert);            // once the page is drawn
                    SelectedIssue = alert;
                    break;
                case SearchPlace.Rule when hit.Target is WorkbenchRule rule:
                    if (!OpenWherever(3)) break;
                    OnPropertyChanged(nameof(WorkbenchRules));
                    SelectedWorkbenchRule = rule;
                    StatusMessage = $"Regula „{rule.RuleName}” este deschisă în „Amenințări și detecții”, în „Editor de reguli Sigma / YARA / IOC”.";
                    break;
                case SearchPlace.Page when hit.Target is int tab:
                    PaletteOpen(tab);
                    break;
            }
        }

        private bool OpenInCase(string section, Action select)
        {
            if (!OpenWherever(RoleProfiles.TabInvestigation)) return false;
            Investigation.BackToResultCommand.Execute(null);
            Investigation.ShowAllSections |= section != "Constatări";   // in „Simplu” the other sections are closed until asked for
            if (section == "Constatări") Investigation.ShowFindingsCommand.Execute(null);
            select();
            StatusMessage = $"{FoundInCaseLineStart}Investigație completă (caz)”, secțiunea „{section}”.";
            OpenCaseSection?.Invoke(section);
            return true;
        }

        /// <summary>The events that hold the text, all of them and only them: the other filters of the page would hide some of what the search counted.</summary>
        private void ShowSearchedEvents(string text, ParsedEvent? select)
        {
            ClearFilters();                         // empties the box of the window too
            SearchText = text;
            SearchEventsText = text;
            _searchDebounceTimer?.Stop();           // read now, not after the pause of typing
            _searchedEvents = text;
            if (!string.IsNullOrEmpty(FilterEventId)) FilterEventId = "";
            FilterTimeframePreset = "Toate";
            if (SelectedProfile is { TargetEventIds.Count: > 0 }) SelectedProfile = Profiles.FirstOrDefault(p => p.TargetEventIds.Count == 0);
            EvtxOrder = null;
            _eventToSelect = select;
            EvtxCurrentPage = 1;
            TimelineCurrentPage = 1;
            ReloadEvtxFromDb();
            ReloadTimelineFromDb();
            StatusMessage = $"Pagina arată toate evenimentele care conțin „{text}”{GlobalSearch.Manner(text)}; celelalte filtre ale ei au fost scoase.";
            OnPropertyChanged(nameof(SearchFilterLine));
        }

        private void ShowSearchedRegistry(string text, RegistryArtifact? select)
        {
            SelectedRegistryCategory = "Toate Cheile";
            SearchArtifactsText = text;
            _registryDebounceTimer?.Stop();
            _searchedRegistry = text;
            _artifactToSelect = select;
            RegistryCurrentPage = 1;
            ReloadRegistryFromDb();
            OnPropertyChanged(nameof(SearchFilterLine));
        }

        /// <summary>
        /// After the page of a result was read: its row is selected, so the reader does not look for it again. Afterwards and by itself, like a click: a detail that cannot be shown must not
        /// make the page say that its rows could not be read.
        /// </summary>
        private void SelectSearchedEvent()
        {
            if (_eventToSelect is not { } wanted) return;
            _eventToSelect = null;
            if (Events.FirstOrDefault(e => e.EventId == wanted.EventId && e.TimeCreated == wanted.TimeCreated && e.MachineName == wanted.MachineName && e.Message == wanted.Message && e.XmlData == wanted.XmlData) is { } row)
                ToWindow(() => SelectedEvent = row);
        }

        private void SelectSearchedArtifact()
        {
            if (_artifactToSelect is not { } wanted) return;
            _artifactToSelect = null;
            if (RegistryArtifacts.FirstOrDefault(a => a.KeyPath == wanted.KeyPath && a.ValueName == wanted.ValueName && a.ValueData == wanted.ValueData && a.Category == wanted.Category) is { } row)
                ToWindow(() => SelectedArtifact = row);
        }

        /// <summary>Said above a page that shows only what a search result asked for; "" = the page is not filtered by the search.</summary>
        public string SearchFilterLine =>
            SelectedTabIndex is 1 or 4 && IsOfSearch(_searchedEvents, SearchEventsText) ? FilterLine(SearchEventsText)
            : SelectedTabIndex == 2 && IsOfSearch(_searchedRegistry, SearchArtifactsText) ? FilterLine(SearchArtifactsText) : "";

        private static bool IsOfSearch(string? asked, string? now) => !string.IsNullOrEmpty(asked) && asked == now;
        private static string FilterLine(string text) => $"Pagina arată numai rândurile care conțin „{text}”{GlobalSearch.Manner(text)}, din căutarea de sus.";

        /// <summary>
        /// What a page reads, and with which text: after a search from the top the rows it counted, by words; a text the person wrote on the page itself is looked for exactly as written.
        /// </summary>
        private (IDatabaseService Rows, string Text) RowsFor(string? searched, string typed) => IsOfSearch(searched, typed) ? SearchedRows.Of(_databaseService, typed) : (_databaseService, typed);

        /// <summary>The page shows all its rows again.</summary>
        [RelayCommand]
        private void RemoveSearchFilter()
        {
            if (SelectedTabIndex == 2)
            {
                SearchArtifactsText = "";
                _registryDebounceTimer?.Stop();
                _searchedRegistry = null;
                RegistryCurrentPage = 1;
                ReloadRegistryFromDb();
            }
            else
            {
                SearchEventsText = "";
                _searchDebounceTimer?.Stop();
                _searchedEvents = null;
                EvtxCurrentPage = 1;
                TimelineCurrentPage = 1;
                ReloadEvtxFromDb();
                ReloadTimelineFromDb();
            }
            OnPropertyChanged(nameof(SearchFilterLine));
        }

        /// <summary>
        /// Another case, an import or an emptied database: what was searched belongs to the data of before, and so does a filter the search left on a page. The pages are read by what
        /// replaces the data, not here.
        /// </summary>
        private void ForgetSearch()
        {
            _eventToSelect = null;
            _artifactToSelect = null;
            if (IsOfSearch(_searchedEvents, SearchEventsText)) { SearchEventsText = ""; _searchDebounceTimer?.Stop(); }
            if (IsOfSearch(_searchedRegistry, SearchArtifactsText)) { SearchArtifactsText = ""; _registryDebounceTimer?.Stop(); }
            _searchedEvents = _searchedRegistry = null;
            CloseSearch();
            SearchText = "";
            OnPropertyChanged(nameof(SearchFilterLine));
        }

        protected override void OnPropertyChanged(PropertyChangedEventArgs e)
        {
            base.OnPropertyChanged(e);
            if (e.PropertyName is nameof(SelectedTabIndex) or nameof(SearchEventsText) or nameof(SearchArtifactsText)) base.OnPropertyChanged(new PropertyChangedEventArgs(nameof(SearchFilterLine)));
            else if (e.PropertyName is nameof(FilterCritical) or nameof(FilterHigh) or nameof(FilterMedium) or nameof(FilterInfo) or nameof(FilterFailedLogins) or nameof(FilterPrivEsc))
                base.OnPropertyChanged(new PropertyChangedEventArgs(nameof(EventFiltersHideRows)));
        }
    }
}
