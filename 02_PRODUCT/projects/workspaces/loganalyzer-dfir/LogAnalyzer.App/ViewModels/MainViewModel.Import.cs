using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using LogAnalyzer.Core.Interfaces;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Infrastructure;
using LogAnalyzer.Infrastructure.Parsers;

namespace LogAnalyzer.UI.ViewModels
{
    /// <summary>„Încarcă jurnale Windows” and „Încarcă un folder de probe”: the button that stops the import, and what the pages and the reports say about an import that did not read everything.</summary>
    public partial class MainViewModel
    {
        /// <summary>The import that can still be stopped; null once the files are read (the analysis of what was read is short and has no half-way).</summary>
        private ImportRun? _import;
        /// <summary>What the search for files in the chosen folder could not do; told with the problems of the import that follows.</summary>
        private string _folderProblem = "";

        public bool CanStopImport => _import is { StopAsked: false };

        [RelayCommand(CanExecute = nameof(CanStopImport))]
        private void StopImport()
        {
            _import?.Stop();
            LoadingSubDetail = "Se oprește importul; ce s-a citit până acum se păstrează.";
            ImportCanBeStopped(_import);
        }

        private void ImportCanBeStopped(ImportRun? import)
        {
            _import = import;
            OnPropertyChanged(nameof(CanStopImport));
            StopImportCommand.NotifyCanExecuteChanged();
        }

        private const string CaseStaysOpen = ", care rămâne deschis în „Investigație completă”.";

        /// <summary>The source of the pages after an import: the loaded files, and what is missing of them. It stays there, and in the reports, until other data is loaded.</summary>
        /// <param name="openCase">The case that is open on its own page while these pages show the files; "" = none.</param>
        /// <param name="loaded">The names of the loaded files (<see cref="ImportRun.Named"/>): said on the line, not part of what is missing.</param>
        internal static string ImportSourceLine(string missing, string openCase = "", string loaded = "") =>
            (openCase.Length == 0 ? NoCaseSourceLine : LoadedFiles + ", nu cazul " + openCase + CaseStaysOpen)
            + (loaded.Length == 0 ? "" : " " + loaded.Replace(NamesEnd.ToString(), "") + "." + NamesEnd) + (missing.Length == 0 ? "" : " " + missing);

        /// <summary>Invisible; closes the names of the files on the source line, so that they are never read back as something missing.</summary>
        private const char NamesEnd = '\u2063';
        private static string WithoutNames(string rest) => rest[(rest.IndexOf(NamesEnd) + 1)..].Trim();

        /// <summary>What <see cref="ImportSourceLine"/> added; null when the pages show a case.</summary>
        internal static string? MissingFromImport(string sourceLine)
        {
            if (sourceLine.StartsWith(NoCaseSourceLine, StringComparison.Ordinal)) return WithoutNames(sourceLine[NoCaseSourceLine.Length..]);
            if (!sourceLine.StartsWith(LoadedFiles + ", nu cazul ", StringComparison.Ordinal)) return null;
            var end = sourceLine.IndexOf(CaseStaysOpen, StringComparison.Ordinal);
            return end < 0 ? null : WithoutNames(sourceLine[(end + CaseStaysOpen.Length)..]);
        }

        /// <summary>The case that is open on its own page, also while these pages show loaded files; "" = none.</summary>
        private string OpenCaseId => Investigation?.CurrentResult?.Case?.Info.CaseId ?? "";

        internal const string CustodyOfLoadedFiles = "Fișierele încărcate: lanțul de custodie nu a fost verificat în această sesiune";

        /// <summary>From now on the pages show loaded files, and every line on them says so. A case that is open stays open on its own page.</summary>
        private void PagesShowLoadedFiles()
        {
            _workspaceCaseId = "";
            _currentSessionHashes = _lastAnalysisLine = "";      // of files whose rows are gone: no report may give them as its source
            WorkspaceSourceLine = ImportSourceLine("", OpenCaseId);
            if (OpenCaseId.Length > 0) ProvenanceStatusMessage = CustodyOfLoadedFiles;   // it was the result of the case
            _timelineHosts = null;
            ShowSourceCaptions(caseOpen: false, 0);
        }

