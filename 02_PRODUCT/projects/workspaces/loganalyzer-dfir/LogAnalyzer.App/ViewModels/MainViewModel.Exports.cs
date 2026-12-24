using System;
using System.Collections.Generic;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Core.Services;
using LogAnalyzer.Dfir.Language;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Win32;

namespace LogAnalyzer.UI.ViewModels
{
    /// <summary>Exports of the main window (audit 2026-12-22): the sealed package is the archive of the open case, never a package made up from the session.</summary>
    public partial class MainViewModel
    {
        [ObservableProperty] private string _analystNoteMessage = string.Empty;
        private string _noteCaseId = string.Empty;
        private bool _notesFollowCase;

        partial void OnIsAnalystDrawerOpenChanged(bool value)
        {
            if (!value) return;
            if (!_notesFollowCase)
            {
                _notesFollowCase = true;
                Investigation.StateChanged += (_, _) => OnPropertyChanged(nameof(AnalystCaseStatus));
            }
            AnalystNoteMessage = string.Empty;
            OnPropertyChanged(nameof(AnalystCaseStatus));   // the stage may have changed on the Investigation page
        }

        partial void OnAnalystCaseNotesChanged(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) _noteCaseId = string.Empty;
            else if (_noteCaseId.Length == 0) _noteCaseId = Investigation.CurrentResult?.Case.Info.CaseId ?? string.Empty;
        }

        [RelayCommand]
        private void SaveAnalystNote()
        {
            if (!LogAnalyzer.Core.Services.LicenseGate.Require(LogAnalyzer.Core.Services.LicenseFeatures.CaseLocal, out var licenseRefusal)) { AnalystNoteMessage = licenseRefusal; return; }
            var (saved, message) = AnalystNoteStore.Save(Investigation.CurrentResult?.Case, LogAnalyzer.Dfir.Auth.OperatorIdentity.Who, AnalystCaseNotes, ref _noteCaseId);
            if (saved)
            {
                AnalystCaseNotes = string.Empty;
                Investigation.RefreshWorkflow();
            }
            AnalystNoteMessage = message;
        }

        /// <summary>The severity word of a timeline row made from an event, so that the severity filter of the screen has something to compare.</summary>
        internal static string TimelineSeverity(string? level) => EventLevels.Canonical(level) switch
        {
            EventLevels.Critical => "Critical",
            EventLevels.Error => "High",
            EventLevels.Warning => "Medium",
            EventLevels.Information => "Info",
            EventLevels.Verbose => "Detaliat",
            _ => level ?? "",
        };

        /// <summary>Why nothing is exported while data is still being loaded (a file would hold a part of it and not say so) or another export is made; null when neither.</summary>
        private string? LoadingRefusal() => _exporting ? "Un alt export este în curs. Reluați după ce se termină; nu s-a creat niciun fișier."
            : IsLoading || _workspaceGate.CurrentCount == 0
            ? "Încărcarea datelor nu s-a terminat. Exportați după terminare; nu s-a creat niciun fișier."
            : null;

        /// <summary>Why no file that tells what the analysis found is made while it runs: it would say that nothing was looked for. Null when it is over.</summary>
        private string? AnalysisRefusal() => _aiRunning ? "Analiza evenimentelor este în curs. Exportați după terminarea ei; nu s-a creat niciun fișier." : null;

        private bool _exporting;

        /// <summary>
        /// Keeps the data of the pages as it is while an export reads the working database (away from the window's thread) and writes its file: an import or a case that comes
        /// meanwhile waits for it, so that no file is made of two sets of data. Null, with the reason shown, when nothing can be exported now: also while the rows of an older
        /// version change their layout, which may take minutes.
        /// </summary>
        private IDisposable? HoldDataForExport()
        {
            if (LoadingRefusal() is { } refusal) { StatusMessage = refusal; return null; }
            if (WaitsForOlderRows is { } waits) { StatusMessage = waits + " Exportați după ce se termină; nu s-a creat niciun fișier."; return null; }
            _workspaceGate.Wait(0);     // free: this thread has just seen it, and only this thread takes it
            _exporting = true;
            _exportOf = _replacementsSaid;
            _kerberosSaid = KerberosLine(_aiRunning || _analysisOf != _replacementsSaid ? null : KerberosFindings?.Select(f => f.Severity).ToList(), SecurityLogRead,
                LogAnalyzer.UI.Views.LocalAccountsScope.IsInsula ? "" : LogAnalyzer.Core.Services.Edition.ModuleCatalog.Pages.Single(p => p.Key == "8.ad").Title, _wholeSession?.AdCut ?? "");
            var held = new HeldData(this);
            _ = SayWhatTheExportWaitsFor(held);
            return held;
        }

