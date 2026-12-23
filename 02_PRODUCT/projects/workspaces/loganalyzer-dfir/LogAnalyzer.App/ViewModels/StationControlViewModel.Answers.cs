using System;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using LogAnalyzer.Dfir.Windows.Audit;

namespace LogAnalyzer.UI.ViewModels
{
    /// <summary>
    /// What a button far below the page's status line answered, shown beside that button (T7-9): the report, export and comparison row, and the box of the security
    /// officer. The status line still says it too.
    /// </summary>
    public partial class StationControlViewModel
    {
        [ObservableProperty] private string _reportAnswer = "";
        [ObservableProperty] private bool _reportAnswerIsAlert;
        [ObservableProperty] private string _officerAnswer = "";
        [ObservableProperty] private bool _officerAnswerIsAlert;

        /// <summary>A refusal, a failure or a warning, not a confirmation: told by its words.</summary>
        internal static bool IsAlert(string said)
        {
            foreach (var mark in new[] { "NU ", " nu ", "Nu ", "ATENȚIE", "Rulați", "Completați", "lips", "ocupat" })
                if (said.Contains(mark, StringComparison.Ordinal)) return true;
            return false;
        }

        /// <summary>Runs a button's work and keeps what it said; a work that says nothing (a window closed) leaves the status line as it was and nothing beside the button.</summary>
        private void AnswerBeside(bool officer, Action work)
        {
            var before = Status;
            Status = "";
            ReportAnswer = OfficerAnswer = "";
            try { work(); }
            finally
            {
                var said = Status;
                if (said.Length == 0) Status = before;
                if (officer) { OfficerAnswerIsAlert = IsAlert(said); OfficerAnswer = said; }
                else
                {
                    // the same refusal already stands under these buttons, beside „Completează măsurile”, and follows the table: it is not written twice
                    if (said == CorrectiveActionsMissing) said = "";
                    ReportAnswerIsAlert = IsAlert(said); ReportAnswer = said;
                }
            }
        }

        /// <summary>What the status line says after the refused report, once every row has what it needs.</summary>
        internal const string MeasuresCompleteStatus = "Toate neconformitățile deschise au măsură, responsabil și termen. Raportul poate fi făcut acum.";

        /// <summary>A change in the table: the refusal is counted again everywhere it is still shown, and so is „Ce urmează?”.</summary>
        partial void OnCorrectiveActionsMissingChanged(string? oldValue, string newValue)
        {
            if (!string.IsNullOrEmpty(oldValue) && _report is not null)
            {
                if (OfficerAnswer == oldValue) { OfficerAnswerIsAlert = IsAlert(newValue); OfficerAnswer = newValue; }
                if (Status == oldValue) Status = newValue.Length > 0 ? newValue : MeasuresCompleteStatus;
            }
            CountSteps();
        }

        partial void OnResultChanged(ControlResultScreen? oldValue, ControlResultScreen? newValue) => CountSteps();

        private void CountSteps()
        {
            if (Result is { } shown && shown.WithMeasures(CorrectiveActionItems.ToList()) is var now && !ReferenceEquals(now, shown)) Result = now;
        }
    }
}