        // the four steps of the window that shows the import
        internal const string StepFiles = "Pasul 1 din 4: se verifică fișierele", StepRead = "Pasul 2 din 4: se citesc evenimentele și valorile din registru",
            StepRules = "Pasul 3 din 4: se caută semne de atac", StepPages = "Pasul 4 din 4: se pregătesc paginile";

        /// <summary>What an analysis found, for a person who does not know the names of the techniques.</summary>
        /// <param name="stored">The rows were in the working database already, from an earlier use of the application or an import that broke off, and the rules were run over them again.</param>
        /// <param name="ofAPart">What the score was made from when that is not everything (<see cref="PartlyRead"/>); "" = everything.</param>
        internal static string AnalysisLine(int risk, int alerts, int kerberos, int lolbas, int scenarios, bool partly = false, bool stored = false, string ofAPart = "", bool signsInAll = false)
        {
            var found = new List<string>();
            if (alerts > 0) found.Add(RoText.Count(alerts, "alertă", "alerte"));
            if (kerberos > 0) found.Add(RoText.Count(kerberos, "semn de atac asupra parolelor de domeniu (Kerberos)", "semne de atac asupra parolelor de domeniu (Kerberos)"));
            if (lolbas > 0) found.Add(RoText.Count(lolbas, "folosire suspectă a unui program din Windows", "folosiri suspecte ale unor programe din Windows"));
            if (scenarios > 0) found.Add(RoText.Count(scenarios, "scenariu posibil de atac", "scenarii posibile de atac"));
            return (stored ? "Regulile au fost verificate asupra datelor rămase în baza de lucru: " : "Analiza fișierelor încărcate s-a terminat: ") + $"scorul lor de risc este {risk} din 100{(ofAPart.Length > 0 ? $", din citire parțială: {ofAPart}" : "")}. " + (found.Count > 0 ? "S-au găsit: " + string.Join("; ", found) + "."
                : (partly ? "În ce s-a putut citi din datele încărcate" : "În datele încărcate") + (ofAPart.Length == 0 ? " nu s-au găsit alerte, atacuri asupra parolelor de domeniu, "
                    : signsInAll ? " nu s-au găsit alerte sau atacuri asupra parolelor de domeniu, iar în cele mai noi evenimente nu s-au găsit " : " nu s-au găsit alerte, iar în cele mai noi evenimente nu s-au găsit atacuri asupra parolelor de domeniu, ") + "folosiri suspecte ale programelor din Windows sau scenarii posibile de atac."
                + (partly ? " Ce nu s-a putut citi este scris pe pagini, în rândul despre sursa datelor." : ""));
        }

        /// <summary>Said before the files take the place of the case in the advanced pages. False = nothing is loaded.</summary>
        private bool MayReplaceTheCase()
        {
            if (_workspaceCaseId.Length == 0 || Ask(ImportOverCaseQuestion(_workspaceCaseId), "Încărcarea fișierelor")) return true;
            _folderProblem = "";
            StatusMessage = $"Nu s-a încărcat nimic: paginile avansate arată în continuare cazul {_workspaceCaseId}.";
            return false;
        }

        // ───────────── before anything is emptied ─────────────

        internal const string NothingLoadedKept = "Nu s-a încărcat nimic; paginile arată în continuare ce era încărcat.";