        private sealed class HeldData(MainViewModel owner) : IDisposable
        {
            private volatile bool _over;
            public bool Over => _over;
            public void Dispose() { _over = true; owner._exporting = false; owner._workspaceGate.Release(); }
        }

        /// <summary>Which data the pages showed when the export began (<see cref="Replacements"/>).</summary>
        private int _exportOf;

        internal const string NotExported = "Exportul nu s-a făcut și nu s-a creat niciun fișier. ";

        /// <summary>
        /// Asked after the last read of an export and before its file is written. True = an older version of the application has put its own data in the working database since the export
        /// began, so the source line, the alerts and the hashes do not belong to the rows that were read: no file is made, the pages say it and are read again.
        /// </summary>
        private bool ReplacedMeanwhile()
        {
            SayWhatAnOlderVersionDid();
            if (_replacementsSaid == _exportOf) return false;
            _ = SayAfterTheAnalysis(NotExported + OlderVersionNotice);
            return true;
        }

        /// <summary>An older version put its own data in the working database while the rows of a table were written.</summary>
        private sealed class ReplacedWhileWrittenException : Exception;

        /// <summary>Asked when the last row of a table is written and before the file gets the name that was chosen: it never holds rows of two sets of data, nor of one the pages did not show.</summary>
        private void StopWhenReplaced()
        {
            if (Replacements() != _exportOf) throw new ReplacedWhileWrittenException();
        }

        private string? WaitsForOlderRows => SlowText is var text && text != SearchingText ? text : null;

        /// <summary>The read of an export may be the one that finds the rows of an older version. It then waits for all of them, in the background, and the status line says so.</summary>
        private async Task SayWhatTheExportWaitsFor(HeldData held)
        {
            while (!held.Over)
            {
                await Task.Delay(500).ConfigureAwait(false);
                if (WaitsForOlderRows is { } waits) ToWindow(() => { if (!held.Over) StatusMessage = waits + " Exportul se face după aceea."; });
            }
        }

        internal static string RegistrySearch(string category, string search) =>
            category == "Persistență (Run/Autorun)" ? $"[CAT:Persist]{search}"
            : category == "Configurație (Sistem)" ? $"[CAT:Config]{search}"
            : search;

        /// <summary>
        /// The table the current page shows, with the filters of the screen said in words; no table on other pages. What the screen holds is taken here; what is returned counts the
        /// rows in the working database, so it is run away from the window's thread.
        /// </summary>
        private Func<(TableCsv? Table, string Filters)> ScreenTable()
        {
            var (searched, searchedText) = RowsFor(_searchedEvents, SearchEventsText);
            var search = GetFilteredSearchText(searchedText);
            var levels = new[] { (FilterCritical, "Critic"), (FilterHigh, "Eroare"), (FilterMedium, "Avertisment"), (FilterInfo, "Informativ") };
            var filters = new List<string>();
            if (!string.IsNullOrWhiteSpace(SearchEventsText)) filters.Add($"căutare „{SearchEventsText}”{(IsOfSearch(_searchedEvents, SearchEventsText) ? GlobalSearch.Manner(SearchEventsText) : "")}");
            if (levels.Any(l => !l.Item1)) filters.Add("niveluri " + (levels.Any(l => l.Item1) ? string.Join(", ", levels.Where(l => l.Item1).Select(l => l.Item2)) : "niciunul"));
            if (FilterTimeframePreset is "Ultima zi" or "Ultimele 7 zile") filters.Add("perioada: " + FilterTimeframePreset.ToLowerInvariant());
            var missing = MissingRows() is { Length: > 0 } left ? " " + left : "";   // a table made of a part of the files says so in the file too
            string Said(List<string> parts, string order) => (parts.Count == 0 ? "Fără filtre." : "Filtre: " + string.Join("; ", parts) + ".") + " " + order + missing;
            const string newest = "Ordinea: cele mai noi primele.";

            var eventParts = new List<string>(filters);
            if (!string.IsNullOrWhiteSpace(FilterEventId)) eventParts.Add("ID-uri " + FilterEventId);
            if (FilterFailedLogins) eventParts.Add("autentificări eșuate");
            if (FilterPrivEsc) eventParts.Add("conturi și privilegii");
            var ids = SelectedProfile?.TargetEventIds ?? new List<int>();
            if (ids.Count > 0) eventParts.Add($"profil „{SelectedProfile!.Name}”");
            var registry = new List<string>();
            if (!string.IsNullOrWhiteSpace(SearchArtifactsText)) registry.Add($"căutare „{SearchArtifactsText}”{(IsOfSearch(_searchedRegistry, SearchArtifactsText) ? GlobalSearch.Manner(SearchArtifactsText) : "")}");
            if (RegistrySearch(SelectedRegistryCategory, "").Length > 0) registry.Add($"categoria „{SelectedRegistryCategory}”");
            var (values, valuesText) = RowsFor(_searchedRegistry, SearchArtifactsText);
            var registrySearch = RegistrySearch(SelectedRegistryCategory, valuesText);
            var tab = SelectedTabIndex;
            var alerts = tab == 3 ? IssuesView.Cast<DetectedIssue>().ToList() : [];
            var alertFilter = (HideVerifiedAlerts ? "Alertele verificate sunt ascunse. Ordinea: cea din tabel." : "Toate alertele sesiunii. Ordinea: cea din tabel.") + missing;

            return () =>
            {
                switch (tab)
                {
                    case 1:
                        return (TableCsv.Events(searched, search, ids), Said(eventParts, newest));
                    case 2:
                        return (TableCsv.Registry(values, registrySearch), Said(registry, "Ordinea: cea a importului."));
                    case 3:
                        return (TableCsv.Alerts(alerts), alertFilter);
                    case 4:
                        return (TableCsv.Timeline(searched, search), Said(filters, newest));
                    default:
                        return (null, "");
                }
            };
        }

