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

        /// <summary>Said after the next control when the answers of a finished one were left out, so an empty list is not a surprise.</summary>
        private const string AnswersDroppedNote =
            " Răspunsurile de la verificările manuale, observațiile, numărul de înregistrare și marcajul ale controlului anterior nu au fost preluate; completați-le pentru acest control.";

        private bool _answersDropped;

        /// <summary>
        /// Leaves nothing of the previous control. What a person typed for a FINISHED control (manual answers, notes, registration number, marking) goes with it, however
        /// the next one is started („Control nou”, Ctrl+Enter, „Rulează controlul”); what was typed before the first run of a control stays.
        /// </summary>
        private void DiscardControl()
        {
            _lastReportPdf = null;   // first: emptying the fields below is not a change of a saved report
            if (_report is not null)
            {
                _answersDropped = Notes.Length > 0 || RegistrationNumber.Length > 0 || MarkingLevel.Length > 0 || ManualItems.Any(m => m.Answer != ManualAnswer.NotAnswered || m.Note.Length > 0);
                foreach (var m in ManualItems) { m.Answer = ManualAnswer.NotAnswered; m.Note = ""; }
                Notes = "";
                RegistrationNumber = "";
                MarkingLevel = "";
            }
            _report = null;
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