        /// <summary>
        /// Asked when the pages already show something: a file that cannot be read empties nothing, and the person says whether the chosen files take the place of what is there.
        /// False = nothing is loaded and nothing is emptied.
        /// </summary>
        private async Task<bool> MayReplaceWhatIsLoadedAsync(string[] files)
        {
            (int Events, int Registry) shown = (0, 0);
            bool unknown = false;
            try
            {
                shown = await Task.Run(() => _databaseService.KnownTotals is { } known ? (known.Events, known.RegistryValues)
                    : (_databaseService.GetEventsCount(null!, null!, null!), _databaseService.GetRegistryArtifactsCount(null!)));
            }
            catch (Exception ex) when (ex is Microsoft.Data.Sqlite.SqliteException or IOException or InvalidOperationException)
            {
                unknown = true;   // not the same as empty: the person is asked before it is emptied
                _auditService.LogAction("IMPORT_ERRORS", "Totalurile bazei de lucru nu au putut fi citite: " + ErrorText.Of(ex));   // the import that follows says what is wrong with the database
            }
            if (_workspaceCaseId.Length == 0 && shown is (0, 0) && !unknown) return true;

            var why = new List<string>();
            IsLoading = true;
            LoadingProgress = 0;
            LoadingStepTitle = StepFiles;
            LoadingSubDetail = "Se verifică dacă fișierele alese pot fi citite…";
            bool readable;
            try { readable = await Task.Run(() => AnyCanBeReadAsync(files, why)); }
            finally { IsLoading = false; }
            if (!readable)
            {
                _folderProblem = "";
                StatusMessage = NothingLoadedKept;
                _auditService.LogAction("IMPORT_ERRORS", NothingLoadedKept + " " + string.Join(" | ", why));
                TellTheImport(NothingLoadedKept + "\n\n" + ImportReportText(why, []), "Nimic de încărcat");
                return false;
            }
            if (_workspaceCaseId.Length > 0) return MayReplaceTheCase();
            // only the files something was read from: of the others the pages show nothing. Rows of an earlier session have no names
            IReadOnlyList<string> from = string.IsNullOrEmpty(_currentSessionHashes) ? [] : _filesRead ?? [];
            if (Ask(unknown ? ImportOverUnknownQuestion : ImportOverFilesQuestion(shown.Events, shown.Registry, from), "Încărcarea fișierelor")) return true;
            _folderProblem = "";
            StatusMessage = NothingLoadedKept;
            return false;
        }

        /// <summary>The files of the last import that gave rows, by name.</summary>
        private IReadOnlyList<string>? _filesRead;

        internal const string ImportOverUnknownQuestion =
            "Baza de lucru nu a putut fi citită, deci nu se știe ce este încărcat acum. Încărcarea o golește și pune în ea numai fișierele alese.\n\nÎncărcați fișierele?";

        internal static string ImportOverFilesQuestion(int events, int registry, IReadOnlyList<string> from) =>
            "Paginile arată acum " + RoText.Count(events, "eveniment", "evenimente")
            + (registry > 0 ? " și " + RoText.Count(registry, "artefact", "artefacte") + " de registru" : "")
            + (from.Count == 0 ? " din baza de lucru" : " din " + string.Join("; ", from.Take(2)) + (from.Count > 2 ? $" și încă {RoText.Count(from.Count - 2, "fișier", "fișiere")}" : ""))
            + ". După încărcare vor arăta numai fișierele alese.\n\nÎncărcați fișierele?";

        /// <summary>True at the first of the files that gives a record; <paramref name="why"/> gets the reason of each one before it that gives none.</summary>
        internal async Task<bool> AnyCanBeReadAsync(IReadOnlyList<string> files, List<string> why)
        {
            var paths = new LogAnalyzer.UI.Services.SecurePathService();
            foreach (var file in files)
            {
                var kind = ImportRun.KindOf(file);
                if (kind == ImportRun.Kind.None) continue;
                var name = Path.GetFileName(file);
                try
                {
                    if (!paths.IsSafeRegularFile(file)) { why.Add($"{name}: nu este un fișier obișnuit."); continue; }
                    if (kind == ImportRun.Kind.Csv)
                    {
                        var report = new CsvImportReport();
                        await foreach (var _ in _triageCsvParser.ParseArtifactAsync(file, report, CancellationToken.None)) return true;
                        why.Add(report.Problem(name) ?? $"{name} (CSV): nu s-a recunoscut niciun rând.");
                    }
                    else if (kind == ImportRun.Kind.Evtx)
                    {
                        // a parser of its own: a case that is loading keeps the counts of the shared one
                        if ((_eventParser is EvtxParser ? new EvtxParser() : _eventParser).ParseEvtxFile(file).Any()) return true;
                        why.Add($"{name} (EVTX): nu s-a citit nicio înregistrare.");
                    }
                    else
                    {
                        if ((kind == ImportRun.Kind.Reg ? _registryParser.ParseRegFile(file) : _registryParser.ParseNtUserDat(file)).Any()) return true;
                        why.Add($"{name} (registru): nu s-a citit nicio valoare.");
                    }
                }
                catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
                {
                    why.Add($"{name}: {ErrorText.Of(ex).TrimEnd('.')}.");
                }
            }
            if (why.Count == 0) why.Add("Niciunul dintre fișierele alese nu este de un tip pe care acest import îl citește (.evtx, .reg, .dat, .csv).");
            return false;
        }

