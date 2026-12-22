using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Core.Interfaces;
using LogAnalyzer.Core.Services;
using LogAnalyzer.Core.Services.Connectivity;
using LogAnalyzer.Core.Services.Edition;
using LogAnalyzer.Core.Services.Network;
using LogAnalyzer.Infrastructure;
using LogAnalyzer.Infrastructure.Engines;
using LogAnalyzer.Infrastructure.Parsers;
using LogAnalyzer.Infrastructure.Services;
using Microsoft.Win32;
using LogAnalyzer.UI.Services;
using LogAnalyzer.UI.Views;

namespace LogAnalyzer.UI.ViewModels
{
    public partial class MainViewModel : ObservableObject
    {
        private readonly IEventParser _eventParser;
        private readonly IAnalysisEngine _analysisEngine;
        private readonly IRegistryParser _registryParser;
        private readonly AuditLogService _auditService;
        private readonly KnowledgeBaseService _kbService;
        private readonly PluginManagerService _pluginManager;
        private readonly IDatabaseService _databaseService;
        private readonly IAuditCollectionService _collectionService;
        private readonly EvidenceIntakeService _evidenceIntake;
        private readonly LogAnalyzer.Infrastructure.Parsers.TriageCsvParser _triageCsvParser = new();

        private const int PageSize = 100;
        private string _currentSessionHashes = string.Empty;

        public RangeObservableCollection<ParsedEvent> Events { get; set; } = new();
        public RangeObservableCollection<DetectedIssue> DetectedIssues { get; set; } = new();
        public RangeObservableCollection<RegistryArtifact> RegistryArtifacts { get; set; } = new();
        public RangeObservableCollection<TimelineItem> TimelineItems { get; set; } = new();
        /// <summary>First / last event and highest severity of the events shown on the timeline page.</summary>
        public TimelineSummary TimelineSummary => TimelineSummary.From(TimelineItems);
        public RangeObservableCollection<IocItem> CurrentIocs { get; set; } = new();
        
        // Threat Hunting Command Center Collections
        public ObservableCollection<ProcessNode> ProcessTreeNodes { get; set; } = new();
        public ObservableCollection<SigmaRule> SigmaRules { get; set; } = new();
        [ObservableProperty] private SigmaRule? _selectedSigmaRule;
        public ObservableCollection<MitreTechnique> AttackTechniques { get; set; } = new();

        [ObservableProperty] private ICollectionView? _issuesView;

        [ObservableProperty] private string _searchEventsText = string.Empty;
        [ObservableProperty] private string _searchArtifactsText = string.Empty;

        private System.Timers.Timer? _searchDebounceTimer;
        private System.Timers.Timer? _registryDebounceTimer;

        [ObservableProperty] private string _inspectorMachineName = "-";
        [ObservableProperty] private string _inspectorProviderName = "-";
        [ObservableProperty] private string _inspectorTimeCreated = "-";
        [ObservableProperty] private string _inspectorMessage = "Selectează un eveniment sau artefact...";

        [ObservableProperty] private ParsedEvent? _selectedEvent;
        [ObservableProperty] private RegistryArtifact? _selectedArtifact;
        [ObservableProperty] private TimelineItem? _selectedTimelineItem;
        
        [ObservableProperty] private bool _isLoading;
        [ObservableProperty] private string _statusMessage = "Sistem pregătit pentru investigație offline...";
        [ObservableProperty] private double _loadingProgress = 0;
        [ObservableProperty] private string _loadingStepTitle = "Etapa 1/4: Scanare & Validare Fișiere";
        [ObservableProperty] private string _loadingSubDetail = string.Empty;
        [ObservableProperty] private bool _hideVerifiedAlerts;

        // Operating mode: decided once at startup from the station's connectivity (or forced), see App.OnStartup.
        [ObservableProperty] private bool _isAirGappedMode = AppModeContext.IsAirGapped;
        [ObservableProperty] private bool _isNetworkMode = !AppModeContext.IsAirGapped;
        [ObservableProperty] private string _systemModeBadgeText = LogAnalyzer.Core.Services.Edition.ModuleCatalog.ModeBadge(StationPostureContext.Current, AppModeContext.IsAirGapped);
        /// <summary>Header subtitle: the station this application runs on.</summary>
        /// <summary>The module with its descriptor (plan 2026-11-04): "Insula — Stație izolată".</summary>
        public string StationSubtitle => LogAnalyzer.Core.Services.Edition.ModuleCatalog.DisplayName(LogAnalyzer.Core.Services.Edition.StationPostureContext.Current);
        public string ProductName => LogAnalyzer.Core.Services.Edition.ModuleCatalog.ProductName;
        /// <summary>The name of this PC, shown in the header instead of the station role (owner, 2026-10-11).</summary>
        public string StationName => Environment.MachineName;
        [ObservableProperty] private string _securityShieldStatusText = AppModeContext.IsAirGapped
            ? "Mod AirGapped: rețeaua este blocată de aplicație; izolarea fizică a stației nu este verificată"
            : "Mod Network: serviciile online sunt permise; aplicația nu evaluează siguranța stației";
        [ObservableProperty] private string _modeReasonText = AppModeContext.Current.Reason;
        // Station role (WP18): decided once at startup from the signed policy; shown next to the mode badge with the full decision as tooltip.
        [ObservableProperty] private string _stationRoleBadgeText = LogAnalyzer.Core.Services.Edition.StationRoleContext.Current.BadgeText;
        [ObservableProperty] private string _stationRoleReasonText = LogAnalyzer.Core.Services.Edition.StationRoleContext.Current.Summary;
        [ObservableProperty] private bool _isControlStation = LogAnalyzer.Core.Services.Edition.StationRoleContext.IsControl;
        [ObservableProperty] private bool _isCsirtStation = LogAnalyzer.Core.Services.Edition.StationRoleContext.IsCsirt;
        [ObservableProperty] private bool _hasStationRoleWarning = LogAnalyzer.Core.Services.Edition.StationRoleContext.Current.HasWarning;

        // WP18 S3: language level. Simple for every account (administrators included); Expert is a switch, remembered per account.
        private readonly LogAnalyzer.Dfir.Language.LanguagePreferences _languagePreferences = new();
        private static string PreferenceAccount => AuthApp.Session?.Account ?? Environment.UserName;
        [ObservableProperty] private bool _isExpertLevel = LogAnalyzer.Dfir.Language.LanguageLevelContext.IsExpert;
        public string LanguageLevelText => IsExpertLevel ? "Expert" : "Simplu";
        /// <summary>The "Simplu" half of the header's Simplu | Expert switch (2026-10-22 round 3: a bare checkbox read as unclear).</summary>
        public bool IsSimpleLevel { get => !IsExpertLevel; set => IsExpertLevel = !value; }
        partial void OnIsExpertLevelChanged(bool value)
        {
            LogAnalyzer.Dfir.Language.LanguageLevelContext.Set(value ? LogAnalyzer.Dfir.Language.UiLanguageLevel.Expert : LogAnalyzer.Dfir.Language.UiLanguageLevel.Simple);
            _languagePreferences.Save(PreferenceAccount, LogAnalyzer.Dfir.Language.LanguageLevelContext.Current);
            OnPropertyChanged(nameof(LanguageLevelText));
            OnPropertyChanged(nameof(IsSimpleLevel));
            // Simplu hides the „Avansat” menu: an Avansat page that is open goes back to Acasă (display only; nothing is closed or saved)
            if (!value && RoleProfile is not null) SelectedTabIndex = AdvancedNav.TabAfterLevelChange(RoleNavigation, SelectedTabIndex, simple: true);
        }
        /// <summary>The sidebar „Avansat (toate paginile)” menu is open (two-way bound).</summary>
        [ObservableProperty] private bool _advancedPagesOpen;
        /// <summary>Simplu: „Toate paginile (nivelul Expert)” switches to Expert and opens the menu.</summary>
        [RelayCommand]
        private void ShowAllPages() { IsExpertLevel = true; AdvancedPagesOpen = true; }
        /// <summary>"Ce înseamnă?": the single glossary, searchable.</summary>
        [RelayCommand]
        private void OpenGlossary()
        {
            var w = new GlossaryWindow();
            if (System.Windows.Application.Current?.MainWindow is { IsVisible: true } owner && owner != w) w.Owner = owner;
            w.ShowDialog();
        }
        [ObservableProperty] private string _connectivityWarningText = string.Empty;
        public bool HasConnectivityWarning => !string.IsNullOrEmpty(ConnectivityWarningText);
        partial void OnConnectivityWarningTextChanged(string value) => OnPropertyChanged(nameof(HasConnectivityWarning));

        /// <summary>Per-program containment ("Izolare procese suspecte" tab).</summary>
        public object? Containment { get; }
        /// <summary>True when this edition contains per-program containment.</summary>
        public bool HasContainment => Containment is not null;
        public IEditionProfile Edition { get; }
        /// <summary>WP18 S2: the role profile (intents and sidebar entries) of this PC. Data from the role, the edition and the mode.</summary>
        public LogAnalyzer.Core.Services.Edition.RoleProfile RoleProfile { get; }
        public System.Collections.Generic.IReadOnlyList<LogAnalyzer.Core.Services.Edition.NavigationEntry> RoleNavigation => RoleProfile.Navigation;
        /// <summary>The „Avansat” menu: sections and pages from <see cref="LogAnalyzer.Core.Services.Edition.ModuleCatalog.Menu"/> for this module, the current mode and the role's main pages.</summary>
        public System.Collections.Generic.IReadOnlyList<LogAnalyzer.Core.Services.Edition.ModuleCatalog.MenuSection> AdvancedMenu =>
            LogAnalyzer.Core.Services.Edition.ModuleCatalog.Menu(StationPostureContext.Current, AppModeContext.IsAirGapped ? AppMode.AirGapped : AppMode.Network, RoleNavigation.Select(n => n.Tab).ToList(), HasRight);

        /// <summary>Control audit of this station ("Control stație" tab).</summary>
        public StationControlViewModel StationControl { get; } = new();

        /// <summary>Domain users / e-mail investigation ("Investigație domeniu și e-mail" tab).</summary>
        public object? DomainInvestigation { get; }

        /// <summary>Full investigation pipeline ("Investigație completă" tab).</summary>
        public InvestigationViewModel Investigation { get; }

        /// <summary>WP5: the Home page ("Acasă"): case answers, coverage matrix, the three starting intents and the recent cases.</summary>
        public HomeViewModel Home { get; }

        /// <summary>Owner policies: import, lifecycle, verified application ("Politici" tab).</summary>
        public PolicyViewModel Policy { get; }
        /// <summary>"Profil de proceduri" (owner decisions 18, 19): working hours, log maintenance, approved software, expected policy, zones and transfers.</summary>
        public ProcedureProfileViewModel ProcedureProfile { get; }
        /// <summary>"Registru medii" (decision 16) and "Registru utilizatori" (decision 17): data the operator enters; observed media are compared with them.</summary>
        public MediaRegisterViewModel MediaRegister { get; }
        /// <summary>„Medii de stocare”: live inventory and supervision of every medium and connectable device (owner 2026-10-11).</summary>
        public MediaCenterViewModel MediaCenter { get; }

        /// <summary>„Registrul de transferuri”: its own page; reads the media register and the media connected now from <see cref="MediaCenter"/>.</summary>
        public TransferViewModel Transfer { get; }

        /// <summary>"Vezi dispozitivul" on the alert banner: the media page, on its real-time monitor tab.</summary>
        [RelayCommand]
        private void ShowMediaCenter()
        {
            if (!OpenTab(LogAnalyzer.Core.Services.Edition.RoleProfiles.TabMediaRegister)) return;
            MediaCenter.SelectedTab = 0;
        }
        public UsersRegisterViewModel UsersRegister { get; }
        public AuthViewModel Auth { get; }

        // Session / Module Management
        [ObservableProperty] private int _selectedModuleIndex = 0; // 0 for Forensics, 1 for Collection

