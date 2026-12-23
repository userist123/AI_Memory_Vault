using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Windows.Investigation;

namespace LogAnalyzer.UI.ViewModels
{
    /// <summary>
    /// Evaluation 2026-11-05: the advanced pages (Panou general, Firul atacului, Conturi locale și USB, Jurnale, Cronologie, MITRE) read a working
    /// database filled only by „Încarcă jurnale”, so next to a case with 67 123 events and a critical incident chain they showed 16 161 events,
    /// 0 alerts and „niciun atac”. Now the open case is their source: when a run ends or a case is opened, the working database is refilled from
    /// the case's own EVTX copies (read in place, no second custody import) and the alerts are the case's findings, not a second rule engine.
    /// </summary>
    public partial class MainViewModel
    {
        /// <summary>Says which data the advanced pages show; printed on them so the operator never mistakes one data set for another.</summary>
        [ObservableProperty] private string _workspaceSourceLine = NoCaseSourceLine;

        internal const string LoadedFiles = "Paginile avansate arată fișierele încărcate cu „Încarcă jurnale Windows”";
        public const string NoCaseSourceLine = LoadedFiles + " (niciun caz deschis).";

        /// <summary>Above the registry table: that its rows come from the open case ("" = they do not).</summary>
        [ObservableProperty] private string _registrySourceLine = "";
        /// <summary>The empty state of the timeline page, by what was looked for.</summary>
        [ObservableProperty] private string _timelineEmptyText = "Nu este niciun eveniment în listă.";
        private string _caseRegistryEmptyText = "";

        // „Conturi locale și USB”: what its empty tables say, by whether any event of a .evtx file could be read.
        public const string TableHintFromEvents = "Niciun rând de afișat. Tabelul se completează din analiza evenimentelor încărcate.";
        public const string TableHintNoEvtx = "Niciun rând: cazul deschis nu are evenimente citite din fișiere .evtx, deci acest tabel nu este calculat. Aceasta nu înseamnă că nu s-a întâmplat nimic.";
        public const string MediaHintFromEvents = "Niciun rând: în evenimentele citite nu apare niciun mediu de stocare. Windows scrie evenimentul 6416 numai dacă auditul Plug and Play este pornit; lipsa rândurilor nu dovedește că nu s-a conectat nimic.";
        public const string SessionsHintFromEvents = "Niciun rând: analiza nu a fost rulată sau datele analizate nu conțin evenimente 4624, 4634, 4647, 4800 ori 4801 ale unui cont de utilizator (interactiv).";
        [ObservableProperty] private string _standaloneTableHint = TableHintFromEvents;
        [ObservableProperty] private string _standaloneMediaHint = MediaHintFromEvents;
        [ObservableProperty] private string _standaloneSessionsHint = SessionsHintFromEvents;

        internal void ShowStandaloneHints(bool noEvtx)
        {
            StandaloneTableHint = noEvtx ? TableHintNoEvtx : TableHintFromEvents;
            StandaloneMediaHint = noEvtx ? TableHintNoEvtx : MediaHintFromEvents;
            StandaloneSessionsHint = noEvtx ? TableHintNoEvtx : SessionsHintFromEvents;
        }

        private const string LoadedEvents = "Total înregistrări încărcate";
        // What the cards say under their numbers, by where the numbers come from.
        [ObservableProperty] private string _eventsCaption = LoadedEvents;
        [ObservableProperty] private string _alertsCaption = AlertsOfLoadedEvents;
        [ObservableProperty] private string _hostsCaption = "Stații distincte din evenimentele încărcate";
        [ObservableProperty] private string _timelineBadge = "Din jurnale";
        public TimelineSummary ShownTimelineSummary => AdvancedCaseData.PageSummary(TimelineItems.ToList());
        /// <summary>Stations named by the case timeline, when the pages show the timeline; null = they are counted from the loaded events.</summary>
        private int? _timelineHosts;

        /// <param name="timelineRows">Rows of the case timeline shown because no log file gave events; 0 otherwise.</param>
        private void ShowSourceCaptions(bool caseOpen, int timelineRows, bool noEvtx = false)
        {
            ShowStandaloneHints(noEvtx);
            EventsCaption = timelineRows > 0 ? $"Înregistrări de jurnal Windows din cronologia cazului (care are {LogAnalyzer.Dfir.Language.RoText.Count(timelineRows, "rând", "rânduri")})" : caseOpen ? "Total înregistrări din cazul curent" : LoadedEvents;
            _alertsSource = caseOpen ? "Constatările cazului deschis" : AlertsOfLoadedEvents;
            ShowAlertsCaption();
            HostsCaption = timelineRows > 0 ? "Stații numite în cronologia cazului" : "Stații distincte din evenimentele încărcate";
            TimelineBadge = timelineRows > 0 ? "Din cronologia cazului" : "Din jurnale";
        }