        // ───────────── what is said at the end ─────────────

        private const int ProblemsSaid = 8, ProblemLength = 220;

        /// <summary>The window at the end of an import: short enough for a small screen. The whole list is in the audit.</summary>
        internal static string ImportReportText(IReadOnlyList<string> problems, IReadOnlyList<string> notes)
        {
            static string Short(string problem) => problem.Length <= ProblemLength ? problem : problem[..ProblemLength].TrimEnd() + "…";
            var said = new List<string>();
            if (problems.Count > 0)
            {
                // a file refused whole was not „imported in part”, and one file is not „some files”
                bool whole = problems.All(p => p.Contains("nu este nimic în pagini", StringComparison.Ordinal) || p.Contains("Nu s-a putut păstra nimic", StringComparison.Ordinal));
                var head = (problems.Count == 1 ? "Un fișier nu a fost importat" : whole ? "Aceste fișiere nu au fost importate" : "Unele fișiere nu au fost importate") + (whole ? "" : " complet");
                said.Add(head + ":\n\n" + string.Join("\n", problems.Take(ProblemsSaid).Select(Short)));
                if (problems.Count > ProblemsSaid) said.Add($"și încă {problems.Count - ProblemsSaid}.");
            }
            if (notes.Count > 0)
                said.Add("De reținut despre datele citite:\n\n" + string.Join("\n", notes.Take(ProblemsSaid)) + (notes.Count > ProblemsSaid ? $"\nși încă {notes.Count - ProblemsSaid}." : ""));
            if (problems.Any(p => p.Contains(LogAnalyzer.Infrastructure.Parsers.CsvImportReport.ColumnsNotKnown, StringComparison.Ordinal)))
                said.Add("Tabelele CSV recunoscute: " + LogAnalyzer.Infrastructure.Parsers.CsvImportReport.KnownTableNames + ".");
            if (problems.Count > 0 || notes.Count > ProblemsSaid) said.Add("Textul întreg este în jurnalul de audit al aplicației.");
            if (problems.Any(p => p.Contains("(EVTX)", StringComparison.Ordinal)))
                said.Add("Pentru probe EVTX folosiți și „Investigație completă”, care raportează golurile de probă.");
            return string.Join("\n\n", said);
        }

        /// <summary>For the tests: takes the place of the message window.</summary>
        internal Action<string, string>? ImportTold { get; set; }

        private void TellTheImport(string text, string title, MessageBoxImage image = MessageBoxImage.Warning)
        {
            if (ImportTold is { } told) told(text, title);
            else MessageBox.Show(text, title, MessageBoxButton.OK, image);
        }

        /// <summary>The analysis after an import takes the status line; what was said about the import is said again after it.</summary>
        private async Task AnalyseThenSayAsync(string warning)
        {
            await RunAiAnalysis();
            var ofTheAnalysis = StatusMessage == _lastAnalysisLine;
            StatusMessage = SayAfterAnalysis(StatusMessage, _activityLine, warning);
            if (ofTheAnalysis) _lastAnalysisLine = StatusMessage;
        }

        internal static string ImportOverCaseQuestion(string caseId) =>
            $"Paginile avansate arată acum cazul {caseId}. După încărcare vor arăta numai fișierele alese, nu cazul.\n\n"
            + "Cazul rămâne deschis și neschimbat în „Investigație completă”; ca să îl vedeți din nou în paginile avansate, îl deschideți de acolo.\n\nÎncărcați fișierele?";

