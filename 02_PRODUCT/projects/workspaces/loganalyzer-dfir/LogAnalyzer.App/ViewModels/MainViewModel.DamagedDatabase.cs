using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using LogAnalyzer.UI.Services;

namespace LogAnalyzer.UI.ViewModels
{
    /// <summary>What the pages say and offer when the working database is not what they left there: a part of it can no longer be read, or an older version put its own data in it.</summary>
    public partial class MainViewModel
    {
        internal const string OlderVersionNotice =
            "O versiune mai veche a aplicației, pornită cu același cont Windows, a încărcat alte date în baza de lucru: paginile avansate arată acum datele ei. "
            + "Ce era încărcat înainte cu această versiune nu mai este aici; încărcați din nou jurnalele sau deschideți din nou cazul.";

        /// <summary>
        /// An older version of the application emptied the database for an import of its own. The rows of before are gone, so the line about the source must not go on naming their case or
        /// their files, and no page may give its rows as those of the case. It is said once on the status line (after the analysis, which writes there too) and stays above the pages.
        /// </summary>
        private void SayWhatAnOlderVersionDid()
        {
            if (Replacements() is var found && found == _replacementsSaid) return;
            _replacementsSaid = found;
            _currentSessionHashes = _lastAnalysisLine = "";      // of files whose rows are gone: no report may give them as its source
            var notice = OlderVersionNotice + (DetectedIssues.Any(i => !i.IsTestAlert) ? " Alertele din listă sunt ale datelor de dinainte." : "");
            WorkspaceSourceLine = _workspaceCaseId.Length > 0 ? $"Paginile avansate nu mai arată cazul {_workspaceCaseId}. {notice}" : ImportSourceLine(notice);
            ShowSourceCaptions(caseOpen: _workspaceCaseId.Length > 0, 0);   // the alerts are still those of the case; no number is
            _workspaceCaseId = "";
            _timelineHosts = null;
            ReloadEvtxFromDb(); ReloadRegistryFromDb(); ReloadTimelineFromDb(); ReloadDashboardStats();   // also what was shown before the read that found it
            if (AlertsLoaded) _ = RunAnalysisAsync(announce: false);       // the numbers of the other pages (accounts, USB, Active Directory) are counted in the events
            else RunRules();                             // they were not run over the rows of before either
            _ = SayAfterTheAnalysis(notice);
        }

        // how many times an older version was found to have put its own data in the database, and how many of them the pages have told
        private int _replacements, _replacementsSaid;
        private static readonly object ReplacementsGate = new();

        /// <summary>To be asked after a read, from any thread. The database answers once; here the answer stays, so that a page that heard it does not take it from an export, or the other way round.</summary>
        private int Replacements()
        {
            lock (ReplacementsGate) return _databaseService.OlderVersionReplacedTheData() ? ++_replacements : _replacements;
        }

        private string? _lineAfterTheAnalysis;

        /// <summary>Says it at once, and again when an analysis that is running has put its own line there. Of several lines the last one stays.</summary>
        private async Task SayAfterTheAnalysis(string line)
        {
            StatusMessage = _lineAfterTheAnalysis = line;
            while (_aiRunning) await Task.Delay(SlowRead);
            if (ReferenceEquals(_lineAfterTheAnalysis, line)) StatusMessage = line;
        }

        /// <summary>The data the question was asked about: with "No" it does not come again until an import or a case puts other data there.</summary>
        private int? _damageAskedOf;

        /// <summary>
        /// A damaged part of the file is found only when a page reads it, long after the start (<see cref="StartupDatabase.Open"/>): the same offer is made then, after the page has
        /// said why it is empty.
        /// </summary>
        private void AskAboutDamage(Exception ex)
        {
            if (_damageAskedOf == _dataSet || _databaseService.WhyUnreadable(ex) is not { } reason) return;
            _damageAskedOf = _dataSet;
            ToWindow(() => _ = SetDamagedAsideAsync(reason));
        }

        private async Task SetDamagedAsideAsync(string reason)
        {
            var asked = _dataSet;
            if (!Ask(StartupDatabase.QuestionWhileRunning(reason), "LogAnalyzer – baza de lucru")) return;
            string outcome;
            var replaced = false;
            await _workspaceGate.WaitAsync();            // an import, a case or an export that is running ends first
            try
            {
                if (asked != _dataSet) return;           // an import or a case has put other data there since
                await Task.Run(() => StartupDatabase.SetAside(_databaseService, reason, detail => _auditService.LogAction("database.set_aside", detail)));
                replaced = true;
                _currentSessionHashes = _lastAnalysisLine = "";
                _timelineHosts = null;
                Events.Clear(); RegistryArtifacts.Clear(); DetectedIssues.Clear(); TimelineItems.Clear();
                var noCase = Investigation.CurrentResult?.Case is null;
                if (noCase)
                {
                    _workspaceCaseId = ""; WorkspaceSourceLine = NoCaseSourceLine;
                    AlertsAre("");
                    ShowSourceCaptions(caseOpen: false, 0);
                    ReloadEvtxFromDb(); ReloadRegistryFromDb(); ReloadTimelineFromDb(); ReloadDashboardStats(); UpdateDatabaseSize();
                    await RunAnalysisAsync(announce: false);
                }
                outcome = "Baza de lucru care nu se mai putea citi a fost pusă deoparte (nu s-a șters nimic) și se folosește una nouă."
                    + (noCase ? " Încărcați din nou jurnalele ca să le vedeți în paginile avansate." : "");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
            {
                outcome = $"Baza de lucru nu a putut fi înlocuită cu una nouă: {LogAnalyzer.Dfir.Language.ErrorText.Of(ex).TrimEnd('.')}. Închideți celelalte ferestre ale aplicației, apoi porniți-o din nou: întrebarea apare iar dacă baza tot nu poate fi citită.";
            }
            finally { _workspaceGate.Release(); }
            if (replaced && Investigation.CurrentResult is { Case: not null } open) await LoadCaseIntoWorkspaceAsync(open);
            await SayAfterTheAnalysis(outcome);
        }
    }
}