        private CancellationTokenSource? _caseWorkspaceCts;
        private string _workspaceCaseId = "";

        private void OnInvestigationStateChanged(object? sender, EventArgs e)
        {
            if (Investigation.CurrentResult is { Case: not null } r) _ = LoadCaseIntoWorkspaceAsync(r);
        }

        /// <summary>The case EVTX copies the advanced pages read: inside the case folder only, existing, each path once.</summary>
        internal static IReadOnlyList<string> CaseEvtxFiles(LogAnalyzer.Dfir.Case.CaseWorkspace ws)
        {
            var files = new List<string>();
            foreach (var e in ws.LoadEvidence())
            {
                if (!e.StoredPath.EndsWith(".evtx", StringComparison.OrdinalIgnoreCase)) continue;
                if (ws.TryFullPath(e.StoredPath, out var full) && File.Exists(full)) files.Add(full);
            }
            return files.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        /// <summary>
        /// The case's findings as the alerts of the advanced pages (same ids, severity, technique and text as the case report). An alert carries the
        /// event-log records its finding names as evidence, read from the case timeline; a finding that names none gets none.
        /// </summary>
        /// <param name="rejected">The findings the reviewer decided are „fals pozitiv”, with the decision (<see cref="ClosureSection.Rejected"/>).</param>
        internal static List<DetectedIssue> IssuesFromFindings(IEnumerable<Finding> findings, IReadOnlyList<TimelineEvent>? timeline = null, IReadOnlyDictionary<string, LogAnalyzer.Dfir.Case.FindingReview>? rejected = null)
        {
            var list = findings.ToList();
            var named = list.SelectMany(f => f.SupportingEvidence).Select(r => (r.EvidenceId, r.Locator)).ToHashSet();
            var rows = new Dictionary<(string, string), TimelineEvent>();
            foreach (var e in timeline ?? [])
                if (named.Contains((e.EvidenceId, e.Locator)) && e.Source.StartsWith("EventLog:", StringComparison.Ordinal)) rows.TryAdd((e.EvidenceId, e.Locator), e);

            return list.Select(f =>
            {
                var (title, severity) = Told(f, rejected);
                var issue = new DetectedIssue
                {
                    Title = title,
                    Severity = severity,
                    Explanation = f.Description,
                    Plain = LogAnalyzer.Dfir.Language.PlainStory.Current(f),   // the same sentence as the investigation page
                    MitreTechniqueId = f.MitreTechniqueId ?? "",
                    MitreTacticName = LogAnalyzer.Dfir.Language.RoLabels.Category(f.Category ?? ""),
                    RecommendedNextSteps = [.. f.RecommendedNextSteps],
                };
                var matches = new EventMatches();
                foreach (var key in f.SupportingEvidence.Select(r => (r.EvidenceId, r.Locator)).Distinct())
                    if (rows.TryGetValue(key, out var e) && int.TryParse(e.EventId, out var id))
                        matches.Add(new ParsedEvent
                        {
                            EventId = id,
                            TimeCreated = e.Time.Utc?.UtcDateTime ?? default,
                            ProviderName = e.Provider,
                            MachineName = e.Host.Length > 0 ? e.Host : null,
                            Message = e.Summary,
                        });
                if (matches.Count > 0) matches.AttachTo(issue);
                if ((f.FirstSeenUtc ?? f.LastSeenUtc) is { } seen) issue.CreatedAt = seen.UtcDateTime;
                issue.LastSeenUtc = f.LastSeenUtc?.UtcDateTime;   // the finding knows it also for evidence that is no event-log record
                return issue;
            }).ToList();
        }

        /// <summary>
        /// The title and the severity of the alert of a finding. One that the reviewer rejected as „fals pozitiv” stays in the list and says it, but is informative: the pages that count the grave
        /// alerts do not count it, as the result of the case and the report do not (T17-2).
        /// </summary>
        internal static (string Title, string Severity) Told(Finding f, IReadOnlyDictionary<string, LogAnalyzer.Dfir.Case.FindingReview>? rejected) =>
            rejected?.GetValueOrDefault(f.FindingId) is { } decision ? ($"{f.FindingId} · {f.Title} ({ClosureSection.RejectedWords(decision)})", "Info")
            : ($"{f.FindingId} · {f.Title}", f.Severity switch
            {
                LogAnalyzer.Dfir.Model.Severity.Critical => "Critical",
                LogAnalyzer.Dfir.Model.Severity.High => "High",
                LogAnalyzer.Dfir.Model.Severity.Medium => "Medium",
                LogAnalyzer.Dfir.Model.Severity.Low => "Low",
                _ => "Info",
            });

        /// <summary>A decision was recorded while the case stands on the advanced pages: its alert says it at once, and what is counted from the alerts is counted again.</summary>
        private void OnInvestigationDecided(object? sender, EventArgs e)
        {
            if (Investigation.CurrentResult is not { Case: { } ws } r || _workspaceCaseId != ws.Info.CaseId || !AlertsLoaded) return;
            var rejected = ClosureSection.Rejected(ws, r.Findings);
            foreach (var f in r.Findings)
                if (DetectedIssues.FirstOrDefault(i => i.Title.StartsWith(f.FindingId + " · ", StringComparison.Ordinal)) is { } alert) (alert.Title, alert.Severity) = Told(f, rejected);
            ReloadDashboardStats();
            ShowMitreCoverage();
            UpdateStorylineAndAptAttribution();
        }

        /// <summary>The steps of a finding as the window of its alert shows them under „Ce faceți”; "" = the alert has none of its own.</summary>
        internal static string StepsOf(DetectedIssue alert) => alert.RecommendedNextSteps is not { Count: > 0 } steps ? ""
            : steps.Count == 1 ? steps[0] : string.Join(Environment.NewLine, steps.Select((s, i) => $"{i + 1}. {s}"));

        internal static string CaseSourceLine(InvestigationResult r, int events, int problems, int timelineRows = 0, int timelineRecords = 0)
        {
            static string N(int n, string one, string many) => LogAnalyzer.Dfir.Language.RoText.Count(n, one, many);
            var findings = r.Findings.Count == 1 ? "singura constatare a lui" : $"cele {N(r.Findings.Count, "constatare", "constatări")} ale lui";
            var source = events > 0 ? $"{N(events, "eveniment", "evenimente")} din copiile EVTX ale cazului și {findings}."
                : timelineRows > 0 ? $"din cronologia cazului, {N(timelineRows, "eveniment", "evenimente")} (din care {N(timelineRecords, "înregistrare de jurnal Windows", "înregistrări de jurnal Windows")}), și {findings}. "
                    + "Nu s-a citit niciun eveniment dintr-un fișier .evtx, deci ce se numără numai din jurnale (conturi, USB, Active Directory, scor de risc) nu este calculat."
                : $"cazul nu are niciun eveniment citit; se arată {findings}.";
            return $"Paginile avansate arată cazul {r.Case!.Info.CaseId} („{r.Case.Info.Name}”): {source}"
                + (problems > 0 ? $" {N(problems, "fișier EVTX nu a putut fi citit complet", "fișiere EVTX nu au putut fi citite complet")} (vezi jurnalul aplicației)." : "");
        }

        /// <summary>
        /// Refills the working database and the alerts from the case. Review 2026-11-05: loads and manual imports run one at a time behind
        /// <see cref="_workspaceGate"/> (a newer one cancels the older and waits for it, so two cases never share the store); the token reaches every
        /// 5000-event batch; any failure is shown in the banner, never left as „Se încarcă…”.
        /// </summary>
        internal async Task LoadCaseIntoWorkspaceAsync(InvestigationResult r)
        {
            _caseWorkspaceCts?.Cancel();
            var cts = new CancellationTokenSource();
            _caseWorkspaceCts = cts;
            var ws = r.Case!;
            await _workspaceGate.WaitAsync();
            try
            {
                if (cts.IsCancellationRequested) return;
                WorkspaceSourceLine = $"Se încarcă în paginile avansate cazul {ws.Info.CaseId}…";
                Events.Clear(); RegistryArtifacts.Clear(); DetectedIssues.Clear(); TimelineItems.Clear();
                _workspaceCaseId = ws.Info.CaseId;
                _timelineHosts = null;
                AlertsAre($"Se încarcă în paginile avansate cazul {ws.Info.CaseId}. Până se termină, alertele lui nu sunt încărcate.");
                ShowSourceCaptions(caseOpen: true, 0);
                var errors = new List<string>();
                int timelineRows = 0, timelineRecords = 0, notWhole = 0;
                int saved = await Task.Run(() =>
                {
                    _databaseService.ClearDatabase();
                    KeepOrigin(ws.Info.CaseId, CaseNotWhole);   // until the last row of the case is stored
                    int n = 0;
                    // the registry records the case already has (its parsers read the hives): the page „Analiza registrului” shows them, nothing is parsed again
                    var records = AdvancedCaseData.RegistryRecords(r.Timeline).ToList();
                    _databaseService.SaveRegistryArtifacts(records);
                    if (records.Count == 0) _caseRegistryEmptyText = AdvancedCaseData.NoRegistryText(ws.Info.CaseId, ws.LoadEvidence(), r.Parsing);
                    else _caseRegistryEmptyText = "";
                    foreach (var f in CaseEvtxFiles(ws))
                    {
                        cts.Token.ThrowIfCancellationRequested();
                        int before = errors.Count;
                        n += IngestEvtxFile(f, errors, cts.Token);
                        if (errors.Count > before) notWhole++;   // more than one line can be about the same file
                    }
                    // no log file gave an event: the pages show the case's own timeline, so they are not blank next to a case with findings
                    if (n == 0)
                    {
                        foreach (var chunk in r.Timeline.Chunk(5000))
                        {
                            cts.Token.ThrowIfCancellationRequested();
                            var logRows = chunk.Select(AdvancedCaseData.EventRecord).OfType<ParsedEvent>().ToList();
                            _databaseService.SaveTimeline(chunk.Select(AdvancedCaseData.TimelineRow));
                            _databaseService.SaveEvents(logRows);
                            timelineRows += chunk.Length;
                            timelineRecords += logRows.Count;
                        }
                        if (timelineRows > 0)
                            _timelineHosts = r.Timeline.Select(e => e.Host).Where(h => h.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Count();
                    }
                    KeepOrigin(ws.Info.CaseId, notWhole == 0 ? "" : LogAnalyzer.Dfir.Language.RoText.Count(notWhole, "fișier EVTX al lui nu a putut fi citit complet.", "fișiere EVTX ale lui nu au putut fi citite complet."));
                    return n;
                }, cts.Token);
                if (cts.IsCancellationRequested) return;
                AlertsAre("");
                var rejected = ClosureSection.Rejected(ws, r.Findings);
                foreach (var i in IssuesFromFindings(r.Findings.OrderBy(f => rejected.ContainsKey(f.FindingId)).ThenByDescending(f => f.Severity).ThenBy(f => f.FirstSeenUtc ?? DateTimeOffset.MaxValue).ToList(), r.Timeline, rejected)) DetectedIssues.Add(i);
                ShowSourceCaptions(caseOpen: true, timelineRows, noEvtx: saved == 0);
                if (errors.Count > 0) _auditService.LogAction("CASE_WORKSPACE_ERRORS", string.Join(" | ", errors));
                EvtxCurrentPage = 1; RegistryCurrentPage = 1; TimelineCurrentPage = 1;
                ReloadEvtxFromDb(); ReloadRegistryFromDb(); ReloadTimelineFromDb(); ReloadDashboardStats(); UpdateDatabaseSize();
                ProvenanceStatusMessage = $"Cazul {ws.Info.CaseId}: {Investigation.IntegrityLine}";
                WorkspaceSourceLine = CaseSourceLine(r, saved, notWhole, timelineRows, timelineRecords);
                await RunAnalysisAsync(announce: false);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                WorkspaceSourceLine = $"Cazul {ws.Info.CaseId} nu a putut fi încărcat în paginile avansate: {LogAnalyzer.Dfir.Language.ErrorText.Of(ex).TrimEnd('.')}. Paginile avansate pot fi goale sau incomplete.";
                // nothing of the case shown before stays on the pages under this one's name
                _timelineHosts = null;
                AlertsAre(AlertsOfCase(ws.Info.CaseId));
                Events.Clear(); RegistryArtifacts.Clear(); DetectedIssues.Clear(); TimelineItems.Clear();
                try
                {
                    await Task.Run(_databaseService.ClearDatabase);
                    ReloadEvtxFromDb(); ReloadRegistryFromDb(); ReloadTimelineFromDb(); ReloadDashboardStats();
                    await RunAnalysisAsync(announce: false);
                }
                catch (Exception dex) when (dex is not OutOfMemoryException) { StatusMessage = "Paginile avansate nu au putut fi golite: " + LogAnalyzer.Dfir.Language.ErrorText.Of(dex); }
                try { _auditService.LogAction("CASE_WORKSPACE_FAILED", $"{ws.Info.CaseId}: {ex.GetType().Name}: {LogAnalyzer.Dfir.Language.ErrorText.Of(ex)}"); } catch (Exception aex) when (aex is IOException or UnauthorizedAccessException) { }
            }
            finally { _workspaceGate.Release(); }
        }

        private readonly SemaphoreSlim _workspaceGate = new(1, 1);
        private bool _analysisRerun, _analysisRerunAnnounce;
    }
}