        /// <summary>What the working database knows of its rows from an earlier start: the case they were taken from, or an import that did not come to its end.</summary>
        private void SayWhereTheStoredRowsComeFrom()
        {
            if (_databaseService.Origin is not { } origin) return;
            WorkspaceSourceLine = origin.CaseId.Length > 0 ? StoredCaseLine(origin) : ImportSourceLine(origin.Missing);
            if (origin.CaseId.Length > 0) EventsCaption = $"Înregistrări rămase din cazul {origin.CaseId}";
        }

        internal static string StoredCaseLine(DataOrigin origin) =>
            $"Paginile avansate arată cazul {origin.CaseId} așa cum a rămas în baza de lucru de la folosirea anterioară a programului; cazul nu este deschis acum, iar alertele lui nu sunt încărcate. "
            + "Deschideți cazul ca să îl vedeți întreg." + (origin.Missing.Length > 0 ? " " + origin.Missing : "");

        internal const string CaseNotWhole = "Încărcarea lui în paginile avansate nu s-a terminat, deci lipsesc rânduri; cazul însuși nu este atins.";

        /// <summary>Keeps with the rows where they come from and what is missing of them. The rows matter more: when this cannot be written the import goes on and the audit says it.</summary>
        private void KeepOrigin(string caseId, string missing)
        {
            try { _databaseService.KeepOrigin(new DataOrigin(caseId, missing)); }
            catch (Exception ex) when (ex is IOException or Microsoft.Data.Sqlite.SqliteException or InvalidOperationException)
            {
                _auditService.LogAction("WORKSPACE_ORIGIN_NOT_KEPT", ex.GetType().Name + ": " + LogAnalyzer.Dfir.Language.ErrorText.Of(ex));
            }
        }

        // ───────────── reading the files ─────────────

        /// <summary>The records of a file up to the place where its reader gives up; then <paramref name="broke"/> is told why and what was given stays given.</summary>
        internal static IEnumerable<T> UpToTheBreak<T>(IEnumerable<T> records, Action<Exception> broke)
        {
            IEnumerator<T>? reader = null;
            try
            {
                while (true)
                {
                    bool more;
                    try { more = (reader ??= records.GetEnumerator()).MoveNext(); }
                    catch (Exception ex) when (ex is not OperationCanceledException) { broke(ex); more = false; }
                    if (!more) yield break;
                    yield return reader.Current;
                }
            }
            finally { reader?.Dispose(); }
        }

        internal static async IAsyncEnumerable<T> UpToTheBreak<T>(IAsyncEnumerable<T> records, Action<Exception> broke)
        {
            IAsyncEnumerator<T>? reader = null;
            try
            {
                while (true)
                {
                    bool more;
                    try { more = await (reader ??= records.GetAsyncEnumerator()).MoveNextAsync(); }
                    catch (Exception ex) when (ex is not OperationCanceledException) { broke(ex); more = false; }
                    if (!more) yield break;
                    yield return reader.Current;
                }
            }
            finally { if (reader is not null) await reader.DisposeAsync(); }
        }

        /// <summary>What is said of a file whose reader gave up, and the run remembers it for the pages and the reports.</summary>
        private static string BrokenOff(string file, string kind, Exception why, long kept, ImportRun? run)
        {
            run?.BrokeOff(file, kept);
            return $"{Path.GetFileName(file)} ({kind}): {ErrorText.Of(why).TrimEnd('.')}. "
                + (kept == 0 ? "Nu s-a putut păstra nimic din acest fișier." : $"S-au păstrat primele {RoText.Count(kept, "înregistrare", "înregistrări")}; restul fișierului lipsește.");
        }

