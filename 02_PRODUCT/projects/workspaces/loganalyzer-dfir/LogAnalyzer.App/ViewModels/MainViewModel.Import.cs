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
        internal static string ImportSourceLine(string missing, string openCase = "") =>
            (openCase.Length == 0 ? NoCaseSourceLine : LoadedFiles + ", nu cazul " + openCase + CaseStaysOpen) + (missing.Length == 0 ? "" : " " + missing);

        /// <summary>What <see cref="ImportSourceLine"/> added; null when the pages show a case.</summary>
        internal static string? MissingFromImport(string sourceLine)
        {
            if (sourceLine.StartsWith(NoCaseSourceLine, StringComparison.Ordinal)) return sourceLine[NoCaseSourceLine.Length..].Trim();
            if (!sourceLine.StartsWith(LoadedFiles + ", nu cazul ", StringComparison.Ordinal)) return null;
            var end = sourceLine.IndexOf(CaseStaysOpen, StringComparison.Ordinal);
            return end < 0 ? null : sourceLine[(end + CaseStaysOpen.Length)..].Trim();
        }

        /// <summary>The case that is open on its own page, also while these pages show loaded files; "" = none.</summary>
        private string OpenCaseId => Investigation?.CurrentResult?.Case?.Info.CaseId ?? "";

        internal const string CustodyOfLoadedFiles = "Fișierele încărcate: lanțul de custodie nu a fost verificat în această sesiune";

        /// <summary>From now on the pages show loaded files, and every line on them says so. A case that is open stays open on its own page.</summary>
        private void PagesShowLoadedFiles()
        {
            _workspaceCaseId = "";
            _currentSessionHashes = "";                  // of files whose rows are gone: no report may give them as its source
            WorkspaceSourceLine = ImportSourceLine("", OpenCaseId);
            if (OpenCaseId.Length > 0) ProvenanceStatusMessage = CustodyOfLoadedFiles;   // it was the result of the case
            _timelineHosts = null;
            ShowSourceCaptions(caseOpen: false, 0);
        }

        // the four steps of the window that shows the import
        internal const string StepFiles = "Pasul 1 din 4: se verifică fișierele", StepRead = "Pasul 2 din 4: se citesc evenimentele și valorile din registru",
            StepRules = "Pasul 3 din 4: se caută semne de atac", StepPages = "Pasul 4 din 4: se pregătesc paginile";

        /// <summary>What an analysis found, for a person who does not know the names of the techniques.</summary>
        internal static string AnalysisLine(int risk, int alerts, int kerberos, int lolbas, int scenarios)
        {
            var found = new List<string>();
            if (alerts > 0) found.Add(RoText.Count(alerts, "alertă", "alerte"));
            if (kerberos > 0) found.Add(RoText.Count(kerberos, "semn de atac asupra parolelor de domeniu (Kerberos)", "semne de atac asupra parolelor de domeniu (Kerberos)"));
            if (lolbas > 0) found.Add(RoText.Count(lolbas, "folosire suspectă a unui program din Windows", "folosiri suspecte ale unor programe din Windows"));
            if (scenarios > 0) found.Add(RoText.Count(scenarios, "șir suspect de evenimente", "șiruri suspecte de evenimente"));
            return $"Analiza s-a terminat: scor de risc {risk} din 100. " + (found.Count > 0 ? "S-au găsit: " + string.Join("; ", found) + "."
                : "În datele încărcate nu s-au găsit alerte, atacuri asupra parolelor de domeniu, folosiri suspecte ale programelor din Windows sau șiruri suspecte de evenimente.");
        }

        /// <summary>Said before the files take the place of the case in the advanced pages. False = nothing is loaded.</summary>
        private bool MayReplaceTheCase()
        {
            if (_workspaceCaseId.Length == 0 || Ask(ImportOverCaseQuestion(_workspaceCaseId), "Încărcarea fișierelor")) return true;
            _folderProblem = "";
            StatusMessage = $"Nu s-a încărcat nimic: paginile avansate arată în continuare cazul {_workspaceCaseId}.";
            return false;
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
                await foreach (var ev in UpToTheBreak(_triageCsvParser.ParseArtifactAsync(file, report, CancellationToken.None), ex => broke = ex))
                {
                    if (run.EndsHere(n + batch.Count)) break;
                    batch.Add(ev);
                    timelineBatch.Add(new TimelineItem
                    {
                        Timestamp = ev.TimeCreated,
                        Source = "TRIAGE",
                        Category = ev.ProviderName ?? "Triage",
                        Severity = TimelineSeverity(ev.Level),
                        Description = ev.Message ?? "-",
                        UserOrHost = ev.MachineName ?? "-"
                    });
                    if (batch.Count >= 2000) SaveBatch();
                }
                SaveBatch();
            }
            catch (Exception ex) { broke = ex; }
            // Never skip a file silently: the operator must know what is missing from the analysis.
            var problem = report.Problem(Path.GetFileName(file));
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
            ReloadEvtxFromDb(); ReloadRegistryFromDb(); ReloadTimelineFromDb(); ReloadDashboardStats();
            StatusMessage = why;
            _auditService.LogAction("IMPORT_ERRORS", ex.GetType().Name + ": " + LogAnalyzer.Dfir.Language.ErrorText.Of(ex));
            MessageBox.Show(why, "Import incomplet", MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        /// <summary>The files of a folder and of the folders in it. When the folders in it cannot be gone through, only its own files, and <paramref name="problem"/> says so.</summary>
        internal static string[] FilesOf(string folder, out string problem)
        {
            problem = "";
            try
            {
                var files = new DirectoryInfo(folder).EnumerateFiles("*.*", new EnumerationOptions { IgnoreInaccessible = true, RecurseSubdirectories = true }).Select(f => f.FullName).ToArray();
                if (files.Length > 0) return files;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                problem = $"{folder}: subfolderele nu au putut fi parcurse ({ErrorText.Of(ex).TrimEnd('.')}); s-au luat numai fișierele aflate direct în el.";
            }
            return Directory.GetFiles(folder);
        }
    }
}