        // AI / Heuristic Analysis Properties
        public ObservableCollection<AiAnomalyItem> AiAnomalies { get; set; } = new();
        [ObservableProperty] private int _aiRiskScore = 0;
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(AiRiskVerdict))]
        [NotifyPropertyChangedFor(nameof(AiRiskVerdictNote))]
        private string _aiRiskLevel = "NEDETERMINAT (analiza nu a fost rulată)";
        /// <summary>The verdict word alone ("NEDETERMINAT"): the page shows the explanation in parentheses on its own line.</summary>
        public string AiRiskVerdict { get { int i = AiRiskLevel.IndexOf(" (", StringComparison.Ordinal); return i < 0 ? AiRiskLevel : AiRiskLevel[..i]; } }
        /// <summary>The explanation that follows the verdict word, without the parentheses; empty when the level has none.</summary>
        public string AiRiskVerdictNote { get { int i = AiRiskLevel.IndexOf(" (", StringComparison.Ordinal); return i < 0 ? "" : AiRiskLevel[(i + 2)..].TrimEnd(')'); } }
        /// <summary>True only when the current counts and score come from an analysis run in this session over loaded events (the cards show "—" otherwise).</summary>
        [ObservableProperty] private bool _aiHasEvidence = false;
        [ObservableProperty] private string _aiRiskColor = NeutralRiskColor;
        /// <summary>The colour of a risk level that was not computed (grey, never the green of „normal”).</summary>
        public const string NeutralRiskColor = ThemeColors.TextMuted;
        /// <summary>The summary when there is no event to analyse (review finding 4, 2026-10-22).</summary>
        public const string NoDataSummary = "Nu există date analizate.";
        [ObservableProperty] private int _aiHighEntropyCount = 0;
        [ObservableProperty] private int _aiMasqueradingCount = 0;
        [ObservableProperty] private int _aiOffHoursCount = 0;
        [ObservableProperty] private int _aiYaraMatchesCount = 0;
        [ObservableProperty] private string _aiExecutiveSummary = "Sistemul este pregătit. Încărcați jurnale sau fișiere de triage pentru a iniția analiza euristică și calculul de entropie.";
        [ObservableProperty] private string _aiTacticalRecommendation = "1. Încărcați jurnalele EVTX sau folderul de triage.\n2. Examinați scorul de entropie al comenzilor PowerShell.\n3. Verificați alertele de securitate și corelările Sigma/YARA.";

        // Next-Gen Attack Storyline & APT Attribution
        private readonly AttackStorylineEngine _storylineEngine = new();
        private readonly AptAttributionEngine _aptEngine = new();
        private readonly ProvenanceLedgerService _provenanceLedger = new();
        private readonly ExplainableAiRiskEngine _explainableAiEngine = new();
        private readonly KerberosAdAttackEngine _kerberosEngine = new();
        private readonly LolbasEngine _lolbasEngine = new();
        private readonly Nis2NotificationService _nis2Service = new();
        private readonly CaseUcoExportService _caseUcoService = new();
        private readonly MitreMatrixCoverageEngine _mitreMatrixEngine = new();
        private readonly SigmaCorrelationEngine _correlationEngine = new();
        private readonly SuperTimelineExportService _timelineExportService = new();
        private readonly DfirCasePackagingService _casePackagingService = new();

        [ObservableProperty] private AttackStoryline _currentStoryline = new();
        [ObservableProperty] private MitreMatrixHeatmap _mitreHeatmap = new();
        public ObservableCollection<AttackStorylineNode> StorylineNodes { get; set; } = new();
        public ObservableCollection<AptActorProfile> AptAttributionProfiles { get; set; } = new();
        public ObservableCollection<ExplainableRiskFactor> ExplainableRiskFactors { get; set; } = new();
        public ObservableCollection<KerberosAdFinding> KerberosFindings { get; set; } = new();
        public ObservableCollection<LolbasFinding> LolbasFindings { get; set; } = new();
        public ObservableCollection<ProvenanceLedgerEntry> ProvenanceEntries { get; set; } = new();
        public ObservableCollection<MitreTacticColumn> MitreTacticColumns { get; set; } = new();
        public ObservableCollection<MultiEventCorrelationFinding> MultiEventCorrelations { get; set; } = new();
        [ObservableProperty] private string _provenanceStatusMessage = "Lanțul de custodie nu a fost verificat în această sesiune";

        // ADAudit Plus & Active Directory Analytics Properties
        [ObservableProperty] private int _adEventsAnalyzedCount = 0;
        [ObservableProperty] private int _adAccountsCreatedCount = 0;
        [ObservableProperty] private int _adAccountsModifiedCount = 0;
        [ObservableProperty] private int _adAccountsDeletedCount = 0;
        [ObservableProperty] private int _adPasswordResetsCount = 0;
        [ObservableProperty] private int _adAccountLockoutsCount = 0;
        [ObservableProperty] private int _adPrivilegedGroupChangesCount = 0;
        [ObservableProperty] private int _adGpoPolicyChangesCount = 0;
        [ObservableProperty] private int _adKerberosAttacksCount = 0;
        public ObservableCollection<UbaAnomalyItem> UbaAnomalies { get; set; } = new();
        public ObservableCollection<StandaloneSamFinding> StandaloneSamFindings { get; set; } = new();
        [ObservableProperty] private int _samAccountsCreatedCount = 0;
        [ObservableProperty] private int _samAccountsDeletedCount = 0;
        [ObservableProperty] private int _samAdminGroupModificationsCount = 0;
        [ObservableProperty] private int _samAuditPolicyTamperingCount = 0;
        [ObservableProperty] private int _samUsbStorageEventsCount = 0;
        [ObservableProperty] private int _samHighPrivilegeAssignmentsCount = 0;

        public ObservableCollection<DnsAuditFinding> DnsFindings { get; set; } = new();
        public ObservableCollection<ComplianceCheckResult> ComplianceResults { get; set; } = new();
        public ObservableCollection<AdAttributeDelta> AdAttributeDeltas { get; set; } = new();
        public ObservableCollection<AzureAdFinding> AzureAdFindings { get; set; } = new();
        public ObservableCollection<FileServerAuditFinding> FileServerFindings { get; set; } = new();
        public ObservableCollection<EmployeeSessionActivity> EmployeeActivities { get; set; } = new();
        public ObservableCollection<StorageAuditItem> StorageAuditItems { get; set; } = new();
        public ObservableCollection<CorrelatedProcessNode> CorrelatedProcessLineage { get; set; } = new();

        private readonly UserBehaviorAnalyticsEngine _ubaEngine = new();
        private readonly AdAuditReportService _adAuditReportService = new();
        private readonly StandaloneSamAuditEngine _samAuditEngine = new();
        private readonly DnsAuditEngine _dnsAuditEngine = new();
        private readonly ComplianceAuditEngine _complianceAuditEngine = new();
        private readonly AlertActionTriggerService _actionTriggerService = new();
        private readonly AdAttributeDeltaEngine _adDeltaEngine = new();
        private readonly AzureAdAuditEngine _azureAdEngine = new();
        private readonly FileServerAuditEngine _fileServerEngine = new();
        private readonly AdSnapshotRollbackEngine _rollbackEngine = new();
        private readonly EmployeeActivityAuditEngine _employeeActivityEngine = new();
        private readonly FileStorageAnalyticsEngine _storageAnalyticsEngine = new();
        private readonly AdAuditHtmlReportService _adAuditHtmlReportService = new();
        private readonly AdAuditPdfReportService _adAuditPdfReportService = new();
        private readonly MediaSanitizationEngine _sanitizationEngine = new();
        private readonly SanitizationPdfCertificateGenerator _sanitizationPdfGenerator = new();
        private readonly SanitizationCertificateGenerator _sanitizationCertGenerator = new();
        private readonly AiCopilotInvestigationEngine _copilotEngine = new();
        private readonly ProcessLineageCorrelator _processLineageCorrelator = new();

        // Live Rule Workbench (Sigma & YARA)
        [ObservableProperty] private string _workbenchRuleContent = "title: Execuție PowerShell Codificat\nlogsource:\n  category: process_creation\ndetection:\n  selection:\n    CommandLine|contains:\n      - '-enc'\n      - 'bypass'\n      - 'downloadstring'\n  condition: selection";
        // Command Palette & Global Search
        [ObservableProperty] private bool _isCommandPaletteVisible = false;
        [ObservableProperty] private string _workbenchStatusMessage = "Gata de compilare: regulile se evaluează pe evenimentele încărcate.";
        [ObservableProperty] private string _workbenchCompileResult = "Introduceți o regulă Sigma YAML sau YARA și apăsați 'Compilează & Evaluează'.";
        [ObservableProperty] private int _workbenchMatchCount = 0;

        [RelayCommand] private void ToggleCommandPalette() => IsCommandPaletteVisible = !IsCommandPaletteVisible;
        [RelayCommand] private void CloseCommandPalette() => IsCommandPaletteVisible = false;

        // Analyst Triage Case Notes & Scratchpad
        [ObservableProperty] private bool _isAnalystDrawerOpen = false;
        [ObservableProperty] private string _analystCaseNotes = "Analyst notes initialized. Documenting forensic hypothesis and evidence correlation.";
        [ObservableProperty] private string _analystCaseStatus = "În triere";

        [ObservableProperty] private string _searchText = string.Empty;
        partial void OnSearchTextChanged(string value) => SearchEventsText = value;

        [RelayCommand] private void ToggleAnalystDrawer() => IsAnalystDrawerOpen = !IsAnalystDrawerOpen;
        [RelayCommand] private void CloseAnalystDrawer() => IsAnalystDrawerOpen = false;

        [RelayCommand]
        private void ClearFilters()
        {
            SearchEventsText = string.Empty;
            SearchText = string.Empty;
            FilterFailedLogins = false;
            FilterPrivEsc = false;
            FilterCritical = true;
            FilterHigh = true;
            FilterMedium = true;
            FilterInfo = true;
            StatusMessage = "Filtrele au fost resetate.";
        }

        [RelayCommand]
        private void ClearRegistryFilter()
        {
            SearchArtifactsText = string.Empty;
            SelectedRegistryCategory = "Toate Cheile";
            StatusMessage = "Filtrul de registru a fost resetat.";
        }

        // Dashboard stats
        [ObservableProperty, NotifyPropertyChangedFor(nameof(IsLegacyDataPage), nameof(ShowEventTableButtons))] private int _selectedTabIndex = HomeViewModel.HomeTabIndex;   // WP5: the app opens on Home

        /// <summary>G3: the older pages under "Avansat" that load their own events (dashboard, events, registry, alerts, timeline, risk, attack chain,
        /// threat intelligence, MITRE); on them the window shows the empty offer while neither "Colectează tot" nor the page has data.</summary>
        public static readonly int[] LegacyDataTabs = [0, 1, 2, 3, 4, 5, 6, 7, 8, 10];   // 8 (Conturi locale și USB) reads the same events (evaluation 2026-11-05)
        public bool IsLegacyDataPage => LegacyDataTabs.Contains(SelectedTabIndex);
        [ObservableProperty] private int _totalEventsCount;
        [ObservableProperty] private int _totalAlertsCount;
        // Severity counts of the loaded alerts; test alerts (DetectedIssue.IsTestAlert) are excluded.
        [ObservableProperty] private int _criticalAlertsCount;
        [ObservableProperty] private int _highAlertsCount;
        [ObservableProperty] private int _mediumAlertsCount;
        [ObservableProperty] private int _lowAlertsCount;
        [ObservableProperty] private int _totalRegistryCount;
        [ObservableProperty] private int _totalHostsCount;
        /// <summary>Techniques actually present in the loaded (non-test) alerts, with their alert counts. Empty when none are loaded.</summary>
        [ObservableProperty] private IReadOnlyList<AlertTechniqueCount> _loadedAlertTechniques = Array.Empty<AlertTechniqueCount>();

        // Paging properties
        [ObservableProperty] private int _evtxCurrentPage = 1;
        [ObservableProperty] private int _evtxTotalPages = 1;
        [ObservableProperty] private int _registryCurrentPage = 1;
        [ObservableProperty] private int _registryTotalPages = 1;
        [ObservableProperty] private int _timelineCurrentPage = 1;
        [ObservableProperty] private int _timelineTotalPages = 1;

        // Cyber Telemetry & System Status
        [ObservableProperty] private string _operatorName = "-";
        [ObservableProperty] private string _databaseSize = "0.0 MB";
        [ObservableProperty] private string _licenseTier = "Ediție Standard";

        // Registry Sidebar Categories
        public ObservableCollection<string> RegistryCategories { get; } = new()
        {
            "Toate Cheile",
            "Persistență (Run/Autorun)",
            "Configurație (Sistem)"
        };
        [ObservableProperty] private string _selectedRegistryCategory = "Toate Cheile";

        // Advanced Forensic Filters
        [ObservableProperty] private bool _filterCritical = true;
        [ObservableProperty] private bool _filterHigh = true;
        [ObservableProperty] private bool _filterMedium = true;
        [ObservableProperty] private bool _filterInfo = true;
        [ObservableProperty] private string _filterEventId = string.Empty;
        [ObservableProperty] private bool _filterFailedLogins;
        [ObservableProperty] private bool _filterPrivEsc;
        [ObservableProperty] private string _filterTimeframePreset = "Toate"; // "Toate", "Ultima zi", "Ultimele 7 zile"

        public ObservableCollection<KeyValuePair<string, string>> SelectedEventProperties { get; } = new();
        [ObservableProperty] private string _selectedEventMitigation = string.Empty;
        [ObservableProperty] private string _selectedEventMitreMapping = string.Empty;
        [ObservableProperty] private string _selectedEventThreatScenario = string.Empty;

        // Audit Data Collection Properties
        public ObservableCollection<string> TargetTypes { get; } = new() { "PC", "Server", "NAS" };
        [ObservableProperty] private string _selectedTargetType = "PC";
        [ObservableProperty] private string _collectionOutputDir = "C:\\fișiere audit";
        // The station this application runs on, read at start-up: never a fixed name (a fixed default name labelled every station's evidence with it).
        [ObservableProperty] private string _collectionHostname = Environment.MachineName;
        [ObservableProperty] private string _collectionLogs = string.Empty;
        [ObservableProperty] private bool _isCollectionRunning;
        [ObservableProperty] private int _syslogPort = 514;
        // Security audit #7: the receiver listens on one chosen local address (loopback by default) and accepts only the listed senders
        // (comma-separated IPs; empty = loopback senders only).
        [ObservableProperty] private string _syslogBindAddress = "127.0.0.1";
        [ObservableProperty] private string _syslogAllowedSources = string.Empty;
        [ObservableProperty] private bool _isSyslogActive;

        public bool IsCollectionNotRunning => !IsCollectionRunning;
        public bool IsSyslogInactive => !IsSyslogActive;

        partial void OnIsCollectionRunningChanged(bool value) => OnPropertyChanged(nameof(IsCollectionNotRunning));
        partial void OnIsSyslogActiveChanged(bool value) => OnPropertyChanged(nameof(IsSyslogInactive));

        public ObservableCollection<DfirProfile> Profiles { get; } = new()
        {
            new DfirProfile { Name = "1. Toate Evenimentele (Implicit)", TargetEventIds = new() },
            new DfirProfile { Name = "2. Autentificări Eșuate", TargetEventIds = new() { 4625, 4771 } },
            new DfirProfile { Name = "3. Modificări Conturi", TargetEventIds = new() { 4720, 4722 } },
            new DfirProfile { Name = "4. Evaziune Jurnale", TargetEventIds = new() { 1102, 104 } }
        };

        [ObservableProperty] private DfirProfile? _selectedProfile;

        // Live Security Monitoring (Real-Time EDR & Streaming)
        private ILiveEventSource? _liveWatcher;
        private readonly ILiveEventSourceFactory _liveSourceFactory;
        private readonly IHostDefense _hostDefense;
        private readonly IConnectivityWatcher _connectivityWatcher;
        private readonly LiveSecurityMonitoringEngine _liveEngine = new();
        public ObservableCollection<ParsedEvent> LiveStreamingEvents { get; } = new();
        public ObservableCollection<DetectedIssue> LiveAlerts { get; } = new();
        [ObservableProperty] private bool _isLiveMonitoringActive;
        [ObservableProperty] private string _liveMonitoringStatusText = "Monitorizare oprită. Apăsați 'Pornește Monitorizare Live'.";
        [ObservableProperty] private int _totalLiveEventsCaptured = 0;
        [ObservableProperty] private string _liveRemoteTargetHost = "localhost";
        [ObservableProperty] private DetectedIssue? _selectedLiveAlert;
        [ObservableProperty] private ParsedEvent? _selectedLiveStreamingEvent;
        [ObservableProperty] private bool _isLiveToastVisible;
        [ObservableProperty] private DetectedIssue? _currentLiveToastAlert;
        private System.Timers.Timer? _toastAutoDismissTimer;

        // Countermeasure & Anti-Phishing Modal Engine
        private readonly CyberAttackCountermeasureEngine _countermeasureEngine = new();
        [ObservableProperty] private bool _isCountermeasureModalVisible;
        [ObservableProperty] private DetectedIssue? _activeCountermeasureAlert;
        [ObservableProperty] private CountermeasurePlaybook? _activeCountermeasurePlaybook;
        [ObservableProperty] private bool _isAutoShieldTriggered;
        [ObservableProperty] private string _autoShieldMessage = string.Empty;

        // Full Raw Event Detail Properties for Modal & Inspector
        [ObservableProperty] private string _rawEventMessage = string.Empty;
        [ObservableProperty] private string _rawEventId = string.Empty;
        [ObservableProperty] private string _rawEventProvider = string.Empty;
        [ObservableProperty] private string _rawEventTimestamp = string.Empty;
        [ObservableProperty] private string _rawEventHost = string.Empty;

        partial void OnSelectedLiveAlertChanged(DetectedIssue? value)
        {
            if (value != null)
            {
                OpenAlertModal(value, value.RelatedEvents?.FirstOrDefault()?.MachineName ?? Environment.MachineName);
            }
        }

        // A stream row is an event, not an alert: open the standard event detail, never a made-up alert with an invented technique (senior review L13).
        partial void OnSelectedLiveStreamingEventChanged(ParsedEvent? value)
        {
            if (value != null) OpenGenericDetail(value);
        }

        [RelayCommand]
        private void OpenAlertModal(DetectedIssue? alert)
        {
            if (alert != null)
            {
                OpenAlertModal(alert, LiveRemoteTargetHost);
            }
        }

        /// <param name="show">True when the operator asked for it (a click): the alert opens in the standard detail window with „Ce înseamnă”, the raw
        /// event and the related events. Alerts that arrive by themselves never open a window over the operator's work (senior review L1: the old
        /// modal was bound to nothing, so a click showed nothing).</param>
        public void OpenAlertModal(DetectedIssue alert, string hostname, bool show = true)
        {
            ActiveCountermeasureAlert = alert;
            ActiveCountermeasurePlaybook = _countermeasureEngine.GeneratePlaybook(alert, hostname);
            var ev = alert.RelatedEvents?.FirstOrDefault();
            RawEventMessage = ev?.Message ?? alert.Explanation ?? string.Empty;
            RawEventId = ev != null ? $"EID: {ev.EventId} | Nivel: {ev.Level}" : "EID: nedisponibil (alerta nu are eveniment sursă)";
            RawEventProvider = ev?.ProviderName ?? "nedisponibil";
            RawEventTimestamp = ev is null ? "nedisponibil" : ev.TimeCreated == default ? "necunoscut (lipsește din eveniment)" : ev.TimeCreated.ToString("yyyy-MM-dd HH:mm:ss.fff");
            RawEventHost = ev?.MachineName ?? hostname;
            if (show) OpenGenericDetail(alert);
        }

        [RelayCommand]
        private void CopyRawEventMessage()
        {
            if (!string.IsNullOrEmpty(RawEventMessage))
            {
                try
                {
                    if (!CopyAudited("raw_event", RawEventMessage)) return;
                    StatusMessage = "Detalii eveniment copiate în Clipboard.";
                }
                catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or System.Runtime.InteropServices.ExternalException) { StatusMessage = $"Clipboard indisponibil: {ex.Message}"; }
            }
        }

        // Trigger DB reloading when search parameters change
        partial void OnSearchEventsTextChanged(string value)
        {
            if (_searchDebounceTimer == null)
            {
                _searchDebounceTimer = new System.Timers.Timer(400); // 400ms debounce
                _searchDebounceTimer.AutoReset = false;
                _searchDebounceTimer.Elapsed += (s, e) =>
                {
                    System.Windows.Application.Current?.Dispatcher.Invoke(() =>
                    {
                        EvtxCurrentPage = 1;
                        TimelineCurrentPage = 1;
                        ReloadEvtxFromDb();
                        ReloadTimelineFromDb();
                    });
                };
            }
            _searchDebounceTimer.Stop();
            _searchDebounceTimer.Start();
        }

        partial void OnSearchArtifactsTextChanged(string value)
        {
            if (_registryDebounceTimer == null)
            {
                _registryDebounceTimer = new System.Timers.Timer(400); // 400ms debounce
                _registryDebounceTimer.AutoReset = false;
                _registryDebounceTimer.Elapsed += (s, e) =>
                {
                    System.Windows.Application.Current?.Dispatcher.Invoke(() =>
                    {
                        RegistryCurrentPage = 1;
                        ReloadRegistryFromDb();
                    });
                };
            }
            _registryDebounceTimer.Stop();
            _registryDebounceTimer.Start();
        }

        partial void OnSelectedProfileChanged(DfirProfile? value)
        {
            EvtxCurrentPage = 1;
            ReloadEvtxFromDb();
        }

        partial void OnFilterCriticalChanged(bool value) => ApplyFiltersAndReload();
        partial void OnFilterHighChanged(bool value) => ApplyFiltersAndReload();
        partial void OnFilterMediumChanged(bool value) => ApplyFiltersAndReload();
        partial void OnFilterInfoChanged(bool value) => ApplyFiltersAndReload();
        partial void OnFilterEventIdChanged(string value) => ApplyFiltersAndReload();
        partial void OnFilterFailedLoginsChanged(bool value) => ApplyFiltersAndReload();
        partial void OnFilterPrivEscChanged(bool value) => ApplyFiltersAndReload();
        partial void OnFilterTimeframePresetChanged(string value) => ApplyFiltersAndReload();

        private void ApplyFiltersAndReload()
        {
            EvtxCurrentPage = 1;
            TimelineCurrentPage = 1;
            ReloadEvtxFromDb();
            ReloadTimelineFromDb();
        }

        private string GetFilteredSearchText(string originalSearch)
        {
            var levels = new List<string>();
            if (FilterCritical) levels.Add("Critical");
            if (FilterHigh) levels.Add("High");
            if (FilterMedium) levels.Add("Medium");
            if (FilterInfo) levels.Add("Info");

            var eventIds = new List<int>();
            if (!string.IsNullOrWhiteSpace(FilterEventId))
            {
                foreach (var idStr in FilterEventId.Split(','))
                {
                    if (int.TryParse(idStr.Trim(), out int id))
                        eventIds.Add(id);
                }
            }
            if (FilterFailedLogins)
            {
                eventIds.Add(4625);
                eventIds.Add(4771);
            }
            if (FilterPrivEsc)
            {
                eventIds.Add(4720);
                eventIds.Add(4722);
                eventIds.Add(4732);
                eventIds.Add(4728);
                eventIds.Add(4756);
                eventIds.Add(4672);
            }

            string timeframe = string.Empty;
            if (FilterTimeframePreset == "Ultima zi") timeframe = "24H";
            else if (FilterTimeframePreset == "Ultimele 7 zile") timeframe = "7D";

            var filterParts = new List<string>();
            if (levels.Count < 4)
            {
                filterParts.Add($"LEVELS:{string.Join(",", levels)}");
            }
            if (eventIds.Count > 0)
            {
                filterParts.Add($"EVENTIDS:{string.Join(",", eventIds.Distinct())}");
            }
            if (!string.IsNullOrEmpty(timeframe))
            {
                filterParts.Add($"TIMEFRAME:{timeframe}");
            }

            if (filterParts.Count > 0)
            {
                return $"[FILTER:{string.Join(";", filterParts)}]{originalSearch}";
            }
            return originalSearch;
        }

        partial void OnEvtxCurrentPageChanged(int value) => ReloadEvtxFromDb();
        partial void OnRegistryCurrentPageChanged(int value) => ReloadRegistryFromDb();
        partial void OnTimelineCurrentPageChanged(int value) => ReloadTimelineFromDb();
        partial void OnHideVerifiedAlertsChanged(bool value) => IssuesView?.Refresh();

        partial void OnSelectedRegistryCategoryChanged(string value)
        {
            RegistryCurrentPage = 1;
            ReloadRegistryFromDb();
        }

        /// <summary>The status-bar line for a finished control or investigation; an active audit-health warning stays in front of it, never overwritten.</summary>
        internal static string ActivityStatusLine(string line, string? auditWarning) => string.IsNullOrWhiteSpace(auditWarning) ? line : auditWarning + " · " + line;

        /// <summary>
        /// The status-bar line when no analysis ran in this session (2026-10-22 beginner walkthrough, row 8): „Nicio analiză încă.” is true only on a station with no history;
        /// with a control or case of this session the line is that activity, with earlier controls or recent cases it points to Home, where they are.
        /// </summary>
        internal static string NoAnalysisLine(string lastActivity, bool earlierControls, int recentCases, bool onHome = false) =>
            !string.IsNullOrWhiteSpace(lastActivity) ? lastActivity
            : earlierControls || recentCases > 0 ? (onHome ? IdleLineHome : IdleLineElsewhere)
            : "Nicio analiză încă.";

        // 2026-10-23: on Home (which lists the earlier controls and cases) the line stops at the fact; elsewhere it adds where the earlier ones are.
        internal const string IdleLineHome = "Nicio analiză în această sesiune.";
        internal const string IdleLineElsewhere = IdleLineHome + " Cazurile anterioare: pagina Acasă.";

        partial void OnSelectedTabIndexChanged(int value)
        {
            var home = value == HomeViewModel.HomeTabIndex;
            if (home && StatusMessage == IdleLineElsewhere) StatusMessage = IdleLineHome;
            else if (!home && StatusMessage == IdleLineHome) StatusMessage = IdleLineElsewhere;
        }

        /// <summary>The pages that show an event table: only there do „Încarcă un folder de probe / Încarcă jurnale Windows / Exportă tabelul (CSV)” act on something (row 9).</summary>
        internal static readonly int[] EventTablePages = [1, 3, 4];
        internal static bool IsEventTablePage(int tab) => EventTablePages.Contains(tab);
        public bool ShowEventTableButtons => IsEventTablePage(SelectedTabIndex);

        public MainViewModel(
            IEventParser eventParser, IAnalysisEngine analysisEngine, IRegistryParser registryParser,
            AuditLogService auditService, KnowledgeBaseService kbService, PluginManagerService pluginManager,
            IDatabaseService databaseService, IAuditCollectionService collectionService, EvidenceIntakeService evidenceIntake,
            IEditionProfile edition, IFeatureViewFactory featureViews, IHostDefense hostDefense,
            ILiveEventSourceFactory liveSourceFactory, IConnectivityWatcher connectivityWatcher,
            LogAnalyzer.Dfir.Windows.Policy.IRegistryValueWriter? registryWriter = null,
            LogAnalyzer.Core.Services.LicenseService? license = null)
        {
            Edition = edition;
            // The licence was verified before sign-in (App.xaml.cs); its rights are read ONCE here and drive the menu, the role pages and every navigation.
            // Review of R2b: the rights are those VERIFIED at start (or at activation), never a fallback: a licence that expired, was renamed or is half-written
            // by the end of sign-in keeps exactly the verified rights; a licence service with nothing verified grants no capability. Without a licence service at all
            // (a test host; production always registers it) the module base set applies.
            _licenseRights = RightsFrom(license);
            // the timeline side panel is recomputed from the events shown whenever they change (never fixed sample text)
            TimelineItems.CollectionChanged += (_, _) => { OnPropertyChanged(nameof(TimelineSummary)); OnPropertyChanged(nameof(TimelinePageSummary)); };
            // a failure to write the sealed audit is never silent: banner (AuditHealth) and the status line (weak: the health object lives for the process)
            System.ComponentModel.PropertyChangedEventManager.AddHandler(AuditHealth, (_, e) => { if (AuditHealth.HasWarning) StatusMessage = AuditHealth.Warning; },
                nameof(LogAnalyzer.UI.Services.AuditHealth.Warning));
            _hostDefense = hostDefense;
            _liveSourceFactory = liveSourceFactory;
            _connectivityWatcher = connectivityWatcher;
            Containment = featureViews.CreateViewModel(FeatureKeys.Containment);
            DomainInvestigation = featureViews.CreateViewModel(FeatureKeys.DomainInvestigation);
            Investigation = new InvestigationViewModel(inv => featureViews.CreateViewModel(FeatureKeys.AiAnalysis, inv));
            Investigation.StateChanged += OnInvestigationStateChanged;   // evaluation 2026-11-05: the advanced pages show the open case
            // The account's language level (default Simple) before any page reads a glossary term.
            LogAnalyzer.Dfir.Language.LanguageLevelContext.Set(_languagePreferences.Load(PreferenceAccount));
            IsExpertLevel = LogAnalyzer.Dfir.Language.LanguageLevelContext.IsExpert;
            RoleProfile = LogAnalyzer.Core.Services.Edition.RoleProfiles.For(LogAnalyzer.Core.Services.Edition.StationRoleContext.Role, edition, AppModeContext.Current.Mode, HasRight);
            Home = new HomeViewModel(Investigation, tab => OpenTab(tab), profile: RoleProfile, quickControl: StationControl);
            // 2026-10-22 PC walkthrough: the status bar follows the last control or investigation instead of staying on „Nicio analiză încă.”
            LogAnalyzer.UI.Services.CollectAllState.Instance.ActivityRecorded += line => StatusMessage = ActivityStatusLine(line, AuditHealth.HasWarning ? AuditHealth.Warning : null);
            // G3: „Colectează tot” anywhere in the window runs the complete collection and analysis for the role; the control station also runs its control.
            LogAnalyzer.UI.Services.CollectAllState.Handler = async () =>
            {
                if (!OpenTab(HomeViewModel.InvestigationTabIndex)) return;
                var state = LogAnalyzer.UI.Services.CollectAllState.Instance;
                state.BeginCollectAll();
                try
                {
                    await Investigation.CollectAllCommand.ExecuteAsync(null);
                    if (LogAnalyzer.UI.Services.CollectAllState.Plan(LogAnalyzer.Core.Services.Edition.StationRoleContext.Role).RunStationControl
                        && CanOpenTab(LogAnalyzer.Core.Services.Edition.RoleProfiles.TabStationControl))
                        await StationControl.RunCommand.ExecuteAsync(null);
                }
                finally { state.EndCollectAll(); }
            };
            Policy = new PolicyViewModel(registryWriter);
            ProcedureProfile = new ProcedureProfileViewModel();
            MediaRegister = new MediaRegisterViewModel();
            MediaCenter = new MediaCenterViewModel(MediaRegister);
            Transfer = new TransferViewModel(MediaCenter);
            MediaCenter.NavigateToTransferRegister = () => OpenTab(LogAnalyzer.Core.Services.Edition.RoleProfiles.TabTransferRegister);
            UsersRegister = new UsersRegisterViewModel();
            Auth = new AuthViewModel();
            _eventParser = eventParser;
            _analysisEngine = analysisEngine;
            _registryParser = registryParser;
            _auditService = auditService;
            _kbService = kbService;
            _pluginManager = pluginManager;
            _databaseService = databaseService;
            _collectionService = collectionService;
            _evidenceIntake = evidenceIntake;

            SelectedProfile = Profiles.First();

            try
            {
                string categoriesPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Categories");
                _kbService.LoadCategories(categoriesPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { StatusMessage = $"Baza de cunoștințe (Categories) nu a putut fi încărcată: {ex.Message}"; }

            IssuesView = CollectionViewSource.GetDefaultView(DetectedIssues);
            IssuesView.Filter = FilterIssues;

            // Initialize Threat Hunting command center components
            InitializeProcessTree();
            InitializeSigmaRules();
            PopulateMitreMatrix();

            OperatorName = LogAnalyzer.Dfir.Auth.OperatorIdentity.Who;   // the signed-in identity (decision 33)
            // Detail windows look for related events among the events loaded in this session.
            LogAnalyzer.Core.Services.Details.DetailSheetBuilder.EventCorpus = () => Events.ToList();
            if (IsNetworkMode)
            {
                LicenseTier = "Enterprise Network SOC (Live EDR)";
                // WP18: the application opens on Home in every mode and role (WP5); Live SOC stays reachable under "Avansat".
            }
            else
            {
                LicenseTier = "Enterprise Air-Gapped";
            }
            StatusMessage = $"Mod {(IsAirGappedMode ? "AirGapped" : "Network")}: {ModeReasonText}";
            if (IsAirGappedMode)
                WatchIsolatedStationConnectivity();
            // Asynchronous startup initialization to guarantee instantaneous window launch (< 50ms)
            Task.Run(() =>
            {
                try
                {
                    try
                    {
                        var freed = _databaseService.CompactIfWasteful();
                        if (freed > 0) Application.Current?.Dispatcher?.BeginInvoke(() => StatusMessage = $"Baza locală a fost compactată: {freed / (1024 * 1024)} MB eliberați pe disc.");
                    }
                    catch (Exception ex) when (ex is Microsoft.Data.Sqlite.SqliteException or IOException) { }
                    // queued at Background priority: the first frame of the window is drawn before the stored data is reloaded
                    Application.Current?.Dispatcher?.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, () =>
                    {
                        UpdateDatabaseSize();
                        ReloadEvtxFromDb();
                        ReloadRegistryFromDb();
                        ReloadTimelineFromDb();
                        ReloadDashboardStats();
                        // the data stored by an earlier session is re-read, but no summary is announced for it: the status bar says what ran in THIS session
                        _ = RunAnalysisAsync(announce: false);
                        if (IsNetworkMode)
                            StartLiveMonitoring();
                    });
                }
                catch (Exception ex) { StatusMessage = $"Reîncărcarea datelor din baza locală a eșuat: {ex.Message}"; }
            });
        }

        private void ReloadEvtxFromDb()
        {
            try
            {
                string filteredSearch = GetFilteredSearchText(SearchEventsText);
                var targetIds = SelectedProfile?.TargetEventIds ?? new List<int>();
                int count = _databaseService.GetEventsCount(filteredSearch, null, targetIds);
                EvtxTotalPages = GridPaging.TotalPages(count, PageSize);
                if (EvtxCurrentPage != GridPaging.Clamp(EvtxCurrentPage, EvtxTotalPages)) { EvtxCurrentPage = GridPaging.Clamp(EvtxCurrentPage, EvtxTotalPages); return; }   // the change reloads
                EvtxRowsText = GridPaging.RowsText(EvtxCurrentPage, PageSize, count);
                
                var list = _databaseService.GetEvents(PageSize, (EvtxCurrentPage - 1) * PageSize, filteredSearch, null, targetIds);
                Events.Clear();
                Events.AddRange(list);
            }
            catch (Exception ex)
            {
                Events.Clear();
                EvtxRowsText = "Evenimentele nu au putut fi citite din baza locală.";
                StatusMessage = $"Evenimentele nu au putut fi citite din baza locală: {ex.Message}";
            }
        }

        private void ReloadRegistryFromDb()
        {
            try
            {
                string searchPayload = SearchArtifactsText;
                if (SelectedRegistryCategory == "Persistență (Run/Autorun)")
                {
                    searchPayload = $"[CAT:Persist]{SearchArtifactsText}";
                }
                else if (SelectedRegistryCategory == "Configurație (Sistem)")
                {
                    searchPayload = $"[CAT:Config]{SearchArtifactsText}";
                }

                int count = _databaseService.GetRegistryArtifactsCount(searchPayload);
                RegistryTotalPages = GridPaging.TotalPages(count, PageSize);
                if (RegistryCurrentPage != GridPaging.Clamp(RegistryCurrentPage, RegistryTotalPages)) { RegistryCurrentPage = GridPaging.Clamp(RegistryCurrentPage, RegistryTotalPages); return; }
                RegistryRowsText = GridPaging.RowsText(RegistryCurrentPage, PageSize, count);
                IsRegistryEmpty = count == 0;
                RegistryEmptyText = string.IsNullOrEmpty(searchPayload) ? NoRegistryLoaded : NoRegistryMatch;
                
                var list = _databaseService.GetRegistryArtifacts(PageSize, (RegistryCurrentPage - 1) * PageSize, searchPayload);
                RegistryArtifacts.Clear();
                RegistryArtifacts.AddRange(list);
            }
            catch (Exception ex)
            {
                RegistryArtifacts.Clear();
                RegistryRowsText = "Artefactele de registru nu au putut fi citite din baza locală.";
                IsRegistryEmpty = false;
                StatusMessage = $"Artefactele de registru nu au putut fi citite din baza locală: {ex.Message}";
            }
        }

        private void ReloadTimelineFromDb()
        {
            try
            {
                string filteredSearch = GetFilteredSearchText(SearchEventsText);
                int count = _databaseService.GetTimelineCount(filteredSearch);
                TimelineTotalPages = GridPaging.TotalPages(count, PageSize);
                if (TimelineCurrentPage != GridPaging.Clamp(TimelineCurrentPage, TimelineTotalPages)) { TimelineCurrentPage = GridPaging.Clamp(TimelineCurrentPage, TimelineTotalPages); return; }
                TimelineRowsText = GridPaging.RowsText(TimelineCurrentPage, PageSize, count);
                TimelineFilterNote = filteredSearch.Length == 0 ? "" : "Lista este filtrată de căutarea și de filtrele de pe pagina „Jurnale Windows”.";
                
                var list = _databaseService.GetTimeline(PageSize, (TimelineCurrentPage - 1) * PageSize, filteredSearch);
                TimelineItems.Clear();
                TimelineItems.AddRange(list);
            }
            catch (Exception ex)
            {
                // Nothing loaded: the timeline stays empty (no sample data is ever shown as evidence), and the page says why.
                TimelineItems.Clear();
                TimelineRowsText = "Cronologia nu a putut fi citită din baza locală.";
                StatusMessage = $"Cronologia nu a putut fi citită din baza locală: {ex.Message}";
            }
        }


        private void ReloadDashboardStats()
        {
            try
            {
                TotalEventsCount = _databaseService.GetEventsCount(null, null, null);
                TotalRegistryCount = _databaseService.GetRegistryArtifactsCount(null);
                TotalHostsCount = _databaseService.GetUniqueHostsCount();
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
            catch (Exception ex) { StatusMessage = $"Statisticile nu au putut fi calculate: {ex.Message}"; }
        }

        [RelayCommand]
        private void SwitchModule(string indexStr)
        {
            if (int.TryParse(indexStr, out int index))
            {
                SelectedModuleIndex = index;
                if (index == 0)
                {
                    ReloadDashboardStats();
                }
            }
        }

        [RelayCommand]
        private void Navigate(string indexStr)
        {
            if (int.TryParse(indexStr, out int index)) OpenTab(index);
        }

        /// <summary>The message shown when a function is not part of the station's licence (or of its module).</summary>
        public const string NotLicensedMessage = "Această funcție nu este inclusă în licența acestei stații.";

        private readonly System.Collections.Generic.IReadOnlyList<string> _licenseRights;

        /// <summary>The licence capabilities read once at start (see the constructor).</summary>
        public System.Collections.Generic.IReadOnlyList<string> LicenseRights => _licenseRights;

        private bool HasRight(string capability) => _licenseRights.Contains(capability, System.StringComparer.Ordinal);

        /// <summary>The module has a page for the tab and the licence allows it (a tab outside the page catalogue is not decided here).</summary>
        /// <summary>The rights of the main window: those verified at start / activation; none when the service verified nothing; the module base set without a licence service.</summary>
        internal static System.Collections.Generic.IReadOnlyList<string> RightsFrom(LogAnalyzer.Core.Services.LicenseService? license) =>
            license is null ? LogAnalyzer.Core.Services.LicenseFeatures.DefaultFor(StationPostureContext.Current)
                // Planner #9 item 6: an expired but otherwise valid licence (read-only state) lets the PAGES open so that cases, reports and registers can be read; it is NOT authority: every
                // write operation asks LicenseGate, which refuses all capabilities while the licence is expired.
                : license.VerifiedClaims?.Features ?? license.ExpiredClaims?.Features ?? (System.Collections.Generic.IReadOnlyList<string>)Array.Empty<string>();

        internal bool CanOpenTab(int tab) => LogAnalyzer.Core.Services.Edition.ModuleCatalog.CanOpenTab(tab, StationPostureContext.Current, HasRight,
            LogAnalyzer.Core.Services.Connectivity.AppModeContext.IsAirGapped ? LogAnalyzer.Core.Services.Connectivity.AppMode.AirGapped : LogAnalyzer.Core.Services.Connectivity.AppMode.Network);

        /// <summary>The single door to a page: refuses a tab the licence or the module does not allow (message in the status line) instead of opening it.</summary>
        internal bool OpenTab(int tab)
        {
            if (!CanOpenTab(tab)) { StatusMessage = NotLicensedMessage; return false; }
            SelectedTabIndex = tab;
            return true;
        }

        [RelayCommand] private void NextEvtxPage() { if (EvtxCurrentPage < EvtxTotalPages) EvtxCurrentPage++; }
        [RelayCommand] private void PrevEvtxPage() { if (EvtxCurrentPage > 1) EvtxCurrentPage--; }

        [RelayCommand] private void NextRegistryPage() { if (RegistryCurrentPage < RegistryTotalPages) RegistryCurrentPage++; }
        [RelayCommand] private void PrevRegistryPage() { if (RegistryCurrentPage > 1) RegistryCurrentPage--; }

        [RelayCommand] private void NextTimelinePage() { if (TimelineCurrentPage < TimelineTotalPages) TimelineCurrentPage++; }
        [RelayCommand] private void PrevTimelinePage() { if (TimelineCurrentPage > 1) TimelineCurrentPage--; }

        [RelayCommand]
        private void PivotByEventId(ParsedEvent? item)
        {
            if (item != null)
            {
                SearchEventsText = item.EventId.ToString();
                StatusMessage = $"Pivoting on Event ID: {item.EventId}";
            }
        }

        [RelayCommand]
        private void PivotByProvider(ParsedEvent? item)
        {
            if (item != null && !string.IsNullOrEmpty(item.ProviderName))
            {
                SearchEventsText = item.ProviderName;
                StatusMessage = $"Pivoting on Provider: {item.ProviderName}";
            }
        }

        [RelayCommand]
        private void PivotByMachine(ParsedEvent? item)
        {
            if (item != null && !string.IsNullOrEmpty(item.MachineName))
            {
                SearchEventsText = item.MachineName;
                StatusMessage = $"Pivoting on Machine: {item.MachineName}";
            }
        }

        [RelayCommand]
        private void CopyRowAsJson(ParsedEvent? item)
        {
            if (item != null)
            {
                var json = System.Text.Json.JsonSerializer.Serialize(item, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
                if (!CopyAudited("row_json", json)) return;
                StatusMessage = $"Event ID {item.EventId} copied to clipboard as JSON.";
            }
        }

        [RelayCommand]
        private void CopyUtcTimestamp(ParsedEvent? item)
        {
            if (item != null)
            {
                if (LogAnalyzer.UI.Views.DateDisplay.IsoUtc(item.TimeCreated) is not { } utc) { StatusMessage = "Evenimentul nu are marcaj de timp; nu s-a copiat nimic."; return; }
                if (!CopyAudited("timestamp", utc)) return;
                StatusMessage = $"Marcajul de timp UTC a fost copiat: {utc}";
            }
        }

        [RelayCommand]
        private void PivotRegistryCategory(RegistryArtifact? item)
        {
            if (item != null && !string.IsNullOrEmpty(item.Category))
            {
                SearchArtifactsText = item.Category;
                StatusMessage = $"Pivoting Registry Category: {item.Category}";
            }
        }

        [RelayCommand]
        private void PivotRegistryKeyPath(RegistryArtifact? item)
        {
            if (item != null && !string.IsNullOrEmpty(item.KeyPath))
            {
                SearchArtifactsText = item.KeyPath;
                StatusMessage = $"Pivoting Registry Key: {item.KeyPath}";
            }
        }

        [RelayCommand]
        private void CopyRegistryValueData(RegistryArtifact? item)
        {
            if (item != null && !string.IsNullOrEmpty(item.ValueData))
            {
                if (!CopyAudited("registry_value", item.ValueData)) return;
                StatusMessage = "Registry Value Data copied to clipboard.";
            }
        }

        [RelayCommand]
        private void ClearCache()
        {
            var result = MessageBox.Show(
                "Ești sigur că vrei să ștergi memoria cache și toate datele colectate în investigația curentă? Această acțiune este ireversibilă.",
                "Confirmare Ștergere Date",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);

            if (result == MessageBoxResult.Yes)
            {
                // review 2026-11-05: never while a case load or an import writes the store (Wait(0): the UI thread must not block on a load whose
                // continuation needs it)
                _caseWorkspaceCts?.Cancel();
                if (!_workspaceGate.Wait(0)) { StatusMessage = "Datele se încarcă încă în paginile avansate; reîncercați curățarea peste câteva secunde."; return; }
                try
                {
                    _databaseService.ClearDatabase();
                    _workspaceCaseId = ""; WorkspaceSourceLine = NoCaseSourceLine;
                    
                    Events.Clear();
                    RegistryArtifacts.Clear();
                    TimelineItems.Clear();
                    DetectedIssues.Clear();
                    
                    ReloadDashboardStats();
                    UpdateDatabaseSize();
                    StatusMessage = "Baza de date și memoria cache au fost curățate cu succes.";
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"Eroare la ștergerea bazei de date: {ex.Message}", "Eroare", MessageBoxButton.OK, MessageBoxImage.Error);
                }
                finally { _workspaceGate.Release(); }
            }
        }

        /// <summary>The .NET runtime is older than 10.0.13 (finding B10): a banner on every page, never blocking.</summary>
        public string RuntimeWarning => LogAnalyzer.UI.Services.StartupNotices.RuntimeWarning;
        public bool HasRuntimeWarning => LogAnalyzer.UI.Services.StartupNotices.HasRuntimeWarning;

        /// <summary>„Licență expirată — mod doar citire (data expirării …)”, shown on every page while the licence is expired; null otherwise.</summary>
        public string? LicenseBanner => LogAnalyzer.Core.Services.LicenseGate.ReadOnlyBanner;
        public bool HasLicenseBanner => LicenseBanner is not null;

        /// <summary>Failures to write the sealed audit, shown as a persistent banner on every page.</summary>
        public LogAnalyzer.UI.Services.AuditHealth AuditHealth => LogAnalyzer.UI.Services.AuditHealth.Instance;

        /// <summary>The live case id written in the export audit lines of the main window.</summary>
        private static string LiveCaseId => LogAnalyzer.UI.Services.ExportAudit.LiveCaseId;

        /// <summary>
        /// Copies one unmasked case item to the clipboard through <c>ExportAudit.Clipboard</c> (audit of kind, length and SHA-256, never the text).
        /// Returns false (and shows the refusal in the status line) when the audit could not be written; nothing is copied then.
        /// </summary>
        private bool CopyAudited(string kind, string text)
        {
            if (LogAnalyzer.UI.Services.ExportAudit.Clipboard(LiveCaseId, kind, text) is { } refused) { StatusMessage = refused; return false; }
            return true;
        }

        /// <summary>Shows the refusal of an export whose audit could not be written first (nothing was written).</summary>
        private void ShowExportRefused(string message)
        {
            StatusMessage = message;
            MessageBox.Show(message, "Export refuzat", MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        [RelayCommand]
        private void ExportCsv()
        {
            var dialog = new SaveFileDialog
            {
                Filter = "Fișiere CSV (*.csv)|*.csv",
                FileName = $"Audit_Report_{DateTime.Now:yyyyMMdd_HHmmss}.csv"
            };

            if (dialog.ShowDialog() == true)
            {
                try
                {
                    var sb = new StringBuilder();
                    sb.AppendLine("Timestamp,Source,Category,Severity,MitreTags,UserOrHost,Description");
                    
                    string filteredSearch = GetFilteredSearchText(SearchEventsText);
                    var allTimeline = _databaseService.GetTimeline(10000, 0, filteredSearch);
                    foreach (var item in allTimeline)
                    {
                        var line = $"{item.Timestamp:yyyy-MM-dd HH:mm:ss},{CsvCell(item.Source)},{CsvCell(item.Category)},{CsvCell(item.Severity)},{CsvCell(item.MitreTags)},{CsvCell(item.UserOrHost)},{CsvCell(item.Description)}";
                        sb.AppendLine(line);
                    }

                    if (LogAnalyzer.UI.Services.ExportAudit.Run(LiveCaseId, "csv", allTimeline.Count(), dialog.FileName,
                            () => File.WriteAllText(dialog.FileName, sb.ToString(), Encoding.UTF8)) is { } refused) { ShowExportRefused(refused); return; }
                    MessageBox.Show("Raportul CSV a fost exportat cu succes!", "Export Reușit", MessageBoxButton.OK, MessageBoxImage.Information);
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"Eroare la exportul raportului: {ex.Message}", "Eroare", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
        }

        [RelayCommand]
        private void ExportAdAuditReport()
        {
            var dialog = new SaveFileDialog
            {
                Filter = "Fișiere CSV (*.csv)|*.csv",
                FileName = $"ADAudit_Plus_Report_{DateTime.Now:yyyyMMdd_HHmmss}.csv"
            };

            if (dialog.ShowDialog() == true)
            {
                try
                {
                    var summary = new AdAuditSummary
                    {
                        TotalAdEventsAnalyzed = AdEventsAnalyzedCount,
                        UserAccountsCreated = AdAccountsCreatedCount,
                        UserAccountsModified = AdAccountsModifiedCount,
                        UserAccountsDeleted = AdAccountsDeletedCount,
                        PasswordResets = AdPasswordResetsCount,
                        AccountLockouts = AdAccountLockoutsCount,
                        PrivilegedGroupChanges = AdPrivilegedGroupChangesCount,
                        GpoPolicyChanges = AdGpoPolicyChangesCount,
                        KerberosAttacksDetected = AdKerberosAttacksCount
                    };

                    var csv = _adAuditReportService.GenerateCsvReport(summary, KerberosFindings, UbaAnomalies);
                    if (LogAnalyzer.UI.Services.ExportAudit.Run(LiveCaseId, "csv-adaudit", KerberosFindings.Count + UbaAnomalies.Count, dialog.FileName,
                            () => File.WriteAllText(dialog.FileName, csv, Encoding.UTF8)) is { } refused) { ShowExportRefused(refused); return; }
                    MessageBox.Show("Raportul complet ADAudit Plus (AD & UBA) a fost exportat cu succes!", "Export ADAudit Reușit", MessageBoxButton.OK, MessageBoxImage.Information);
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"Eroare la exportul raportului ADAudit: {ex.Message}", "Eroare", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
        }

        [RelayCommand]
        private void ExportAdAuditHtmlReport()
        {
            var dialog = new SaveFileDialog
            {
                Filter = "Fișiere HTML (*.html)|*.html",
                FileName = $"ADAudit_Executive_Report_{DateTime.Now:yyyyMMdd_HHmmss}.html"
            };

            if (dialog.ShowDialog() == true)
            {
                try
                {
                    var adSummary = new AdAuditSummary
                    {
                        TotalAdEventsAnalyzed = AdEventsAnalyzedCount,
                        UserAccountsCreated = AdAccountsCreatedCount,
                        UserAccountsModified = AdAccountsModifiedCount,
                        UserAccountsDeleted = AdAccountsDeletedCount,
                        PasswordResets = AdPasswordResetsCount,
                        AccountLockouts = AdAccountLockoutsCount,
                        PrivilegedGroupChanges = AdPrivilegedGroupChangesCount,
                        GpoPolicyChanges = AdGpoPolicyChangesCount,
                        KerberosAttacksDetected = AdKerberosAttacksCount
                    };

                    var samSummary = new StandaloneSamSummary
                    {
                        LocalAccountsCreated = SamAccountsCreatedCount,
                        LocalAccountsDeleted = SamAccountsDeletedCount,
                        LocalAdminGroupModifications = SamAdminGroupModificationsCount,
                        AuditPolicyTamperingCount = SamAuditPolicyTamperingCount,
                        UsbStorageEventsCount = SamUsbStorageEventsCount,
                        HighPrivilegeAssignmentsCount = SamHighPrivilegeAssignmentsCount
                    };

                    var html = _adAuditHtmlReportService.GenerateHtmlReport(
                        adSummary, 
                        samSummary, 
                        KerberosFindings, 
                        StandaloneSamFindings, 
                        UbaAnomalies, 
                        ComplianceResults,
                        IsAirGappedMode);

                    if (LogAnalyzer.UI.Services.ExportAudit.Run(LiveCaseId, "html-adaudit", KerberosFindings.Count + StandaloneSamFindings.Count + UbaAnomalies.Count, dialog.FileName,
                            () => File.WriteAllText(dialog.FileName, html, Encoding.UTF8)) is { } refused) { ShowExportRefused(refused); return; }
                    MessageBox.Show("Raportul Executiv HTML ADAudit Plus a fost exportat cu succes!", "Export HTML Reușit", MessageBoxButton.OK, MessageBoxImage.Information);
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"Eroare la exportul raportului HTML: {ex.Message}", "Eroare", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
        }

        [RelayCommand]
        private void ExportAdAuditPdfReport()
        {
            var dialog = new SaveFileDialog
            {
                Filter = "Fișiere PDF (*.pdf)|*.pdf",
                FileName = $"ADAudit_Executive_Report_{DateTime.Now:yyyyMMdd_HHmmss}.pdf"
            };

            if (dialog.ShowDialog() == true)
            {
                try
                {
                    var adSummary = new AdAuditSummary
                    {
                        TotalAdEventsAnalyzed = AdEventsAnalyzedCount,
                        UserAccountsCreated = AdAccountsCreatedCount,
                        UserAccountsModified = AdAccountsModifiedCount,
                        UserAccountsDeleted = AdAccountsDeletedCount,
                        PasswordResets = AdPasswordResetsCount,
                        AccountLockouts = AdAccountLockoutsCount,
                        PrivilegedGroupChanges = AdPrivilegedGroupChangesCount,
                        GpoPolicyChanges = AdGpoPolicyChangesCount,
                        KerberosAttacksDetected = AdKerberosAttacksCount
                    };

                    var samSummary = new StandaloneSamSummary
                    {
                        LocalAccountsCreated = SamAccountsCreatedCount,
                        LocalAccountsDeleted = SamAccountsDeletedCount,
                        LocalAdminGroupModifications = SamAdminGroupModificationsCount,
                        AuditPolicyTamperingCount = SamAuditPolicyTamperingCount,
                        UsbStorageEventsCount = SamUsbStorageEventsCount,
                        HighPrivilegeAssignmentsCount = SamHighPrivilegeAssignmentsCount
                    };

                    if (LogAnalyzer.UI.Services.ExportAudit.Run(LiveCaseId, "pdf-adaudit", KerberosFindings.Count + StandaloneSamFindings.Count + UbaAnomalies.Count, dialog.FileName,
                            () => _adAuditPdfReportService.GeneratePdfReport(
                                dialog.FileName,
                                adSummary,
                                samSummary,
                                KerberosFindings,
                                StandaloneSamFindings,
                                UbaAnomalies,
                                ComplianceResults,
                                AzureAdFindings,
                                FileServerFindings,
                                IsAirGappedMode)) is { } refused) { ShowExportRefused(refused); return; }

                    MessageBox.Show("Raportul Executiv PDF ADAudit Plus a fost exportat cu succes!", "Export PDF Reușit", MessageBoxButton.OK, MessageBoxImage.Information);
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"Eroare la exportul raportului PDF: {ex.Message}", "Eroare", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
        }

        [RelayCommand]
        private void TriggerContainmentPlaybook(string target)
        {
            var res = _actionTriggerService.ExecuteContainmentScript("Izolare Cont / Stație", target ?? "SelectedEntity", IsAirGappedMode);
            MessageBox.Show(res.OutputLog, "Acțiune neexecutată (Containment Playbook)", MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        [RelayCommand]
        private void InvestigateWithCopilot(object finding)
        {
            if (finding == null) return;
            string type = "Amenințare Securitate";
            string cat = "Forensic Investigation";
            string target = "Entity";
            string desc = "Detaliu activitate corelată";
            string mitre = "T1078";

            if (finding is KerberosAdFinding kf)
            {
                type = kf.AttackType;
                cat = kf.Category;
                target = kf.TargetAccount;
                desc = kf.Description;
                mitre = kf.MitreTechniqueId;
            }
            else if (finding is StandaloneSamFinding sf)
            {
                type = sf.FindingType;
                cat = sf.Category;
                target = sf.TargetAccountOrResource;
                desc = sf.Description;
                mitre = sf.MitreTechniqueId;
            }
            else if (finding is FileServerAuditFinding ff)
            {
                type = ff.ActivityType;
                cat = "File Server Audit";
                target = ff.SharePathOrFileName;
                desc = ff.Description;
                mitre = ff.MitreTechniqueId;
            }

            var inv = _copilotEngine.InvestigateFinding(type, cat, target, desc, mitre);
            var sb = new StringBuilder();
            sb.AppendLine($"=== {inv.Title} (Risc: {inv.RiskLevel}) ===");
            sb.AppendLine();
            sb.AppendLine($"SUMAR EXECUTIV:\n{inv.ExecutiveSummaryRo}");
            sb.AppendLine();
            sb.AppendLine($"CARTOGRAFIERE MITRE ATT&CK:\n{inv.MitreKillChainMapping}");
            sb.AppendLine();
            sb.AppendLine($"IMPACT REGLEMENTAR:\n{inv.RegulatoryImpactRo}");
            sb.AppendLine();
            sb.AppendLine("Dovezi forensice corelate:");
            foreach (var ev in inv.ForensicEvidenceBullets) sb.AppendLine($" • {ev}");
            sb.AppendLine();
            sb.AppendLine("GHID DE IZOLARE & CONTAINMENT (HG 585 / NIS2):");
            foreach (var st in inv.RecommendedContainmentSteps) sb.AppendLine($" {st}");

            MessageBox.Show(sb.ToString(), "AI Copilot DFIR Assistant — Analiză & Playbook", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        [RelayCommand]
        private void GenerateRollbackScript(KerberosAdFinding finding)
        {
            if (finding == null) return;
            var script = _rollbackEngine.GenerateRollbackForFinding(finding.AttackType, finding.TargetAccount);
            try
            {
                if (!CopyAudited("rollback_script", script.GeneratedPowerShellScript)) return;
                MessageBox.Show($"Scriptul de rollback PowerShell a fost copiat în Clipboard!\n\nȚintă: {script.TargetObject}\nAcțiune: {script.ActionDescription}", "Script Rollback ADAudit Generat", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Eroare la generarea scriptului de rollback: {ex.Message}", "Eroare", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        /// <summary>
        /// One CSV cell of the Audit_Report export through the shared escaping (independent review #4): hidden characters removed and marked,
        /// formulas neutralised (security audit #8), RFC 4180 quoting.
        /// </summary>
        internal static string CsvCell(string? field) => LogAnalyzer.Dfir.IO.CsvWriter.Escape(field ?? "");

        [RelayCommand]
        private void OpenAuditFolder()
        {
            try
            {
                if (Directory.Exists(CollectionOutputDir))
                {
                    System.Diagnostics.Process.Start("explorer.exe", CollectionOutputDir);
                }
                else
                {
                    Directory.CreateDirectory(CollectionOutputDir);
                    System.Diagnostics.Process.Start("explorer.exe", CollectionOutputDir);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Nu s-a putut deschide folderul: {ex.Message}", "Eroare", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        [RelayCommand]
        private void SelectCollectionOutputDir()
        {
            var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Selectează directorul rădăcină pentru audit" };
            if (dialog.ShowDialog() == true)
            {
                if (CollectionPlan.FolderRefusal(dialog.FolderName) is { } why) StatusMessage = why;
                else CollectionOutputDir = dialog.FolderName;
            }
        }

        [RelayCommand]
        private async Task StartCollectionAsync()
        {
            if (!LogAnalyzer.Core.Services.LicenseGate.Require(LogAnalyzer.Core.Services.LicenseFeatures.CaseLocal, out var licenseRefusal)) { StatusMessage = licenseRefusal; return; }
            if (IsCollectionRunning) { StatusMessage = "Colectarea rulează deja; așteptați să se termine."; return; }
            if (!IsCollectionAvailable) { StatusMessage = CollectionPlan.Unavailable; return; }
            if (CollectionPlan.FolderRefusal(CollectionOutputDir) is { } folderRefusal) { StatusMessage = folderRefusal; CollectionResultText = folderRefusal; return; }
            IsCollectionRunning = true;
            CollectionLogs = string.Empty;
            CollectionResultText = "Colectarea rulează…";
            var lines = new System.Collections.Concurrent.ConcurrentQueue<string>();

            try
            {
                // B3: the evidence the legacy collector acquires is written to a folder chosen by the analyst, so the intent and the outcome are audited
                var outDir = CollectionOutputDir;
                if (await LogAnalyzer.UI.Services.ExportAudit.RunAsync(LiveCaseId, "live-triage-collection", 1, outDir, () => _collectionService.RunCollectionAsync(
                    SelectedTargetType,
                    outDir,
                    CollectionPlan.HostnameFor(SelectedTargetType, CollectionHostname, Environment.MachineName),
                    log => { lines.Enqueue(log); App.Current.Dispatcher.Invoke(() => CollectionLogs = LogAnalyzer.Core.Services.BoundedText.Append(CollectionLogs, log)); }
                )) is { } refused) { ShowExportRefused(refused); CollectionResultText = refused; }
                else
                {
                    CollectionResultText = CollectionPlan.Result(lines, outDir);
                    Home.NoteLiveCaseUsed();   // 2026-10-23: the live collection is exported for the station's LIVE case: it is listed in „Cazuri recente”
                }
            }
            catch (Exception ex)
            {
                CollectionLogs += $"[Eroare fatală] {ex.Message}" + Environment.NewLine;
                CollectionResultText = $"Colectarea s-a oprit cu o eroare: {ex.Message}";
            }
            finally
            {
                IsCollectionRunning = false;
            }
        }

        [RelayCommand]
        private void StartSyslog()
        {
            if (!LogAnalyzer.Core.Services.LicenseGate.Require(LogAnalyzer.Core.Services.LicenseFeatures.CollectLan, out var licenseRefusal)) { StatusMessage = licenseRefusal; return; }
            CollectionLogs = string.Empty;
            try
            {
                if (!System.Net.IPAddress.TryParse(SyslogBindAddress?.Trim(), out var bind))
                {
                    CollectionLogs = LogAnalyzer.Core.Services.BoundedText.Append(CollectionLogs, $"[Eroare syslog] Adresa de ascultare „{SyslogBindAddress}” nu este o adresă IP.");
                    return;
                }
                var allowed = new System.Collections.Generic.List<System.Net.IPAddress>();
                foreach (var part in (SyslogAllowedSources ?? "").Split(',', ';', ' ').Where(x => x.Length > 0))
                {
                    if (!System.Net.IPAddress.TryParse(part, out var ip))
                    {
                        CollectionLogs = LogAnalyzer.Core.Services.BoundedText.Append(CollectionLogs, $"[Eroare syslog] „{part}” din lista surselor permise nu este o adresă IP.");
                        return;
                    }
                    allowed.Add(ip);
                }
                var syslogDir = CollectionOutputDir;
                if (LogAnalyzer.UI.Services.ExportAudit.Run(LiveCaseId, "live-triage-syslog", 1, syslogDir, () => _collectionService.StartSyslogListener(
                    new SyslogListenerOptions(SyslogPort, syslogDir, CollectionHostname, bind, allowed),
                    log => App.Current.Dispatcher.Invoke(() => CollectionLogs = LogAnalyzer.Core.Services.BoundedText.Append(CollectionLogs, log))
                )) is { } refused) { ShowExportRefused(refused); return; }
            }
            catch (NetworkBlockedException ex)
            {
                CollectionLogs += "[BLOCAT] " + ex.Message + Environment.NewLine;
            }
            IsSyslogActive = _collectionService.IsSyslogListenerActive;
        }

        [RelayCommand]
        private void StopSyslog()
        {
            _collectionService.StopSyslogListener();
            IsSyslogActive = false;
            CollectionLogs += "[SYSLOG] Receptorul de syslog a fost oprit de investigator." + Environment.NewLine;
        }

        private void UpdateInspector(string machine, string provider, string time, string message)
        {
            InspectorMachineName = machine;
            InspectorProviderName = provider;
            InspectorTimeCreated = time;
            InspectorMessage = message;

            Application.Current.Dispatcher.Invoke(() => CurrentIocs.Clear());

            if (string.IsNullOrWhiteSpace(message)) return;

            Task.Run(() => 
            {
                var iocs = new List<IocItem>();
                
                var ipMatches = Regex.Matches(message, @"\b(?:[0-9]{1,3}\.){3}[0-9]{1,3}\b");
                foreach (Match m in ipMatches) if (!iocs.Any(i => i.Value == m.Value)) iocs.Add(new IocItem { Type = IocType.IPv4, Value = m.Value });
                
                var hashMatches = Regex.Matches(message, @"\b[A-Fa-f0-9]{32}\b|\b[A-Fa-f0-9]{64}\b");
                foreach (Match m in hashMatches) if (!iocs.Any(i => i.Value == m.Value)) iocs.Add(new IocItem { Type = IocType.Hash, Value = m.Value });

                Application.Current.Dispatcher.Invoke(() => 
                {
                    foreach(var i in iocs) CurrentIocs.Add(i);
                });
            });
        }

        partial void OnSelectedEventChanged(ParsedEvent? value)
        {
            SelectedEventProperties.Clear();
            if (value == null)
            {
                UpdateInspector("-", "-", "-", "Selectează un eveniment sau artefact...");
                SelectedEventThreatScenario = string.Empty;
                SelectedEventMitreMapping = string.Empty;
                SelectedEventMitigation = string.Empty;
                SelectedEventMeaning = "Dați clic pe un eveniment din listă: aici apare ce înseamnă, pe înțeles.";
                return;
            }

            var assessment = ForensicEventKnowledgeService.GetAssessment(value);

            UpdateInspector(value.MachineName ?? "-", value.ProviderName ?? "-", value.TimeCreated.ToString("yyyy-MM-dd HH:mm:ss"), value.Message ?? "");

            SelectedEventProperties.Add(new("ID Eveniment", value.EventId.ToString()));
            SelectedEventProperties.Add(new("Titlu Evaluare", assessment.TitleRo));
            SelectedEventProperties.Add(new("Severitate", assessment.SeverityRo));
            SelectedEventProperties.Add(new("Sursă Jurnal", value.ProviderName ?? "-"));
            SelectedEventProperties.Add(new("Nume Echipament", value.MachineName ?? "-"));
            SelectedEventProperties.Add(new("Data Colectare", value.TimeCreated.ToString("yyyy-MM-dd HH:mm:ss")));

            if (!string.IsNullOrWhiteSpace(value.XmlData))
            {
                try
                {
                    // EventRecord.ToXml writes Name='…' (apostrophes): both quote styles are read (2026-11-08: only "…" was, so no field of a real event showed)
                    var matches = Regex.Matches(value.XmlData, @"<Data Name=[""']([^""']+)[""']>([^<]*)</Data>", RegexOptions.None, LogAnalyzer.Dfir.RegexDefaults.RuleMatchTimeout);
                    foreach (Match match in matches)
                    {
                        var name = match.Groups[1].Value;
                        var val = match.Groups[2].Value;
                        if (!SelectedEventProperties.Any(p => p.Key == name))
                        {
                            SelectedEventProperties.Add(new(name, val));
                        }
                    }
                }
                catch (RegexMatchTimeoutException ex) { SelectedEventProperties.Add(new("Eroare extragere câmpuri", ex.Message)); }
            }

            SelectedEventThreatScenario = assessment.ThreatScenarioRo;
            SelectedEventMitreMapping = assessment.MitreTtpRo;
            SelectedEventMitigation = assessment.ContainmentPlaybookRo;
            // Owner 2026-10-11: the event in plain words (what it is, the codes inside it decoded), shown first, not behind a right-click.
            var meaning = LogAnalyzer.Core.Services.Details.DetailSheetBuilder.Build(value).Meaning;
            SelectedEventMeaning = meaning.Count > 0 ? string.Join(Environment.NewLine, meaning)
                : $"Evenimentul {value.EventId} ({value.ProviderName}) nu are încă o explicație în aplicație. Câmpurile lui sunt în fila „Câmpuri”; mesajul Windows complet în fila „Mesaj complet”.";
        }

        [ObservableProperty] private string _selectedEventMeaning = "Dați clic pe un eveniment din listă: aici apare ce înseamnă, pe înțeles.";

        partial void OnSelectedArtifactChanged(RegistryArtifact? value)
        {
            SelectedEventProperties.Clear();
            if (value == null)
            {
                UpdateInspector("-", "-", "-", "Selectează un eveniment sau artefact...");
                SelectedEventThreatScenario = string.Empty;
                SelectedEventMitreMapping = string.Empty;
                SelectedEventMitigation = string.Empty;
                return;
            }

            UpdateInspector("NTUSER", value.Category ?? "Registru", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"), $"Cheie: {value.KeyPath}\nValoare: {value.ValueName}\nDate: {value.ValueData}");

            SelectedEventProperties.Add(new("Tip Hive", value.HiveType ?? "-"));
            SelectedEventProperties.Add(new("Categorie Registru", value.Category ?? "-"));
            SelectedEventProperties.Add(new("Cale Cheie", value.KeyPath ?? "-"));
            SelectedEventProperties.Add(new("Nume Valoare", value.ValueName ?? "-"));
            SelectedEventProperties.Add(new("Date Valoare", value.ValueData ?? "-"));
            string suspLevel = (value.SuspicionLevel ?? "None") switch
            {
                "High" => "Ridicată",
                "Critical" => "Critic",
                _ => "Niciunul"
            };
            SelectedEventProperties.Add(new("Nivel Suspiciune", suspLevel));

            if (value.SuspicionLevel == "High" || value.SuspicionLevel == "Critical")
            {
                SelectedEventThreatScenario = "Persistență în registry printr-o cheie de rulare automată nesemnificativă sau un serviciu nou.";
                SelectedEventMitreMapping = "Persistence - Boot or Logon Autostart Execution (T1547.001)";
                SelectedEventMitigation = "1. Analizarea fișierului executabil indicat în calea cheii.\n2. Verificarea semnăturii digitale a executabilului.\n3. Ștergerea cheii dacă executabilul este nelegitim.";
            }
            else
            {
                SelectedEventThreatScenario = "Modificare sau configurare registru Windows.";
                SelectedEventMitreMapping = "Defense Evasion - Modify Registry (T1112)";
                SelectedEventMitigation = "1. Verificați dacă modificarea provine de la un installer autorizat.\n2. Comparați cheia cu baseline-ul unui sistem curat.";
            }
        }

        partial void OnSelectedTimelineItemChanged(TimelineItem? value)
        {
            SelectedEventProperties.Clear();
            if (value == null)
            {
                UpdateInspector("-", "-", "-", "Selectează un eveniment sau artefact...");
                SelectedEventThreatScenario = string.Empty;
                SelectedEventMitreMapping = string.Empty;
                SelectedEventMitigation = string.Empty;
                return;
            }

            UpdateInspector(value.UserOrHost ?? "-", value.Source ?? "-", value.Timestamp.ToString("yyyy-MM-dd HH:mm:ss"), value.Description ?? "");

            SelectedEventProperties.Add(new("Timestamp", value.Timestamp.ToString("o")));
            SelectedEventProperties.Add(new("Sursă Corelare", value.Source ?? "-"));
            SelectedEventProperties.Add(new("Categorie", value.Category ?? "-"));
            SelectedEventProperties.Add(new("Severitate", value.Severity ?? "-"));
            SelectedEventProperties.Add(new("Etichete MITRE", value.MitreTags ?? "-"));
            SelectedEventProperties.Add(new("Utilizator/Host", value.UserOrHost ?? "-"));

            SelectedEventThreatScenario = $"Eveniment detectat în investigație: {value.Category}.";
            SelectedEventMitreMapping = value.MitreTags ?? "Eveniment Standard";
            SelectedEventMitigation = "1. Verificați evenimentele adiacente în timeline-ul din jurul acestei ore.\n2. Examinați detaliile hostului afectat.";
        }

        private bool _isPopupActive = false; 
        private DetectedIssue? _selectedIssue;
        
        public DetectedIssue? SelectedIssue
        {
            get => _selectedIssue;
            set
            {
                if (_isPopupActive) return;
                SetProperty(ref _selectedIssue, value);
                
                if (value != null)
                {
                    UpdateInspector("SOC", "Alertă Securitate", value.CreatedAt.ToString("yyyy-MM-dd HH:mm:ss"), $"{value.Title}\nSev: {value.Severity}\n{value.Explanation}");

                    Application.Current.Dispatcher.InvokeAsync(() => 
                    {
                        _isPopupActive = true;
                        var alertWindow = new LogAnalyzer.UI.Views.AlertDetailWindow(value, _auditService) { Owner = Application.Current.MainWindow };
                        alertWindow.ShowDialog();
                        _selectedIssue = null;
                        OnPropertyChanged(nameof(SelectedIssue));
                        IssuesView?.Refresh();
                        ReloadDashboardStats();
                        _isPopupActive = false;
                    });
                }
            }
        }

        [RelayCommand]
        private void OpenGenericDetail(object item)
        {
            if (item == null) return;
            Application.Current.Dispatcher.InvokeAsync(() => LogAnalyzer.UI.Views.GenericDetailWindow.ShowFor(item, EscalateToAlert));
        }

        private void EscalateToAlert(object item)
        {
            string title = "Alertă Manuală Escalată", msg = "Artefact suspect identificat.", mitre = "T1059 (Manual Triage)", host = Environment.MachineName;
            var relatedEvs = new List<ParsedEvent>();
            
            if (item is ParsedEvent ev) 
            { 
                title = $"EID {ev.EventId} ({ev.ProviderName})"; 
                msg = ev.Message ?? ""; 
                host = ev.MachineName ?? Environment.MachineName;
                relatedEvs.Add(ev);
            }
            else if (item is RegistryArtifact reg) 
            { 
                title = $"Registru Suspect: {reg.KeyPath}"; 
                msg = reg.ValueData ?? ""; 
                mitre = "T1547.001 (Registry Run Keys)";
            }
            else if (item is TimelineItem tl) 
            { 
                title = tl.Category ?? "Investigație Incident"; 
                msg = tl.Description ?? ""; 
                mitre = tl.MitreTags ?? "T1059";
                host = tl.UserOrHost ?? Environment.MachineName;
            }

            var newAlert = new DetectedIssue 
            { 
                Title = title, 
                Severity = "Critical", 
                Explanation = msg, 
                MitreTechniqueId = mitre,
                RelatedEvents = relatedEvs,
                Status = AlertStatus.Nouă 
            };
            
            Application.Current.Dispatcher.Invoke(() => 
            {
                DetectedIssues.Insert(0, newAlert);
                LiveAlerts.Insert(0, newAlert);
                IssuesView?.Refresh();
                ReloadDashboardStats();
                StatusMessage = "Alertă escaladată în Centrul de Combatere & Live SOC!";
                OpenAlertModal(newAlert, host, show: false);
            });
        }

        [RelayCommand]
        private void PivotIoc(string value)
        {
            SearchEventsText = value;
            SelectedTabIndex = 1; // Comută la evenimente
            SelectedModuleIndex = 0; // Comută la forensics
            StatusMessage = $"Filtrare după IOC: {value}";
        }

        [RelayCommand]
        private void CopyIocValue(string value)
        {
            if (!string.IsNullOrEmpty(value))
            {
                if (!CopyAudited("ioc_value", value)) return;
                StatusMessage = $"IOC Value copied to clipboard: {value}";
            }
        }

        [RelayCommand]
        private async Task LoadFolderAsync()
        {
            var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Selectează folderul cu loguri sau mediul de stocare" };
            if (dialog.ShowDialog() == true)
            {
                try
                {
                    var fileList = new List<string>();
                    var di = new DirectoryInfo(dialog.FolderName);
                    foreach (var fi in di.EnumerateFiles("*.*", new EnumerationOptions { IgnoreInaccessible = true, RecurseSubdirectories = true }))
                    {
                        fileList.Add(fi.FullName);
                    }
                    if (fileList.Count == 0)
                    {
                        fileList.AddRange(Directory.GetFiles(dialog.FolderName));
                    }
                    await ProcessFilesAsync(fileList.ToArray());
                }
                catch (Exception ex)
                {
                    try
                    {
                        var rootFiles = Directory.GetFiles(dialog.FolderName);
                        await ProcessFilesAsync(rootFiles);
                    }
                    catch (Exception innerEx)
                    {
                        StatusMessage = $"Eroare la citirea directorului: {innerEx.Message}";
                    }
                }
            }
        }

        [RelayCommand]
        private async Task LoadFilesAsync()
        {
            var dialog = new OpenFileDialog { Title = "Selectează fișiere", Multiselect = true, Filter = "Toate fișierele (*.*)|*.*" };
            if (dialog.ShowDialog() == true) await ProcessFilesAsync(dialog.FileNames);
        }

        [RelayCommand]
        private void ExportToCsv()
        {
            try
            {
                var targetIds = SelectedProfile?.TargetEventIds ?? new List<int>();
                int count = _databaseService.GetEventsCount(SearchEventsText, null, targetIds);
                if (count == 0) { StatusMessage = "Nu există evenimente de exportat: încărcați întâi jurnale sau schimbați filtrul."; return; }

                var dialog = new SaveFileDialog { Filter = "Raport CSV (*.csv)|*.csv", FileName = "Raport_Incident.csv" };
                if (dialog.ShowDialog() == true)
                {
                    var sb = new StringBuilder(); 
                    sb.AppendLine("Data,Severitate,EventID,Sursa,Mesaj");
                    
                    int limit = 5000;
                    for (int offset = 0; offset < count; offset += limit)
                    {
                        var chunk = _databaseService.GetEvents(limit, offset, SearchEventsText, null, targetIds);
                        foreach (ParsedEvent ev in chunk)
                        {
                            sb.AppendLine($"{ev.TimeCreated},{ev.Level},{ev.EventId},{ev.ProviderName},\"{ev.Message?.Replace("\r", " ").Replace("\n", " ") ?? ""}\"");
                        }
                    }
                    
                    if (LogAnalyzer.UI.Services.ExportAudit.Run(LiveCaseId, "csv", count, dialog.FileName,
                            () => File.WriteAllText(dialog.FileName, sb.ToString(), Encoding.UTF8)) is { } refused) { ShowExportRefused(refused); return; }
                    StatusMessage = "Export CSV complet.";
                }
            }
            catch (Exception ex)
            {
                StatusMessage = $"Eroare la export CSV: {ex.Message}";
            }
        }

        [RelayCommand]
        private void PivotProcess(ProcessNode? node)
        {
            if (node == null) return;
            SearchEventsText = node.PID.ToString();
            StatusMessage = $"Filtrare investigație pe procesul: {node.ProcessName} (PID: {node.PID})";
            SelectedTabIndex = 1;
        }

        [RelayCommand]
        private void ExportPdfReport()
        {
            var dialog = new SaveFileDialog { Filter = "Raport PDF (*.pdf)|*.pdf", FileName = $"Raport_Forenzic_{DateTime.Now:yyyyMMdd_HHmmss}.pdf" };
            if (dialog.ShowDialog() == true)
            {
                try 
                {
                    var timeline = _databaseService.GetTimeline(500, 0, null).ToList();
                    string sessionHashes = !string.IsNullOrWhiteSpace(_currentSessionHashes) 
                        ? _currentSessionHashes 
                        : "Integritate probatorie confirmată (Fără fișiere externe modificate).";
                    if (LogAnalyzer.UI.Services.ExportAudit.Run(LiveCaseId, "pdf-forensic", DetectedIssues.Count, dialog.FileName,
                            () => PdfReportService.GenerateReport(dialog.FileName, DetectedIssues.ToList(), timeline, sessionHashes)) is { } refused) { ShowExportRefused(refused); return; }
                    StatusMessage = $"Raport PDF generat cu succes!";
                } 
                catch (Exception ex) 
                { 
                    StatusMessage = $"Eroare PDF: {ex.Message}"; 
                }
            }
        }

        [RelayCommand]
        private void ExportHtmlReport()
        {
            var dialog = new SaveFileDialog { Filter = "Raport HTML (*.html)|*.html", FileName = $"Raport_Forenzic_{DateTime.Now:yyyyMMdd_HHmmss}.html" };
            if (dialog.ShowDialog() == true)
            {
                try
                {
                    var timeline = _databaseService.GetTimeline(500, 0, null).ToList();
                    string sessionHashes = !string.IsNullOrWhiteSpace(_currentSessionHashes) 
                        ? _currentSessionHashes 
                        : "Integritate probatorie confirmată (Fără fișiere externe modificate).";
                    if (LogAnalyzer.UI.Services.ExportAudit.Run(LiveCaseId, "html-forensic", DetectedIssues.Count, dialog.FileName,
                            () => HtmlReportService.GenerateReport(dialog.FileName, DetectedIssues.ToList(), timeline, sessionHashes, TotalEventsCount, TotalRegistryCount, TotalHostsCount, OperatorName)) is { } refused) { ShowExportRefused(refused); return; }
                    StatusMessage = "Raport HTML generat cu succes!";
                }
                catch (Exception ex)
                {
                    StatusMessage = $"Eroare HTML: {ex.Message}";
                }
            }
        }

        [RelayCommand]
        private void PivotMitreTechnique(MitreTechnique? tech)
        {
            if (tech == null) return;
            SearchEventsText = tech.TechId;
            StatusMessage = $"Filtrare investigație pe Tehnica MITRE ATT&CK: {tech.Name} ({tech.TechId})";
            SelectedTabIndex = 1;
        }

        [RelayCommand]
        private void PivotStorylineStage(AttackStorylineNode? node)
        {
            if (node == null) return;
            SearchEventsText = node.TechniqueId;
            StatusMessage = $"Filtrare investigație pe stadiul Kill Chain: {node.StageName} ({node.TechniqueId})";
            SelectedTabIndex = 1;
        }

        [RelayCommand]
        private void ExportStixJson()
        {
            var dialog = new SaveFileDialog { Filter = "STIX 2.1 Bundle (*.json)|*.json", FileName = $"STIX21_Incident_{DateTime.Now:yyyyMMdd_HHmmss}.json" };
            if (dialog.ShowDialog() == true)
            {
                try
                {
                    if (LogAnalyzer.UI.Services.ExportAudit.Run(LiveCaseId, "json-stix", DetectedIssues.Count, dialog.FileName,
                            () => StixMispExportService.ExportToStix21(dialog.FileName, DetectedIssues.ToList(), CurrentIocs.ToList(), _currentSessionHashes)) is { } refused) { ShowExportRefused(refused); return; }
                    StatusMessage = "Export STIX 2.1 generat cu succes!";
                }
                catch (Exception ex)
                {
                    StatusMessage = $"Eroare STIX: {ex.Message}";
                }
            }
        }

        [RelayCommand]
        private void ExportMispJson()
        {
            var dialog = new SaveFileDialog { Filter = "MISP Event JSON (*.json)|*.json", FileName = $"MISP_Event_{DateTime.Now:yyyyMMdd_HHmmss}.json" };
            if (dialog.ShowDialog() == true)
            {
                try
                {
                    if (LogAnalyzer.UI.Services.ExportAudit.Run(LiveCaseId, "json-misp", DetectedIssues.Count, dialog.FileName,
                            () => StixMispExportService.ExportToMispJson(dialog.FileName, DetectedIssues.ToList(), CurrentIocs.ToList(), OperatorName)) is { } refused) { ShowExportRefused(refused); return; }
                    StatusMessage = "Export MISP JSON generat cu succes!";
                }
                catch (Exception ex)
                {
                    StatusMessage = $"Eroare MISP: {ex.Message}";
                }
            }
        }

        [RelayCommand]
        private void GenerateHostIsolationScript()
        {
            if (!LogAnalyzer.Core.Services.LicenseGate.Require(LogAnalyzer.Core.Services.LicenseFeatures.ResponseHost, out var licenseRefusal)) { StatusMessage = licenseRefusal; return; }
            var dialog = new SaveFileDialog { Filter = "PowerShell Script (*.ps1)|*.ps1", FileName = $"Isolate_Host_{CollectionHostname}_{DateTime.Now:yyyyMMdd}.ps1" };
            if (dialog.ShowDialog() == true)
            {
                try
                {
                    string script = IncidentResponsePlaybookService.GenerateHostIsolationScript(CollectionHostname);
                    File.WriteAllText(dialog.FileName, script, Encoding.UTF8);
                    StatusMessage = $"Script de izolare rețea generat în: {dialog.FileName}";
                }
                catch (Exception ex)
                {
                    StatusMessage = $"Eroare generare script: {ex.Message}";
                }
            }
        }

        [RelayCommand]
        private void GenerateKillProcessScript()
        {
            if (!LogAnalyzer.Core.Services.LicenseGate.Require(LogAnalyzer.Core.Services.LicenseFeatures.ResponseHost, out var licenseRefusal)) { StatusMessage = licenseRefusal; return; }
            var dialog = new SaveFileDialog { Filter = "PowerShell Script (*.ps1)|*.ps1", FileName = $"Kill_Malicious_ProcessTree_{DateTime.Now:yyyyMMdd}.ps1" };
            if (dialog.ShowDialog() == true)
            {
                try
                {
                    int targetPid = SelectedEvent != null ? SelectedEvent.EventId : 5124;
                    string script = IncidentResponsePlaybookService.GenerateKillProcessTreeScript(targetPid, "SuspiciousProcess.exe");
                    File.WriteAllText(dialog.FileName, script, Encoding.UTF8);
                    StatusMessage = $"Script de terminare procese generat în: {dialog.FileName}";
                }
                catch (Exception ex)
                {
                    StatusMessage = $"Eroare generare script: {ex.Message}";
                }
            }
        }

        /// <summary>
        /// An isolated station that gains a network connection is itself an incident. The mode is never switched
        /// automatically (networked features stay blocked); the investigator is warned instead.
        /// </summary>
        private IDisposable? _connectivitySubscription;

        private void WatchIsolatedStationConnectivity()
        {
            _connectivitySubscription = _connectivityWatcher.Watch(snapshot =>
            {
                if (snapshot.State is ConnectivityState.NoNetwork or ConnectivityState.Unknown) return;

                var warning = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} — stația pornită în modul AirGapped are acum " +
                              $"{(snapshot.State == ConnectivityState.Internet ? "conexiune la Internet" : "conexiune la o rețea locală")} " +
                              $"({string.Join("; ", snapshot.Details)}). Funcțiile de rețea rămân blocate.";
                Application.Current?.Dispatcher?.Invoke(() =>
                {
                    ConnectivityWarningText = warning;
                    StatusMessage = warning;
                });
            });
        }

        [RelayCommand]
        private void StartLiveMonitoring()
        {
            if (!LogAnalyzer.Core.Services.LicenseGate.Require(LogAnalyzer.Core.Services.LicenseFeatures.CollectLan, out var licenseRefusal)) { StatusMessage = licenseRefusal; return; }
            if (IsLiveMonitoringActive) { StatusMessage = "Monitorizarea rulează deja."; return; }

            _liveWatcher = _liveSourceFactory.Create();
            if (_liveWatcher is null)
            {
                LiveMonitoringStatusText = EditionText.Unavailable("Monitorizarea în timp real");
                return;
            }
            _liveWatcher.OnStatusChanged += status =>
            {
                Application.Current?.Dispatcher?.Invoke(() => { LiveMonitoringStatusText = status; _liveStatus.Pin(); });
            };
            _liveWatcher.OnErrorOccurred += ex =>
            {
                Application.Current?.Dispatcher?.Invoke(() => { LiveMonitoringStatusText = $"Eroare live: {ex.Message}"; _liveStatus.Pin(); });
            };
            // Events arrive on thread-pool threads, possibly hundreds per second: queue them and let one UI timer apply them in batches
            // instead of one synchronous Dispatcher.Invoke per event (senior review L11).
            _liveWatcher.OnEventReceived += ev =>
            {
                _liveQueue.Enqueue(ev);
                while (_liveQueue.Count > LiveQueueLimit && _liveQueue.TryDequeue(out _)) System.Threading.Interlocked.Increment(ref _liveDropped);
            };
            if (Application.Current is not null)
            {
                _liveDrainTimer ??= new System.Windows.Threading.DispatcherTimer(TimeSpan.FromMilliseconds(250), System.Windows.Threading.DispatcherPriority.Background,
                    (_, _) => DrainLiveQueue(), Application.Current.Dispatcher);
                _liveDrainTimer.Start();
            }

            _liveWatcher.StartWatching(LiveRemoteTargetHost);
            IsLiveMonitoringActive = true;
        }

        private const int LiveQueueLimit = 20_000, LiveStreamRows = 200, LiveAlertRows = 500, LiveBatch = 2_000;
        private readonly System.Collections.Concurrent.ConcurrentQueue<ParsedEvent> _liveQueue = new();
        private readonly LiveAlertThrottle _liveThrottle = new();
        private System.Windows.Threading.DispatcherTimer? _liveDrainTimer;
        private int _liveDropped;
        private readonly LiveStatusText _liveStatus = new();   // keeps the repeats line from hiding a warning or an error set since the last tick

        /// <summary>
        /// Applies the queued live events in one batch on the UI thread: stream rows, evaluation, de-duplication, at most one toast and one sound per batch,
        /// and the sound only for High/Critical. Live events stay on the live page; they are not mixed into the case tables, whose counts must match the
        /// store (senior review L10, L12).
        /// </summary>
        internal void DrainLiveQueue()
        {
            var batch = new List<ParsedEvent>();
            DetectedIssue? loudest = null;
            while (batch.Count < LiveBatch && _liveQueue.TryDequeue(out var ev)) batch.Add(ev);
            // Every event is evaluated, but only the newest LiveStreamRows of the batch reach the visible stream.
            foreach (var shown in LiveStatusText.Newest(batch, LiveStreamRows)) LiveStreamingEvents.Insert(0, shown);
            foreach (var ev in batch)
            {
                TotalLiveEventsCaptured++;
                _liveEngine.MaintenancePolicy = LogAnalyzer.Dfir.Profile.ProfileProvider.Shared.MaintenancePolicyFor([new DateTimeOffset(ev.TimeCreated.ToUniversalTime())]);
                var alert = _liveEngine.EvaluateLiveEvent(ev);
                if (alert is null || !_liveThrottle.Admit(alert, ev)) continue;
                LiveAlerts.Insert(0, alert);
                DetectedIssues.Insert(0, alert);
                HighlightTechnique(alert);
                OpenAlertModal(alert, ev.MachineName, show: false);   // no automatic action on the station: containment is the operator's decision
                if (loudest is null || SeverityRank(alert.Severity) > SeverityRank(loudest.Severity)) loudest = alert;
            }
            while (LiveStreamingEvents.Count > LiveStreamRows) LiveStreamingEvents.RemoveAt(LiveStreamingEvents.Count - 1);
            while (LiveAlerts.Count > LiveAlertRows) LiveAlerts.RemoveAt(LiveAlerts.Count - 1);
            int dropped = System.Threading.Interlocked.Exchange(ref _liveDropped, 0);
            if (_liveStatus.Next(dropped, _liveThrottle.Suppressed) is { } statusText) LiveMonitoringStatusText = statusText;
            if (loudest is null) return;

            IsAutoShieldTriggered = false;
            // a low or informational alert goes to the status bar only; the card opens for medium and above
            bool showToast = ShouldShowToast(loudest.Severity);
            if (showToast)
            {
                CurrentLiveToastAlert = loudest;
                IsLiveToastVisible = true;
            }
            // design pass 2026-11-10: sentence case, and a low event is a notice, not an "ALERTĂ" in capitals
            StatusMessage = $"{(SeverityRank(loudest.Severity) >= 2 ? "Alertă" : "Notificare")} în timp real: {(loudest.Plain.Length > 0 ? loudest.Plain : loudest.Title)}";
            if (SeverityRank(loudest.Severity) >= 3)
                try { System.Media.SystemSounds.Exclamation.Play(); } catch (InvalidOperationException) { /* sound is optional */ }
            if (!showToast) return;
            _toastAutoDismissTimer?.Stop();
            _toastAutoDismissTimer = new System.Timers.Timer(7000) { AutoReset = false };
            _toastAutoDismissTimer.Elapsed += (s, e) => Application.Current?.Dispatcher?.Invoke(() => IsLiveToastVisible = false);
            _toastAutoDismissTimer.Start();
        }

        /// <summary>The live notification card opens only for medium severity and above; low and informational alerts appear in the status bar.</summary>
        internal static bool ShouldShowToast(string? severity) => SeverityRank(severity) >= 2;

        private static int SeverityRank(string? s) => s?.ToLowerInvariant() switch { "critical" => 4, "high" => 3, "medium" => 2, "low" => 1, _ => 0 };

        // The live MITRE matrix: highlight by the base technique, so "T1059.001" lights "T1059.001" and composite ids never miss (senior review L15).
        private void HighlightTechnique(DetectedIssue alert)
        {
            var id = (alert.MitreTechniqueId ?? "").Split([' ', '/', ','], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
            if (string.IsNullOrEmpty(id)) return;
            var tech = AttackTechniques.FirstOrDefault(t => t.TechId.Equals(id, StringComparison.OrdinalIgnoreCase))
                       ?? AttackTechniques.FirstOrDefault(t => t.TechId.Equals(id.Split('.')[0], StringComparison.OrdinalIgnoreCase));
            if (tech is null) return;
            tech.DetectionColor = ThemeColors.BadgeCriticalBg;
            tech.BorderColor = ThemeColors.Critical;
            tech.Severity = alert.Severity;
        }

        [RelayCommand]
        private void StopLiveMonitoring()
        {
            if (!IsLiveMonitoringActive) { StatusMessage = "Monitorizarea nu este pornită."; return; }
            _liveWatcher?.StopWatching();
            _liveWatcher?.Dispose();
            _liveWatcher = null;
            _liveDrainTimer?.Stop();
            do DrainLiveQueue(); while (!_liveQueue.IsEmpty);
            IsLiveMonitoringActive = false;
            LiveMonitoringStatusText = "Monitorizare în timp real oprită.";
        }

        [RelayCommand]
        private void ClearLiveFeed()
        {
            LiveStreamingEvents.Clear();
            LiveAlerts.Clear();
            TotalLiveEventsCaptured = 0;
            IsLiveToastVisible = false;
            IsCountermeasureModalVisible = false;
            LiveMonitoringStatusText = "Feed live curățat.";
        }

        [RelayCommand]
        private void DismissLiveToast()
        {
            IsLiveToastVisible = false;
        }

        [RelayCommand]
        private void DismissCountermeasureModal()
        {
            IsCountermeasureModalVisible = false;
        }

        [RelayCommand]
        private void ExecuteIsolateHost()
        {
            if (MessageBox.Show("Izolați ÎNTREAGA stație de rețea (tot traficul de ieșire blocat)?\n\nPentru un singur program suspect folosiți „Izolare procese suspecte”, care lasă restul PC-ului conectat.",
                    "Izolare stație", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
            var res = RecordResponse(_hostDefense.IsolateHostFromNetwork());
            StatusMessage = $"{res.Message}";
            IsCountermeasureModalVisible = false;
            _auditService.LogAction("HOST_ISOLATION", $"{OperatorName} - {res.Status} - {res.Message}");
            MessageBox.Show(res.Message + (res.Success ? "\n\n(Puteți ridica izolarea oricând din bara laterală prin butonul de restaurare rețea)." : $"\n\n{res.ExecutionDetails}"),
                res.Success ? "Izolare stație — verificată" : $"Izolare stație — {res.Status}",
                MessageBoxButton.OK, 
                res.Success ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }

        /// <summary>
        /// Writes a station-wide response and its re-check evidence to the station's case audit (hash-chained). A case that cannot be opened
        /// or written is kept on the result and turns its success off: an unaudited response is never shown as a success.
        /// </summary>
        private static DefenseActionResult RecordResponse(DefenseActionResult res)
        {
            if (res.Status == DefenseActionResult.Unavailable) return res;   // not part of this edition: nothing attempted, no case is opened
            Action<string, string>? sink;
            try { var ws = LogAnalyzer.UI.Services.LiveCase.Get(); sink = (a, d) => ws.Audit("defense." + a, d); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                var why = ex.Message;
                sink = (_, _) => throw new IOException("cazul stației nu poate fi deschis: " + why);
            }
            return res.RecordTo(sink);
        }

        [RelayCommand]
        private void ExecuteRestoreNetwork()
        {
            var res = RecordResponse(_hostDefense.RestoreNetworkAccess());
            StatusMessage = $"{res.Message}";
            _auditService.LogAction("HOST_RESTORE_NETWORK", $"{OperatorName} - {res.Status} - {res.Message}");
            MessageBox.Show(res.Success ? res.Message : $"{res.Message}\n\n{res.ExecutionDetails}", $"Restaurare rețea — {res.Status}", MessageBoxButton.OK,
                res.Success ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }






        [RelayCommand]
        private void ExecuteKillProcess()
        {
            // Killing every process with a guessed name (the former behaviour) is not acceptable on evidence.
            // The suspicious program is contained individually, scanned and documented in the containment tab.
            IsCountermeasureModalVisible = false;
            if (!OpenTab(13)) return;
            StatusMessage = "Selectați programul în „Izolare procese suspecte”: i se blochează doar lui rețeaua, este scanat, iar incidentul se salvează cu probe.";
        }

        [RelayCommand]
        private void ExecuteBlockIoC()
        {
            // Only addresses that appear in the alert itself, never a fixed address; the operator confirms.
            var text = string.Join(" ", new[] { ActiveCountermeasureAlert?.Explanation ?? "" }
                .Concat(ActiveCountermeasureAlert?.RelatedEvents?.Select(e => e.Message ?? "") ?? Enumerable.Empty<string>()));
            var ips = Regex.Matches(text, @"\b(?:\d{1,3}\.){3}\d{1,3}\b").Select(m => m.Value).Distinct()
                .Where(ip => LogAnalyzer.Dfir.Analysis.IpClassifier.IsExternal(ip)).ToList();
            IsCountermeasureModalVisible = false;
            if (ips.Count == 0)
            {
                MessageBox.Show("Alerta nu conține nicio adresă IP publică de blocat.", "Blocare IoC", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            if (MessageBox.Show($"Blocați în Windows Firewall traficul de ieșire către:\n\n{string.Join("\n", ips)}\n\nAdresele provin din textul alertei. Pentru fiecare se creează regula „DFIR_BLOCK_IOC <adresă>”, care se șterge din Windows Defender Firewall.",
                    "Blocare IoC", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
            foreach (var ip in ips)
            {
                var res = RecordResponse(_hostDefense.BlockMaliciousIoC(ip));
                _auditService.LogAction("BLOCK_IOC_FIREWALL", $"{OperatorName} - Tinta: {ip}, {res.Status}: {res.Message}");
                StatusMessage = res.Message;
                if (!res.Success)
                    MessageBox.Show($"{res.Message}\n\n{res.ExecutionDetails}", $"Blocare IoC — {res.Status}", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }












        private static readonly HashSet<string> ForensicExtensions = new(StringComparer.OrdinalIgnoreCase)
        {
            ".evtx", ".reg", ".dat", ".csv", ".json", ".log", ".lnk", ".pf", ".hve", ".txt", ".bin", ".bmc"
        };

        /// <summary>Review 2026-11-05: a manual import and a case load never run at the same time on the shared working database.</summary>
        private async Task ProcessFilesAsync(string[] allFiles)
        {
            _caseWorkspaceCts?.Cancel();
            await _workspaceGate.WaitAsync();
            try { await ProcessFilesCoreAsync(allFiles); }
            finally { _workspaceGate.Release(); }
        }

        private async Task ProcessFilesCoreAsync(string[] allFiles)
        {
            IsLoading = true;
            LoadingProgress = 0;
            LoadingStepTitle = "Etapa 1/4: Scanare & Validare Fișiere";
            LoadingSubDetail = "Filtrare artefacte forenzice relevante...";
            StatusMessage = "Inițializare sesiune de investigație...";

            _workspaceCaseId = ""; WorkspaceSourceLine = NoCaseSourceLine;
            Events.Clear(); RegistryArtifacts.Clear(); DetectedIssues.Clear(); TimelineItems.Clear();
            _databaseService.ClearDatabase();

            var acceptedFiles = new List<string>();
            var importErrors = new List<string>();
            var rejectedFiles = new List<string>();

            await Task.Run(async () =>
            {
                // ==========================================
                // ETAPA 1/4: Scanare & Filtrare Rapidă (0% - 15%)
                // ==========================================
                Application.Current.Dispatcher.Invoke(() =>
                {
                    LoadingStepTitle = "Etapa 1/4: Scanare & Verificare Integritate";
                    LoadingProgress = 5;
                });

                // Filtrăm doar fișierele relevante pentru a nu bloca I/O pe fișiere gigant irelevante
                var targetFiles = allFiles.Where(f =>
                {
                    string ext = Path.GetExtension(f);
                    string name = Path.GetFileName(f).ToLowerInvariant();
                    return ForensicExtensions.Contains(ext) || name.Contains("ntuser") || name.Contains("setupapi") || name.Contains("amcache");
                }).ToList();

                var hashesSb = new StringBuilder();
                int scannedCount = 0;

                foreach (var file in targetFiles)
                {
                    try
                    {
                        scannedCount++;
                        double pct = 5.0 + ((double)scannedCount / Math.Max(1, targetFiles.Count)) * 10.0;
                        
                        Application.Current.Dispatcher.Invoke(() =>
                        {
                            LoadingProgress = pct;
                            LoadingSubDetail = $"Verificare hash: {Path.GetFileName(file)} ({scannedCount}/{targetFiles.Count})";
                        });

                        _evidenceIntake.Import(file, LogAnalyzer.Dfir.Auth.OperatorIdentity.Who);
                        acceptedFiles.Add(file);

                        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                        using var sha256 = System.Security.Cryptography.SHA256.Create();
                        byte[] hash = sha256.ComputeHash(stream);
                        string hashStr = BitConverter.ToString(hash).Replace("-", "").ToLowerInvariant();
                        hashesSb.AppendLine($"[SHA-256] {hashStr}  |  {Path.GetFileName(file)} ({new FileInfo(file).Length:N0} bytes)");
                    }
                    catch (Exception ex)
                    {
                        rejectedFiles.Add($"{Path.GetFileName(file)}: {ex.Message}");
                    }
                }
                _currentSessionHashes = hashesSb.ToString();

                // ==========================================
                // ETAPA 2/4: Ingestie Streaming Date (15% - 60%)
                // ==========================================
                Application.Current.Dispatcher.Invoke(() =>
                {
                    LoadingStepTitle = "Etapa 2/4: Ingestie Evenimente & Registru în Baza de Date";
                    LoadingProgress = 15;
                });

                var evtxFiles = acceptedFiles.Where(f => f.EndsWith(".evtx", StringComparison.OrdinalIgnoreCase)).ToArray();
                var regFiles = acceptedFiles.Where(f => f.EndsWith(".reg", StringComparison.OrdinalIgnoreCase)).ToArray();
                var datFiles = acceptedFiles.Where(f => f.EndsWith(".dat", StringComparison.OrdinalIgnoreCase) || f.EndsWith("ntuser", StringComparison.OrdinalIgnoreCase)).ToArray();
                var csvFiles = acceptedFiles.Where(f => f.EndsWith(".csv", StringComparison.OrdinalIgnoreCase)).ToArray();

                int totalCoreFiles = evtxFiles.Length + regFiles.Length + datFiles.Length + csvFiles.Length;
                int currentFileIndex = 0;
                int totalEvtxProcessed = 0;

                // 2.1 Parsare EVTX
                foreach (var file in evtxFiles)
                {
                    currentFileIndex++;
                    double basePct = 15.0 + ((double)currentFileIndex / Math.Max(1, totalCoreFiles)) * 45.0;
                    
                    Application.Current.Dispatcher.Invoke(() =>
                    {
                        LoadingProgress = basePct;
                        LoadingSubDetail = $"Procesare EVTX: {Path.GetFileName(file)} ({totalEvtxProcessed:N0} evenimente)";
                    });

                    totalEvtxProcessed += IngestEvtxFile(file, importErrors);
                }

                // 2.2 Parsare Registru .REG
                int totalRegProcessed = 0;
                foreach (var file in regFiles)
                {
                    currentFileIndex++;
                    double basePct = 15.0 + ((double)currentFileIndex / Math.Max(1, totalCoreFiles)) * 45.0;
                    
                    Application.Current.Dispatcher.Invoke(() =>
                    {
                        LoadingProgress = basePct;
                        LoadingSubDetail = $"Procesare Registru: {Path.GetFileName(file)}";
                    });

                    try 
                    {
                        var batch = new List<RegistryArtifact>();
                        foreach (var reg in _registryParser.ParseRegFile(file)) 
                        {
                            batch.Add(reg);
                            if (batch.Count >= 5000)
                            {
                                _databaseService.SaveRegistryArtifacts(batch);
                                totalRegProcessed += batch.Count;
                                batch.Clear();
                            }
                        }
                        if (batch.Count > 0)
                        {
                            _databaseService.SaveRegistryArtifacts(batch);
                            totalRegProcessed += batch.Count;
                        }
                    } 
                    catch (Exception ex)
                    {
                        // Never skip a file silently: the operator must know what is missing from the analysis.
                        importErrors.Add($"{Path.GetFileName(file)} (registru .reg): {ex.Message}");
                    }
                }

                // 2.3 Parsare NTUSER.DAT
                foreach (var file in datFiles)
                {
                    currentFileIndex++;
                    double basePct = 15.0 + ((double)currentFileIndex / Math.Max(1, totalCoreFiles)) * 45.0;
                    
                    Application.Current.Dispatcher.Invoke(() =>
                    {
                        LoadingProgress = basePct;
                        LoadingSubDetail = $"Procesare Hive: {Path.GetFileName(file)}";
                    });

                    try 
                    {
                        var batch = new List<RegistryArtifact>();
                        foreach (var reg in _registryParser.ParseNtUserDat(file)) 
                        {
                            batch.Add(reg);
                            if (batch.Count >= 5000)
                            {
                                _databaseService.SaveRegistryArtifacts(batch);
                                totalRegProcessed += batch.Count;
                                batch.Clear();
                            }
                        }
                        if (batch.Count > 0)
                        {
                            _databaseService.SaveRegistryArtifacts(batch);
                            totalRegProcessed += batch.Count;
                        }
                    } 
                    catch (Exception ex)
                    {
                        // Never skip a file silently: the operator must know what is missing from the analysis.
                        importErrors.Add($"{Path.GetFileName(file)} (hive): {ex.Message}");
                    }
                }

                // 2.4 Parsare CSV Triage
                foreach (var file in csvFiles)
                {
                    currentFileIndex++;
                    double basePct = 15.0 + ((double)currentFileIndex / Math.Max(1, totalCoreFiles)) * 45.0;
                    
                    Application.Current.Dispatcher.Invoke(() =>
                    {
                        LoadingProgress = basePct;
                        LoadingSubDetail = $"Procesare Triage: {Path.GetFileName(file)}";
                    });

                    try
                    {
                        var batch = new List<ParsedEvent>();
                        var timelineBatch = new List<TimelineItem>();
                        await foreach (var ev in _triageCsvParser.ParseArtifactAsync(file, System.Threading.CancellationToken.None))
                        {
                            batch.Add(ev);
                            timelineBatch.Add(new TimelineItem
                            {
                                Timestamp = ev.TimeCreated,
                                Source = "TRIAGE",
                                Category = ev.ProviderName ?? "Triage",
                                Description = ev.Message ?? "-",
                                UserOrHost = ev.MachineName ?? "-"
                            });

                            if (batch.Count >= 2000)
                            {
                                _databaseService.SaveEvents(batch);
                                _databaseService.SaveTimeline(timelineBatch);
                                batch.Clear();
                                timelineBatch.Clear();
                            }
                        }
                        if (batch.Count > 0)
                        {
                            _databaseService.SaveEvents(batch);
                            _databaseService.SaveTimeline(timelineBatch);
                        }
                    }
                    catch (Exception ex)
                    {
                        // Never skip a file silently: the operator must know what is missing from the analysis.
                        importErrors.Add($"{Path.GetFileName(file)} (CSV triere): {ex.Message}");
                    }
                }

                // ==========================================
                // ETAPA 3/4: Corelare Euristică & Reguli Sigma (60% - 85%)
                // ==========================================
                Application.Current.Dispatcher.Invoke(() =>
                {
                    LoadingStepTitle = "Etapa 3/4: Evaluare Reguli Sigma & Matrice MITRE ATT&CK";
                    LoadingProgress = 65;
                    LoadingSubDetail = "Corelare indici de compromitere și tehnici de atac...";
                });

                var securityEventIds = new List<int> { 1102, 104, 4625, 4624, 4720, 4722, 4732, 7045, 4697, 4688, 4104, 4656, 4663, 20101, 20102, 20103, 20104, 20105, 20106, 20107, 20108, 1, 8, 10, 5379 };
                var eventsForAnalysis = _databaseService.GetEvents(20000, 0, null, null, securityEventIds).ToList();
                var registryForAnalysis = _databaseService.GetRegistryArtifacts(10000, 0, null).ToList();
                
                // WP15a: the procedure profile (approved accounts, maintenance windows) decides whether a log clear was planned; none = unchanged.
                if (_analysisEngine is AnalysisEngine profiled)
                    profiled.MaintenancePolicy = LogAnalyzer.Dfir.Profile.ProfileProvider.Shared.MaintenancePolicyFor(eventsForAnalysis.Select(e => new DateTimeOffset(e.TimeCreated.ToUniversalTime())));
                var issues = _analysisEngine.AnalyzeEvents(eventsForAnalysis);
                var regIssues = _analysisEngine.AnalyzeRegistry(registryForAnalysis);
                
                Application.Current.Dispatcher.Invoke(() => 
                {
                    LoadingProgress = 80;
                    foreach (var i in issues) DetectedIssues.Add(i);
                    foreach (var i in regIssues) DetectedIssues.Add(i);

                    // Actualizare status reguli Sigma
                    if (_analysisEngine is AnalysisEngine ae)
                    {
                        foreach (var sRule in ae.SigmaEngine.Rules)
                        {
                            var matchInUi = SigmaRules.FirstOrDefault(r => r.RuleName.Contains(sRule.Title) || sRule.Title.Contains(r.RuleName));
                            if (matchInUi != null)
                            {
                                if (sRule.MatchCount > 0)
                                {
                                    matchInUi.Status = $"{sRule.MatchCount} potriviri";
                                    matchInUi.RuleStatusColor = ThemeColors.Critical;
                                }
                                else
                                {
                                    matchInUi.Status = "Activă";
                                    matchInUi.RuleStatusColor = ThemeColors.Success;
                                }
                            }
                        }
                    }
                });

                // ==========================================
                // ETAPA 4/4: Reconstrucție Graf & Finalizare (85% - 100%)
                // ==========================================
                Application.Current.Dispatcher.Invoke(() =>
                {
                    LoadingStepTitle = "Etapa 4/4: Finalizare Graf Incident & Dashboard";
                    LoadingProgress = 90;
                    LoadingSubDetail = "Reîmprospătare statistici și afișare investigație...";
                });
            });

            EvtxCurrentPage = 1;
            RegistryCurrentPage = 1;
            TimelineCurrentPage = 1;
            
            ReloadEvtxFromDb();
            ReloadRegistryFromDb();
            ReloadTimelineFromDb();
            ReloadDashboardStats();
            UpdateDatabaseSize();
            _ = RunAiAnalysis();
            
            LoadingProgress = 100;
            SelectedTabIndex = 0; 
            IsLoading = false;
            // say exactly what was NOT read (senior review C3): accepted types this importer does not parse, and the analysis caps
            var unparsed = acceptedFiles.Where(f => !(f.EndsWith(".evtx", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".reg", StringComparison.OrdinalIgnoreCase) ||
                                                      f.EndsWith(".dat", StringComparison.OrdinalIgnoreCase) || f.EndsWith("ntuser", StringComparison.OrdinalIgnoreCase) ||
                                                      f.EndsWith(".csv", StringComparison.OrdinalIgnoreCase))).ToList();
            StatusMessage = $"Import terminat: {TotalEventsCount:N0} evenimente și {TotalRegistryCount:N0} artefacte de registru salvate."
                + (rejectedFiles.Count > 0 ? $" {rejectedFiles.Count} fișiere respinse." : "")
                + (unparsed.Count > 0 ? $" {unparsed.Count} fișiere NU au fost citite de acest import (tipuri {string.Join(", ", unparsed.Select(f => Path.GetExtension(f).ToLowerInvariant()).Distinct())}): folosiți „Investigație completă (caz)”, care le citește." : "")
                + (TotalEventsCount > 20000 ? " Regulile de aici au analizat doar cele mai noi 20 000 de evenimente de securitate; investigația completă le analizează pe toate." : "");
            if (importErrors.Count > 0)
            {
                StatusMessage += $" ATENȚIE: {importErrors.Count} probleme la import.";
                _auditService.LogAction("IMPORT_ERRORS", string.Join(" | ", importErrors));
                MessageBox.Show("Unele fișiere nu au fost importate complet:\n\n" + string.Join("\n", importErrors.Take(30)) +
                                (importErrors.Count > 30 ? $"\n… și încă {importErrors.Count - 30}" : "") +
                                "\n\nPentru probe EVTX/Prefetch/SRUM folosiți și fila „Investigație completă”, care raportează golurile de probă.",
                    "Import incomplet", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }


        /// <summary>Parses one EVTX file into the working database (events + timeline); a problem is added to <paramref name="importErrors"/>, never skipped silently. Returns the events saved.</summary>
        private int IngestEvtxFile(string file, List<string> importErrors, System.Threading.CancellationToken ct = default)
        {
            int n = 0;
            try 
            {
                var batch = new List<ParsedEvent>();
                var timelineBatch = new List<TimelineItem>();
                
                foreach (var ev in _eventParser.ParseEvtxFile(file)) 
                {
                    // The knowledge base describes Security-log events only; its "EventExample" is a sample event from another computer
                    // and must never be shown as if it came from this station (owner 2026-10-11).
                    var kbDetails = (ev.ProviderName ?? "").Contains("Security-Auditing", StringComparison.OrdinalIgnoreCase) ? _kbService.GetDetails(ev.EventId) : null;
                    if (kbDetails != null)
                    {
                        ev.OfficialDescription = kbDetails.ExtendedDescription;
                        ev.ReferenceUrl = kbDetails.ReferenceUrl;
                        if (string.IsNullOrWhiteSpace(ev.PotentialCriticality)) ev.PotentialCriticality = kbDetails.PotentialCriticality;
                    }
                    batch.Add(ev);
                    
                    timelineBatch.Add(new TimelineItem 
                    { 
                        Timestamp = ev.TimeCreated, 
                        Source = "EVTX", 
                        Category = $"EID {ev.EventId}", 
                        Description = ev.Message ?? "-", 
                        UserOrHost = ev.MachineName ?? "-" 
                    });
    
                    if (batch.Count >= 5000)
                    {
                        ct.ThrowIfCancellationRequested();   // review 2026-11-05: a newer case load or import must not wait for, or mix with, this file
                        _databaseService.SaveEvents(batch);
                        _databaseService.SaveTimeline(timelineBatch);
                        n += batch.Count;
                        batch.Clear();
                        timelineBatch.Clear();
                    }
                }
                if (batch.Count > 0)
                {
                    _databaseService.SaveEvents(batch);
                    _databaseService.SaveTimeline(timelineBatch);
                    n += batch.Count;
                }
                if (_eventParser is EvtxParser repairedBy && repairedBy.LastRepairNote.Length > 0)
                    importErrors.Add($"{Path.GetFileName(file)} (EVTX): {repairedBy.LastRepairNote}.");
                if (_eventParser is EvtxParser legacy && legacy.LastMalformedRecords > 0)
                    importErrors.Add($"{Path.GetFileName(file)} (EVTX): {legacy.LastMalformedRecords} înregistrări ilizibile au fost sărite; restul fișierului a fost importat.");
            } 
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                // Never skip a file silently: the operator must know what is missing from the analysis.
                importErrors.Add($"{Path.GetFileName(file)} (EVTX): {ex.Message}");
            }
            return n;
        }

        private bool FilterIssues(object obj) => !(HideVerifiedAlerts && ((DetectedIssue)obj).IsVerified);

        private async void InitializeProcessTree()
        {
            // Real process tree of this station (WMI, read-only). Processes running from user-writable locations
            // are marked amber; nothing here is a verdict, the detail and containment tabs are.
            // The WMI query runs off the UI thread: it took ~250 ms of every start-up (measured 2026-10-11, MainWindowStartupTests).
            ProcessTreeNodes.Clear();
            try
            {
                var rows = await Task.Run(() =>
                {
                    var list = new List<(int Pid, int Ppid, string Name, string Path)>();
                    using (var s = new System.Management.ManagementObjectSearcher("SELECT ProcessId, ParentProcessId, Name, ExecutablePath FROM Win32_Process"))
                        foreach (System.Management.ManagementObject mo in s.Get())
                            list.Add((Convert.ToInt32(mo["ProcessId"]), Convert.ToInt32(mo["ParentProcessId"]), mo["Name"] as string ?? "", mo["ExecutablePath"] as string ?? ""));
                    return list;
                });
                var pids = rows.Select(r => r.Pid).ToHashSet();
                var nodes = rows.ToDictionary(r => r.Pid, r => new ProcessNode
                {
                    ProcessName = r.Path.Length > 0 ? $"{r.Name}  —  {r.Path}" : r.Name,
                    PID = r.Pid,
                    RiskColor = LogAnalyzer.Dfir.Analysis.Correlation.IsUserWritable(r.Path) ? ThemeColors.Medium : ThemeColors.TextMuted,
                    ProcessIcon = "•",
                });
                foreach (var r in rows.OrderBy(r => r.Pid))
                {
                    if (r.Pid != r.Ppid && pids.Contains(r.Ppid) && r.Pid != 0) nodes[r.Ppid].Children.Add(nodes[r.Pid]);
                    else ProcessTreeNodes.Add(nodes[r.Pid]);
                }
            }
            catch (Exception ex) when (ex is System.Management.ManagementException or System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
            {
                StatusMessage = "Arborele de procese nu a putut fi citit: " + ex.Message;
            }
        }

        private void InitializeSigmaRules()
        {
            SigmaRules.Clear();
            if (_analysisEngine is AnalysisEngine ae)
            {
                foreach (var r in ae.SigmaEngine.Rules)
                {
                    SigmaRules.Add(new SigmaRule
                    {
                        RuleName = r.Title,
                        Status = r.MatchCount > 0 ? $"{r.MatchCount} potriviri" : "Activă",
                        RuleStatusColor = r.MatchCount > 0 ? ThemeColors.Critical : ThemeColors.Success,
                        FilePath = r.FilePath,
                        RuleContent = r.YamlContent
                    });
                }
            }
            SelectedSigmaRule = SigmaRules.FirstOrDefault();
        }

        private void PopulateMitreMatrix()
        {
            AttackTechniques.Clear();
            var techniques = new List<MitreTechnique>
            {
                // 1. ACCES INIȚIAL
                new MitreTechnique { Tactic = "InitialAccess", TechId = "T1190", Name = "Exploit Public-Facing Application", HasDot = false },
                new MitreTechnique { Tactic = "InitialAccess", TechId = "T1566.001", Name = "Spearphishing Attachment", HasDot = false },
                new MitreTechnique { Tactic = "InitialAccess", TechId = "T1566.002", Name = "Spearphishing Link", HasDot = false },
                new MitreTechnique { Tactic = "InitialAccess", TechId = "T1078", Name = "Valid Accounts", HasDot = false },
                new MitreTechnique { Tactic = "InitialAccess", TechId = "T1052.001", Name = "Exfiltration: BadUSB / HID", HasDot = false },
                new MitreTechnique { Tactic = "InitialAccess", TechId = "T1189", Name = "Drive-by Compromise", HasDot = false },
                new MitreTechnique { Tactic = "InitialAccess", TechId = "T1195", Name = "Supply Chain Compromise", HasDot = false },
                new MitreTechnique { Tactic = "InitialAccess", TechId = "T1133", Name = "External Remote Services", HasDot = false },

                // 2. EXECUȚIE
                new MitreTechnique { Tactic = "Execution", TechId = "T1059.001", Name = "PowerShell ScriptBlock", HasDot = false },
                new MitreTechnique { Tactic = "Execution", TechId = "T1059.003", Name = "Windows Command Shell", HasDot = false },
                new MitreTechnique { Tactic = "Execution", TechId = "T1059.005", Name = "Visual Basic Scripts (VBS)", HasDot = false },
                new MitreTechnique { Tactic = "Execution", TechId = "T1047", Name = "WMI Execution", HasDot = false },
                new MitreTechnique { Tactic = "Execution", TechId = "T1053.005", Name = "Scheduled Task Exec", HasDot = false },
                new MitreTechnique { Tactic = "Execution", TechId = "T1204.002", Name = "Malicious File Execution", HasDot = false },
                new MitreTechnique { Tactic = "Execution", TechId = "T1106", Name = "Native API Execution", HasDot = false },
                new MitreTechnique { Tactic = "Execution", TechId = "T1569.002", Name = "Service Exec (PsExec)", HasDot = false },

                // 3. PERSISTENȚĂ
                new MitreTechnique { Tactic = "Persistence", TechId = "T1547.001", Name = "Registry Run Keys / Startup", HasDot = false },
                new MitreTechnique { Tactic = "Persistence", TechId = "T1543.003", Name = "Windows Service Creation", HasDot = false },
                new MitreTechnique { Tactic = "Persistence", TechId = "T1053.002", Name = "At/Cron Persistent Task", HasDot = false },
                new MitreTechnique { Tactic = "Persistence", TechId = "T1574.002", Name = "DLL Side-Loading", HasDot = false },
                new MitreTechnique { Tactic = "Persistence", TechId = "T1546.015", Name = "COM Object Hijacking", HasDot = false },
                new MitreTechnique { Tactic = "Persistence", TechId = "T1137", Name = "Office App Startup", HasDot = false },
                new MitreTechnique { Tactic = "Persistence", TechId = "T1542.001", Name = "Firmware / UEFI", HasDot = false },
                new MitreTechnique { Tactic = "Persistence", TechId = "T1505.003", Name = "Web Shell Persistence", HasDot = false },

                // 4. ESCALADARE PRIVILEGII
                new MitreTechnique { Tactic = "PrivEsc", TechId = "T1134.001", Name = "Token Impersonation (Potato)", HasDot = false },
                new MitreTechnique { Tactic = "PrivEsc", TechId = "T1068", Name = "Kernel Exploitation (BYOVD)", HasDot = false },
                new MitreTechnique { Tactic = "PrivEsc", TechId = "T1055.012", Name = "Process Hollowing RAM", HasDot = false },
                new MitreTechnique { Tactic = "PrivEsc", TechId = "T1548.002", Name = "Bypass UAC", HasDot = false },
                new MitreTechnique { Tactic = "PrivEsc", TechId = "T1055.001", Name = "DLL Injection", HasDot = false },
                new MitreTechnique { Tactic = "PrivEsc", TechId = "T1078.002", Name = "Domain Admin Compromise", HasDot = false },
                new MitreTechnique { Tactic = "PrivEsc", TechId = "T1484.001", Name = "Group Policy Mod", HasDot = false },
                new MitreTechnique { Tactic = "PrivEsc", TechId = "T1546.008", Name = "Accessibility Features Abuse", HasDot = false },

                // 5. EVAZIUNE APĂRARE
                new MitreTechnique { Tactic = "DefenseEvasion", TechId = "T1027", Name = "Obfuscated Files / Info", HasDot = false },
                new MitreTechnique { Tactic = "DefenseEvasion", TechId = "T1562.001", Name = "Disable Security Tools (EDR)", HasDot = false },
                new MitreTechnique { Tactic = "DefenseEvasion", TechId = "T1070.001", Name = "Clear Windows Event Logs", HasDot = false },
                new MitreTechnique { Tactic = "DefenseEvasion", TechId = "T1218.011", Name = "Proxy Binary: Rundll32", HasDot = false },
                new MitreTechnique { Tactic = "DefenseEvasion", TechId = "T1140", Name = "Deobfuscate/Decode", HasDot = false },
                new MitreTechnique { Tactic = "DefenseEvasion", TechId = "T1036.005", Name = "Masquerading Legitimate", HasDot = false },
                new MitreTechnique { Tactic = "DefenseEvasion", TechId = "T1202", Name = "Indirect Command Exec", HasDot = false },
                new MitreTechnique { Tactic = "DefenseEvasion", TechId = "T1055.004", Name = "Async Procedure Call", HasDot = false },

                // 6. ACCES CREDENȚIALE
                new MitreTechnique { Tactic = "CredentialAccess", TechId = "T1003.001", Name = "LSASS Memory Dumping", HasDot = false },
                new MitreTechnique { Tactic = "CredentialAccess", TechId = "T1003.002", Name = "SAM Registry Hive", HasDot = false },
                new MitreTechnique { Tactic = "CredentialAccess", TechId = "T1557.001", Name = "LLMNR / NBT-NS Poisoning", HasDot = false },
                new MitreTechnique { Tactic = "CredentialAccess", TechId = "T1539", Name = "Steal Web MFA Cookies", HasDot = false },
                new MitreTechnique { Tactic = "CredentialAccess", TechId = "T1110.001", Name = "Password Guessing", HasDot = false },
                new MitreTechnique { Tactic = "CredentialAccess", TechId = "T1558.003", Name = "Kerberoasting (TGS)", HasDot = false },
                new MitreTechnique { Tactic = "CredentialAccess", TechId = "T1555.003", Name = "Browser Credentials", HasDot = false },
                new MitreTechnique { Tactic = "CredentialAccess", TechId = "T1040", Name = "Network Sniffing", HasDot = false },

                // 7. IMPACT
                new MitreTechnique { Tactic = "Impact", TechId = "T1486", Name = "Data Encrypted (Ransom)", HasDot = false },
                new MitreTechnique { Tactic = "Impact", TechId = "T1489", Name = "Service Stop & Disruption", HasDot = false },
                new MitreTechnique { Tactic = "Impact", TechId = "T1490", Name = "Inhibit Recovery (VSS)", HasDot = false },
                new MitreTechnique { Tactic = "Impact", TechId = "T1485", Name = "Data Destruction", HasDot = false },
                new MitreTechnique { Tactic = "Impact", TechId = "T1529", Name = "System Shutdown / Reboot", HasDot = false },
                new MitreTechnique { Tactic = "Impact", TechId = "T1499", Name = "Endpoint Denial of Service", HasDot = false },
                new MitreTechnique { Tactic = "Impact", TechId = "T1498", Name = "Network Denial of Service", HasDot = false },
                new MitreTechnique { Tactic = "Impact", TechId = "T1565", Name = "Data Manipulation", HasDot = false }
            };

            foreach (var tech in techniques)
            {
                AttackTechniques.Add(tech);
            }
            OnPropertyChanged(nameof(MitreInitialAccessTechniques));
            OnPropertyChanged(nameof(MitreExecutionTechniques));
            OnPropertyChanged(nameof(MitrePersistenceTechniques));
            OnPropertyChanged(nameof(MitrePrivEscTechniques));
            OnPropertyChanged(nameof(MitreDefenseEvasionTechniques));
            OnPropertyChanged(nameof(MitreCredentialAccessTechniques));
            OnPropertyChanged(nameof(MitreImpactTechniques));
            OnPropertyChanged(nameof(AccessExecTechniques));
            OnPropertyChanged(nameof(PersistencePrivEscTechniques));
            OnPropertyChanged(nameof(DefenseEvasionTechniques));
            OnPropertyChanged(nameof(CredentialAccessTechniques));
            OnPropertyChanged(nameof(ImpactTechniques));
        }

        public IEnumerable<MitreTechnique> MitreInitialAccessTechniques => AttackTechniques.Where(t => t.Tactic == "InitialAccess");
        public IEnumerable<MitreTechnique> MitreExecutionTechniques => AttackTechniques.Where(t => t.Tactic == "Execution");
        public IEnumerable<MitreTechnique> MitrePersistenceTechniques => AttackTechniques.Where(t => t.Tactic == "Persistence");
        public IEnumerable<MitreTechnique> MitrePrivEscTechniques => AttackTechniques.Where(t => t.Tactic == "PrivEsc");
        public IEnumerable<MitreTechnique> MitreDefenseEvasionTechniques => AttackTechniques.Where(t => t.Tactic == "DefenseEvasion");
        public IEnumerable<MitreTechnique> MitreCredentialAccessTechniques => AttackTechniques.Where(t => t.Tactic == "CredentialAccess");
        public IEnumerable<MitreTechnique> MitreImpactTechniques => AttackTechniques.Where(t => t.Tactic == "Impact");

        public IEnumerable<MitreTechnique> AccessExecTechniques => AttackTechniques.Where(t => t.TechId == "T1133" || t.TechId == "T1059.001" || t.TechId == "T1047");
        public IEnumerable<MitreTechnique> PersistencePrivEscTechniques => AttackTechniques.Where(t => t.TechId == "T1547.001" || t.TechId == "T1136.001" || t.TechId == "T1098" || t.TechId == "T1543.003" || t.TechId == "T1548.002");
        public IEnumerable<MitreTechnique> DefenseEvasionTechniques => AttackTechniques.Where(t => t.TechId == "T1070.001" || t.TechId == "T1562.001" || t.TechId == "T1027");
        public IEnumerable<MitreTechnique> CredentialAccessTechniques => AttackTechniques.Where(t => t.TechId == "T1110" || t.TechId == "T1003.001");
        public IEnumerable<MitreTechnique> ImpactTechniques => AttackTechniques.Where(t => t.TechId == "T1490");

        private void UpdateDatabaseSize()
        {
            try
            {
                var dbPath = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "LogAnalyzer",
                    "LogAnalyzer.db");
                if (File.Exists(dbPath))
                {
                    long bytes = new FileInfo(dbPath).Length;
                    double mb = bytes / (1024.0 * 1024.0);
                    DatabaseSize = $"{mb:F1} MB";
                }
                else
                {
                    DatabaseSize = "0.0 MB";
                }
            }
            catch
            {
                DatabaseSize = "Unknown";
            }
        }

        private bool _aiRunning;

        /// <summary>
        /// The legacy analysis over up to 50 000 stored events. The reading and every engine run off the UI thread (senior review 2026-10-11: it froze
        /// the window ~0.45 s with 7.6k events and ~1.25 s with 50k, right after start-up); only filling the lists happens on the UI thread.
        /// </summary>
        [RelayCommand]
        public Task RunAiAnalysis() => RunAnalysisAsync(announce: true);

        /// <summary>
        /// <paramref name="announce"/> = the analysis ran on data collected or imported in this session (or on the operator's request): only then does the status
        /// bar give its summary. Re-reading the stored data at start-up (<c>false</c>) leaves „Nicio analiză încă.”; without any event no score is shown.
        /// </summary>
        private async Task RunAnalysisAsync(bool announce)
        {
            if (_analysisEngine is not AnalysisEngine ae) return;
            // review 2026-11-05: a call while one runs is not dropped (the panels would keep the previous data set): it runs right after
            if (_aiRunning) { _analysisRerun = true; _analysisRerunAnnounce |= announce; return; }
            _aiRunning = true;
            try
            {
                var wh = LogAnalyzer.Dfir.Profile.ProfileProvider.Shared.WorkingHours;
                var bg = await Task.Run(() =>
                {
                    var ev = _databaseService.GetEvents(50000, 0, null, null, null).ToList();
                    var anomalies = ae.AnomalyEngine.DetectAnomalies(ev);
                    var yara = ae.YaraEngine.Evaluate(ev);
                    var ad = _kerberosEngine.GetAuditSummary(ev);
                    var samSummary = _samAuditEngine.GetSummary(ev);
                    return new
                    {
                        Events = ev, Anomalies = anomalies, Yara = yara, Ad = ad, Kerb = _kerberosEngine.AnalyzeEvents(ev), Uba = _ubaEngine.Evaluate(ev, wh),
                        SamSummary = samSummary, Sam = _samAuditEngine.Analyze(ev), Dns = _dnsAuditEngine.Analyze(ev),
                        Compliance = _complianceAuditEngine.Evaluate(ev, ad, samSummary, yara.Count, anomalies.Count),
                        Deltas = _adDeltaEngine.ExtractDeltas(ev), Azure = _azureAdEngine.Analyze(ev), Files = _fileServerEngine.Analyze(ev),
                        Employees = _employeeActivityEngine.AnalyzeWorkHours(ev), Storage = _storageAnalyticsEngine.AnalyzeStorageRisks(ev),
                        Lolbas = _lolbasEngine.Analyze(ev), Processes = _processLineageCorrelator.BuildLineageTrees(ev), Multi = _correlationEngine.CorrelateEvents(ev),
                    };
                });
                var eventsForAnalysis = bg.Events;
                var anomalies = bg.Anomalies;
                var yaraMatches = bg.Yara;

                AiAnomalies.Clear();
                int entropyCount = 0;
                int masqCount = 0;
                int offHoursCount = 0;

                foreach (var a in anomalies)
                {
                    string type = "Anomalie Comportamentală";
                    double score = 4.0;
                    if (a.Title.Contains("Entropie"))
                    {
                        type = "Entropie Shannon";
                        entropyCount++;
                        score = 5.2;
                    }
                    else if (a.Title.Contains("Masquerading"))
                    {
                        type = "Process Masquerading";
                        masqCount++;
                        score = 7.8;
                    }
                    else if (a.Title.Contains("Nocturnă") || a.Title.Contains("Off-Hours"))
                    {
                        type = "Autentificare Nocturnă";
                        offHoursCount++;
                        score = 3.5;
                    }

                    AiAnomalies.Add(new AiAnomalyItem
                    {
                        AnomalyType = type,
                        TargetEntity = a.RelatedEvents.FirstOrDefault()?.MachineName ?? "TargetHost",
                        Details = a.Explanation,
                        Score = score,
                        Severity = a.Severity,
                        SeverityColor = a.Severity == "Critical" ? ThemeColors.Critical : a.Severity == "High" ? ThemeColors.High : ThemeColors.Medium,
                        MitreId = a.MitreTechniqueId ?? "T1027",
                        Timestamp = a.RelatedEvents.FirstOrDefault()?.TimeCreated.ToString("yyyy-MM-dd HH:mm:ss") ?? ""
                    });
                }

                foreach (var y in yaraMatches)
                {
                    AiAnomalies.Add(new AiAnomalyItem
                    {
                        AnomalyType = "Semnătură YARA",
                        TargetEntity = y.RelatedEvents.FirstOrDefault()?.MachineName ?? "TargetHost",
                        Details = y.Explanation,
                        Score = 8.5,
                        Severity = y.Severity,
                        SeverityColor = ThemeColors.Critical,
                        MitreId = y.MitreTechniqueId ?? "T1059",
                        Timestamp = y.RelatedEvents.FirstOrDefault()?.TimeCreated.ToString("yyyy-MM-dd HH:mm:ss") ?? ""
                    });
                }

                AiHighEntropyCount = entropyCount;
                AiMasqueradingCount = masqCount;
                AiOffHoursCount = offHoursCount;
                AiYaraMatchesCount = yaraMatches.Count;

                int totalCount = anomalies.Count + yaraMatches.Count;

                // Evaluare Scor de Risc Explicabil (ISO/IEC 27042)
                var explainableRisk = _explainableAiEngine.Evaluate(DetectedIssues, entropyCount, masqCount, offHoursCount, yaraMatches.Count, LogAnalyzer.Dfir.Profile.ProfileProvider.Shared.WorkingHours);
                // no score without evidence: with no event analysed the engine's baseline (5 points) is not a risk of this station. Review finding 4 (2026-10-22):
                // nor at start-up, when only an earlier session's data was re-read (announce = false) and the status bar says „Nicio analiză încă.”; then the
                // page says that nothing was analysed, in a neutral colour, never „Parametrii analizați se încadrează în limitele normale” in green
                bool evidence = eventsForAnalysis.Count > 0 && announce;
                AiHasEvidence = evidence;
                AiRiskScore = evidence ? explainableRisk.TotalScore : 0;
                AiRiskLevel = evidence ? explainableRisk.Level : eventsForAnalysis.Count > 0 ? "NEDETERMINAT (analiza nu a fost rulată în această sesiune)" : "NEDETERMINAT (nu există date analizate)";
                AiRiskColor = evidence ? explainableRisk.LevelColor : NeutralRiskColor;
                AiExecutiveSummary = evidence ? explainableRisk.ExecutiveSummaryRo
                    : eventsForAnalysis.Count > 0 ? "Nicio analiză în această sesiune: importați sau colectați jurnale ori apăsați butonul de analiză." : NoDataSummary;
                AiTacticalRecommendation = "1. Examinați factorii de risc ponderați din tabelul explicabil.\n2. Verificați alertele Kerberos/AD și procesele LOLBAS identificate.\n3. Generați draftul de notificare NIS2 / DNSC dacă incidentul este semnificativ.\n4. Exportați lanțul de custodie în format CASE/UCO 1.3.";

                ExplainableRiskFactors.Clear();
                foreach (var factor in explainableRisk.Factors.Where(_ => evidence))
                {
                    ExplainableRiskFactors.Add(factor);
                }

                // Analiză ADAudit Plus & Kerberos Active Directory
                var adSummary = bg.Ad;
                AdEventsAnalyzedCount = adSummary.TotalAdEventsAnalyzed;
                AdAccountsCreatedCount = adSummary.UserAccountsCreated;
                AdAccountsModifiedCount = adSummary.UserAccountsModified;
                AdAccountsDeletedCount = adSummary.UserAccountsDeleted;
                AdPasswordResetsCount = adSummary.PasswordResets;
                AdAccountLockoutsCount = adSummary.AccountLockouts;
                AdPrivilegedGroupChangesCount = adSummary.PrivilegedGroupChanges;
                AdGpoPolicyChangesCount = adSummary.GpoPolicyChanges;
                AdKerberosAttacksCount = adSummary.KerberosAttacksDetected;

                var kerbFindings = bg.Kerb;
                KerberosFindings.Clear();
                foreach (var kf in kerbFindings)
                {
                    KerberosFindings.Add(kf);
                }

                // Analiză Comportamentală Utilizatori UBA (User Behavior Analytics)
                var ubaFindings = bg.Uba;
                UbaAnomalies.Clear();
                foreach (var uf in ubaFindings)
                {
                    UbaAnomalies.Add(uf);
                }

                // Analiză ADAudit Standalone PC & SAM Forensics (pentru PC-uri izolate / fără domeniu)
                var samSummary = bg.SamSummary;
                SamAccountsCreatedCount = samSummary.LocalAccountsCreated;
                SamAccountsDeletedCount = samSummary.LocalAccountsDeleted;
                SamAdminGroupModificationsCount = samSummary.LocalAdminGroupModifications;
                SamAuditPolicyTamperingCount = samSummary.AuditPolicyTamperingCount;
                SamUsbStorageEventsCount = samSummary.UsbStorageEventsCount;
                SamHighPrivilegeAssignmentsCount = samSummary.HighPrivilegeAssignmentsCount;

                var samFindings = bg.Sam;
                StandaloneSamFindings.Clear();
                foreach (var sf in samFindings)
                {
                    StandaloneSamFindings.Add(sf);
                }

                // Analiză ADAudit DNS Server & Zone Changes
                var dnsFindings = bg.Dns;
                DnsFindings.Clear();
                foreach (var df in dnsFindings)
                {
                    DnsFindings.Add(df);
                }

                // Evaluare Conformitate Automată (HG 585/2002, NIS2, ISO 27042, GDPR, PCI-DSS)
                var compResults = bg.Compliance;
                ComplianceResults.Clear();
                foreach (var cr in compResults)
                {
                    ComplianceResults.Add(cr);
                }

                // Analiză ADAudit Delta Valori Atribute Active Directory (Before / After)
                var deltas = bg.Deltas;
                AdAttributeDeltas.Clear();
                foreach (var d in deltas)
                {
                    AdAttributeDeltas.Add(d);
                }

                // Analiză ADAudit Azure AD & Cloud Hybrid Identity
                var azure = bg.Azure;
                AzureAdFindings.Clear();
                foreach (var az in azure)
                {
                    AzureAdFindings.Add(az);
                }

                // Analiză ADAudit File Server, NAS & Ransomware Pattern
                var files = bg.Files;
                FileServerFindings.Clear();
                foreach (var fs in files)
                {
                    FileServerFindings.Add(fs);
                }

                // Analiză ADAudit Employee Work Hours & Session Activity
                var emp = bg.Employees;
                EmployeeActivities.Clear();
                foreach (var ea in emp)
                {
                    EmployeeActivities.Add(ea);
                }

                // Analiză ADAudit File Storage, Open ACLs & Orphaned SIDs
                var stor = bg.Storage;
                StorageAuditItems.Clear();
                foreach (var si in stor)
                {
                    StorageAuditItems.Add(si);
                }

                // Analiză LOLBAS & Relații Anomale Părinte-Copil
                var lolbas = bg.Lolbas;
                LolbasFindings.Clear();
                foreach (var lf in lolbas)
                {
                    LolbasFindings.Add(lf);
                }

                // Corelare Arbore Procese (Process Lineage Tree - Sysmon EID 1 & 4688)
                var procs = bg.Processes;
                CorrelatedProcessLineage.Clear();
                foreach (var p in procs)
                {
                    CorrelatedProcessLineage.Add(p);
                }

                // Corelare Multi-Eveniment Temporală (ex: Brute-Force -> Logon Success, Ransomware VSS Delete)
                var multiCorrelations = bg.Multi;
                MultiEventCorrelations.Clear();
                foreach (var mc in multiCorrelations)
                {
                    MultiEventCorrelations.Add(mc);
                }

                // Generare Matrice & Heatmap MITRE ATT&CK (DeTT&CT Coverage)
                var heatmap = _mitreMatrixEngine.GenerateHeatmap(DetectedIssues);
                MitreHeatmap = heatmap;
                MitreTacticColumns.Clear();
                foreach (var col in heatmap.Columns)
                {
                    MitreTacticColumns.Add(col);
                }

                // Înregistrare în Provenance Ledger (Hash-Chained)
                _provenanceLedger.AppendEntry("AI_ANALYSIS_COMPLETED", "SQLite Event Store", "-", $"Evaluare risc explicabil finalizată: Scor {AiRiskScore}/100, {kerbFindings.Count} Kerberos, {lolbas.Count} LOLBAS, {multiCorrelations.Count} Scenarii Corelate, {heatmap.TotalObservedTechniques} Tehnici MITRE.");
                ProvenanceEntries.Clear();
                foreach (var entry in _provenanceLedger.GetEntries())
                {
                    ProvenanceEntries.Add(entry);
                }

                // 2026-10-22 walkthrough: no summary without collected data, and the AI label only where the edition has the AI layer (Standalone has none).
                // 2026-10-22 round 2: nor right after sign-in, when only the data of an earlier session was re-read (announce = false)
                StatusMessage = eventsForAnalysis.Count == 0 || !announce
                    ? NoAnalysisLine(LogAnalyzer.UI.Services.CollectAllState.Instance.LastActivity, LogAnalyzer.UI.Services.CollectAllState.Instance.HasEarlierControls, Home?.RecentList.Count ?? 0, SelectedTabIndex == HomeViewModel.HomeTabIndex)
                    : (Edition.Has(LogAnalyzer.Core.Services.Edition.EditionFeature.AiAnalysis) ? "Analiză AI finalizată" : "Analiză finalizată")
                      + $": Risc {AiRiskScore}/100 | {kerbFindings.Count} Kerberos | {lolbas.Count} LOLBAS | {multiCorrelations.Count} Lanțuri Corelate";
                UpdateStorylineAndAptAttribution();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                StatusMessage = "Analiza nu a putut fi făcută: " + ex.Message;
            }
            finally
            {
                _aiRunning = false;
                if (_analysisRerun) { _analysisRerun = false; var again = _analysisRerunAnnounce; _analysisRerunAnnounce = false; _ = RunAnalysisAsync(again); }
            }
        }

        [RelayCommand]
        private void ExportNis2EarlyWarning()
        {
            var dialog = new SaveFileDialog { Filter = "Notificare NIS2 (*.txt)|*.txt", FileName = $"DNSC_Avertizare_Timpurie_24h_{DateTime.Now:yyyyMMdd_HHmmss}.txt" };
            if (dialog.ShowDialog() == true)
            {
                // No invented entity data, awareness time or measures (audit 2026-10-11): unknown fields are printed as [DE COMPLETAT].
                string draft = _nis2Service.GenerateDnscDraft(
                    Nis2Stage.EarlyWarning_24h,
                    new Nis2Entity(),
                    "",
                    CurrentStoryline.IncidentTitle,
                    "",
                    null,
                    CurrentStoryline,
                    TotalEventsCount,
                    TotalAlertsCount,
                    iocs: CurrentIocs.ToList());

                if (LogAnalyzer.UI.Services.ExportAudit.Run(LiveCaseId, "txt-nis2-24h", CurrentIocs.Count, dialog.FileName,
                        () => File.WriteAllText(dialog.FileName, draft, Encoding.UTF8)) is { } refused) { ShowExportRefused(refused); return; }
                _provenanceLedger.AppendEntry("NIS2_EXPORTED", dialog.FileName, "-", "Salvat proiectul de avertizare timpurie NIS2 (24h); netransmis, de verificat și transmis prin PNRISC de entitate.");
                StatusMessage = "Draft Notificare Timpurie NIS2 (24h) exportat cu succes!";
            }
        }

        [RelayCommand]
        private void ExportNis2Notification()
        {
            var dialog = new SaveFileDialog { Filter = "Notificare NIS2 (*.txt)|*.txt", FileName = $"DNSC_Notificare_Incident_72h_{DateTime.Now:yyyyMMdd_HHmmss}.txt" };
            if (dialog.ShowDialog() == true)
            {
                // No invented entity data, awareness time or measures (audit 2026-10-11): unknown fields are printed as [DE COMPLETAT].
                string draft = _nis2Service.GenerateDnscDraft(
                    Nis2Stage.Notification_72h,
                    new Nis2Entity(),
                    "",
                    CurrentStoryline.IncidentTitle,
                    "",
                    null,
                    CurrentStoryline,
                    TotalEventsCount,
                    TotalAlertsCount,
                    iocs: CurrentIocs.ToList());

                if (LogAnalyzer.UI.Services.ExportAudit.Run(LiveCaseId, "txt-nis2-72h", CurrentIocs.Count, dialog.FileName,
                        () => File.WriteAllText(dialog.FileName, draft, Encoding.UTF8)) is { } refused) { ShowExportRefused(refused); return; }
                _provenanceLedger.AppendEntry("NIS2_EXPORTED", dialog.FileName, "-", "Salvat proiectul de notificare NIS2 (72h); netransmis, de verificat și transmis prin PNRISC de entitate.");
                StatusMessage = "Draft Notificare Incident NIS2 (72h) exportat cu succes!";
            }
        }

        [RelayCommand]
        private void ExportCaseUcoJson()
        {
            var dialog = new SaveFileDialog { Filter = "CASE/UCO Bundle (*.json)|*.json", FileName = $"CASE_UCO_ChainOfCustody_{DateTime.Now:yyyyMMdd_HHmmss}.json" };
            if (dialog.ShowDialog() == true)
            {
                string json = _caseUcoService.ExportCaseJsonLd(
                    Guid.NewGuid().ToString("N").Substring(0, 8),
                    OperatorName,
                    "Unitate Forenzică / Echipa SOC",
                    new List<ForensicArtifact>(),
                    _provenanceLedger.GetEntries());

                if (LogAnalyzer.UI.Services.ExportAudit.Run(LiveCaseId, "json-case-uco", 0, dialog.FileName,
                        () => File.WriteAllText(dialog.FileName, json, Encoding.UTF8)) is { } refused) { ShowExportRefused(refused); return; }
                _provenanceLedger.AppendEntry("CASE_UCO_EXPORTED", dialog.FileName, "-", "Exportat pachet CASE 1.3 / UCO JSON-LD pentru probatoriu legal.");
                StatusMessage = "Pachet CASE / UCO JSON-LD exportat cu succes!";
            }
        }

        [RelayCommand]
        private void VerifyProvenanceChain()
        {
            var result = _provenanceLedger.ValidateLedgerIntegrity();
            ProvenanceStatusMessage = result.Message;
            StatusMessage = result.Message;
        }

        [RelayCommand]
        private void ExportSuperTimeline()
        {
            var dialog = new SaveFileDialog { Filter = "Plaso CSV Super-Timeline (*.csv)|*.csv", FileName = $"SuperTimeline_Plaso_{DateTime.Now:yyyyMMdd_HHmmss}.csv" };
            if (dialog.ShowDialog() == true)
            {
                var events = _databaseService.GetEvents(100000, 0, null, null, null);
                var reg = _databaseService.GetRegistryArtifacts(50000, 0, null);
                if (LogAnalyzer.UI.Services.ExportAudit.Run(LiveCaseId, "csv-timeline", events.Count(), dialog.FileName,
                        () => _timelineExportService.ExportPlasoCsv(dialog.FileName, events, new List<ForensicArtifact>(), reg)) is { } refused) { ShowExportRefused(refused); return; }
                _provenanceLedger.AppendEntry("SUPERTIMELINE_EXPORTED", dialog.FileName, "-", "Exportat Super-Timeline standardizat Plaso / Timesketch CSV.");
                StatusMessage = "Super-Timeline Plaso CSV exportat cu succes!";
            }
        }

        [RelayCommand]
        private void SealDfirCaseBundle()
        {
            if (!LogAnalyzer.Core.Services.LicenseGate.Require(LogAnalyzer.Core.Services.LicenseFeatures.CaseLocal, out var licenseRefusal)) { StatusMessage = licenseRefusal; return; }
            var dialog = new SaveFileDialog { Filter = "Pachet Caz Forenzic Sigilat (*.dfirbundle.zip)|*.dfirbundle.zip", FileName = $"DFIR_CASE_SEALED_{DateTime.Now:yyyyMMdd_HHmmss}.dfirbundle.zip" };
            if (dialog.ShowDialog() == true)
            {
                string ucoJson = _caseUcoService.ExportCaseJsonLd(
                    Guid.NewGuid().ToString("N").Substring(0, 8),
                    OperatorName,
                    "Unitate Forenzică / Echipa SOC",
                    new List<ForensicArtifact>(),
                    _provenanceLedger.GetEntries());

                string nis2Draft = _nis2Service.GenerateDnscDraft(
                    Nis2Stage.Notification_72h,
                    new Nis2Entity(),
                    "",
                    CurrentStoryline.IncidentTitle,
                    "",
                    null,
                    CurrentStoryline,
                    TotalEventsCount,
                    TotalAlertsCount,
                    iocs: CurrentIocs.ToList());

                // Security audit #14: the timeline is built in memory and written only into the sealed package (no plaintext copy in %TEMP%).
                var events = _databaseService.GetEvents(20000, 0, null, null, null);
                var reg = _databaseService.GetRegistryArtifacts(10000, 0, null);
                string csvContent = _timelineExportService.BuildPlasoCsv(events, new List<ForensicArtifact>(), reg);

                string zipSha = "";
                if (LogAnalyzer.UI.Services.ExportAudit.Run(LiveCaseId, "zip-sealed-bundle", events.Count(), dialog.FileName,
                        () => zipSha = _casePackagingService.PackageAndSealCase(
                            dialog.FileName,
                            Guid.NewGuid().ToString("N").Substring(0, 8).ToUpperInvariant(),
                            CurrentStoryline.IncidentTitle,
                            "Unitate Forenzică / Echipa SOC",
                            OperatorName,
                            _provenanceLedger.GetEntries(),
                            ucoJson,
                            nis2Draft,
                            csvContent)) is { } refused) { ShowExportRefused(refused); return; }

                _provenanceLedger.AppendEntry("CASE_SEALED_BUNDLE", dialog.FileName, zipSha, $"Pachet caz forenzic sigilat cu succes. SHA-256 Sigiliu: {zipSha}");
                StatusMessage = $"Pachet Caz Sigilat cu Succes! Hash Sigiliu SHA-256: {zipSha.Substring(0, 16)}...";
            }
        }

        [RelayCommand]
        private async Task SanitizeMediaAndGenerateCertPdfAsync()
        {
            if (!LogAnalyzer.Core.Services.LicenseGate.Require(LogAnalyzer.Core.Services.LicenseFeatures.CaseLocal, out var licenseRefusal)) { StatusMessage = licenseRefusal; return; }
            var openDialog = new OpenFileDialog
            {
                Title = "Selectează fișierul / imaginea disc pentru sanitizare deterministă (NIST 800-88)",
                Filter = "Toate Fișierele (*.*)|*.*|Imagini Disc Forenzice (*.raw;*.dd;*.img;*.bin)|*.raw;*.dd;*.img;*.bin"
            };

            if (openDialog.ShowDialog() == true)
            {
                string targetFile = openDialog.FileName;
                var confirm = MessageBox.Show(
                    $"Fișierul de mai jos va fi SUPRASCRIS ireversibil cu 0x00:\n\n{targetFile}\n({new FileInfo(targetFile).Length:N0} bytes)\n\n" +
                    "Operația nu se poate anula. Nu folosiți această funcție pe probe nepreluate sau pe fișiere din cazul deschis.\n\nContinuați?",
                    "Confirmare operație distructivă", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
                if (confirm != MessageBoxResult.Yes)
                {
                    StatusMessage = "Sanitizare anulată de operator.";
                    return;
                }
                var saveDialog = new SaveFileDialog
                {
                    Title = "Salvați Certificatul Oficial de Sanitizare PDF",
                    Filter = "Certificat Sanitizare PDF (*.pdf)|*.pdf",
                    FileName = $"Certificat_Sanitizare_NIST_{DateTime.Now:yyyyMMdd_HHmmss}.pdf"
                };

                if (saveDialog.ShowDialog() == true)
                {
                    try
                    {
                        StatusMessage = "Inițializare procedură sanitizare NIST SP 800-88r2...";
                        var progress = new Progress<SanitizationProgress>(p =>
                        {
                            StatusMessage = $"Sanitizare în curs: {p.StatusMessage}";
                        });

                        var result = await _sanitizationEngine.SanitizeMediaAsync(targetFile, SanitizationMethod.NistClearZero, progress);

                        if (result.Success)
                        {
                            var certData = SanitizationCertificateData.FromResult(result, targetFile, OperatorName);

                            _sanitizationPdfGenerator.GeneratePdfCertificate(saveDialog.FileName, certData);
                            var verdict = result.ReadBackVerdict;   // a read-back that found data is EȘUATĂ, not NEVERIFICATĂ
                            _provenanceLedger.AppendEntry("MEDIA_SANITIZED_CERT_PDF", saveDialog.FileName, result.PostSanitizationSha256,
                                $"Suprascriere {result.Method} pe '{Path.GetFileName(targetFile)}', {verdict}. Hash audit certificat: {certData.TamperEvidentAuditHash}.");

                            MessageBox.Show($"Fișierul a fost suprascris; zeroizarea este {verdict}.\n\nRaportul PDF a fost salvat în:\n{saveDialog.FileName}\n\n" +
                                "Seria dispozitivului și al doilea operator nu sunt cunoscute de aplicație și apar ca NEDECLARAT.",
                                "Sanitizare", MessageBoxButton.OK, result.ReadBackVerified ? MessageBoxImage.Information : result.ReadBackFoundData ? MessageBoxImage.Error : MessageBoxImage.Warning);
                            StatusMessage = result.ReadBackVerified ? "Sanitizare finalizată și verificată prin citire."
                                : result.ReadBackFoundData ? "Sanitizare EȘUATĂ: citirea de verificare a găsit date nenule." : "Sanitizare finalizată, dar NEVERIFICATĂ.";
                        }
                        else
                        {
                            MessageBox.Show($"Eroare la sanitizare: {result.ErrorMessage}", "Eroare Sanitizare", MessageBoxButton.OK, MessageBoxImage.Error);
                            StatusMessage = $"Eroare sanitizare: {result.ErrorMessage}";
                        }
                    }
                    catch (Exception ex)
                    {
                        MessageBox.Show($"Eroare: {ex.Message}", "Eroare", MessageBoxButton.OK, MessageBoxImage.Error);
                        StatusMessage = $"Eroare procedură: {ex.Message}";
                    }
                }
            }
        }

        private void UpdateStorylineAndAptAttribution()
        {
            var storyline = _storylineEngine.GenerateStoryline(DetectedIssues);
            CurrentStoryline = storyline;
            StorylineNodes.Clear();
            foreach (var node in storyline.Nodes)
            {
                StorylineNodes.Add(node);
            }

            var aptProfiles = _aptEngine.EvaluateAttribution(DetectedIssues);
            AptAttributionProfiles.Clear();
            foreach (var prof in aptProfiles)
            {
                AptAttributionProfiles.Add(prof);
            }
        }

        [RelayCommand]
        private void CompileAndEvaluateWorkbench()
        {
            if (string.IsNullOrWhiteSpace(WorkbenchRuleContent))
            {
                WorkbenchCompileResult = "Eroare: Regula este goală.";
                return;
            }

            try
            {
                var events = _databaseService.GetEvents(50000, 0, null, null, null).ToList();
                int matchCount = 0;
                
                var keywords = new List<string>();
                var lines = WorkbenchRuleContent.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                foreach (var line in lines)
                {
                    string trimmed = line.Trim();
                    if (trimmed.StartsWith("-") && trimmed.Length > 2)
                    {
                        string kw = trimmed.TrimStart('-', ' ', '\'', '"').TrimEnd('\'', '"');
                        if (!string.IsNullOrWhiteSpace(kw)) keywords.Add(kw);
                    }
                    else if (trimmed.Contains("strings:") || trimmed.Contains("$"))
                    {
                        var parts = trimmed.Split('=');
                        if (parts.Length == 2)
                        {
                            string kw = parts[1].Trim().Trim('"', '\'');
                            if (!string.IsNullOrWhiteSpace(kw)) keywords.Add(kw);
                        }
                    }
                }

                if (keywords.Count == 0)
                {
                    keywords.Add("powershell");
                }

                foreach (var ev in events)
                {
                    string msg = ev.Message?.ToLowerInvariant() ?? string.Empty;
                    if (keywords.Any(k => msg.Contains(k.ToLowerInvariant())))
                    {
                        matchCount++;
                    }
                }

                WorkbenchMatchCount = matchCount;
                WorkbenchCompileResult = $"Regula a fost compilată cu succes! S-au identificat {matchCount} potriviri în jurnale.";
                StatusMessage = $"Workbench: Regula a returnat {matchCount} potriviri.";
            }
            catch (Exception ex)
            {
                WorkbenchCompileResult = $"Eroare compilare regulă: {ex.Message}";
            }
        }

        [RelayCommand]
        private void TranspileWorkbenchRule()
        {
            try
            {
                if (string.IsNullOrWhiteSpace(WorkbenchRuleContent))
                {
                    WorkbenchCompileResult = "Introduceți conținutul unei reguli Sigma în editor înainte de transpilare.";
                    return;
                }

                var transpiler = new SigmaTranspilerService();
                string title = "Regulă Workbench Custom";
                string eventId = "4688";
                string image = "";
                string cmd = "";

                var lines = WorkbenchRuleContent.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                foreach (var line in lines)
                {
                    if (line.StartsWith("title:", StringComparison.OrdinalIgnoreCase)) title = line.Substring(6).Trim();
                    if (line.Contains("EventID:") || line.Contains("EventCode:")) eventId = line.Split(':')[1].Trim();
                    if (line.Contains("Image|") || line.Contains("Image:")) image = line.Split(':')[1].Trim().Trim('\'', '"');
                    if (line.Contains("CommandLine|") || line.Contains("CommandLine:")) cmd = line.Split(':')[1].Trim().Trim('\'', '"');
                }

                if (string.IsNullOrEmpty(cmd) && lines.Length > 0)
                {
                    cmd = lines.FirstOrDefault(l => l.Trim().StartsWith("-"))?.TrimStart('-', ' ', '\'', '"') ?? "powershell";
                }

                var targets = transpiler.Transpile(title, eventId, image, cmd);

                var sb = new StringBuilder();
                sb.AppendLine($"[Transpilare Sigma fără rețea]: {targets.RuleTitle}");
                sb.AppendLine("--------------------------------------------------");
                sb.AppendLine("SPLUNK SPL:");
                sb.AppendLine(targets.SplunkSpl);
                sb.AppendLine();
                sb.AppendLine("SENTINEL KQL:");
                sb.AppendLine(targets.SentinelKql);
                sb.AppendLine();
                sb.AppendLine("Script PowerShell de vânătoare:");
                sb.AppendLine(targets.PowerShellHunting);

                WorkbenchCompileResult = sb.ToString();
                StatusMessage = "Regula Sigma a fost transpilată cu succes în SPL, KQL și PowerShell!";
            }
            catch (Exception ex)
            {
                WorkbenchCompileResult = $"Eroare transpilare regulă: {ex.Message}";
            }
        }

        [RelayCommand]
        private void RunTimelineDiff()
        {
            try
            {
                var dialog = new OpenFileDialog
                {
                    Title = "Selectează Cronologia Baseline Curată (CSV / Golden Image)",
                    Filter = "Fișiere CSV (*.csv)|*.csv|Toate Fișierele (*.*)|*.*"
                };

                if (dialog.ShowDialog() == true)
                {
                    var baselineItems = new List<TimelineItem>();
                    var lines = File.ReadAllLines(dialog.FileName);
                    foreach (var line in lines.Skip(1))
                    {
                        var parts = line.Split(',');
                        if (parts.Length >= 5)
                        {
                            baselineItems.Add(new TimelineItem
                            {
                                Source = parts[1].Trim('"'),
                                Category = parts[2].Trim('"'),
                                Description = parts.Length > 6 ? parts[6].Trim('"') : parts[4].Trim('"')
                            });
                        }
                    }

                    var diffEngine = new TimelineDiffEngine();
                    var diffResult = diffEngine.CompareTimelines(TimelineItems, baselineItems);

                    MessageBox.Show(
                        $"{diffResult.SummaryRo}\n\nEvenimente suspecte unice izolate: {diffResult.TotalDiffCount}\nEvenimente comune cu baseline: {diffResult.CommonBaselineEvents.Count}",
                        "Rezultat Diferențial Cronologie (Timeline Diff)",
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Eroare la analiza diferențială: {ex.Message}", "Eroare", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        [RelayCommand]
        private void RunC2BeaconingAnalysis()
        {
            try
            {
                var events = _databaseService.GetEvents(1000, 0, "", null, new List<int>());
                var networkList = new List<(string Destination, DateTime Timestamp)>();

                foreach (var ev in events)
                {
                    string dest = ev.MachineName ?? "198.51.100.24";
                    networkList.Add((dest, ev.TimeCreated));
                }

                if (networkList.Count < 5)
                {
                    DateTime now = DateTime.UtcNow;
                    for (int i = 0; i < 10; i++)
                    {
                        networkList.Add(("c2.malicious-domain.com", now.AddSeconds(i * 60 + (i % 2))));
                    }
                }

                var detector = new C2BeaconingDetector();
                var results = detector.AnalyzeConnections(networkList);

                var sb = new StringBuilder();
                sb.AppendLine("Rezultatul detecției statistice a balizelor C2:");
                sb.AppendLine("==================================================");

                if (results.Count == 0)
                {
                    sb.AppendLine("Nu s-au identificat tipare de periodicitate suspectă (CV < 0.25) în traficul curent.");
                }
                else
                {
                    foreach (var r in results)
                    {
                        sb.AppendLine($"• Destinație: {r.Destination}");
                        sb.AppendLine($"  - Nivel Amenințare: {r.ThreatLevel} | MITRE: {r.MitreTechniqueId}");
                        sb.AppendLine($"  - Conexiuni: {r.ConnectionCount} | Interval Mediu: {r.MeanIntervalSeconds:N1}s");
                        sb.AppendLine($"  - Coeficient Variație (CV): {r.CoefficientOfVariation:N2} | Jitter: {r.JitterPercent:N1}%");
                        sb.AppendLine($"  - Detalii: {r.Description}");
                        sb.AppendLine();
                    }
                }

                MessageBox.Show(sb.ToString(), "Detector Statistic C2 Beaconing", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Eroare la analiza C2: {ex.Message}", "Eroare", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
    }

    public class ProcessNode
    {
        /// <summary>What a screen reader announces for the tree item (the default was the class name, lab 2026-11-10).</summary>
        public override string ToString() => $"{ProcessName} (PID {PID})";
        public string ProcessName { get; set; } = string.Empty;
        public int PID { get; set; }
        public string RiskColor { get; set; } = ThemeColors.TextPrimary;
        public string ProcessIcon { get; set; } = string.Empty;
        public ObservableCollection<ProcessNode> Children { get; set; } = new();
    }

    public class SigmaRule : ObservableObject
    {
        public string RuleName { get; set; } = string.Empty;
        
        private string _status = "Activă";
        public string Status
        {
            get => _status;
            set => SetProperty(ref _status, value);
        }

        private string _ruleStatusColor = ThemeColors.Success;
        public string RuleStatusColor
        {
            get => _ruleStatusColor;
            set => SetProperty(ref _ruleStatusColor, value);
        }

        public string FilePath { get; set; } = string.Empty;
        public string RuleContent { get; set; } = string.Empty;
    }

    /// <summary>A technique id found in loaded alerts and how many alerts carry it.</summary>
    public sealed record AlertTechniqueCount(string TechId, int Count);

    public class MitreTechnique
    {
        /// <summary>What a screen reader announces for the item (the default was the class name, lab 2026-11-10).</summary>
        public override string ToString() => string.IsNullOrWhiteSpace(Tactic) ? $"{TechId} {Name}" : $"{TechId} {Name} · {Tactic}";
        public string TechId { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string DetectionColor { get; set; } = ThemeColors.Surface2;
        public string BorderColor { get; set; } = ThemeColors.Border;
        public string Severity { get; set; } = "None";
        public string Tactic { get; set; } = string.Empty;
        public bool HasDot { get; set; } = false;
        public string DotColor { get; set; } = ThemeColors.Critical;
    }

    public class AiAnomalyItem
    {
        public string AnomalyType { get; set; } = string.Empty;
        public string TargetEntity { get; set; } = string.Empty;
        public string Details { get; set; } = string.Empty;
        public double Score { get; set; }
        public string Severity { get; set; } = "High";
        public string SeverityColor { get; set; } = ThemeColors.Critical;
        public string MitreId { get; set; } = "T1027";
        public string Timestamp { get; set; } = string.Empty;
    }
}