        /// <summary>Reads the registry values of one file into the working database; returns how many were saved.</summary>
        private int IngestRegistryFile(string file, string kind, Func<string, IEnumerable<RegistryArtifact>> read, List<string> importErrors, ImportRun run)
        {
            int n = 0;
            Exception? broke = null;
            try
            {
                var batch = new List<RegistryArtifact>();
                void SaveBatch()
                {
                    if (batch.Count == 0) return;
                    _databaseService.SaveRegistryArtifacts(batch);
                    n += batch.Count;
                    batch.Clear();
                }
                foreach (var value in UpToTheBreak(read(file), ex => broke = ex))
                {
                    if (run.EndsHere(n + batch.Count, events: false)) break;
                    batch.Add(value);
                    if (batch.Count >= 5000) SaveBatch();
                }
                SaveBatch();
            }
            catch (Exception ex) { broke = ex; }   // the database took no more
            // Never skip a file silently: the operator must know what is missing from the analysis.
            if (broke is not null) importErrors.Add(BrokenOff(file, kind, broke, n, run));
            if (n > 0) run.Loaded(file);
            return n;
        }

        /// <summary>Reads one CSV into the working database (events and timeline); returns how many rows were saved.</summary>
        private async Task<int> IngestCsvFileAsync(string file, List<string> importErrors, ImportRun run)
        {
            int n = 0;
            Exception? broke = null;
            var report = new LogAnalyzer.Infrastructure.Parsers.CsvImportReport();      // what kind of table it was and which rows were left out
            try
            {
                var batch = new List<ParsedEvent>();
                var timelineBatch = new List<TimelineItem>();
                void SaveBatch()
                {
                    if (batch.Count == 0) return;
                    _databaseService.SaveEvents(batch);
                    _databaseService.SaveTimeline(timelineBatch);
                    n += batch.Count;
                    batch.Clear();
                    timelineBatch.Clear();
                }
                var bytesPerRow = ImportRun.BytesPerRow(file);
                await foreach (var ev in UpToTheBreak(_triageCsvParser.ParseArtifactAsync(file, report, CancellationToken.None), ex => broke = ex))
                {
                    if (run.EndsHere(n + batch.Count, bytesPerRow: bytesPerRow)) break;
                    batch.Add(ev);
                    if (ev.TimeCreated != default) timelineBatch.Add(new TimelineItem      // a row without a time has no place in a timeline
                    {
                        Timestamp = ev.TimeCreated,
                        Source = "TRIAGE",
                        Category = ev.ProviderName ?? "Triage",
                        Severity = TimelineSeverity(ev.Level),
                        Description = LogAnalyzer.Core.Services.EventRules.IsLogClear(ev) || ev.EventId == 4719 ? EventSummary.Of(ev) : ev.Message ?? "-",   // what hides traces is told in Romanian (T14, row 19)
                        UserOrHost = ev.MachineName ?? "-"
                    });
                    if (batch.Count >= 2000) SaveBatch();
                }
                SaveBatch();
            }
            catch (Exception ex) { broke = ex; }
            // Never skip a file silently: the operator must know what is missing from the analysis.
            var problem = report.Problem(Path.GetFileName(file));
            foreach (var note in report.Notes) if (n > 0) run.Note(file, note);
            if (n > 0)
            {
                run.Loaded(file);
                if (report.LeftOut > 0) run.ReadInPart(file, n, report.LeftOut);
                if (broke is null && report.Refusal is not null) run.BrokeOff(file, n);   // the parser keeps its own exceptions
            }
            if (broke is not null)
            {
                importErrors.Add(BrokenOff(file, "CSV", broke, n, run));
                if (n == 0) KeepAsNotRead(file, ErrorText.Of(broke), importErrors);
            }
            else if (n == 0 && !run.StopAsked)
            {
                run.GaveNothing(file);
                importErrors.Add(problem is not null ? problem + " Din acest fișier nu este nimic în pagini."
                    : $"{Path.GetFileName(file)} (CSV): nu s-a recunoscut niciun rând; din acest fișier nu este nimic în pagini.");
                KeepAsNotRead(file, problem ?? "nu s-a recunoscut niciun rând.", importErrors);
            }
            else if (problem is not null && !run.StopAsked) importErrors.Add(problem);
            return n;
        }

