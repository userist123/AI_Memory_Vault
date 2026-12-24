using System;
using System.Threading.Tasks;
using LogAnalyzer.Dfir.Windows.Investigation;

namespace LogAnalyzer.UI.ViewModels
{
    /// <summary>
    /// Review Z2-3 and Z2-5: what the page says about one case (integrity verdict, read-only notice, filters, notes, a tested rule) stands only beside
    /// that case. A case is not opened while an analysis or a re-check runs, and everything per case is cleared in one place when the shown case changes.
    /// </summary>
    public partial class InvestigationViewModel
    {
        public const string CaseOpenWhileBusy =
            "O analiză sau o verificare este în curs, deci alt caz nu se deschide acum. Așteptați să se încheie sau opriți-o de pe pagina „Investigație completă”, apoi deschideți cazul.";
        public const string RecheckNotDone = "Reverificare: nerulată (nedeterminat).";

        /// <summary>Why another case cannot be opened now; null when it can.</summary>
        public string? CaseOpenRefusal => IsBusy ? CaseOpenWhileBusy : null;

        /// <summary>
        /// Opens a case folder on a background task and shows it; the answer is the sentence for the operator. Refused while busy, also when the
        /// analysis was started while this case was still being opened.
        /// </summary>
        public async Task<string> OpenCaseFolderAsync(string folder, LogAnalyzer.Dfir.Case.RecentCases recent)
        {
            if (CaseOpenRefusal is { } busy) return busy;
            try
            {
                var res = await CaseLoader.OpenAsync(folder, recent);
                if (!res.Opened) return "Cazul nu a fost deschis: " + res.RefusedReason;
                if (!ShowLoaded(res.Case!)) return "Cazul nu a fost deschis. " + CaseOpenWhileBusy;   // shown: raises StateChanged, Home refreshes
                return res.Case!.ReadOnly
                    ? "Caz deschis doar pentru citire: " + string.Join("; ", res.Case.ReadOnlyReasons)
                    : $"Caz deschis: {res.Case.Workspace.Info.CaseId}.";
            }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or InvalidOperationException or OperationCanceledException)
            {
                return "Cazul nu a putut fi deschis: " + LogAnalyzer.Dfir.Language.ErrorText.Of(ex);
            }
        }

        private bool IsShown(LogAnalyzer.Dfir.Case.CaseWorkspace ws) => ReferenceEquals(_result?.Case, ws);

        /// <summary>Called by <see cref="ShowResult"/> before the new result is put in place; nothing here writes a case.</summary>
        private void ResetCaseState(InvestigationResult next)
        {
            // from here on every page tells its times in the zone recorded in this case, not in the zone of the case shown before
            LogAnalyzer.Dfir.Language.CaseClock.ShowCase(next.Case.Info);
            // every result is new: the verdict, the read-only state and the opened case of the earlier one never carry over
            Loaded = null;
            IsReadOnlyCase = false;
            ReadOnlyNotice = "";
            IntegrityLine = RecheckNotDone;
            VerificationLine = VerificationText(next);
            if (_result is { } before && string.Equals(before.Case.Root, next.Case.Root, StringComparison.OrdinalIgnoreCase)) return;

            _suppressFill = true;   // the grid is filled once, from the new result
            try
            {
                SelectedTimelineEvent = null;
                TimelineFilter = ""; TimelineFromText = ""; TimelineToText = ""; TimelineOnlyBookmarked = false;
                SelectedTimelineSource = AllSources;
            }
            finally { _suppressFill = false; }
            SelectedSavedView = null; CompareViewName = null; NewViewName = ""; AnnotationText = ""; TimelineNotesLine = "";
            SelectedEntity = null; GraphSearch = ""; PathFrom = ""; PathTo = "";
            SelectedWorkflowTask = null; SelectedWorkflowReview = null; SelectedDecision = -1; WorkflowReason = ""; NewTaskTitle = ""; NewTaskAssignee = ""; NewParticipantAccount = "";
            RevealRecordId = ""; RevealPseudonym = ""; RevealReason = ""; RedactionPreviewRows.Clear(); RedactionPreviewLine = "";
            _ruleRun = null; _ruleBaseline = null; _ruleRunText = ""; RuleLabLines.Clear(); RuleLabProblem = false; RuleLabSummary = RuleLabStart;
            MemoryRunLines.Clear();
            ClosureText = ""; ReportStatus = "";
        }
    }
}
