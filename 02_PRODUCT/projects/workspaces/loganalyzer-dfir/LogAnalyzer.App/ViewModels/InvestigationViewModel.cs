using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Windows.Acquisition;
using LogAnalyzer.Dfir.Windows.Investigation;
using Microsoft.Win32;

namespace LogAnalyzer.UI.ViewModels
{
    /// <summary>"Investigație completă": collect from this station and/or import evidence, run the pipeline, review findings, export the report.</summary>
    public partial class InvestigationViewModel : ObservableObject
    {
        private InvestigationResult? _result;
        private CancellationTokenSource? _cts;

        public ObservableCollection<string> ImportFiles { get; } = new();

        /// <summary>Station zone of files that came from a verified remote package (stored path → zone id), passed to the run's import.</summary>
        private readonly Dictionary<string, string> _importZones = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>Evidence type and origin note decided at the remote-package import (stored path → both), passed to the run's import (lab 2026-11-16).</summary>
        private readonly Dictionary<string, (string SourceType, string Note)> _importCarried = new(StringComparer.OrdinalIgnoreCase);
        public ObservableCollection<Finding> Findings { get; } = new();

        /// <summary>R7c: the acquisition run records of the case ("Colectări" tab), read with their integrity verdict by the pipeline or the case loader (no second hashing here).</summary>
        public ObservableCollection<LogAnalyzer.Dfir.Case.AcquisitionRunRow> AcquisitionRuns { get; } = new();
        [ObservableProperty] private string _acquisitionRunsLine = NoCaseText;

        internal void FillAcquisitionRuns(IReadOnlyList<LogAnalyzer.Dfir.Case.AcquisitionRunRow> rows, string error = "")
        {
            AcquisitionRuns.Clear();
            foreach (var r in rows) AcquisitionRuns.Add(r);
            var bad = rows.Count(r => r.HasProblem);
            AcquisitionRunsLine = error.Length > 0 ? "Fișele de colectare nu au putut fi citite: " + error
                : rows.Count == 0 ? "Nicio fișă de colectare în acest caz"
                : $"{LogAnalyzer.Dfir.Language.RoText.Count(rows.Count, "colectare înregistrată", "colectări înregistrate")}, {LogAnalyzer.Dfir.Language.RoText.Count(bad, "cu problemă", "cu probleme")}";
        }

        /// <summary>Tab 9 "Istoricul probelor": the custody chain of the open case (Logs/chain_of_custody.jsonl), newest first, with the chain verdict.</summary>
        public ObservableCollection<LogAnalyzer.Dfir.Case.CustodyRow> CustodyRows { get; } = new();
        [ObservableProperty] private string _custodyLine = NoCaseCustodyLine;
        [ObservableProperty] private bool _custodyProblem;
        [ObservableProperty] private bool _custodyLoading;
        internal const string NoCaseCustodyLine = "Niciun caz deschis: deschideți sau creați un caz în „Investigație completă” ca să vedeți cine a avut fiecare probă și ce s-a făcut cu ea.";

        internal void FillCustody(LogAnalyzer.Dfir.Case.CustodyLedger? ledger, string error = "")
        {
            CustodyRows.Clear();
            if (ledger is not null) foreach (var r in ledger.Rows) CustodyRows.Add(r);
            CustodyProblem = error.Length > 0 || ledger is null || ledger.ChainProblem || ledger.Rows.Any(r => r.Unreadable);
            CustodyLine = error.Length > 0 ? "Lanțul de custodie nu a putut fi citit: " + LogAnalyzer.Dfir.Case.AcquisitionRunOverview.Clean(error, 240)
                : ledger is null ? NoCaseCustodyLine
                : ledger.ChainLine + (ledger.Rows.Any(r => r.Unreadable) ? " · există linii ilizibile în jurnal" : "");
        }

        /// <summary>Reads the custody chain of the open case again (after an export or a state change), off the UI thread.</summary>
        [RelayCommand]
        private async Task RefreshCustody()
        {
            if (_result?.Case is not { } ws || CustodyLoading) { if (_result is null) FillCustody(null); return; }
            CustodyLoading = true;
            try
            {
                var ledger = await Task.Run(() => LogAnalyzer.Dfir.Case.CustodyOverview.Load(ws));
                if (ReferenceEquals(_result?.Case, ws)) FillCustody(ledger);
            }
            catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException) { if (ReferenceEquals(_result?.Case, ws)) FillCustody(null, LogAnalyzer.Dfir.Language.ErrorText.Of(ex)); }
            finally { CustodyLoading = false; }
        }

        // WP6a (U4): the finding chosen in the grid and its card. The card is built from the finding and the case data by LogAnalyzer.Dfir.Presentation; selecting changes nothing in the case.
        private LogAnalyzer.Dfir.Presentation.EvidenceContext _evidenceContext = LogAnalyzer.Dfir.Presentation.EvidenceContext.Empty;
        [ObservableProperty] private Finding? _selectedFinding;
        [ObservableProperty] private FindingCardViewModel? _selectedCard;

        partial void OnSelectedFindingChanged(Finding? value) => SelectedCard = value is null ? null : new FindingCardViewModel(
            LogAnalyzer.Dfir.Presentation.FindingCardModel.Build(value, _evidenceContext, _result?.Verification?.Of(value.FindingId)?.CheckLines()));