        /// <summary>The chain of custody, which says that the file was received, says also that nothing of it could be read, and why.</summary>
        private void KeepAsNotRead(string file, string why, List<string> importErrors)
        {
            try { _evidenceIntake.NotRead(file, LogAnalyzer.Dfir.Auth.OperatorIdentity.Who, why); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                importErrors.Add($"{Path.GetFileName(file)} (CSV): lanțul de custodie spune numai că fișierul a fost primit, nu și că nu s-a putut citi nimic din el: {ErrorText.Of(ex).TrimEnd('.')}.");
            }
        }

        /// <summary>An import that broke off (the working database could not be emptied or read): the window is free again and says it, and the pages show what the database holds.</summary>
        private void ImportFailed(Exception ex)
        {
            IsLoading = false;
            var why = $"Importul nu s-a terminat: {ErrorText.Of(ex).TrimEnd('.')}. Paginile pot fi goale sau incomplete.";
            WorkspaceSourceLine = ImportSourceLine(why, OpenCaseId);
            _ = Task.Run(() => KeepOrigin("", why));    // the next start says it too
            if (!AlertsLoaded) AlertsAre(RulesNotRun("importul nu s-a terminat"), rulesOwed: true);
            ReloadEvtxFromDb(); ReloadRegistryFromDb(); ReloadTimelineFromDb(); ReloadDashboardStats();
            StatusMessage = why;
            _auditService.LogAction("IMPORT_ERRORS", ex.GetType().Name + ": " + LogAnalyzer.Dfir.Language.ErrorText.Of(ex));
            MessageBox.Show(why, "Import incomplet", MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        /// <summary>
        /// Every file of a folder and of the folders in it, also the hidden ones and those of Windows (a registry hive is both), each folder on its own: one that cannot be opened leaves out
        /// only itself, and <paramref name="problem"/> names it. Links are not followed: they lead out of the folder, or round in it. The folder chosen must be readable.
        /// </summary>
        internal static string[] FilesOf(string folder, out string problem)
        {
            var files = new List<string>();
            var closed = new List<string>();
            var links = new List<string>();
            var waiting = new Stack<string>([folder]);
            while (waiting.TryPop(out var at))
            {
                try
                {
                    var own = new List<string>();
                    foreach (var entry in new DirectoryInfo(at).EnumerateFileSystemInfos("*", new EnumerationOptions { IgnoreInaccessible = false, AttributesToSkip = 0 }).OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase))
                    {
                        if (IsLink(entry)) links.Add(entry.FullName);
                        else if (entry is DirectoryInfo) own.Add(entry.FullName);
                        else files.Add(entry.FullName);
                    }
                    for (var i = own.Count - 1; i >= 0; i--) waiting.Push(own[i]);
                }
                catch (Exception ex) when (at != folder && ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
                {
                    closed.Add($"{Path.GetRelativePath(folder, at)} ({ErrorText.Of(ex).TrimEnd('.')})");
                }
            }
            string Named(List<string> names) => string.Join("; ", names.Take(LeftOutNamed)) + (names.Count > LeftOutNamed ? $"; și încă {names.Count - LeftOutNamed}" : "");
            problem = string.Join(" ", new[]
            {
                closed.Count == 0 ? "" : $"{folder}: {RoText.Count(closed.Count, "folder nu a putut fi deschis", "foldere nu au putut fi deschise")}, iar fișierele din {(closed.Count == 1 ? "el" : "ele")} nu s-au citit: {Named(closed)}.",
                links.Count == 0 ? "" : $"{folder}: {RoText.Count(links.Count, "legătură spre alt loc nu a fost urmată", "legături spre alte locuri nu au fost urmate")}: {Named([.. links.Select(l => Path.GetRelativePath(folder, l))])}.",
            }.Where(t => t.Length > 0));
            return [.. files];
        }

        /// <summary>A symbolic link or a junction. What OneDrive or the deduplication of a server keeps has the same attribute, but is the file itself.</summary>
        private static bool IsLink(FileSystemInfo entry)
        {
            if (!entry.Attributes.HasFlag(FileAttributes.ReparsePoint)) return false;
            try { return entry.LinkTarget is not null; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return true; }
        }
    }
}
