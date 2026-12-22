using System;
using System.Collections.Generic;
using System.Linq;
using LogAnalyzer.Dfir.Flow;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Windows.Audit;

namespace LogAnalyzer.UI.ViewModels
{
    /// <summary>One control at a time: a new one (or a failed one) leaves nothing of the previous one that a button could still act on.</summary>
    public partial class StationControlViewModel
    {
        /// <summary>Tests: runs inside <see cref="Run"/> before anything is collected (a failure there is a failed run).</summary>
        internal Action? RunStarting { get; set; }

        /// <param name="newControl">„Control nou”: the controller's answers to the manual checks of a finished control go with it.</param>
        private void DiscardControl(bool newControl)
        {
            if (newControl && _report is not null)
            {
                foreach (var m in ManualItems) { m.Answer = ManualAnswer.NotAnswered; m.Note = ""; }
                Notes = "";
            }
            _report = null;
            _lastReportPdf = null;
            _anchorAfterSigning = "";
            _controlFinishAudited = false;
            SavedReportInfo = ""; OfficerInfo = ""; VerifyResult = "";
            OfficerStatus = ControlReportPdf.OfficialLabel + ".";
            Result = null; Comparison = null; ComparisonChanges.Clear();
            Checks.Clear(); Users.Clear(); Actions.Clear(); SelectedCheck = null; SelectedAction = null;
            ClassifiedFiles.Clear(); SelectedClassifiedFile = null; ClassifiedSummary = "";
            Summary = ""; GapsText = "";
            ClearCorrectiveActions();
            OnPropertyChanged(nameof(AnchorLine)); OnPropertyChanged(nameof(HasAnchor)); OnPropertyChanged(nameof(ResultCounts));
        }

        /// <summary>The refusal when a NECONFORM check of the control has no open measure in the list; null when every one has.</summary>
        internal static string? MissingMeasureRefusal(ControlReport report, IEnumerable<CorrectiveAction> items)
        {
            var open = items.Where(a => a.State == CorrectiveState.Deschisa).Select(a => a.CheckId).ToHashSet(StringComparer.Ordinal);
            var missing = report.Checks.Where(c => c.Status == ControlStatus.Neconform && !open.Contains(c.Id)).Select(c => c.Id).ToList();
            return missing.Count == 0 ? null
                : $"Raportul nu s-a generat: lista de măsuri nu are măsură pentru {RoText.CountFem(missing.Count, "verificare NECONFORMĂ", "verificări NECONFORME")} ({string.Join(", ", missing)}). Rulați din nou controlul.";
        }
    }
}