        /// <summary>The case data the card looks evidence details up in. A case file that cannot be read leaves the details "necunoscut în caz" on the card; nothing is guessed.</summary>
        private static LogAnalyzer.Dfir.Presentation.EvidenceContext BuildEvidenceContext(InvestigationResult r)
        {
            IReadOnlyList<EvidenceItem> items;
            try { items = r.Case.LoadEvidence(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { items = []; }
            return new LogAnalyzer.Dfir.Presentation.EvidenceContext { CaseRoot = r.Case.Root, Items = items, Timeline = r.Timeline, Parsing = r.Parsing, Gaps = ReadingNotes.Missing(r.Gaps), PeriodFromUtc = r.Case.Info.Scope.PeriodFromUtc, PeriodToUtc = r.Case.Info.Scope.PeriodToUtc };
        }
        /// <summary>WP14a: the findings of the "Air-gap integrity" category (Finding.AirGap carries channel, authorised?, who, when, object, classification, direction, destination, evidence).</summary>
        public ObservableCollection<Finding> AirGapFindings { get; } = new();
        [ObservableProperty] private string _airGapSummary = "Integritate air-gap: nedefinită (nicio analiză încă).";
        /// <summary>WP14b: the findings of the "Combined sequences" category (control gap + media, SMB + staging + USB, portable software + archive + USB); Finding.Sequence carries the ordered steps.</summary>
        public ObservableCollection<Finding> SequenceFindings { get; } = new();
        /// <summary>„Cine ce a făcut”: the findings regrouped by person, in the order they happened (the same list the report prints).</summary>
        public ObservableCollection<LogAnalyzer.Dfir.Language.PersonStory> PeopleStories { get; } = new();
        public string PeopleIntro => LogAnalyzer.Dfir.Language.PeopleStory.Intro;

        /// <summary>Tells „Cine ce a făcut” again from the result and the users register of this moment (the report builds it the same way when printed).</summary>
        internal void RefreshPeopleStories()
        {
            PeopleStories.Clear();
            if (_result is null) return;
            foreach (var s in InvestigationReportText.PeopleStories(_result.Findings, InvestigationReportText.CaseZone(_result.Case.Info).Zone, LogAnalyzer.Dfir.Language.AccountResolver.FromEvents(_result.Timeline)))
                PeopleStories.Add(s);
        }
        [ObservableProperty] private string _sequenceSummary = "Secvențe combinate: nedefinite (nicio analiză încă).";
        [ObservableProperty] private string _sequenceSteps = "";
        /// <summary>E7: "Activitatea utilizatorului" tab: ShellBags, RecentDocs, Office MRU and Recycle Bin ($I) rows, the ones in classified folders or on removable volumes first.</summary>
        public ObservableCollection<LogAnalyzer.Dfir.Analysis.UserActivityItem> UserActivity { get; } = new();
        [ObservableProperty] private string _userActivitySummary = "Activitatea utilizatorului: nedefinită (nicio analiză încă).";
        /// <summary>Most rows the tab lists; the rest stay in the timeline (the summary says how many were left out).</summary>
        public const int MaxUserActivityRows = 5000;
        /// <summary>What the times of this tab mean (shown above the table, next to the time column).</summary>
        public string UserActivityTimeNote =>
            "Ce înseamnă ora: ShellBags = ultima actualizare a intrării folderului de către Explorer (nu prima deschidere, nu dovedește citirea unui fișier); RecentDocs = ora cheii, doar pentru cea mai nouă intrare; " +
            "Office MRU = ultima deschidere de aplicația Office (UTC); Deschide/Salvează (OpenSaveMRU, LastVisitedMRU) = ora cheii listei, doar pentru cea mai recentă alegere, iar alegerea nu dovedește citirea sau scrierea fișierului; Coș de reciclare = ora ștergerii (UTC), iar „conținut golit sau eliminat” înseamnă că fișierul $R lipsește, nu că elementul nu a existat. " +
            "Rândurile din foldere clasificate sau de pe volume amovibile sunt primele; sunt urme slabe, DE VERIFICAT, nu dovezi de acces la conținut.";
        /// <summary>WP14a: the zone of the analysed system, as the operator declares it (compared with the zone in the media register).</summary>
        [ObservableProperty] private string _systemZone = "";
        [ObservableProperty] private string _registerLine = "Registre: nedefinite (nicio analiză încă).";
        public ObservableCollection<TimelineEvent> Timeline { get; } = new();
        public ObservableCollection<LogAnalyzer.Dfir.Analysis.AntiForensicCheck> AntiForensics { get; } = new();
        /// <summary>WP15b: "Cronologie politici" (same lines as the investigation PDF).</summary>
        public ObservableCollection<LogAnalyzer.Dfir.Analysis.PolicyReportLine> PolicyTimelineLines { get; } = new();
        [ObservableProperty] private string _policyTimelineSummary = "Cronologie politici: nedefinită (nicio analiză încă).";
        public ObservableCollection<LogAnalyzer.Dfir.Graph.Entity> GraphEntities { get; } = new();
        public ObservableCollection<LogAnalyzer.Dfir.Graph.GraphEdgeRow> GraphEdges { get; } = new();

        // Evidence Graph explorer: find entities, show an entity's edges with their evidence or derivation, the path between two.
        [ObservableProperty] private string _graphSearch = "";
        [ObservableProperty] private LogAnalyzer.Dfir.Graph.Entity? _selectedEntity;
        [ObservableProperty] private string _pathFrom = "";
        [ObservableProperty] private string _pathTo = "";
        private const string NoGraph = "Legăturile dintre evenimente nu sunt în acest caz. Rulați din nou analiza.";
        [ObservableProperty] private string _graphStatus = "Rulați investigația; apoi căutați o entitate (fișier, domeniu, IP, serviciu, constatare…).";

        partial void OnGraphSearchChanged(string value) => FillGraphEntities();

        partial void OnSelectedEntityChanged(LogAnalyzer.Dfir.Graph.Entity? value)
        {
            GraphEdges.Clear();
            if (_result?.Graph is not { } g || value is null) return;
            foreach (var r in LogAnalyzer.Dfir.Graph.GraphExplorer.EdgesOf(g, value.Id)) GraphEdges.Add(r);
            GraphStatus = $"{value.Type} {value.Label}: {RoText.CountFem(GraphEdges.Count, "legătură", "legături")}.";
        }

        private void FillGraphEntities()
        {
            GraphEntities.Clear();
            if (_result?.Graph is not { } g) return;
            foreach (var e in LogAnalyzer.Dfir.Graph.GraphExplorer.Search(g, GraphSearch)) GraphEntities.Add(e);
        }

        [RelayCommand]
        private void FindPath()
        {
            GraphEdges.Clear();
            if (_result?.Graph is not { } g) { GraphStatus = _result is null ? "Rulați întâi investigația." : NoGraph; return; }
            var a = LogAnalyzer.Dfir.Graph.GraphExplorer.Search(g, PathFrom, 1).FirstOrDefault();
            var b = LogAnalyzer.Dfir.Graph.GraphExplorer.Search(g, PathTo, 1).FirstOrDefault();
            if (a is null || b is null) { GraphStatus = "Nu găsesc una dintre entități."; return; }
            var path = LogAnalyzer.Dfir.Graph.GraphExplorer.PathBetween(g, a.Id, b.Id);
            foreach (var r in path) GraphEdges.Add(r);
            GraphStatus = path.Count == 0 ? $"{a.Label} și {b.Label} nu sunt legate în graf." : $"Drum {a.Label} → {b.Label}: {RoText.CountFem(path.Count, "legătură", "legături")}, fiecare cu proba sau derivarea ei.";
        }

        // Remote collection packages. The optional AI layer is a separate screen of the unclassified edition (AiAnalysisViewModel).
        /// <summary>The optional AI screen's view model; null in the classified edition (no AI code in that build).</summary>
        public object? AiAnalysis { get; private set; }

        /// <summary>False in the classified edition: its „Analiză AI (locală)” tab is then hidden instead of saying the feature is missing.</summary>
        public bool HasAiAnalysis => AiAnalysis is not null;

        /// <summary>The finished investigation, for optional layers that read it (AI explanation). Null before a run.</summary>
        public InvestigationResult? CurrentResult => _result;

        /// <summary>Raised when a new investigation result is available.</summary>
        public event EventHandler? ResultChanged;

        /// <summary>Raised when the page's case state is complete: after the integrity re-check of a run, or after an existing case was opened (WP5 Home refreshes from it).</summary>
        public event EventHandler? StateChanged;

        /// <summary>Raised when the workflow closed or reopened the case shown here (tester T8-5): only what is written about its state changes.</summary>
        public event EventHandler<LogAnalyzer.Dfir.Case.CaseLifecycle>? LifecycleChanged;

        private const string CaseStateMark = " · stare: ";

        /// <summary>The way back from a closed case, only when the workflow would accept it; otherwise why there is none (R18B-4: the page promised a step that was then refused).</summary>
        private static string ReopenHint(LogAnalyzer.Dfir.Case.CaseWorkspace ws)
        {
            try { return new LogAnalyzer.Dfir.Case.CaseWorkflow(ws).Reopening is { Ok: false } no ? $"Nu se poate redeschide: {no.Reason}." : "Aprobatorul îl poate redeschide din „Flux de lucru”, cu motiv."; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { return "Nu se știe dacă poate fi redeschis: " + LogAnalyzer.Dfir.Language.ErrorText.Of(ex); }
        }

        /// <summary>The page and Home say the new state at once, as they do when the case is opened.</summary>
        private void ShowLifecycle(LogAnalyzer.Dfir.Case.CaseLifecycle state)
        {
            bool closed = state == LogAnalyzer.Dfir.Case.CaseLifecycle.Sealed;
            Summary = (Summary.IndexOf(CaseStateMark, StringComparison.Ordinal) is >= 0 and var at ? Summary[..at] : Summary) + CaseStateMark + LogAnalyzer.Dfir.Case.CaseLifecycleNames.Label(state);
            IsReadOnlyCase = closed;
            ClosureText = "";   // the prints were taken in the state before (T13-1)
            ReadOnlyNotice = closed ? "Cazul este închis. Probele, constatările și deciziile nu se mai schimbă; " + ClosedStillAudits + ReopenHint(_result!.Case) : "";
            LifecycleChanged?.Invoke(this, state);
        }

        /// <summary>What a closed case still records (T13-2): the number of the closing in the paper register is smaller than the one printed on a report made after it.</summary>
        private const string ClosedStillAudits = "deschiderile, reverificările și rapoartele se adaugă în jurnalul de audit, după înregistrarea închiderii. ";

        /// <summary>WP5: the existing case shown on this page (null for a result of a run made here).</summary>
        public LogAnalyzer.Dfir.Windows.Investigation.LoadedCase? Loaded { get; private set; }

        /// <summary>True while an opened case is sealed, archived, invalidated or failed its integrity re-check: the page shows it for reading only.</summary>
        [ObservableProperty] [NotifyPropertyChangedFor(nameof(OffersWorkflow))] private bool _isReadOnlyCase;
        /// <summary>„Deschide „Flux de lucru”” stands beside the notice of a closed case: there it is seen who closed it and how it is reopened (tester T10-8).</summary>
        public bool OffersWorkflow => IsReadOnlyCase && _result?.Case.IsReadOnlyBecauseClosed == true;
        [ObservableProperty] private string _readOnlyNotice = "";

        private static string VerificationText(InvestigationResult r) => r.Verification is { } v
            ? v.BannerRomanian + " (verificare automată, nu externă)" + (v.Warning is { } w ? Environment.NewLine + w : "")
            : "Verificare: nerulată pentru această analiză (nedeterminat).";

        /// <summary>
        /// WP5 (R9.1): shows an existing case, opened by <see cref="LogAnalyzer.Dfir.Windows.Investigation.CaseLoader"/>, on the same page and with the same
        /// collections as a fresh run. Read-only cases say why; what could not be restored is listed in the log, never hidden.
        /// </summary>
        public bool ShowLoaded(LogAnalyzer.Dfir.Windows.Investigation.LoadedCase loaded)
        {
            if (CaseOpenRefusal is not null) return false;   // the running analysis would write its verdict beside this case
            // the system zone is what the operator declared for the case worked on before, not for this one
            if (_result is { } before && !string.Equals(before.Case.Root, loaded.Result.Case.Root, StringComparison.OrdinalIgnoreCase)) SystemZone = "";
            ShowResult(loaded.Result, opened: true);
            Loaded = loaded;
            IntegrityLine = loaded.Recheck?.Summary ?? RecheckNotDone;
            OperationStatus = LogAnalyzer.Dfir.Analysis.StateLabels.RomanianOperation[loaded.Result.State] + " — " + loaded.Result.StateReason;
            Summary += CaseStateMark + LogAnalyzer.Dfir.Case.CaseLifecycleNames.Label(loaded.Lifecycle);
            IsReadOnlyCase = loaded.ReadOnly;
            ReadOnlyNotice = loaded.ReadOnly ? "Caz deschis doar pentru citire: " + string.Join("; ", loaded.ReadOnlyReasons) + (loaded.Workspace.IsReadOnlyBecauseClosed ? "; " + ClosedStillAudits + ReopenHint(loaded.Workspace) : "") : "";
            Log = $"Caz deschis: {loaded.Workspace.Info.CaseId} ({loaded.Workspace.Root}).{Environment.NewLine}" + string.Concat(loaded.Notes.Select(n => "Notă: " + n + Environment.NewLine));
            StateChanged?.Invoke(this, EventArgs.Empty);
            return true;
        }

        public InvestigationViewModel(Func<InvestigationViewModel, object?>? aiFactory = null)
        {
            AiAnalysis = aiFactory?.Invoke(this);
            ImportFiles.CollectionChanged += (_, _) => { if (ImportFiles.Count == 0) _folderRead = null; OnPropertyChanged(nameof(ImportLine)); };
            _signingUnread = SigningFileProblem() is not null;   // an unread settings file left the fields empty
            _signingGuard.Loaded(SigningSettingsPath, !_signingUnread);
            // a person written in the users register after the analysis is named in „Cine ce a făcut” too (review 2026-11-07); weak, so a closed screen is not kept alive
            var weak = new WeakReference<InvestigationViewModel>(this);
            Action? onRegister = null;
            onRegister = () =>
            {
                if (!weak.TryGetTarget(out var vm)) { LogAnalyzer.Dfir.Language.PlainStory.CurrentPersonOfChanged -= onRegister; return; }
                // only the running application has a screen to refresh; without one (tests in parallel) another test's view model is never touched (review round 2, R3)
                if (System.Windows.Application.Current?.Dispatcher is not { } d) return;
                if (d.CheckAccess()) vm.RefreshPeopleStories(); else d.BeginInvoke(vm.RefreshPeopleStories);
            };
            LogAnalyzer.Dfir.Language.PlainStory.CurrentPersonOfChanged += onRegister;
        }

        [ObservableProperty] private string _remoteHost = "";
        [ObservableProperty] private string _remoteJustification = "";
        /// <summary>Unticked by default: the user hives hold personal history, so they are in a package only when the operator asks.</summary>
        [ObservableProperty] private bool _remoteIncludeUserHives;
        /// <summary>Unticked by default, like the user hives: SRUM and the recent items (shortcuts, Jump Lists) are personal history, so they are in a package only when the operator asks. One box for both.</summary>
        [ObservableProperty] private bool _remoteIncludePersonalHistory;

        /// <summary>The artifact list a package request carries: the default list, plus "user-hives" only when the operator ticked the box.</summary>
        public static IReadOnlyList<string> RemoteArtifactList(bool includeUserHives) => RemoteCollection.ArtifactsFor(includeUserHives);

        /// <summary>The list of <see cref="RemoteArtifactList"/> plus SRUM and the recent items when the operator ticked the personal-history box.</summary>
        public static IReadOnlyList<string> RemoteWithPersonalHistory(IReadOnlyList<string> list, bool includePersonalHistory) =>
            includePersonalHistory ? [.. list, .. RemoteCollection.PersonalHistoryArtifacts.Where(a => !list.Contains(a))] : list;

        /// <summary>Called as soon as a request is authorized: the choice of the user hives applies to that request only, so a new request needs a new tick.</summary>
        public void EndRemoteRequest() { RemoteIncludeUserHives = false; RemoteIncludePersonalHistory = false; }

        /// <summary>The status line after a package is generated; it says whether the user hives were included.</summary>
        public static string RemoteGeneratedStatus(string requestId, string host, string scriptFile, bool includeUserHives, bool includePersonalHistory = false) =>
            $"Cererea {requestId} autorizată pentru {host} și înregistrată în caz. " +
            (includeUserHives ? "Hive-urile utilizatorilor (NTUSER.DAT, UsrClass.dat) SUNT incluse în pachet (istoric personal). " : "Hive-urile utilizatorilor NU sunt incluse în pachet. ") +
            (includePersonalHistory ? "Istoricul personal (SRUM, fișiere recente, transcrieri PowerShell) ESTE inclus în pachet. " : "Istoricul personal (SRUM, fișiere recente, transcrieri PowerShell) nu este inclus în pachet. ") +
            $"Urmați pașii de mai jos ca să rulați {scriptFile} pe {host}.";
        [ObservableProperty] private string _remoteStatus = "Pachetul rulează pe stația țintă (local, fără rețea), calculează SHA-256 acolo; îl aduceți pe suport extern și îl verificați aici înainte de import.";

        public string[] Profiles { get; } = { "Rapid (jurnale, Prefetch, stare live)", "Standard (+ SRUM)", "Complet (+ hive-uri utilizatori, Coș $I)" };
        [ObservableProperty] private int _profileIndex = 1;
        /// <summary>The box of the lower form. One choice with step 1 of the assistant, whose default is the brought folder: it started ticked, and the examiner's own computer was investigated (T14-2).</summary>
        [ObservableProperty] private bool _collectFromThisStation;
        // Case scope (owner decision 23): mandatory; the case is not created while a field is missing. Nothing is pre-filled on the operator's behalf.
        public string[] LegalBases { get; } = { "Incident", "Audit", "Control" };
        public string[] NetworkCategories { get; } = { "Rețea izolată (fără legătură în afară)", "Calculator izolat, fără rețea", "Conectat" };
        public string[] ClassificationLevels { get; } = { "Clasificat", "Neclasificat" };
        [ObservableProperty] private string _scopePurpose = "";
        [ObservableProperty] private string _scopeApprover = "";
        /// <summary>Systems in scope, separated by comma or semicolon.</summary>
        [ObservableProperty] private string _scopeSystems = "";
        [ObservableProperty] private DateTime? _scopeFrom;
        [ObservableProperty] private DateTime? _scopeTo;
        [ObservableProperty] private int _legalBasisIndex = -1;
        [ObservableProperty] private int _networkIndex = -1;
        [ObservableProperty] private int _classificationIndex = -1;

        /// <summary>The act that authorises this investigation and the marking of its report, as its form shows them (lab T3, 22.12.2026: they were printed from the investigation before, unseen).</summary>
        [ObservableProperty] private string _scopeAct = "";
        [ObservableProperty] private string _scopeMarking = "";
        // The notes come from the scope dialog (this form has no field for them).
        private string _scopeNotes = "";

        /// <summary>The marking last put in the field by the application: a new proposal replaces only that one, never what a person wrote or emptied.</summary>
        private string _scopeMarkingProposed = "";

        private void ProposeScopeMarking()
        {
            // the marking of this station is not the one of evidence brought from another: none is proposed then, and OtherStationMarkingNote says so
            var proposed = CollectFromThisStation ? LogAnalyzer.UI.Services.ReportMarking.Proposed : "";
            if (string.Equals(ScopeMarking, _scopeMarkingProposed, StringComparison.Ordinal)) ScopeMarking = _scopeMarkingProposed = proposed;
        }

        /// <summary>Said beside the empty marking field of an investigation over brought evidence; "" when this station has no marking or a person wrote one.</summary>
        private string OtherStationMarkingNote() =>
            CollectFromThisStation || ScopeMarking.Trim().Length > 0 || LogAnalyzer.UI.Services.ReportMarking.Proposed is not { Length: > 0 } own ? ""
                : $"Marcajul acestei stații („{own}”) nu este propus, pentru că probele sunt de pe altă stație. Scrieți marcajul stației lor, dacă are unul.";

        /// <summary>
        /// An investigation of THIS station: its scope is asked at the start (dialog pre-filled from the last case); a confirmed scope then fills the fields still EMPTY, so the
        /// investigation does not ask for the same answers twice. What a person typed is never overwritten. Never called for evidence brought from another station: that one has its
        /// own scope, in this form.
        /// </summary>
        public bool AskScopeAtStart()
        {
            _stationScopeSentence = null;
            if (LogAnalyzer.UI.Services.LiveCase.EnsureScopeAtStart()) _stationScopeSentence = CopyStationScope();
            else ProposeScopeMarking();
            return BuildScope().MissingFields().Count == 0;
        }

        private CaseScope BuildScope() => new()
        {
            Notes = _scopeNotes, AuthorizingAct = ScopeAct.Trim(), Marking = ScopeMarking.Trim(),
            Purpose = ScopePurpose.Trim(),
            Approver = ScopeApprover.Trim(),
            SystemsInScope = ScopeSystems.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList(),
            PeriodFromUtc = ScopeFrom is { } f ? new DateTimeOffset(DateTime.SpecifyKind(f.Date, DateTimeKind.Utc)) : null,
            PeriodToUtc = ScopeTo is { } t ? new DateTimeOffset(DateTime.SpecifyKind(t.Date, DateTimeKind.Utc)).AddDays(1).AddTicks(-1) : null,
            LegalBasis = LegalBasisIndex switch { 0 => LegalBasis.Incident, 1 => LegalBasis.Audit, 2 => LegalBasis.Control, _ => LegalBasis.Unspecified },
            Network = NetworkIndex switch { 0 => NetworkCategory.AirGappedNetwork, 1 => NetworkCategory.StandalonePc, 2 => NetworkCategory.Connected, _ => NetworkCategory.Unspecified },
            Classification = ClassificationIndex switch { 0 => ClassificationLevel.Classified, 1 => ClassificationLevel.Unclassified, _ => ClassificationLevel.Unspecified },
        };

        /// <summary>What is still missing or refused in the scope of the form: the mandatory fields and a marking that is not one („neclasificat”), as in the scope dialog.</summary>
        private System.Collections.Generic.List<string> ScopeProblems()
        {
            var missing = BuildScope().MissingFields().ToList();
            if (new LogAnalyzer.Dfir.Case.ScopeForm { Marking = ScopeMarking }.MarkingError() is { } bad) missing.Add(bad);
            return missing;
        }

        [ObservableProperty] private string _caseName = ProposedCaseName(thisStation: false);
        /// <summary>The name last proposed by the application: it follows the source of the evidence until a person writes another one.</summary>
        private string _caseNameProposed = ProposedCaseName(thisStation: false);

        /// <summary>The name of this computer only for evidence of this computer: a case from a folder of another station does not carry it.</summary>
        internal static string ProposedCaseName(bool thisStation) => $"Investigație {(thisStation ? Environment.MachineName : "probe importate")} {DateTime.Now:yyyy-MM-dd}";

        private void ProposeCaseName()
        {
            if (CaseName.Trim().Length > 0 && !string.Equals(CaseName, _caseNameProposed, StringComparison.Ordinal)) return;
            CaseName = _caseNameProposed = ProposedCaseName(CollectFromThisStation);
        }

        /// <summary>The scope the last run used, and whether it was about this station.</summary>
        private (CaseScope Scope, bool ThisStation)? _scopeUsed;

        /// <summary>Another source of the evidence: the proposed name follows it, and the answers the last run used for the other station are not taken over in silence (also from „Colectează tot”).</summary>
        partial void OnCollectFromThisStationChanged(bool value)
        {
            // step 1 says the same source; the box ticked beside a folder or files leaves them chosen, and the start asks about the two computers
            if (!value || ImportFiles.Count == 0 && !FolderWaits) IntakeFromThisStation = value;
            ProposeCaseName();
            if (_scopeUsed is { } used && used.ThisStation != value && LogAnalyzer.Dfir.Case.ScopeForm.Changes(used.Scope, BuildScope()).Count == 0)
            {
                ForgetScope();
                // back to this station after another one: none of the answers given for the other one stays, the station's own scope fills the form
                if (value) { ScopePurpose = ScopeApprover = ""; ScopeFrom = ScopeTo = null; LegalBasisIndex = NetworkIndex = ClassificationIndex = -1; }
            }
            if (!value) { ProposeScopeMarking(); TakeBackStationScope(); }
        }

        /// <summary>What belongs to one investigation only: its act, its marking, its notes and its systems. Without the systems the scope is incomplete, so it is asked again.</summary>
        private void ForgetScope() => ScopeAct = ScopeMarking = _scopeMarkingProposed = _scopeNotes = ScopeSystems = "";
        // WP18 S5: "Pentru cine este raportul?" (UX contract §15) — the audience chooses the sections, never the facts.
        public string[] ReportAudienceLabels { get; } = LogAnalyzer.Dfir.Reporting.ReportAudiences.All.Select(LogAnalyzer.Dfir.Reporting.ReportAudiences.Label).ToArray();
        [ObservableProperty] private int _reportAudienceIndex = (int)LogAnalyzer.Dfir.Reporting.ReportAudience.Everything;
        public string ReportAudienceDescription => LogAnalyzer.Dfir.Reporting.ReportAudiences.Description((LogAnalyzer.Dfir.Reporting.ReportAudience)Math.Clamp(ReportAudienceIndex, 0, ReportAudienceLabels.Length - 1));
        partial void OnReportAudienceIndexChanged(int value) => OnPropertyChanged(nameof(ReportAudienceDescription));
        [ObservableProperty] private string _log = "";
        [ObservableProperty, NotifyPropertyChangedFor(nameof(IntakeProgress))] private bool _isBusy;
        /// <summary>True once a result (a run, or a case opened from disk) is shown; before it, „Simplu” shows one sentence instead of empty result tabs.</summary>
        [ObservableProperty] private bool _hasResult;
        /// <summary>Operation state of the last run (UX contract §20), in Romanian. "Finalizat" does not mean any finding is verified.</summary>
        [ObservableProperty] private string _operationStatus = LogAnalyzer.Dfir.Analysis.StateLabels.RomanianOperation[OperationState.NotStarted];
        [ObservableProperty] private string _summary = "";
        /// <summary>Verdict of the last integrity re-check of the case (WP3b): valid, modified n, missing n, chain broken or legacy. Reports only; nothing is repaired.</summary>
        [ObservableProperty] private string _integrityLine = "";
        /// <summary>WP4: verdict counts from the verification module (Analysis/verification.json) and, when any finding is CONTRADICTED or REJECTED, the warning.</summary>
        [ObservableProperty] private string _verificationLine = "";
        [ObservableProperty] private string _chains = NoCaseText;
        [ObservableProperty] private string _gapsText = NoCaseText;
        [ObservableProperty] private string _timelineFilter = "";

        partial void OnTimelineFilterChanged(string value) => FillTimeline();

        [RelayCommand]
        private void AddFiles()
        {
            var dlg = new OpenFileDialog { Multiselect = true, Filter = "Probe (*.evtx;*.pf;SRUDB.dat;*.pcapng;hive-uri;Amcache.hve;History)|*.evtx;*.pf;SRUDB.dat;*.pcapng;SYSTEM;SOFTWARE;NTUSER.DAT;*.hiv;Amcache.hve;History|Toate fișierele|*.*" };
            if (LogAnalyzer.Dfir.Language.FolderMemory.Shared.Get(LogAnalyzer.Dfir.Language.FolderMemory.Evidence) is { } last) dlg.InitialDirectory = last;   // usability 2026-10-16
            if (dlg.ShowDialog() != true) return;
            LogAnalyzer.Dfir.Language.FolderMemory.Shared.Remember(LogAnalyzer.Dfir.Language.FolderMemory.Evidence, dlg.FileName);
            AddBrought(dlg.FileNames);
        }

        /// <summary>
        /// Files brought from elsewhere: „Colectează de pe această stație” is never left on by itself beside them (tester T8-3: the case named after one station also held 121
        /// minutes of the other one). The person can put it back; the start then asks.
        /// </summary>
        internal int AddBrought(IEnumerable<string> files)
        {
            int before = ImportFiles.Count;
            foreach (var f in files) if (!ImportFiles.Contains(f)) ImportFiles.Add(f);
            if (ImportFiles.Count == before) return 0;
            if (CollectFromThisStation)
            {
                if (IntakeFromThisStation) IntakeFolder = "";   // a folder chosen before this station does not come back with these files
                CollectFromThisStation = false;
                RunNotice = ("„Colectează de pe această stație” a fost debifată, pentru că ați adăugat probe aduse: altfel rezultatul ar amesteca două calculatoare. Bifați-o din nou numai dacă le vreți pe amândouă în același caz. " + OtherStationMarkingNote()).TrimEnd();
            }
            else if (OtherStationMarkingNote() is { Length: > 0 } marking) RunNotice = marking;
            return ImportFiles.Count - before;
        }

        /// <summary>A folder is taken whole, as the assistant takes it (one list, <see cref="IncomingEvidence"/>); what is left out, and what will not be read, is said by name.</summary>
        internal void AddBroughtFolder(string folder)
        {
            var scan = IncomingEvidence.Scan(folder);
            int added = AddBrought(scan.Importable);
            Log += $"Folder adăugat: {LogAnalyzer.Dfir.Language.RoText.Count(added, "fișier nou", "fișiere noi")} în lista de probe. {scan.Summary} "
                 + (scan.Problems.Count == 0 ? "Niciun fișier al folderului nu a fost lăsat deoparte."
                    : $"Lăsate deoparte, pentru că nu s-au putut citi ({scan.Problems.Count}): {string.Join("; ", scan.Problems.Take(10))}{(scan.Problems.Count > 10 ? "; …" : "")}")
                 + Environment.NewLine;
        }

        /// <summary>The question before a start that mixes two computers; replaced in tests.</summary>
        internal Func<string, bool> AskTwoComputers { get; set; } = UnsavedEdits.Ask;

        [RelayCommand]
        private void AddFolder()
        {
            var dlg = new OpenFolderDialog { Title = "Folder cu probe aduse: se iau toate fișierele, și din subfoldere" };
            if (LogAnalyzer.Dfir.Language.FolderMemory.Shared.Get(LogAnalyzer.Dfir.Language.FolderMemory.Evidence) is { } last) dlg.InitialDirectory = last;   // usability 2026-10-16
            if (dlg.ShowDialog() != true) return;
            LogAnalyzer.Dfir.Language.FolderMemory.Shared.Remember(LogAnalyzer.Dfir.Language.FolderMemory.Evidence, dlg.FolderName);
            AddBroughtFolder(dlg.FolderName);
        }

        /// <summary>No brought evidence is chosen any more: the folder of step 1 leaves with its files, or the start would read it again (T14-2).</summary>
        [RelayCommand]
        private void ClearFiles()
        {
            ImportFiles.Clear();
            IntakeFolder = "";
            if (IntakeFromThisStation) return;
            IntakeRestart();
            if (CollectFromThisStation) IntakeFromThisStation = true;   // the only source left
        }

        // ───────── T14-2: the folder chosen in step 1 and the lower form ─────────

        /// <summary>The folder of step 1 whose files are in the list of evidence; null = none, also for a folder that had no files. An emptied list forgets it.</summary>
        private IncomingEvidenceScan? _folderRead;

        /// <summary>A folder is chosen in step 1 and its files are not in the list yet.</summary>
        private bool FolderWaits => IntakeFromFolder && IntakeFolder.Trim().Length > 0 && IntakeFolder != _folderRead?.Folder;

        /// <summary>How many files the start imports; „0” beside a chosen folder that was not read yet looked as if nothing was chosen.</summary>
        public string ImportLine => $"Fișiere de importat: {ImportFiles.Count}" + (FolderWaits ? ". Folderul ales mai sus nu este încă în listă: „Pornește investigația” îl citește întâi." : "");

        private void FolderIsRead(IncomingEvidenceScan scan) { _folderRead = scan.HasAnything ? scan : null; OnPropertyChanged(nameof(ImportLine)); }

        /// <summary>The files of the folder read before leave the list; those added in the form stay.</summary>
        private void TakeOutReadFolder()
        {
            foreach (var f in _folderRead?.Importable ?? []) ImportFiles.Remove(f);
            _folderRead = null;
        }

        /// <summary>
        /// „Pornește investigația” with a folder chosen in step 1 that „Înainte” has not read: its files join the list, in place of those of the folder read before. Null = go on; otherwise why nothing
        /// starts and what to do.
        /// </summary>
        private string? ReadWaitingFolder()
        {
            if (!FolderWaits) return null;
            var scan = IncomingEvidence.Scan(IntakeFolder);
            if (!scan.HasAnything)
                return $"Nu s-a pornit nimic: din folderul ales, „{IntakeFolder}”, nu s-a putut lua nicio probă ("
                     + (!Directory.Exists(IntakeFolder) ? "folderul nu există sau nu poate fi citit" : scan.Problems.Count > 0 ? scan.Problems[0].TrimEnd('.') : "nu conține fișiere")
                     + "). Alegeți alt folder la „De unde vin probele?”; pentru calculatorul acesta, alegeți acolo „Această stație”.";
            TakeOutReadFolder();
            var there = ImportFiles.ToHashSet(StringComparer.Ordinal);
            foreach (var f in scan.Importable) if (there.Add(f)) ImportFiles.Add(f);
            FolderIsRead(scan);
            Log += $"Folder scanat: {scan.Summary}{Environment.NewLine}";
            return null;
        }

        // ───────── WP18 S4: "Primește probe de la o stație", in three steps ─────────

        private readonly LogAnalyzer.Dfir.Flow.GuidedFlow _intake = new("Primește probe de la o stație",
        [
            new LogAnalyzer.Dfir.Flow.FlowStep("folder", "De unde vin probele?", "Alegeți: colectez acum de pe această stație (doar citire) sau folderul (ori suportul) adus de la stația afectată. Nimic nu se copiază încă."),
            new LogAnalyzer.Dfir.Flow.FlowStep("found", "Ce s-a găsit?", "Ce conține folderul, ce lipsește și ce nu este probă. Integritatea se calculează la import."),
            new LogAnalyzer.Dfir.Flow.FlowStep("scope", "Scopul cazului", "De ce, pentru ce perioadă, pe ce sisteme, cine aprobă. Fără scop nu se creează cazul."),
        ]);
        // Step 1 of the wizard (owner decision 2026-10-22, „Simplu” has no other form): the evidence comes from this station (collected now, read-only) or from a folder
        // brought from the affected station. The default is the folder, as before; „this station” maps to the same switch the Expert form has (CollectFromThisStation).
        private bool _intakeFromThisStation;
        public bool IntakeFromThisStation
        {
            get => _intakeFromThisStation;
            set
            {
                if (!SetProperty(ref _intakeFromThisStation, value)) return;
                OnPropertyChanged(nameof(IntakeFromFolder));
                if (value) { TakeOutReadFolder(); if (IntakeScan is not null) IntakeRestart(); }
                CollectFromThisStation = value;   // the box of the lower form follows (T14-2)
                OnPropertyChanged(nameof(ImportLine));
            }
        }
        public bool IntakeFromFolder
        {
            get => !_intakeFromThisStation;
            set => IntakeFromThisStation = !value;
        }
        [ObservableProperty, NotifyPropertyChangedFor(nameof(ImportLine))] private string _intakeFolder = "";
        [ObservableProperty] private IncomingEvidenceScan? _intakeScan;
        [ObservableProperty] private string _intakeError = "";
        public ObservableCollection<IncomingFamily> IntakeFamilies { get; } = new();
        public string IntakeTitle => _intake.Title;
        /// <summary>Evaluation 2026-11-05: the wizard said „Gata” while the analysis was still running.</summary>
        public string IntakeProgress => IsBusy ? "Analiza rulează…" : _intake.ProgressText;
        public int IntakeStepIndex => _intake.StepIndex;
        public string IntakeStepTitle => _intake.Current.Title;
        public string IntakeQuestion => _intake.Current.Question;
        public bool IntakeCanGoBack => _intake.CanGoBack;
        public bool IntakeStopped => _intake.Stopped;
        public string IntakeNextText => _intake.IsLastStep ? "Pornește analiza" : "Înainte";

        private void RaiseIntake()
        {
            foreach (var n in new[] { nameof(IntakeProgress), nameof(IntakeStepIndex), nameof(IntakeStepTitle), nameof(IntakeQuestion), nameof(IntakeCanGoBack), nameof(IntakeStopped), nameof(IntakeNextText) })
                OnPropertyChanged(n);
            IntakeError = _intake.LastError;
        }

        private string? ValidateIntakeStep() => _intake.StepIndex switch
        {
            0 => IntakeFromThisStation ? null : string.IsNullOrWhiteSpace(IntakeFolder) || !Directory.Exists(IntakeFolder) ? "Alegeți folderul cu probele aduse de la stație." : null,
            1 => IntakeScan is { HasAnything: true } ? null : "Folderul nu conține probe pe care aplicația să le poată importa; alegeți alt folder.",
            _ => ScopeProblems() is { Count: > 0 } m ? "Scopul cazului este incomplet; câmpuri lipsă: " + string.Join(", ", m.Select(ScopeFieldRo)) : null,
        };

        /// <summary>The field names of <see cref="CaseScope.MissingFields"/> in Romanian: in „Simplu” the wizard is the only form, and its message must not be in English.</summary>
        internal static string ScopeFieldRo(string field) => field switch
        {
            "purpose" => "scopul",
            "period.from" => "perioada de la",
            "period.to" => "perioada până la",
            "period (to precedes from)" => "perioada (data de sfârșit e înaintea celei de început)",
            "systems in scope" => "sistemele în scop",
            "approver" => "aprobatorul",
            "legal basis" => "motivul",
            "system category (network)" => "categoria sistemului (rețea)",
            "system category (classified/unclassified)" => "nivelul de clasificare",
            _ => field,
        };

        /// <summary>
        /// „Alege folderul…”: usability 2026-10-16 — the dialog starts in the folder used last time and, once a folder is chosen on the first step, the scan runs at
        /// once (no extra „Înainte”).
        /// </summary>
        [RelayCommand]
        private async Task IntakePickFolder()
        {
            var dlg = new OpenFolderDialog { Title = "Folderul (sau suportul) cu probele aduse de la stația afectată" };
            if (LogAnalyzer.Dfir.Language.FolderMemory.Shared.Get(LogAnalyzer.Dfir.Language.FolderMemory.Evidence) is { } last) dlg.InitialDirectory = last;
            if (dlg.ShowDialog() != true) return;
            IntakeFromFolder = true;
            IntakeFolder = dlg.FolderName;
            LogAnalyzer.Dfir.Language.FolderMemory.Shared.Remember(LogAnalyzer.Dfir.Language.FolderMemory.Evidence, dlg.FolderName);
            if (_intake.StepIndex == 0 && !_intake.Completed) await IntakeNext();
        }

        [RelayCommand]
        private async Task IntakeNext()
        {
            if (_intake.Completed) { _intake.Restart(); RaiseIntake(); return; }
            // This station: its scope first, at the start; the later scope step is then already filled. Evidence from another station never opens the window of this one (lab T3, B11):
            // its scope is asked at the scope step.
            string? copied = null;
            if (_intake.StepIndex == 0 && IntakeFromThisStation) { CollectFromThisStation = true; AskScopeAtStart(); copied = _stationScopeSentence?.Replace("Nu s-a pornit nimic: verificați", "Verificați").Replace(" și apăsați din nou", " la pasul „Scopul cazului”"); }
            // before the start: the station's scope may have been changed meanwhile (control page), or fields are still empty
            else if (_intake.IsLastStep && !_intake.Completed && CollectFromThisStation && LogAnalyzer.UI.Services.LiveCase.ScopeConfirmedThisSession && CopyStationScope() is { } say) { IntakeError = say; return; }
            var error = ValidateIntakeStep();
            if (error is not null) { IntakeError = error; return; }
            bool wasLast = _intake.IsLastStep;
            if (_intake.StepIndex == 0 && IntakeFromThisStation)
            {
                // this station: nothing to scan or import; the „what was found” step only exists for a folder, so it is skipped
                IntakeScan = null; IntakeFamilies.Clear(); ImportFiles.Clear();
                Log += "Probele se colectează acum de pe această stație (doar citire)." + Environment.NewLine;
                _intake.Next(); _intake.Next();
                RaiseIntake();
                if (copied is not null) IntakeError = copied;
                return;
            }
            if (_intake.StepIndex == 0)
            {
                IntakeScan = IncomingEvidence.Scan(IntakeFolder);
                IntakeFamilies.Clear(); foreach (var fam in IntakeScan.Families) IntakeFamilies.Add(fam);
                ImportFiles.Clear(); foreach (var f in IntakeScan.Importable) ImportFiles.Add(f);
                FolderIsRead(IntakeScan);
                CollectFromThisStation = false;
                ProposeScopeMarking();
                Log += $"Folder scanat: {IntakeScan.Summary}{Environment.NewLine}";
            }
            _intake.Next();
            RaiseIntake();
            if (!wasLast && _intake.IsLastStep && OtherStationMarkingNote() is { Length: > 0 } marking) IntakeError = marking;
            if (wasLast && _intake.Completed) await Run();
        }

        [RelayCommand] private void IntakeBack() { _intake.Back(); if (IntakeScan is null && _intake.StepIndex == 1) _intake.Back(); RaiseIntake(); }
        [RelayCommand] private void IntakeStop() { _intake.Stop(); RaiseIntake(); Log += "Primirea probelor a fost oprită; ce ați ales rămâne." + Environment.NewLine; }
        [RelayCommand] private void IntakeRestart() { _intake.Restart(); IntakeScan = null; IntakeFamilies.Clear(); RaiseIntake(); }

        /// <summary>A start that was refused is said where the person looks, not only in the log box.</summary>
        private void NotStarted(string why) { RunNotice = why; Log += why + Environment.NewLine; }

        [RelayCommand]
        private async Task Run()
        {
            if (!LogAnalyzer.Core.Services.LicenseGate.Require(LogAnalyzer.Core.Services.LicenseFeatures.CaseLocal, out var licenseRefusal)) { NotStarted(licenseRefusal); return; }   // collection / import / analysis write the case
            if (IsBusy) { NotStarted("O analiză rulează deja; așteptați să se încheie sau opriți-o."); return; }   // review 2026-11-08, P7
            if (ReadWaitingFolder() is { } notRead) { FormOpen = true; NotStarted(notRead); return; }
            if (!CollectFromThisStation && ImportFiles.Count == 0) { NotStarted("Alegeți colectarea de pe această stație sau adăugați probe de importat."); return; }
            if (StationScopeNeedsASecondLook())
            {
                FormOpen = true;
                NotStarted(_stationScopeSentence!);
                if (_result is null) OperationStatus = "nepornit: verificați scopul din formular și porniți din nou";
                if (LogAnalyzer.UI.Services.CollectAllState.Instance.IsRunning) LogAnalyzer.UI.Services.CollectAllState.Instance.Status = "Colectarea nu a produs date: " + RunNotice;
                return;
            }
            var scope = BuildScope();
            var missingScope = ScopeProblems();
            if (missingScope.Count > 0)
            {
                // tester T1-4: the refusal was one line with English field names in a small log box, and the case shown before stayed as if it were the result
                RunNotice = InvestigationCasePage.NoScopeNotice(missingScope.Select(ScopeFieldRo), HasResult ? _result?.Case.Info.Name : null, CollectFromThisStation);
                Log += RunNotice + Environment.NewLine;
                FormOpen = true;   // the form in place of the card „Rezultatul cazului …”
                if (_result is null) OperationStatus = "nepornit: scopul cazului nu este completat";
                // „Colectează tot” with a case open: said here, its own message only covers the screen without a case
                if (LogAnalyzer.UI.Services.CollectAllState.Instance.IsRunning) LogAnalyzer.UI.Services.CollectAllState.Instance.Status = "Colectarea nu a produs date: " + RunNotice;
                return;
            }
            if (CollectFromThisStation && ImportFiles.Count > 0 && !AskTwoComputers(InvestigationCasePage.TwoComputersQuestion(ImportFiles.Count)))
            {
                FormOpen = true;
                NotStarted(InvestigationCasePage.TwoComputersRefused);
                return;
            }
            // the scope of the investigation stays with its case: the case of this station gets its own only from its window (LiveCase.Configure)
            _scopeUsed = (scope, CollectFromThisStation);
            IsBusy = true;
            OperationStatus = LogAnalyzer.Dfir.Analysis.StateLabels.RomanianOperation[OperationState.Running];
            _cts = new CancellationTokenSource();
            Log = "";
            var progress = new Progress<string>(m => { ProgressStep = m; Log += $"{DateTime.Now:HH:mm:ss}  {m}{Environment.NewLine}"; });
            string? startedRoot = null;   // the folder of the case this run created, said if it stops or fails
            var profile = ProfileIndex switch { 0 => CollectionProfile.Quick, 2 => CollectionProfile.FullForensic, _ => CollectionProfile.Standard };
            var files = ImportFiles.ToList();
            var zones = files.Where(_importZones.ContainsKey).ToDictionary(f => f, f => _importZones[f], StringComparer.OrdinalIgnoreCase);
            var carried = files.Where(_importCarried.ContainsKey).ToDictionary(f => f, f => _importCarried[f], StringComparer.OrdinalIgnoreCase);
            bool collect = CollectFromThisStation;
            var name = CaseName;
            var zone = SystemZone.Trim();
            bool pipelineDone = false, announced = false;
            try
            {
                var made = await Task.Run(() =>
                {
                    var casesRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LogAnalyzer", "Cases");
                    var ws = InvestigationPipeline.NewCase(casesRoot, name, scope);
                    startedRoot = ws.Root;
                    if (files.Count > 0)
                    {
                        ((IProgress<string>)progress).Report($"Import {files.Count} fișiere (copii; originalele nu se modifică)");
                        InvestigationPipeline.Import(ws, files, zones, carried);
                    }
                    // B7: a signed media register in the case folder is verified like on the live path; an invalid one is not used and the reason is shown
                    LogAnalyzer.Dfir.Registers.MediaRegister? signedMedia = null;
                    if (LogAnalyzer.UI.Services.MediaRegisterFlows.FromCase(ws.Root) is { } signedInCase)
                    {
                        ((IProgress<string>)progress).Report(signedInCase.Note);
                        ws.Audit(signedInCase.Used ? "register.signed_media_used" : "register.signed_media_refused", signedInCase.Note);
                        if (signedInCase.Used) signedMedia = LogAnalyzer.Dfir.Registers.SignedMediaRegisterCase.ToMediaRegister(signedInCase.Active.Doc!);
                    }
                    return new InvestigationPipeline { ThreatIntel = LogAnalyzer.UI.Services.ThreatIntelFlows.Active() }.Run(ws, profile, collect, progress, _cts.Token, mediaRegister: signedMedia, systemZone: zone);
                });
                pipelineDone = true;
                ShowResult(made);   // the earlier case is still „the one shown” here, so its per-case fields are cleared
                var checkedCase = made.Case;
                var ct = _cts.Token;
                var verdict = (await Task.Run(() => checkedCase.Recheck(ct))).Summary;
                if (!IsShown(checkedCase)) return;   // the verdict belongs to that case only
                IntegrityLine = verdict;
                RefreshWorkflow();   // the closing list was made before this verdict (T13-4)
                OperationStatus = LogAnalyzer.Dfir.Analysis.StateLabels.RomanianOperation[made.State] + " — " + made.StateReason;
                Summary += $" · analiză: {LogAnalyzer.Dfir.Analysis.StateLabels.RomanianOperation[made.State].ToLower(Ro)} (nu verifică constatările)";
                announced = true;
                StateChanged?.Invoke(this, EventArgs.Empty);
                Log += "Gata. Un clic pe o constatare îi arată fișa, sub tabel; dublu clic sau Enter duce la ea. Dublu clic pe un eveniment din „Cronologie” îi arată toate câmpurile." + Environment.NewLine;
            }
            catch (OperationCanceledException) { OperationStatus = LogAnalyzer.Dfir.Analysis.StateLabels.RomanianOperation[OperationState.Cancelled]; Log += "Oprit de operator." + Environment.NewLine; RunNotice = pipelineDone ? "Analiza s-a încheiat, dar ați oprit verificarea de integritate de după ea: rezultatele sunt afișate, reverificarea nu este făcută." : InvestigationCasePage.StoppedNotice(startedRoot, HasResult); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                OperationStatus = LogAnalyzer.Dfir.Analysis.StateLabels.RomanianOperation[OperationState.Failed] + " — " + LogAnalyzer.Dfir.Language.ErrorText.Of(ex);
                Log += "Eroare: " + LogAnalyzer.Dfir.Language.ErrorText.Of(ex) + Environment.NewLine;
                RunNotice = pipelineDone ? "Rezultatele sunt afișate, dar un pas de după analiză nu s-a încheiat: " + LogAnalyzer.Dfir.Language.ErrorText.Of(ex) : InvestigationCasePage.FailedNotice(LogAnalyzer.Dfir.Language.ErrorText.Of(ex), startedRoot, HasResult);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException && !pipelineDone)
            {
                // evaluation 2026-11-05: a defect inside the analysis (ArgumentException from the evidence graph) reached the dispatcher and
                // closed the whole application; the run is what failed, the window is in a known state, so the run is marked failed instead.
                // Only the pipeline call (review: an error after a finished run still takes the fail-closed path of the global handler).
                OperationStatus = LogAnalyzer.Dfir.Analysis.StateLabels.RomanianOperation[OperationState.Failed] + " — eroare internă în analiză";
                Log += $"Eroare internă în analiză ({ex.GetType().Name}): {LogAnalyzer.Dfir.Language.ErrorText.Of(ex)} Cazul, dacă a apucat să fie creat, rămâne pe disc incomplet; rezultatele afișate acum, dacă există, sunt ale cazului anterior; detaliile sunt în jurnalul de pornire." + Environment.NewLine;
                RunNotice = InvestigationCasePage.FailedNotice("eroare neprevăzută în analiză.", startedRoot, HasResult);
                LogAnalyzer.UI.Services.StartupLog.Append(LogAnalyzer.UI.Services.StartupLog.PathIn(null, "startup_debug.log"), $"{DateTime.Now:o}  Investigation run failed: {LogAnalyzer.UI.Services.StartupLog.Redact(ex.ToString())}{Environment.NewLine}");
            }
            finally
            {
                IsBusy = false;
                if (!pipelineDone && LogAnalyzer.UI.Services.CollectAllState.Instance.IsRunning) LogAnalyzer.UI.Services.CollectAllState.Instance.Status = "Colectarea nu a produs date: " + RunNotice;
                // stopped or failed after the result was shown: Home and the advanced pages still have to leave the case shown before
                if (pipelineDone && !announced) StateChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        [RelayCommand]
        private void Cancel() => _cts?.Cancel();

        /// <summary>Fills every collection and summary line of the page from a result: a run that just finished or an existing case that was opened (WP5).</summary>
        private static readonly System.Globalization.CultureInfo Ro = System.Globalization.CultureInfo.GetCultureInfo("ro-RO");

        private void ShowResult(InvestigationResult result, bool opened = false)
        {
            ResetCaseState(result);
            _result = result;
            HasResult = true;
            SelectedFinding = null;
            _evidenceContext = BuildEvidenceContext(result);
            Findings.Clear();
            foreach (var f in InvestigationCasePage.BySeverity(_result.Findings)) Findings.Add(f);
            FillAcquisitionRuns(_result.AcquisitionRuns, _result.AcquisitionRunsError);
            FillCustody(_result.Custody, _result.CustodyError);
            Answer(WorkflowPart.Stage, "");
            ParticipantQuestion = ""; TakingOut = null; IsReopenAsked = false;
            RefreshWorkflow();
            RefreshRuns();
            FillExecutables();
            FillIdentities();
            FillMemoryImages();
            FillRedactionRecords();
            FillCoverageTimeline();
            AirGapFindings.Clear();
            foreach (var f in InvestigationCasePage.BySeverity(_result.Findings.Where(f => f.Category == LogAnalyzer.Dfir.Analysis.Wp14Rules.Category))) AirGapFindings.Add(f);
            SequenceFindings.Clear();
            foreach (var f in _result.Findings.Where(f => f.Category == LogAnalyzer.Dfir.Analysis.SequenceRules.Category)) SequenceFindings.Add(f);
            RefreshPeopleStories();
            SequenceSummary = SequenceFindings.Count == 0
                ? "Secvențe combinate: nicio secvență observată în sursele colectate; asta nu dovedește că nu s-a întâmplat nimic (o sursă necolectată dă „pas neobservat”, nu absență)."
                : $"Secvențe combinate: {SequenceFindings.Count} ({SequenceFindings.Count(a => a.Severity >= Severity.High)} ridicate). Fiecare arată faptele observate, în ordine, și pașii neobservați; nu stabilește scopul.";
            SequenceSteps = string.Join(Environment.NewLine + Environment.NewLine, SequenceFindings.Select(f =>
                $"{f.Title} [{LogAnalyzer.Dfir.Language.RoLabels.Severity(f.Severity).ToLower(Ro)}] — {f.FindingId}{Environment.NewLine}" +
                string.Join(Environment.NewLine, (f.Sequence?.Steps ?? []).Select(st => st.Observed
                    ? $"  {st.Order}. {LogAnalyzer.Dfir.Language.CaseClock.At(st.WhenUtc)} — {st.Name}: {st.Note} [cont: {(st.Account.Length > 0 ? st.Account : "necunoscut în sursă")}; sursa: {TimelineSourceNames.Of(st.Source)}]"
                    : $"  {st.Order}. {st.Name}: {st.Note}")) +
                $"{Environment.NewLine}  Legătură: {f.Sequence?.Link}{Environment.NewLine}  Constatări componente: {string.Join(", ", f.RelatedFindingIds)}"));
            FillUserActivity(_result.UserActivityView());
            RegisterLine = _result.RegisterLine;
            AirGapSummary = AirGapFindings.Count == 0
                ? "Integritate air-gap: nu s-a observat nimic în sursele colectate; asta nu dovedește că nu s-a întâmplat nimic (jurnalele au o istorie limitată; unele canale pot lipsi, vezi „Surse lipsă sau incomplete”)."
                : $"Integritate air-gap: {RoText.CountFem(AirGapFindings.Count, "constatare", "constatări")}, din care grave: {AirGapFindings.Count(a => a.Severity >= Severity.High)}.";
            ResultChanged?.Invoke(this, EventArgs.Empty);
            LogAnalyzer.UI.Services.CollectAllState.Instance.Publish(result, opened);   // G3: one result, reused by every page
            RefreshTimelineNotes();
            FillTimeline();
            FillResultCard(result);
            var chains = _result.Findings.Where(f => f.RuleId == "INCIDENT-CHAIN").ToList();
            Chains = chains.Count == 0 ? "Niciun lanț de incident (constatări grave grupate în timp)." :
                string.Join(Environment.NewLine + Environment.NewLine, chains.Select(c => $"{c.Title} [{LogAnalyzer.Dfir.Language.RoLabels.Severity(c.Severity).ToLower(Ro)}]{Environment.NewLine}" +
                    string.Join(Environment.NewLine, c.Description.Split(" → ").Select(s => "  → " + s))));
            GapsText = InvestigationCasePage.GapsText(_result.Gaps);
            AntiForensics.Clear();
            foreach (var a in _result.AntiForensics.OrderBy(a => a.Result).ThenBy(a => a.Id)) AntiForensics.Add(a);
            AntiForensicsEmpty = AntiForensics.Count > 0 ? "" : _result.AntiForensicsNotKept.Length > 0 ? _result.AntiForensicsNotKept
                : "Nicio verificare privind ascunderea urmelor nu a fost făcută în această analiză.";
            PolicyTimelineLines.Clear();
            if (_result.PolicyTimeline is { } policyTimeline) foreach (var pl in LogAnalyzer.Dfir.Analysis.PolicyTimelineReport.Lines(policyTimeline)) PolicyTimelineLines.Add(pl);
            PolicyTimelineSummary = _result.PolicyTimelineLine;
            FillGraphEntities();
            GraphStatus = _result.Graph is { } gr ? $"Graf: {RoText.CountFem(gr.Entities.Count, "entitate", "entități")}, {RoText.CountFem(gr.Relationships.Count, "legătură", "legături")}." : NoGraph;
            Summary = $"{_result.Timeline.Count.ToString("N0", Ro)} evenimente · {_result.Findings.Count(f => f.Severity == Severity.Critical)} critice · " +
                      $"{_result.Findings.Count(f => f.Severity == Severity.High)} ridicate · {_result.Findings.Count} constatări · {ReadingNotes.Missing(_result.Gaps).Count} goluri · caz {_result.Case.Info.CaseId}";
        }

        /// <summary>Fills the "Activitatea utilizatorului" tab from the user-activity view of a result (internal for the tests); null = nothing analysed yet.</summary>
        internal void FillUserActivity(LogAnalyzer.Dfir.Analysis.UserActivityReport? report)
        {
            UserActivity.Clear();
            if (report is null) { UserActivitySummary = "Activitatea utilizatorului: nedefinită (nicio analiză încă)."; return; }
            foreach (var i in report.Items.Take(MaxUserActivityRows)) UserActivity.Add(i);
            UserActivitySummary = report.Summary + (report.Total > MaxUserActivityRows ? $" Se listează primele {MaxUserActivityRows.ToString("N0", Ro)}; restul sunt în cronologie." : "");
        }

        private void FillTimeline()
        {
            Timeline.Clear();
            if (_result is null) return;
            // master plan 6.9: one filter for the page and the saved views (text, source, interval, bookmarks); an unreadable date keeps the text filter only
            if (_suppressFill) return;
            var spec = CurrentSpec(strict: false)!;
            foreach (var e in LogAnalyzer.Dfir.Case.TimelineNotebook.Apply(_result.Timeline, spec, Views.BookmarkMarkConverter.Marked).Take(20000)) Timeline.Add(e);
            TimelineEmpty = Timeline.Count > 0 ? "" : _result.Timeline.Count == 0 ? "Niciun eveniment în cronologia acestui caz." : "Niciun eveniment nu trece filtrul ales.";
        }

        [RelayCommand]
        private void ExportPdf()
        {
            if (!LogAnalyzer.Core.Services.LicenseGate.Require(LogAnalyzer.Core.Services.LicenseFeatures.ReportPv, out var licenseRefusal)) { ReportStatus = licenseRefusal; return; }
            if (_result is null)
            {
                // usability 2026-10-16: said on the page, without an extra window to close (it is not an authority or irreversible action)
                Summary = "Ca să faceți raportul de incident, analizați întâi probele: alegeți mai jos de unde vin probele, apoi apăsați „Înainte” până la „Pornește analiza”.";
                ReportStatus = Summary;
                return;
            }
            var dlg = new SaveFileDialog { FileName = $"Raport_{_result.Case.Info.CaseId}{LogAnalyzer.Dfir.Reporting.ReportAudiences.FileSuffix((LogAnalyzer.Dfir.Reporting.ReportAudience)Math.Clamp(ReportAudienceIndex, 0, ReportAudienceLabels.Length - 1))}_{DateTime.Now:yyyyMMdd_HHmm}.pdf", Filter = "PDF (*.pdf)|*.pdf", InitialDirectory = _result.Case.Root };
            if (dlg.ShowDialog() != true) return;
            var audience = (LogAnalyzer.Dfir.Reporting.ReportAudience)Math.Clamp(ReportAudienceIndex, 0, ReportAudienceLabels.Length - 1);
            // F2: Write re-verifies every evidence hash first and prints the result on page 1; F3: the PDF is then signed when a key is configured.
            var result = _result;
            if (LogAnalyzer.UI.Services.ExportAudit.Run(result.Case.Info.CaseId, "pdf", result.Findings.Count, dlg.FileName,
                    () => InvestigationReportPdf.Write(result, dlg.FileName, LogAnalyzer.Dfir.Auth.OperatorIdentity.WhoNamed, audience: audience)) is { } refused)
            {
                ReportStatus = refused;
                System.Windows.MessageBox.Show(refused, "Export refuzat", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
                return;
            }
            _result.Case.Audit("report.pdf", $"{dlg.FileName} · {LogAnalyzer.Dfir.Reporting.ReportAudiences.Label(audience)}");
            ReportStatus = SignReport(dlg.FileName, _result.Case);
            IntegrityLine = _result.Case.LastRecheck?.Summary ?? IntegrityLine;
            RefreshWorkflow();   // the report re-checked the evidence: the closing list says the same verdict (T13-4)
            if (LogAnalyzer.UI.Services.ShellOpen.OpenDocument(dlg.FileName, /* UNC: just chosen in the dialog */ allowUnc: true) is { } notOpened) ReportStatus += " " + notOpened;
        }

        [RelayCommand]
        private void GenerateRemotePackage()
        {
            if (!LogAnalyzer.Core.Services.LicenseGate.Require(LogAnalyzer.Core.Services.LicenseFeatures.CaseLocal, out var licenseRefusal)) { Log = licenseRefusal; return; }
            try
            {
                var ws = LogAnalyzer.UI.Services.LiveCase.GetConfirmed();
                if (ws is null) { RemoteStatus = LogAnalyzer.UI.Services.LiveCase.ScopeRequiredMessage; return; }
                using var id = System.Security.Principal.WindowsIdentity.GetCurrent();
                var includeHives = RemoteIncludeUserHives;
                var includeHistory = RemoteIncludePersonalHistory;
                var (req, sha) = RemoteCollection.Authorize(ws, RemoteHost, LogAnalyzer.Dfir.Auth.OperatorIdentity.WhoDomainQualified, RemoteJustification,
                    RemoteWithPersonalHistory(RemoteArtifactList(includeHives), includeHistory), windowsAccount: id.Name);
                EndRemoteRequest();
                var dlg = new SaveFileDialog { FileName = $"Colectare_{req.TargetHost}.ps1", Filter = "PowerShell (*.ps1)|*.ps1" };
                if (dlg.ShowDialog() != true) { RemoteStatus = $"Cererea {req.RequestId} a fost autorizată, dar pachetul nu a fost salvat."; return; }
                File.WriteAllText(dlg.FileName, RemoteCollection.PackageScript(req, sha), new System.Text.UTF8Encoding(true));
                _remotePackageHost = req.TargetHost;
                RemoteSteps = RemotePackageSteps(dlg.FileName, req.TargetHost, ws.Info.Scope.SystemsInScope);
                RemoteStatus = RemoteGeneratedStatus(req.RequestId, req.TargetHost, Path.GetFileName(dlg.FileName), includeHives, includeHistory) + LiveCaseIntegrity();
            }
            catch (ArgumentException ex) { RemoteStatus = "Oprit: " + LogAnalyzer.Dfir.Language.ErrorText.Of(ex); }
        }

        [RelayCommand]
        private void ImportRemotePackage()
        {
            if (!LogAnalyzer.Core.Services.LicenseGate.Require(LogAnalyzer.Core.Services.LicenseFeatures.CaseLocal, out var licenseRefusal)) { Log = licenseRefusal; return; }
            var dlg = new OpenFolderDialog { Title = "Folderul pachetului colectat (conține manifest.json)" };
            if (dlg.ShowDialog() != true) return;
            if (WrongPackageFolder(dlg.FolderName, _remotePackageHost) is { } wrong) { RemoteStatus = wrong; return; }
            var ws = LogAnalyzer.UI.Services.LiveCase.GetConfirmed();
            if (ws is null) { RemoteStatus = LogAnalyzer.UI.Services.LiveCase.ScopeRequiredMessage; return; }
            var check = RemoteCollection.Verify(ws, dlg.FolderName);
            if (!check.Ok) { RemoteStatus = "Pachetul NU a fost importat: " + string.Join("; ", check.Problems) + LiveCaseIntegrity(); return; }
            var items = RemoteCollection.Import(ws, check);
            if (check.Manifest!.Host.Equals(_remotePackageHost, StringComparison.OrdinalIgnoreCase)) { RemoteSteps = ""; _remotePackageHost = ""; }
            // the station zone each file got at import (the target's, from the manifest) travels with it into the case of the run
            foreach (var i in items.Skip(1)) { var f = ws.FullPath(i.StoredPath); _importZones[f] = i.Timezone; _importCarried[f] = (i.SourceType, i.Notes); }
            AddBrought(items.Skip(1).Select(i => ws.FullPath(i.StoredPath)).ToList());
            var failed = check.Manifest!.Steps.Where(s => s.Status is not ("ok" or "absent")).Select(s => $"{s.Artifact} ({s.Error})").ToList();
            // a log that does not exist on the target (Sysmon not installed) is said as such, not as a failed step (lab SRV01 2026-11-07)
            var absent = check.Manifest.Steps.Where(s => s.Status == "absent").Select(s => s.Artifact.StartsWith("evtx:", StringComparison.Ordinal) ? s.Artifact[5..] : s.Artifact).ToList();
            RemoteStatus = $"Importat: {items.Count - 1} fișiere de pe {check.Manifest.Host}, fiecare cu SHA-256 egal cu cel calculat pe țintă; adăugate la lista de probe." +
                           (failed.Count > 0 ? " Pași eșuați pe țintă: " + string.Join("; ", failed) : "") +
                           (absent.Count > 0 ? " Jurnale care nu există pe țintă (componenta nu e instalată): " + string.Join("; ", absent) + "." : "") + LiveCaseIntegrity();
        }

        /// <summary>The integrity of the station's LIVE case, where a remote request and its package are recorded; said as that case's, never in the page's integrity line.</summary>
        private static string LiveCaseIntegrity() => LogAnalyzer.UI.Services.LiveCase.IntegrityLine is { Length: > 0 } line ? " Cazul LIVE al stației — " + line : "";

        /// <summary>Text shown at case close (owner decision 30): the final chain heads to record in the custody register.</summary>
        [ObservableProperty] private string _closureText = "";

        /// <summary>
        /// "Amprente pentru registrul de custodie": audits the reading (never a closure) and shows the head hashes of the custody and audit chains; the operator copies them out of the case. In a closed
        /// case it shows the codes of the closing again, read from the logs, and writes nothing in the case (tester T13-3: they were seen once).
        /// </summary>
        [RelayCommand]
        private void CloseCase()
        {
            if (!LogAnalyzer.Core.Services.LicenseGate.Require(LogAnalyzer.Core.Services.LicenseFeatures.CaseLocal, out var licenseRefusal)) { ClosureText = licenseRefusal; return; }
            if (_result is null) { ClosureText = "Rulați întâi o investigație sau deschideți un caz: amprentele sunt ale cazului deschis."; return; }
            string prints;
            if (IsReadOnlyCase)
            {
                (string? Text, string Reason) closing;
                try { closing = new LogAnalyzer.Dfir.Case.CaseWorkflow(_result.Case).ClosingPrints(); }
                catch (Exception ex) when (IsFileProblem(ex)) { closing = (null, "jurnalele cazului nu pot fi citite: " + LogAnalyzer.Dfir.Language.ErrorText.Of(ex)); }
                if (closing.Text is null)
                {
                    ClosureText = $"Cazul este deschis doar pentru citire, deci amprente noi nu se iau: luarea lor se scrie în caz. Codurile închiderii nu se pot arăta: {closing.Reason}.";
                    return;
                }
                prints = closing.Text;
            }
            else prints = LogAnalyzer.Dfir.Case.CaseClosure.RegisterPrints(_result.Case, LogAnalyzer.Dfir.Auth.OperatorIdentity.WhoNamed).RegisterText;   // who works in the application, not the account of Windows (T10-14)
            ClosureText = prints;
            try
            {
                if (LogAnalyzer.UI.Services.ExportAudit.Clipboard(_result.Case.Info.CaseId, "closure_register", prints) is { } refused) ClosureText += Environment.NewLine + refused;
                else ClosureText += Environment.NewLine + "(Copiat în clipboard.)";
            }
            catch (System.Runtime.InteropServices.COMException) { /* clipboard busy: the text stays on screen */ }
        }

        [RelayCommand]
        private void OpenCase()
        {
            if (_result is not null && LogAnalyzer.UI.Services.ShellOpen.OpenFolder(_result.Case.Root) is { } notOpened) Log += notOpened + Environment.NewLine;
        }
    }
}
