using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LogAnalyzer.Core.Services.Connectivity;
using LogAnalyzer.Core.Services.Edition;
using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.Coverage;
using LogAnalyzer.Dfir.Home;
using LogAnalyzer.Dfir.Windows.Investigation;
using Microsoft.Win32;

namespace LogAnalyzer.UI.ViewModels
{
    /// <summary>
    /// WP5 / U3 / U21 / U22: the Home page. It answers is there a problem, how serious, is the evidence trustworthy, what was found and what next,
    /// from the case that is open (a run made here or an existing case opened from disk), shows the coverage matrix, and offers the three starting
    /// intents. It never shows SAFE or NORMAL: with nothing found it says "Nimic detectat în sursele analizate" together with the coverage level.
    /// </summary>
    public partial class HomeViewModel : ObservableObject
    {
        /// <summary>Tab index of the Home page in the main window.</summary>
        public const int HomeTabIndex = 22;
        /// <summary>Tab index of "Investigație completă (caz)", where the three intents lead.</summary>
        public const int InvestigationTabIndex = 16;

        private readonly InvestigationViewModel _investigation;
        private readonly Action<int> _navigate;
        private readonly RecentCases _recent;
        private readonly Func<string?> _pickFolder;

        /// <param name="profile">The role profile (WP18): which intents this PC offers. Default: the role decided at startup, on the unclassified edition.</param>
        public HomeViewModel(InvestigationViewModel investigation, Action<int>? navigate = null, RecentCases? recent = null, Func<string?>? pickFolder = null,
            RoleProfile? profile = null, Func<string?>? editionWarning = null, IStationQuickControl? quickControl = null)
        {
            _investigation = investigation;
            QuickControl = quickControl;
            if (quickControl is not null) quickControl.PropertyChanged += OnQuickControlChanged;
            // Owner decision: the Internet edition on an isolated-looking station says so (passive facts only; never changes a result).
            try { EditionWarning = (editionWarning ?? (() => LogAnalyzer.Dfir.Windows.Audit.EditionFit.WarningForThisStation(StationPostureContext.Current)))() ?? ""; }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or InvalidOperationException) { EditionWarning = ""; }
            _navigate = navigate ?? (_ => { });
            _recent = recent ?? new RecentCases(RecentCases.DefaultFile());
            _pickFolder = pickFolder ?? PickFolderWithDialog;
            Profile = profile ?? RoleProfiles.For(StationRoleContext.Role, new UnclassifiedEditionProfile(), AppModeContext.Current.Mode);
            foreach (var i in Profile.PrimaryIntents) PrimaryIntents.Add(new HomeIntentView(i));
            foreach (var i in Profile.MoreIntents) MoreIntents.Add(new HomeIntentView(i));
            RefreshShownIntents();
            System.ComponentModel.PropertyChangedEventManager.AddHandler(LogAnalyzer.UI.Services.LanguageLevelState.Instance, OnLanguageLevelChanged, nameof(LogAnalyzer.UI.Services.LanguageLevelState.IsSimple));
            _investigation.StateChanged += (_, _) => { Refresh(); RecordSessionCase(); };
            _investigation.LifecycleChanged += (_, state) => OnLifecycleChanged(state);
            // a decision written in „Flux de lucru” changes what is left to do: that page answers each of them here
            _investigation.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(InvestigationViewModel.WorkflowStatus) && _investigation.WorkflowStatus.Length > 0) Refresh(); };
            // weak: the state is a process-wide singleton and must not keep a closed page's view model alive
            var weak = new WeakReference<HomeViewModel>(this);
            Action? onControl = null;
            onControl = () =>
            {
                if (weak.TryGetTarget(out var home)) home.OnControlRecorded();
                else LogAnalyzer.UI.Services.CollectAllState.Instance.ControlRecorded -= onControl;
            };
            LogAnalyzer.UI.Services.CollectAllState.Instance.ControlRecorded += onControl;

            ClockMemory.WarningChanged += () =>
            {
                var d = System.Windows.Application.Current?.Dispatcher;
                if (d is null || d.CheckAccess()) OnPropertyChanged(nameof(ClockWarning));
                else d.BeginInvoke(new Action(() => OnPropertyChanged(nameof(ClockWarning))));
            };
            Refresh();
            ReloadRecent();
        }

        /// <summary>"Ediție nepotrivită: …" when the Internet edition runs on a station that looks isolated; empty otherwise.</summary>
        public string EditionWarning { get; } = "";
        public bool HasEditionWarning => EditionWarning.Length > 0;

        // The five answers.
        [ObservableProperty] private string _attentionLabel = "";
        [ObservableProperty] private AttentionLevel _attention;
        [ObservableProperty] private string _problem = "";
        [ObservableProperty] private string _seriousness = "";
        [ObservableProperty] private string _trust = "";
        [ObservableProperty] private string _found = "";
        [ObservableProperty] private string _coverageLine = "";
        [ObservableProperty] private string _caseTitle = "";
        [ObservableProperty] private bool _hasCase;
        [ObservableProperty] private bool _isReadOnly;
        /// <summary>„închis la … de …” when the case shown was closed and not reopened; empty for an open one (T10-6).</summary>
        [ObservableProperty] private string _closedText = "";
        /// <summary>The top of the page says that a case is open: its answers start below the fold (tester T1, 22.12.2026). A closed one is shown, not open.</summary>
        public string OpenCaseLine => !HasCase ? "" : (ClosedText.Length == 0 ? $"Caz deschis: {CaseTitle}." : $"Cazul arătat: {CaseTitle}, {ClosedText}.") + " Rezultatul lui este mai jos, în această pagină.";
        partial void OnHasCaseChanged(bool value) => OnPropertyChanged(nameof(OpenCaseLine));
        partial void OnCaseTitleChanged(string value) => OnPropertyChanged(nameof(OpenCaseLine));
        partial void OnClosedTextChanged(string value) => OnPropertyChanged(nameof(OpenCaseLine));
        [ObservableProperty] private string _readOnlyNotice = "";
        [ObservableProperty] private string _openStatus = "";
        /// <summary>Non-blocking warning from the application's time memory (clock behind its own record or before the Windows install); empty when fine.</summary>
        public string ClockWarning => ClockMemory.StartupWarning;
        /// <summary>Non-blocking startup warning (unprotected install folder in a Debug build, unverified libraries); empty when fine.</summary>
        public string StartupNotice => LogAnalyzer.Dfir.IO.StartupNotice.Text;
        /// <summary>Why the clock is confirmed as corrected (required; written to the chained audit).</summary>
        [ObservableProperty] private string _clockAckReason = "";

        /// <summary>The operator confirms the clock was corrected: writes "clock.ack" and re-evaluates the warning.</summary>
        [RelayCommand]
        private void ConfirmClockCorrected()
        {
            OpenStatus = LogAnalyzer.UI.Services.AuthApp.ConfirmClockCorrected(ClockAckReason);
            if (ClockWarning.Length == 0) ClockAckReason = "";
        }
        [ObservableProperty] private bool _isBusy;

        /// <summary>Short, data-driven next steps (at most <see cref="HomeAggregator.MaxNextSteps"/>).</summary>
        public ObservableCollection<string> NextSteps { get; } = new();
        /// <summary>The coverage matrix (U21): one row per artifact family.</summary>
        public ObservableCollection<CoverageRow> CoverageRows { get; } = new();
        /// <summary>„Simplu”: the same matrix as a few sentences (what was read, what is missing, what that means).</summary>
        public ObservableCollection<string> CoverageSentences { get; } = new();
        public bool ShowCoverageTable => LogAnalyzer.Dfir.Language.LanguageLevelContext.IsExpert;
        public bool ShowCoverageSentences => !ShowCoverageTable;
        /// <summary>Cases opened before; a folder that no longer exists is listed as missing.</summary>
        public ObservableCollection<RecentCaseView> RecentList { get; } = new();

        /// <summary>The role profile this page renders (WP18 S2): data, not decisions.</summary>
        public RoleProfile Profile { get; }
        public string RoleTitle => Profile.Title;
        /// <summary>Heading of the Home intents: the station's name (owner, 2026-10-11: the role is not shown).</summary>
        public string StationHeading => $"Stația {Environment.MachineName}";
        public string RoleIntro => Profile.Intro;
        /// <summary>At most five big buttons, in the user's words. Unavailable ones stay visible, disabled, with the reason.</summary>
        public ObservableCollection<HomeIntentView> PrimaryIntents { get; } = new();
        /// <summary>The rest, under "Mai multe".</summary>
        public ObservableCollection<HomeIntentView> MoreIntents { get; } = new();
        /// <summary>„Alte acțiuni” as the level shows it: Simplu drops the entries that only repeat a main-menu page of this role and the expert-only ones.</summary>
        public ObservableCollection<HomeIntentView> ShownMoreIntents { get; } = new();
        public bool HasShownMoreIntents => ShownMoreIntents.Count > 0;
        /// <summary>Expert-only „Alte acțiuni” entries (not a menu page, but a hand-off outside the control or investigation itself).</summary>
        private static readonly string[] ExpertOnlyMoreIntents = ["send_to_vault"];
        /// <summary>Simplu hides an „Alte acțiuni” entry that opens a page the role's main menu already lists (no extra import/collect action) or is expert-only.</summary>
        internal static bool HiddenInSimple(IntentAvailability i, IReadOnlyList<NavigationEntry> mainMenu) =>
            ExpertOnlyMoreIntents.Contains(i.Key) || (i.Intent.Source == IntentSource.None && mainMenu.Any(n => n.Tab == i.TargetTab));

        /// <summary>
        /// What Home shows as the big actions. Owner decision 2026-10-22: in „Simplu” the big „Pornește controlul” button is the one main action, so the card
        /// „Verifică această stație” (the same action) is left out while that button exists; Expert shows both, as before. Without the quick control the card is the only way
        /// to the control and stays. <see cref="PrimaryIntents"/> keeps the role's full data.
        /// </summary>
        public ObservableCollection<HomeIntentView> ShownPrimaryIntents { get; } = new();

        private void RefreshShownIntents()
        {
            var simple = !LogAnalyzer.Dfir.Language.LanguageLevelContext.IsExpert;
            var moreWanted = MoreIntents.Where(i => !(simple && HiddenInSimple(i.Availability, Profile.Navigation))).ToList();
            if (ShowRows(ShownMoreIntents, moreWanted)) OnPropertyChanged(nameof(HasShownMoreIntents));
            OnPropertyChanged(nameof(ShowCoverageTable)); OnPropertyChanged(nameof(ShowCoverageSentences));
            bool dropControlCard = simple && ShowQuickControl;
            var wanted = PrimaryIntents.Where(i => !(dropControlCard && i.Key == "check_station")).ToList();
            ShowRows(ShownPrimaryIntents, wanted);
        }

        /// <summary>
        /// Adds and removes only the rows that differ. A row rebuilt although it did not change is a new control for UI Automation, and the old one stays in
        /// the tree (customer run 2026-12-22: after Expert and back, a screen reader no longer found „Deschide un control anterior”). Both lists keep the profile's order.
        /// </summary>
        private static bool ShowRows(ObservableCollection<HomeIntentView> shown, IReadOnlyList<HomeIntentView> wanted)
        {
            if (wanted.SequenceEqual(shown)) return false;
            for (int i = shown.Count - 1; i >= 0; i--) if (!wanted.Contains(shown[i])) shown.RemoveAt(i);
            for (int i = 0; i < wanted.Count; i++) if (i >= shown.Count || !ReferenceEquals(shown[i], wanted[i])) shown.Insert(i, wanted[i]);
            return true;
        }

        /// <summary>The one line under the big button: what happens when it is pressed.</summary>
        // the period is written above only until a control was made, „Schimbă perioada” always: the line holds before and after it (T10-16)
        public const string WhatHappensQuickControlText = "Ce se întâmplă: face chiar aici controlul pentru procesul-verbal, pe perioada controlului (o puteți schimba din „Schimbă perioada”); nu face și investigația unui incident. Aplicația doar citește; nu modifică nimic pe stație.";
        public string WhatHappensQuickControl => WhatHappensQuickControlText;

        /// <summary>„Ghidul de început” (3 ecrane): reopened from Home at any time.</summary>
        [RelayCommand] private void OpenGuide() => FirstRunGuideLauncher.Show();

        /// <summary>
        /// Titles of the primary intents (U22, now per role). The question chooser ("A rulat un program?") belongs to WP7; its hook is
        /// <see cref="ChooseQuestion"/>, which does nothing yet.
        /// </summary>
        public string[] Intents => PrimaryIntents.Select(i => i.Title).ToArray();

        /// <summary>Runs an intent: navigates to its page with the source it declares, or says why it is unavailable. Never widens what the edition allows.</summary>
        [RelayCommand]
        private async Task RunIntent(HomeIntentView? intent)
        {
            if (intent is null) return;
            if (!intent.Enabled) { OpenStatus = $"„{intent.Title}” nu este disponibil pe această stație: {intent.Reason}."; return; }
            switch (intent.Source)
            {
                case IntentSource.CollectFromThisStation: _investigation.StartFrom(thisStation: true); _navigate(intent.TargetTab); break;
                case IntentSource.ImportEvidence: _investigation.StartFrom(thisStation: false); _navigate(intent.TargetTab); break;
                case IntentSource.OpenExistingCase:
                    intent.Note = "";
                    var before = _investigation.CurrentResult;
                    await OpenExistingCase();
                    // nothing opened: the reason is said on the button that was pressed, not only further down
                    if (ReferenceEquals(before, _investigation.CurrentResult) && OpenStatus != OpenCancelled) intent.Note = OpenStatus;   // T6-30: a cancellation is said once
                    return;
                default: _navigate(intent.TargetTab); break;
            }
            OpenStatus = $"{intent.Title}: {intent.Description}";
        }

        // ---- usability 2026-10-16: the station control in one click, and what follows it in the same panel ----

        /// <summary>The station control the Home panel drives; null when the page was built without it (tests, other roles).</summary>
        public IStationQuickControl? QuickControl { get; }

        // a named method, not a lambda: the weak event manager keeps only a weak reference to the handler's target, and a lambda may live in a compiler-made closure that is collected at once
        private void OnLanguageLevelChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            // the level changes from the header switch or at sign-in (the UI thread); a change from another thread is handed to the thread that owns the bound collection
            if (_ownerDispatcher is { } d && !d.CheckAccess()) d.BeginInvoke(new Action(RefreshShownIntents));
            else RefreshShownIntents();
        }

        private readonly System.Windows.Threading.Dispatcher? _ownerDispatcher = System.Windows.Threading.Dispatcher.FromThread(System.Threading.Thread.CurrentThread);

        /// <summary>The one-click panel shows when this PC offers „Verifică această stație” and the control is wired.</summary>
        public bool ShowQuickControl => QuickControl is not null && Profile.PrimaryIntents.Concat(Profile.MoreIntents).Any(i => i.Key == "check_station" && i.Enabled);

        /// <summary>„Pornește controlul” (Ctrl+Enter): the control with its defaults; the result and the follow-ups appear in the same panel.</summary>
        [RelayCommand]
        private async Task RunStationControl()
        {
            if (QuickGate() is not { } q || q.IsBusy) return;
            OpenStatus = LogAnalyzer.UI.Services.LiveCase.ClosedNotice;   // said before the work: the report of this control cannot go into a closed case (R18B-7)
            await q.RunQuickAsync();
            RecordLiveCase();
        }

        /// <summary>„Raportul controlului (PDF)” (Ctrl+O).</summary>
        [RelayCommand] private void OpenControlReport() { if (QuickGate() is { } q) { q.OpenReport(); RecordLiveCase(); } }
        /// <summary>„Semnează ca ofițer de securitate” (Ctrl+Shift+S): an authority action; Windows asks the card PIN.</summary>
        [RelayCommand] private void SignControlReport() { if (QuickGate() is { } q) q.SignAsOfficer(); }
        /// <summary>„Exportă pentru ofițer” (Ctrl+E).</summary>
        [RelayCommand] private void ExportForOfficer() { if (QuickGate() is { } q) q.ExportForOfficer(); }

        /// <summary>Review of PR #298: the keyboard shortcuts pass the same role gate as the panel; null (with the reason on the page) when not offered.</summary>
        private IStationQuickControl? QuickGate()
        {
            if (QuickControl is not null && ShowQuickControl) return QuickControl;
            OpenStatus = "Controlul stației dintr-un clic nu este oferit pe această stație; folosiți pagina „Control stație”.";
            return null;
        }
        /// <summary>„Exportă istoricul mediilor pentru ofițer”: the signed media history of #297 (the officer bundle has no unsigned copy).</summary>
        [RelayCommand] private void ExportSignedMediaHistory() { if (QuickGate() is { } q) q.ExportSignedMediaHistory(); }
        /// <summary>„Vezi toate detaliile”: the full control page (checks, users, timeline).</summary>
        [RelayCommand] private void ShowControlDetails() => _navigate(RoleProfiles.TabStationControl);

        /// <summary>„Completează măsurile”: the control page, at the table of measures.</summary>
        [RelayCommand]
        private void CompleteMeasures()
        {
            if (QuickGate() is not { } q) return;
            _navigate(RoleProfiles.TabStationControl);
            q.ShowMissingMeasures();
        }

        /// <summary>WP7 hook: maps a question to an existing workflow. Intentionally empty in WP5.</summary>
        public void ChooseQuestion(string question) { }

        /// <summary>Recomputes the answers from the case shown on the Investigation page, or says that no case is open.</summary>
        public void Refresh()
        {
            (QuickControl as StationControlViewModel)?.RefreshMarkingProposal();   // the level of the station may have been written since (T7-24)
            HomeSummary h;
            if (_investigation.CurrentResult is { } r)
            {
                // closed on this page: the opened case does not hold the reason; reopened on this page: it holds one that is no longer true
                var readOnlyReasons = !_investigation.IsReadOnlyCase ? null : _investigation.Loaded?.ReadOnlyReasons is { Count: > 0 } why ? why : [r.Case.ReadOnlyReason ?? ""];
                var closing = _investigation.IsReadOnlyCase ? CaseClosing.Of(r.Case.Root) : null;
                h = HomeBuilder.Build(r, r.Case, null, readOnlyReasons);
                h = HomeAggregator.Build(AsTheCaseSays(h.Inputs, r, closing is not null));
                ForgetStatusOfAnotherCase(r.Case.Root);
                HasCase = true;
                CaseTitle = $"{r.Case.Info.Name} ({r.Case.Info.CaseId})";
                ClosedText = closing?.Words ?? "";
                IsReadOnly = _investigation.IsReadOnlyCase;
                ReadOnlyNotice = _investigation.ReadOnlyNotice;
            }
            else
            {
                h = HomeBuilder.NoCase();
                ForgetStatusOfAnotherCase("");
                HasCase = false; CaseTitle = ""; ClosedText = ""; IsReadOnly = false; ReadOnlyNotice = "";
            }
            Attention = h.Attention; AttentionLabel = h.AttentionLabel; Problem = h.Problem; Seriousness = h.Seriousness; Trust = h.Trust; Found = h.Found;
            CoverageLine = h.CoverageLine;
            NextSteps.Clear(); foreach (var s in h.NextSteps) NextSteps.Add(s);
            CoverageRows.Clear(); foreach (var row in h.Coverage.Rows) CoverageRows.Add(row);
            var windows = _investigation.CurrentResult is { } shown ? LogAnalyzer.Dfir.Analysis.WindowsHistory.From(shown.Timeline, shown.Case.LoadEvidence()).Last : null;
            CoverageSentences.Clear(); foreach (var line in CoverageStory.Lines(h.Coverage, windows)) CoverageSentences.Add(line);
        }

        /// <summary>
        /// What „Acasă” tells about the case is what the case says of itself: closed or not, the decisions of the reviewer (what he rejected as „fals pozitiv” is not told as a problem here either, T17-2)
        /// and the sources that „Surse lipsă sau incomplete” lists, by the same names, each once (T16-6).
        /// </summary>
        internal static HomeInputs AsTheCaseSays(HomeInputs inputs, InvestigationResult r, bool closed)
        {
            var rejected = ClosureSection.Rejected(r.Case, r.Findings);
            return inputs with
            {
                Closed = closed, DecidedBySeverity = Decided(r),
                RejectedBySeverity = r.Findings.Where(f => rejected.ContainsKey(f.FindingId)).GroupBy(f => f.Severity).ToDictionary(g => g.Key, g => g.Count()),
                TopFindings = rejected.Count == 0 ? inputs.TopFindings : r.Findings.Where(f => !rejected.ContainsKey(f.FindingId))   // in the order and the words of HomeBuilder
                    .OrderByDescending(f => f.Severity).ThenBy(f => f.FindingId, StringComparer.Ordinal).Take(3).Select(f => $"{f.Title} (severitate {LogAnalyzer.Dfir.Language.RoLabels.Severity(f.Severity).ToLowerInvariant()})").ToList(),
                MissingSources = ReadingNotes.Missing(r.Gaps).Select(g => LogAnalyzer.Dfir.Language.SourceNames.Of(g.Artifact)).Distinct(StringComparer.Ordinal).ToList(),
            };
        }

        /// <summary>
        /// The findings that already have a decision in „Flux de lucru”, so „Ce urmează?” does not ask for them again (T10-6). Null when the case has no such log or it cannot be trusted: then all of
        /// them are still to be reviewed. A decision that asks for more evidence leaves the finding open, as in the closing list.
        /// </summary>
        private static Dictionary<LogAnalyzer.Dfir.Model.Severity, int>? Decided(InvestigationResult r)
        {
            try
            {
                var flow = new CaseWorkflow(r.Case);
                if (r.Findings.Count == 0 || !System.IO.File.Exists(flow.LogPath) || flow.Load() is not { Chain.Status: not ChainStatus.Broken } state) return null;
                return r.Findings.Where(f => state.ReviewOf(f) is { } review && review.Decision != FindingDecision.NeedsMoreEvidence)
                    .GroupBy(f => f.Severity).ToDictionary(g => g.Key, g => g.Count());
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
        }

        /// <summary>T13-1: a closing or a reopening is also said where the state before it was still written: the line under the actions and the status bar.</summary>
        private void OnLifecycleChanged(CaseLifecycle state)
        {
            Refresh();
            if (_investigation.CurrentResult is not { } r) return;
            RecordCase(r, state);
            var closed = state == CaseLifecycle.Sealed;
            OpenStatus = closed ? "Cazul a fost închis: acum este arătat doar pentru citire." : "Cazul a fost redeschis: se poate lucra din nou în el.";
            LogAnalyzer.UI.Services.CollectAllState.Instance.RecordLifecycle(r, closed);
        }

        /// <summary>T13-5: the page is shown again; the level of the station may have been saved on another page meanwhile.</summary>
        public void OnShown() => (QuickControl as StationControlViewModel)?.RefreshMarkingProposal();

        /// <summary>T13 row 27: a case was opened from here; the view brings its result into sight.</summary>
        public event Action? CaseShown;

        private string? _casePlace;

        /// <summary>„Caz deschis: X.” is about X: once another case (or none) is shown it goes, so two cases never stand as open.</summary>
        private void ForgetStatusOfAnotherCase(string root)
        {
            if (!string.IsNullOrEmpty(_casePlace) && !string.Equals(_casePlace, root, StringComparison.OrdinalIgnoreCase)) OpenStatus = "";
            _casePlace = root;
        }

        /// <summary>
        /// 2026-10-22 PC walkthrough: a case created in this session (by an investigation) is listed under „Cazuri recente” like one opened from disk.
        /// A case opened from disk is already recorded by <see cref="CaseLoader"/>, without the station its evidence names: only that is added.
        /// </summary>
        private void RecordSessionCase()
        {
            if (_investigation.CurrentResult is not { } r) return;
            if (_investigation.Loaded is null) { RecordCase(r); return; }
            _recent.NoteStation(r.Case.Root, StationOf(r));
            ReloadRecent();
        }

        /// <summary>The station the evidence names, as in the report; "" when it names none: the computer of the analysis is not said to be the station (T10-15).</summary>
        private static string StationOf(InvestigationResult r) =>
            LogAnalyzer.Dfir.Analysis.StationIdentity.FromEvidence(r.Timeline, r.Case.Info.Host, "").Station is var s && s == LogAnalyzer.Dfir.Analysis.StationIdentity.Unknown ? "" : s;

        /// <summary>Folder of the station's LIVE case; settable so tests do not touch the real profile.</summary>
        public string LiveCaseRoot { get; set; } = LogAnalyzer.UI.Services.LiveCase.Root;

        /// <summary>A control finished or a live collection was exported: the station's LIVE case is listed under „Cazuri recente”.</summary>
        public void NoteLiveCaseUsed() => RecordLiveCase();

        private void OnControlRecorded()
        {
            // the control ends on the UI thread; a view model bound to another thread's collection gets the work on its own thread
            if (_ownerDispatcher is { } d && !d.CheckAccess()) d.BeginInvoke(new Action(RecordLiveCase));
            else RecordLiveCase();
        }

        /// <summary>
        /// The station's LIVE case (where a control saves its report and anchor) is listed as soon as a control finished or a live collection was exported,
        /// also when case.json does not exist yet (2026-10-23 PC walkthrough: it exists only after a report or a confirmed scope).
        /// </summary>
        private void RecordLiveCase()
        {
            // the LIVE case is not opened here: opening it would open the case, may confirm a scope (case.json + audit) and start a background re-check
            try
            {
                var root = LiveCaseRoot;
                var file = System.IO.Path.Combine(root, "case.json");
                var title = $"Stația {Environment.MachineName} (caz LIVE)";
                try
                {
                    if (System.IO.File.Exists(file) && LogAnalyzer.Dfir.IO.Json.Read<LogAnalyzer.Dfir.Model.CaseInfo>(file) is { } info)
                        title = string.IsNullOrWhiteSpace(info.Name) ? info.CaseId : info.Name;
                }
                catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidDataException) { /* a corrupt case file still lists the folder */ }
                System.IO.Directory.CreateDirectory(root);
                _recent.Record(root, title, CaseClosing.Of(root) is null ? CaseLifecycle.Active : CaseLifecycle.Sealed, station: Environment.MachineName);
                ReloadRecent();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { /* the list is a convenience */ }
        }

        private void RecordCase(InvestigationResult r, CaseLifecycle state = CaseLifecycle.Active)
        {
            var ws = r.Case;
            _recent.Record(ws.Root, string.IsNullOrWhiteSpace(ws.Info.Name) ? ws.Info.CaseId : ws.Info.Name, state, station: StationOf(r));
            ReloadRecent();
        }

        public void ReloadRecent()
        {
            RecentList.Clear();
            foreach (var c in _recent.Load()) RecentList.Add(c);
            LogAnalyzer.UI.Services.CollectAllState.Instance.HasSavedCases = RecentList.Count > 0;
        }

        private const string OpenCancelled = "Deschiderea cazului a fost anulată.";

        /// <summary>Asks for a case folder and opens it (R9.1).</summary>
        internal async Task OpenExistingCase()
        {
            if (_investigation.CaseOpenRefusal is { } busy) { OpenStatus = busy; return; }
            var folder = _pickFolder();
            if (string.IsNullOrWhiteSpace(folder)) { OpenStatus = OpenCancelled; return; }
            await OpenFolder(folder);
        }

        [RelayCommand]
        private async Task OpenRecent(RecentCaseView? entry)
        {
            if (entry is null) return;
            if (!entry.Exists) { OpenStatus = $"Folderul cazului nu mai există: {entry.Entry.Path}. Intrarea rămâne în listă până o eliminați."; return; }
            if (!System.IO.File.Exists(System.IO.Path.Combine(entry.Entry.Path, "case.json")) && SamePlace(entry.Entry.Path, LiveCaseRoot))
            {
                OpenStatus = "Cazul LIVE al stației nu are încă un raport sau un scop confirmat, deci nu poate fi deschis ca investigație. Se completează la primul raport de control („Acasă”: „Pornește controlul”, apoi „Raportul controlului (PDF)”).";
                return;
            }
            await OpenFolder(entry.Entry.Path);
        }

        private static bool SamePlace(string a, string b) =>
            string.Equals(System.IO.Path.GetFullPath(a).TrimEnd('\\', '/'), System.IO.Path.GetFullPath(b).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);

        /// <summary>Removes an entry from the recent list; only the operator's explicit action does this.</summary>
        [RelayCommand]
        private void ForgetRecent(RecentCaseView? entry)
        {
            if (entry is null) return;
            _recent.Forget(entry.Entry.Path);
            bool audited = LogAnalyzer.UI.Services.AuthApp.Record(LogAnalyzer.Dfir.Auth.OperationAudit.CaseRemovedFromRecent,
                LogAnalyzer.Dfir.Auth.OperationAudit.CaseRemovedFromRecentDetail(System.IO.Path.GetFileName(entry.Entry.Path.TrimEnd('\\', '/')), "removed_from_recent_list; folder_untouched"));
            ReloadRecent();
            if (!audited) OpenStatus = "Cazul a fost scos din listă (folderul nu a fost atins), dar operația nu a putut fi trecută în jurnalul de audit (vezi avertismentul de sus).";
        }

        /// <summary>Opens a case folder on a background task (the integrity re-check can be long) and shows it; a refused folder says why.</summary>
        public async Task OpenFolder(string folder)
        {
            if (_investigation.CaseOpenRefusal is { } busy) { OpenStatus = busy; return; }
            IsBusy = true;
            OpenStatus = "Se deschide cazul și se rulează reverificarea de integritate…";
            var before = _investigation.CurrentResult;
            try { OpenStatus = await _investigation.OpenCaseFolderAsync(folder, _recent); }
            finally { IsBusy = false; ReloadRecent(); }
            if (!ReferenceEquals(before, _investigation.CurrentResult)) CaseShown?.Invoke();
        }

        private static string? PickFolderWithDialog()
        {
            var dlg = new OpenFolderDialog { Title = "Folderul unui caz existent (conține case.json)" };
            return dlg.ShowDialog() == true ? dlg.FolderName : null;
        }
    }

    /// <summary>A Home button as the view shows it: title, one-sentence description, and, when disabled, the reason next to it.</summary>
    public sealed class HomeIntentView : ObservableObject
    {
        private string _note = "";
        /// <summary>What happened when this button was pressed and nothing opened.</summary>
        public string Note { get => _note; set => SetProperty(ref _note, value); }

        public HomeIntentView(IntentAvailability a) { Availability = a; }
        public IntentAvailability Availability { get; }
        public string Key => Availability.Key;
        public string Title => Availability.Title;
        public string Description => Availability.Description;
        public bool Enabled => Availability.Enabled;
        public string Reason => Availability.Reason;
        public int TargetTab => Availability.TargetTab;
        public IntentSource Source => Availability.Intent.Source;
        /// <summary>What the screen reader and the tooltip say: the description, or the reason when the button is disabled.</summary>
        public string Tooltip => Enabled ? Description : $"Nu este disponibil: {Reason}";
        public string ReasonLine => Enabled ? "" : $"Nu este disponibil: {Reason}";
        /// <summary>The list item's name for UI Automation (lab VM 2026-11-06 read „LogAnalyzer.UI.ViewModels.HomeIntentView”).</summary>
        public override string ToString() => Enabled ? Title : $"{Title}: {ReasonLine}";
    }
}
