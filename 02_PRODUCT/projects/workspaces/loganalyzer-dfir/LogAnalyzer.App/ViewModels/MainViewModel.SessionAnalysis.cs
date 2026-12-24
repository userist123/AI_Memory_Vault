using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using LogAnalyzer.Core.Interfaces;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Core.Services;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Infrastructure;
using LogAnalyzer.UI.Services;
using LogAnalyzer.UI.Views;

namespace LogAnalyzer.UI.ViewModels
{
    /// <summary>
    /// The rules of the application over the rows of the working database: one way for an import and for the rows an earlier use left there, so that both give the same alerts with the same
    /// severities. Nothing of the window is here: it is run away from its thread.
    /// </summary>
    internal static class SessionRules
    {
        /// <param name="Alerts">Those of the events, then those of the registry values.</param>
        /// <param name="Scope">"" when the rules read everything (<see cref="AnalysisEngine.ScopeText"/>).</param>
        /// <param name="Sigma">How many events each Sigma rule matched, by the title of the rule.</param>
        internal sealed record Result(IReadOnlyList<DetectedIssue> Alerts, string Scope, IReadOnlyList<(string Title, int Matches)> Sigma);

        // a rule of the engine keeps its number of matches and the engine its maintenance windows: two runs at once would mix them
        private static readonly object OneAtATime = new();

        /// <summary>All the events the rules read, by the list of the engine itself, and all the registry values: a part at a time, however many there are.</summary>
        internal static Result Run(IDatabaseService database, IAnalysisEngine engine, CancellationToken stop = default)
        {
            var ids = AnalysisEngine.EventIds.ToList();
            int events = 0, values = 0;
            IEnumerable<ParsedEvent> Events() { events = 0; foreach (var e in database.GetAllEvents(ids, stop)) { events++; yield return e; } }
            IEnumerable<RegistryArtifact> Values() { foreach (var value in database.GetAllRegistryArtifacts(stop)) { values++; yield return value; } }
            lock (OneAtATime)
            {
                stop.ThrowIfCancellationRequested();
                // WP15a: the procedure profile (approved accounts, maintenance windows) decides whether a log clear was planned; none = unchanged. It asks for the first and the last day.
                if (engine is AnalysisEngine profiled)
                    profiled.MaintenancePolicy = LogAnalyzer.Dfir.Profile.ProfileProvider.Shared.MaintenancePolicyFor(
                        database.GetAllEvents(ids, stop).Where(e => e.TimeCreated != default).Take(1).Concat(database.GetEvents(1, 0, null!, null!, ids, stop).Where(e => e.TimeCreated != default))
                            .Select(e => new DateTimeOffset(e.TimeCreated.ToUniversalTime())));
                var alerts = engine.AnalyzeStored(Events()).ToList();
                stop.ThrowIfCancellationRequested();
                alerts.AddRange(engine.AnalyzeRegistry(Values()));
                stop.ThrowIfCancellationRequested();
                var scope = AnalysisEngine.ScopeText(events, database.GetEventsCount(null!, null!, ids, stop), values, database.GetRegistryArtifactsCount(null!, stop));
                return new(alerts, scope, engine is AnalysisEngine ran ? ran.SigmaEngine.Rules.Select(r => (r.Title, r.MatchCount)).ToList() : []);
            }
        }
    }

    /// <summary>
    /// Whether the list of alerts is the whole answer of the rules for the rows on the pages, and what the pages say until it is (tester T14-1: after a restart the rows were read again but
    /// not the rules, and the pages and the report said 0 alerts, a low risk and nothing to group).
    /// </summary>
    public partial class MainViewModel
    {
        private const string StoredRules = "stored rules";

        /// <summary>"" when the last analysis took everything; written by the import before its result is told.</summary>
        private string _sessionAnalysisScope = "";