        /// <param name="ofThePages">The rows are those of the pages, so the data is held (<see cref="HoldDataForExport"/>); false = the alerts of live monitoring, which no import replaces.</param>
        private async Task SaveTableCsvAsync(TableCsv table, string filters, bool ofThePages)
        {
            var dialog = new SaveFileDialog
            {
                Filter = "Fișiere CSV (*.csv)|*.csv",
                FileName = $"{table.FileStem}_{DateTime.Now:yyyyMMdd_HHmmss}.csv"
            };
            if (dialog.ShowDialog() != true) return;
            var (caseId, file) = (LiveCaseId, dialog.FileName);
            var unfinished = file + ".incomplet";
            int written = 0;
            StatusMessage = $"Se scrie tabelul „{table.Title}” ({LogAnalyzer.Dfir.Language.RoText.Count(table.Count, "rând", "rânduri")})…";
            string? refused;
            try
            {
                refused = await Task.Run(() => LogAnalyzer.UI.Services.ExportAudit.Run(caseId, "csv", table.Count, file, () =>
                {
                    try
                    {
                        if (File.Exists(file)) using (File.Open(file, FileMode.Open, FileAccess.Write, FileShare.None)) { }   // open in another program: said now, not after the last row
                        // the application can be closed meanwhile: a half-written file would be a silent cut, so the name that was chosen appears with the last row
                        using (var writer = new StreamWriter(unfinished, false, Encoding.UTF8)) written = table.Write(new PasswordFreeCsv(writer), filters + " " + PasswordFreeCsv.Notice);
                        if (ofThePages) StopWhenReplaced();
                        File.Move(unfinished, file, overwrite: true);
                    }
                    catch { File.Delete(unfinished); throw; }
                }));
            }
            catch (ReplacedWhileWrittenException) { ReplacedMeanwhile(); return; }
            if (refused is not null) { ShowExportRefused(refused); return; }
            StatusMessage = $"Export CSV, tabelul „{table.Title}”: {written} rânduri (toate paginile)."
                + (written != table.Count ? " Datele s-au schimbat în timpul exportului: fișierul poate avea rânduri lipsă sau repetate." : "");
            MessageBox.Show(StatusMessage, "Export reușit", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        /// <summary>The alerts of live monitoring are not part of the session report, STIX or MISP: this is how they are kept.</summary>
        [RelayCommand]
        private async Task ExportLiveAlertsCsv()
        {
            if (!LogAnalyzer.Core.Services.LicenseGate.Require(LogAnalyzer.Core.Services.LicenseFeatures.ReportPv, out var licenseRefusal)) { StatusMessage = licenseRefusal; return; }
            if (LiveAlerts.Count == 0) { StatusMessage = "Nu există alerte în timp real de salvat; nu s-a creat niciun fișier."; return; }
            try
            {
                await SaveTableCsvAsync(TableCsv.Alerts(LiveAlerts.ToList(), "Alerte_timp_real", "Alerte ale monitorizării în timp real"),
                    $"Alertele păstrate în pagină (cel mult {LiveAlertRows}). Nu fac parte din datele cazului. {_liveAlertList.Note}".TrimEnd(), ofThePages: false);
            }
            catch (Exception ex) { StatusMessage = $"Alertele nu au putut fi salvate: {ErrorText.Of(ex)}"; }
        }

        /// <summary>What the session report, STIX and MISP cover: the source, the volume, the period, and what is not in them. Reads the working database: not on the window's thread.</summary>
        private IReadOnlyList<string> SessionScope()
        {
            int events = _databaseService.GetEventsCount(null!, null!, null!);
            var newest = _databaseService.GetEvents(1, 0, null!, null!, null!).FirstOrDefault()?.TimeCreated ?? default;
            // events without a time sort last, and the tables of a triage may bring thousands of them: the oldest dated one is looked for from the last page on
            DateTime oldest = default;
            for (int to = newest == default ? 0 : events, from; to > 0 && oldest == default; to = from)
            {
                from = Math.Max(0, to - 500);
                oldest = _databaseService.GetEvents(to - from, from, null!, null!, null!).Where(e => e.TimeCreated != default).Select(e => e.TimeCreated).DefaultIfEmpty().Min();
            }
            var kerberos = _kerberosSaid ?? "";
            // none found where none could be found; the isolated edition is for stations without a domain, so there it is not told
            if (kerberos.Length == 0 && events > 0 && !LogAnalyzer.UI.Views.LocalAccountsScope.IsInsula && !_databaseService.GetEvents(1, 0, null!, null!, [4768, 4769, 4771]).Any()) kerberos = NoKerberosEvents;
            return SessionScopeLines(WorkspaceSourceLine, _currentSessionHashes, events, _databaseService.GetRegistryArtifactsCount(null!),
                _databaseService.GetTimelineCount(null!), oldest, newest, _rulesOverStoredRows, kerberos);
        }

        /// <summary>What the files of the session say of the signs of attack on the domain, as the pages showed them when the export began (<see cref="HoldDataForExport"/>).</summary>
        private string? _kerberosSaid;

        internal const string NoKerberosAnalysis = "Semnele de atac asupra parolelor de domeniu (Kerberos) nu au fost căutate: analiza evenimentelor nu s-a făcut pe datele de acum.";
        internal const string NoKerberosEvents = "Semnele de atac asupra parolelor de domeniu (Kerberos) nu au putut fi căutate: datele încărcate nu au evenimente Kerberos (4768, 4769, 4771); le scrie numai un controler de domeniu.";

        /// <summary>
        /// The signs of attack on the passwords of a domain are not alerts, so the list of alerts of a file does not hold them: how many there are, how serious and on which page; "" when they were
        /// looked for and there are none (T16-3).
        /// </summary>
        /// <param name="severities">Of every row of that page; an informative one is an observation and is not counted there either. Null = the analysis of the data on the pages is not over.</param>
        /// <param name="page">The page that lists them; "" = this edition has none.</param>
        /// <param name="cut">Which events were not looked at, in a sentence (<see cref="WholeSession.AdCut"/>); "" = all were.</param>
        internal static string KerberosLine(IReadOnlyList<string>? severities, bool securityLog, string page, string cut = "")
        {
            const string one = "semn de atac asupra parolelor de domeniu (Kerberos)", many = "semne de atac asupra parolelor de domeniu (Kerberos)";
            var signs = (severities ?? []).Where(s => s != "Info").GroupBy(s => s).OrderByDescending(g => Enum.TryParse<LogAnalyzer.Dfir.Model.Severity>(g.Key, true, out var rank) ? rank : 0).ToList();
            if (signs.Count == 0) return severities is null ? NoKerberosAnalysis : !securityLog ? "Semnele de atac asupra parolelor de domeniu (Kerberos) nu au fost căutate: nu s-a analizat niciun jurnal de securitate."
                : cut.Length > 0 ? $"Nu s-au găsit semne de atac asupra parolelor de domeniu (Kerberos). {cut}" : "";
            static string Of(string severity) => "cu severitate " + ExportText.Severity(severity).ToLower(System.Globalization.CultureInfo.GetCultureInfo("ro-RO"));
            int all = signs.Sum(g => g.Count());
            return RoText.Count(all, one, many) + (signs.Count == 1 ? ", " + Of(signs[0].Key) : ": " + string.Join(", ", signs.Select(g => $"{RoText.Number(g.Count())} {Of(g.Key)}")))
                + (all == 1 ? ". Nu este în lista alertelor" : ". Nu sunt în lista alertelor")
                + (page.Length > 0 ? $"; {(all == 1 ? "se vede" : "se văd")} în aplicație pe pagina „{page}”." : $", iar această ediție a aplicației nu are o pagină care să {(all == 1 ? "îl" : "le")} arate.") + (cut.Length > 0 ? " " + cut : "");
        }

        /// <param name="rulesOverStoredRows">The rules were run in this session over rows that no import of this session brought.</param>
        /// <param name="kerberos"><see cref="KerberosLine"/>; "" = no line.</param>
        internal static IReadOnlyList<string> SessionScopeLines(string sourceLine, string sessionHashes, int events, int registry, int timeline, DateTime oldest, DateTime newest, bool rulesOverStoredRows = false, string kerberos = "")
        {
            var missing = MissingFromImport(sourceLine);
            bool fromCase = missing is null;
            var files = (sessionHashes ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select(l => l.Split("|  ", 2)).Where(p => p.Length == 2).Select(p => p[1].Trim()).ToList();
            var lines = new List<string>
            {
                fromCase ? "Sursa datelor: " + sourceLine.Replace("Paginile avansate arată cazul", "cazul")
                : files.Count > 0 ? $"Sursa datelor: {RoText.Count(files.Count, "fișier primit", "fișiere primite")} în această sesiune: {string.Join("; ", files)}. Lista nu dovedește că fiecare fișier a fost citit integral."
                : "Sursa datelor: baza de lucru locală; în această sesiune nu s-au încărcat fișiere și nu s-a deschis un caz, deci fișierele sursă nu sunt cunoscute aici.",
                $"Volum: {RoText.Count(events, "eveniment", "evenimente")}, {RoText.Count(registry, "artefact de registru", "artefacte de registru")}, {RoText.CountFem(timeline, "intrare", "intrări")} în cronologie.",
                oldest == default || newest == default ? "Perioada evenimentelor: necunoscută (nu există evenimente cu oră)."
                    : $"Perioada evenimentelor: {EventTimeText.Utc(oldest)} – {EventTimeText.Utc(newest)}.",
            };
            if (!string.IsNullOrEmpty(missing)) lines.Insert(1, missing);
            if (!fromCase && files.Count == 0 && !rulesOverStoredRows) lines.Add("Regulile de alertare nu au rulat în această sesiune asupra acestor date.");
            else if (!fromCase && rulesOverStoredRows) lines.Add("Regulile de alertare au rulat în această sesiune asupra datelor rămase în baza de lucru.");
            if (kerberos.Length > 0) lines.Add(kerberos);
            lines.Add("Alertele monitorizării în timp real nu sunt incluse.");
            return lines;
        }

        /// <summary>What is missing of the rows on the pages, for a file made of them: what the import of the loaded files left out, or what was not read of a case; "" = nothing.</summary>
        private string MissingRows() => MissingFromImport(WorkspaceSourceLine)
            ?? (_databaseService.Origin is { CaseId.Length: > 0, Missing.Length: > 0 } rows ? $"Datele sunt din cazul {rows.CaseId}. {rows.Missing}" : "");

        /// <summary>
        /// What the AD / station reports were made from, or null with the reason shown: the numbers and findings belong to the last analysis, so a report
        /// is refused while an analysis runs and when the events in the store are no longer the ones that were analysed: also when they are as many, but an older version of the application put them
        /// there. The caller holds the data (<see cref="HoldDataForExport"/>).
        /// </summary>
        private async Task<AdReportScope?> AdScope()
        {
            if (AnalysisRefusal() is { } notOver) { StatusMessage = notOver; return null; }
            try
            {
                var (analysed, whole) = (AdEventsAnalyzedCount, _wholeSession);
                var missing = MissingRows();
                var (scope, refusal) = await Task.Run(() =>
                {
                    var stored = _databaseService.GetEvents(AdReportScope.ReadLimit, 0, null!, null!, null!).ToList();
                    var (read, why) = AdEvents(stored, analysed);
                    int loaded = _databaseService.GetEventsCount(null!, null!, null!);
                    if (why is null && read.Count > 0 && loaded != (whole?.Total ?? stored.Count)) why = NotTheAnalysedData;   // the findings are of all the events that were loaded then
                    return why is null ? (AdReportScope.From(read, loaded - (stored.Count - read.Count)) with { Missing = missing, Signs = whole?.Store }, null) : ((AdReportScope?)null, why);
                });
                if (ReplacedMeanwhile()) return null;
                if (refusal is null && _analysisOf == _replacementsSaid) return scope;
                StatusMessage = refusal ?? NotTheAnalysedData;
            }
            catch (Exception ex) { StatusMessage = $"Raportul nu poate fi făcut: evenimentele nu au putut fi citite ({ErrorText.Of(ex).TrimEnd('.')})."; }
            return null;
        }

        /// <summary>Which data the numbers and findings of the last analysis were counted in (<see cref="Replacements"/>).</summary>
        private int _analysisOf;
        private const int NoAnalysis = -1;

        private const string NotTheAnalysedData = "Datele din baza de lucru nu mai sunt cele analizate. Rulați din nou analiza, apoi exportați; nu s-a creat niciun fișier.";

        internal const string NoEvtxForAdReport =
            "Cazul deschis nu are evenimente citite din fișiere de jurnal Windows (.evtx). Raportul AD / stație se face numai din astfel de evenimente, nu din rândurile cronologiei; nu s-a creat niciun fișier.";

        /// <summary>
        /// The events a report is made from, chosen as the analysis chooses them: the rows taken from a case timeline are shown on the pages, never counted.
        /// With a refusal, no report is made.
        /// </summary>
        internal static (List<ParsedEvent> Read, string? Refusal) AdEvents(IReadOnlyList<ParsedEvent> stored, int analysed)
        {
            var read = stored.Where(e => e.XmlData != AdvancedCaseData.CaseTimelineMarker).ToList();
            if (read.Count == 0 && stored.Count > 0) return (read, NoEvtxForAdReport);
            return (read, read.Count == analysed ? null : NotTheAnalysedData);
        }

        /// <summary>The alerts that are detections (the synthetic „test alert” is never reported).</summary>
        private List<DetectedIssue> ReportableIssues() => DetectedIssues.Where(i => !i.IsTestAlert).ToList();

        /// <summary>What the session report says of the integrity of its data: the hashes of the loaded files; for the case the pages show, its recheck in the words of the screen.</summary>
        private string ReportHashes() =>
            _workspaceCaseId.Length > 0 && Investigation.CurrentResult?.Case?.Info.CaseId == _workspaceCaseId ? CaseIntegrity(_workspaceCaseId, Investigation.IntegrityLine)
            : HashesForReport(WorkspaceSourceLine, _currentSessionHashes);

        internal static string CaseIntegrity(string caseId, string recheck) =>
            $"Cazul {caseId}: {recheck.TrimEnd('.')}. Este rezultatul arătat și pe ecran; reverificarea probelor se face în pagina „Investigație completă”, nu la scrierea acestui raport.";

        /// <summary>
        /// The import hashes belong to the files loaded with „Încarcă jurnale”. When the pages show a case instead (or a case failed to load), they are
        /// not the hashes of the reported data and are not printed.
        /// </summary>
        internal static string HashesForReport(string sourceLine, string sessionHashes) => MissingFromImport(sourceLine) is null ? "" : sessionHashes;

        internal const string NoOpenCaseForArchive =
            "Deschideți sau creați un caz în pagina Investigație, apoi sigilați pachetul. Nu s-a creat niciun fișier.";

        /// <summary>
        /// Archives the case that is open, through the command of the Investigation page (same destination dialog, export audit, signing and verification).
        /// With no case open nothing is written.
        /// </summary>
        internal static void SealOpenCase(InvestigationViewModel investigation, Action<string> status)
        {
            if (investigation.CurrentResult?.Case is null) { status(NoOpenCaseForArchive); return; }
            investigation.ReportStatus = "";
            investigation.ExportCaseArchiveCommand.Execute(null);
            if (investigation.ReportStatus.Length > 0) status(investigation.ReportStatus);   // empty: the operator closed the destination dialog
        }
    }
}
