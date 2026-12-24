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

        /// <summary>Said after the next control when they were kept because no saved report holds them (a control that was only run, or changed after its last save).</summary>
        private const string AnswersKeptNote =
            " Răspunsurile de la verificările manuale, observațiile, măsurile, numărul de înregistrare și marcajul completate înainte au rămas, pentru că nu erau într-un raport salvat; verificați că sunt valabile și pentru acest control.";

        private bool _answersDropped, _answersKept;

        /// <summary>What a person typed (manual answers, notes, measures, registration number, marking) is not in a saved report: it is never thrown away without a question.</summary>
        private bool _typedUnsaved;

        /// <summary>The measures of a control no saved report holds, by check: put back on the rows of the repeated control, whose plan starts again from the previous one.</summary>
        private readonly Dictionary<string, CorrectiveAction> _unsavedMeasures = new(StringComparer.Ordinal);

        private IEnumerable<CorrectiveAction> TypedMeasures => CorrectiveActionItems.Where(a => a.ClosedBy.Length > 0 || (a.State == CorrectiveState.Deschisa && (a.Measure.Length > 0 || a.Responsible.Length > 0 || a.Deadline.Length > 0)));

        private bool AnythingTyped => Notes.Length > 0 || RegistrationNumber.Length > 0 || MarkingTyped
            || ManualItems.Any(m => m.Answer != ManualAnswer.NotAnswered || m.Note.Length > 0) || TypedMeasures.Any();

        /// <summary>After the rows of a repeated control were made: what was typed for the same checks, and is in no report, is on them again.</summary>
        private void RestoreUnsavedMeasures()
        {
            foreach (var a in CorrectiveActionItems.Where(a => a.State == CorrectiveState.Deschisa).ToList())
                if (_unsavedMeasures.Remove(a.CheckId, out var typed))
                {
                    (a.Measure, a.Proposed, a.Responsible, a.Deadline) = (typed.Measure, typed.Proposed, typed.Responsible, typed.Deadline);
                    // a closure by the officer stays only while the repeated control still allows it
                    if (typed.ClosedBy.Length > 0 && _report is not null && CorrectiveActions.CloseByOfficer(a, _report.Checks, "x", typed.ClosedBy, typed.ClosedUtc ?? DateTimeOffset.UtcNow) is null)
                        a.Note = typed.Note;
                }
            _unsavedMeasures.Clear();   // the check is no longer NECONFORM: there is nothing to correct
        }

        /// <summary>One of the fields above changed: it is printed, so a saved report no longer matches, and it exists only on the screen until the next save.</summary>
        private void TypedChanged()
        {
            _typedUnsaved = true;
            InvalidateSavedReport();
        }

        /// <summary>The answer to the question of „Control nou” about what was typed and is not in a saved report.</summary>
        internal enum TypedAnswer { Keep, Clear, Cancel }

        /// <summary>Asks before „Control nou” leaves behind what no saved report holds. Replaceable by tests.</summary>
        internal Func<TypedAnswer> AskAboutTyped { get; set; } = () =>
            System.Windows.MessageBox.Show(
                $"Răspunsurile de la verificările manuale, observațiile, măsurile, numărul de înregistrare sau marcajul acestui control nu sunt într-un raport salvat.{Environment.NewLine}{Environment.NewLine}" +
                $"Le păstrați pentru controlul nou?{Environment.NewLine}{Environment.NewLine}Da = rămân completate · Nu = se șterg · Anulare = rămâneți la controlul de pe ecran",
                "Control nou", System.Windows.MessageBoxButton.YesNoCancel, System.Windows.MessageBoxImage.Question) switch
            {
                System.Windows.MessageBoxResult.Yes => TypedAnswer.Keep,
                System.Windows.MessageBoxResult.No => TypedAnswer.Clear,
                _ => TypedAnswer.Cancel,
            };

        /// <summary>„Control nou”: false when the person chose to stay with the control on the screen (nothing changed).</summary>
        private bool StartNewControl()
        {
            if (_report is not null && _typedUnsaved && AnythingTyped)
                switch (AskAboutTyped())
                {
                    case TypedAnswer.Cancel: Status = "Controlul de pe ecran a rămas neschimbat."; return false;
                    case TypedAnswer.Clear: _typedUnsaved = false; break;   // chosen: it goes with the control
                }
            _flow.Restart();
            DiscardControl();
            LoadPreviousControls();   // the control just left is now „ultimul control terminat” (T13-8)
            _answersDropped = _answersKept = false;   // the person has just decided, nothing is news after the next run
            return true;
        }

        /// <summary>
        /// Leaves nothing of the previous control. What a person typed for a control whose report was SAVED (manual answers, notes, measures, registration number, marking) goes with
        /// it, however the next one is started („Control nou”, Ctrl+Enter, „Pornește controlul”). What no saved report holds stays: a control that was only run is
        /// repeated after a file is repaired, and an hour of answers must not be lost with it (review R11B, M3).
        /// </summary>
        private void DiscardControl()
        {
            _lastReportPdf = null;   // first: emptying the fields below is not a change of a saved report
            if (_report is not null)
            {
                bool typed = AnythingTyped;
                _answersDropped = typed && !_typedUnsaved;
                _answersKept = typed && _typedUnsaved;
                if (_answersKept) foreach (var a in TypedMeasures) _unsavedMeasures[a.CheckId] = a;   // the rows themselves are emptied below
                if (_answersDropped)
                {
                    foreach (var m in ManualItems) m.Clear();
                    Notes = "";
                    RegistrationNumber = "";
                    ForgetMarking();
                    _typedUnsaved = false;   // emptied here, not typed
                }
            }
            _report = null;
            foreach (var m in ManualItems) m.ControlDay = null;   // the day of the control that is gone: the date of the accreditation is judged again on today
            _anchorAfterSigning = "";
            _controlFinishAudited = false;
            SavedReportInfo = ""; OfficerInfo = ""; VerifyResult = "";
            OfficerStatus = ControlReportPdf.OfficialLabel + ".";
            Result = null; Comparison = null; ComparisonChanges.Clear();
            ReportAnswer = OfficerAnswer = UsersEmptyText = ActionsEmptyText = ""; ComparisonOpen = false;
            Checks.Clear(); Users.Clear(); Actions.Clear(); SelectedCheck = null; SelectedAction = null;
            ClassifiedFiles.Clear(); SelectedClassifiedFile = null; ClassifiedSummary = "";
            Summary = ""; GapsText = ""; FinishedLine = "";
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