        /// <summary>"" = the list of alerts is whole. Otherwise why it is not, in the words the pages show: then no page gives a number of alerts, a score or a colour, and no report is made.</summary>
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(AlertsLoaded), nameof(AlertsState), nameof(AlertsEmptyText))]
        private string _alertsNotLoaded = "";
        public bool AlertsLoaded => string.IsNullOrEmpty(AlertsNotLoaded);

        /// <summary>The same in a few words, where a page has room for a number only; "" while the list is whole.</summary>
        public string AlertsState => AlertsLoaded ? "" : _rulesRunning ? "Se verifică regulile…" : "Alertele nu sunt încărcate";

        /// <summary>Under an empty list of alerts.</summary>
        public string AlertsEmptyText => AlertsLoaded ? "Nicio alertă în listă. Alertele apar după analiza evenimentelor încărcate; o listă goală nu dovedește că nu a avut loc un atac." : AlertsNotLoaded;

        /// <summary>„Rulează evaluarea de risc” has to run them: they failed, or the import broke off before them. Not so for a case: its alerts are its findings.</summary>
        private bool _rulesOwed;
        private bool _rulesRunning;
        /// <summary>„Rulează evaluarea de risc” was pressed for the run that goes on: its result is announced.</summary>
        private bool _rulesAsked;
        /// <summary>The rules were run in this session over rows that were in the working database already, not by an import.</summary>
        private bool _rulesOverStoredRows;
        private const string AlertsOfLoadedEvents = "Alerte generate din evenimentele încărcate";
        private string _alertsSource = AlertsOfLoadedEvents;

        internal const string RulesRunning = "Se verifică regulile asupra datelor din baza de lucru… Până se termină, alertele nu sunt încărcate.";
        internal const string RulesAfterTheFiles = "Se citesc fișierele, apoi se verifică regulile. Până se termină, alertele nu sunt încărcate.";
        internal const string StoredRowsJudged = "Regulile au fost verificate asupra datelor din baza de lucru: rezultatul este în „Panou general” și în „Analiza riscului”.";
        internal const string NoScoreWithoutAlerts = "NEDETERMINAT (alertele nu sunt încărcate)";

        internal static string RulesNotRun(string why) =>
            $"Regulile nu au fost verificate: {why.TrimEnd('.')}. Alertele nu sunt încărcate. Ca să le verificați acum, apăsați „Rulează evaluarea de risc” în pagina „Analiza riscului”.";
        internal static string AlertsOfCase(string caseId) => $"Alertele cazului {caseId} nu sunt încărcate. Deschideți cazul ca să le vedeți.";

        /// <summary>
        /// What a score was made from when more events are loaded than the newest that the engines beside the rules look at (<see cref="RunAnalysisAsync"/>); "" when they looked at all.
        /// </summary>
        /// <param name="ofCase">The alerts are the findings of a case.</param>
        internal static string PartlyRead(int read, int total, bool ofCase, bool rulesReadAll = true) => total <= read ? ""
            : (ofCase ? "constatările sunt ale cazului, " : rulesReadAll ? "alertele sunt din toate evenimentele încărcate, " : "")
              + $"celelalte semne numai din cele mai noi {RoText.Number(read)} din {RoText.Count(total, "eveniment", "evenimente")}";

        /// <summary>Such a score says so next to its level, and a low one is not green: what was not read can hold the signs that are missing.</summary>
        internal static (string Level, string Colour) LevelOfAPart(ExplainableRiskAssessment risk, string partly) =>
            ($"{risk.Level.Replace(" (", ", din citire parțială (", StringComparison.Ordinal).TrimEnd(')')}; {partly})", risk.Level.StartsWith("SCĂZUT", StringComparison.Ordinal) ? NeutralRiskColor : risk.LevelColor);

        /// <summary>
        /// Every page that counts the alerts or judges by them hears it here. While they are not loaded: no 0, no score and no green. A run of the rules that is not over stops and gives nothing:
        /// other rows, or none, take the place of those it reads.
        /// </summary>
        /// <param name="notLoaded">"" = the list is whole; the caller counts it (<see cref="ReloadDashboardStats"/>) and has it judged (<see cref="RunAnalysisAsync"/>).</param>
        private void AlertsAre(string notLoaded, bool rulesOwed = false, bool rulesRunning = false)
        {
            _slowWork?.Drop(StoredRules);
            (_rulesOwed, _rulesRunning, _rulesAsked, _rulesOverStoredRows) = (rulesOwed, rulesRunning, false, false);
            AlertsNotLoaded = notLoaded;
            ShowAlertsCaption();
            if (AlertsLoaded) return;
            ShowAlertCounts();
            AiHasEvidence = false;
            AiRiskScore = 0;
            AiRiskLevel = NoScoreWithoutAlerts;
            AiRiskColor = NeutralRiskColor;
            AiExecutiveSummary = AlertsNotLoaded;
            ExplainableRiskFactors.Clear();
            ShowMitreCoverage();
            UpdateStorylineAndAptAttribution();
        }

        private void ShowAlertsCaption() => AlertsCaption = AlertsLoaded ? _alertsSource : AlertsState;

        private void ShowAlertCounts()
        {
            var of = SeverityDistribution.Count(DetectedIssues);
            TotalAlertsCount = TileText.Count(of.Total, AlertsLoaded);
            CriticalAlertsCount = TileText.Count(of.Critical, AlertsLoaded);
            HighAlertsCount = TileText.Count(of.High, AlertsLoaded);
            MediumAlertsCount = TileText.Count(of.Medium, AlertsLoaded);
            LowAlertsCount = TileText.Count(of.LowOrInfo, AlertsLoaded);
            LoadedAlertTechniques = !AlertsLoaded ? null : DetectedIssues
                .Where(i => !i.IsTestAlert && !string.IsNullOrWhiteSpace(i.MitreTechniqueId))
                .GroupBy(i => i.MitreTechniqueId.Trim(), StringComparer.OrdinalIgnoreCase)
                .Select(g => new AlertTechniqueCount(g.Key, g.Count()))
                .OrderByDescending(t => t.Count).ThenBy(t => t.TechId, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        /// <summary>At the start: the rules over the rows an earlier use left. False = they are the rows of a case, whose alerts are its findings and come with the case.</summary>
        private bool RunRulesOverStoredRows()
        {
            if (_databaseService.Origin is { CaseId.Length: > 0 } rows) { AlertsAre(AlertsOfCase(rows.CaseId)); return false; }
            RunRules();
            return true;
        }

        /// <summary>In the background; the alerts, the score and the storyline follow when they end. An empty database gives none, and the pages say what they say of an empty one.</summary>
        private void RunRules()
        {
            AlertsAre(RulesRunning, rulesRunning: true);
            Besides.Read(StoredRules, stop => SessionRules.Run(_databaseService, _analysisEngine, stop), found =>
            {
                var asked = _rulesAsked;
                ShowAlertsOfRules(found);
                _rulesOverStoredRows = true;
                ReloadDashboardStats();
                _ = RunAnalysisAsync(announce: true, ofStoredRows: !asked);
            }, ex =>
            {
                AlertsAre(RulesNotRun(LogAnalyzer.Dfir.Language.ErrorText.Of(ex)), rulesOwed: true);
                StatusMessage = AlertsNotLoaded;
                AskAboutDamage(ex);
                _ = RunAnalysisAsync(announce: false);   // the pages that count events do not need the alerts
            });
        }

        /// <summary>True = the rules have not been run over the rows on the pages: they run now, and the analysis follows their result.</summary>
        private bool RulesComeFirst()
        {
            if (!_rulesOwed && !_rulesRunning) return false;
            if (_rulesOwed) RunRules();
            _rulesAsked = true;
            StatusMessage = AlertsNotLoaded;
            return true;
        }

        /// <summary>The alerts of the rules join those the analyst has added meanwhile; the page of the rules says how often each one matched.</summary>
        private void ShowAlertsOfRules(SessionRules.Result found)
        {
            AlertsAre("");
            DetectedIssues.AddRange(found.Alerts);
            _sessionAnalysisScope = found.Scope;
            foreach (var (title, matches) in found.Sigma)
            {
                if (SigmaRules.FirstOrDefault(r => r.RuleName.Contains(title) || title.Contains(r.RuleName)) is not { } shown) continue;
                shown.Status = matches > 0 ? $"{matches} potriviri" : "Activă";
                shown.RuleStatusColor = matches > 0 ? ThemeColors.Critical : ThemeColors.Success;
            }
        }

        /// <summary>Why no file is made of the alerts now; null when their list is whole. A report with 0 alerts because they were not loaded would say something false.</summary>
        private string? AlertsRefusal() => AlertsLoaded ? null
            : AlertsNotLoaded + (_rulesRunning ? " Exportați după ce se termină; nu s-a creat niciun fișier." : " Nu s-a creat niciun fișier.");
    }
}
