using System;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Policy;
using LogAnalyzer.Dfir.Windows.Policy;

namespace LogAnalyzer.UI.ViewModels
{
    /// <summary>What a second person, or whoever applies, sees before deciding; and what the page says after.</summary>
    public partial class PolicyViewModel
    {
        internal void UseWorkbench(PolicyWorkbench bench) { _bench = bench; Refresh(); }

        /// <summary>The plan on the screen was computed for the very text that is open (same SHA-256).</summary>
        public bool PlanIsForOpened => _policy is not null && _plan is not null && _plan.PolicySha256 == _policy.Sha256;

        private PolicyRecord? Record => _policy is null ? null : _bench.Store.Get(_policy);

        /// <summary>The justification is asked only of who can approve, and only at that step.</summary>
        public bool ShowApprovalReason => PlanIsForOpened && NextStep.Kind == PolicyStepKind.Approve;

        /// <summary>Who approved, when and why; empty before the approval.</summary>
        public string ApprovalLine =>
            Record is { Status: not (PolicyStatus.Draft or PolicyStatus.Validated or PolicyStatus.Tested) } r
            && r.History.LastOrDefault(t => t.To == PolicyStatus.Approved) is { } a
                ? $"Aprobată de {a.Operator} la {StationClock.Shown(a.AtUtc, "dd.MM.yyyy HH:mm")}. Justificare: „{a.Reason}”."
                : "";
        public bool HasApprovalLine => ApprovalLine.Length > 0;

        /// <summary>An application that can still be cancelled, in an edition that changes the station.</summary>
        public bool CanUndo =>
            Record?.Status is PolicyStatus.Deployed or PolicyStatus.Verified or PolicyStatus.PartlyRolledBack
            && (_edition is null || _edition.Has(LogAnalyzer.Core.Services.Edition.EditionFeature.PolicyApply));

        /// <summary>The first line of the page when a tested policy waits for its approval.</summary>
        public string WaitingLine
        {
            get
            {
                var waiting = Library.Where(l => l.StateText == PolicyWords.State(PolicyStatus.Tested)).Select(l => $"„{l.Name}”").ToList();
                return waiting.Count == 0 ? ""
                    : $"Așteaptă aprobare: {string.Join(", ", waiting)}. Aprobarea o face un alt administrator decât cel care a înregistrat politica: apăsați „Deschide” în lista de mai jos.";
            }
        }
        public bool HasWaiting => WaitingLine.Length > 0;

        [ObservableProperty] private string _conformityLine = "";
        public bool HasConformity => ConformityLine.Length > 0;
        partial void OnConformityLineChanged(string value) => OnPropertyChanged(nameof(HasConformity));

        private void NotifyReview()
        {
            OnPropertyChanged(nameof(PlanIsForOpened));
            OnPropertyChanged(nameof(ShowApprovalReason));
            OnPropertyChanged(nameof(ApprovalLine));
            OnPropertyChanged(nameof(HasApprovalLine));
            OnPropertyChanged(nameof(CanUndo));
            OnPropertyChanged(nameof(HasWaiting));
        }

        /// <summary>Read-only. After a change of the station the plan is computed again; on opening, only for a tested or approved policy.</summary>
        private async Task ShowOpenedPlan(bool afterChange = false)
        {
            var p = _policy;
            if (p is null || (!afterChange && Record?.Status is not (PolicyStatus.Tested or PolicyStatus.Approved))) return;
            IsBusy = true;
            try
            {
                var plan = await Task.Run(() => _bench.Plan(p));
                if (ReferenceEquals(p, _policy)) ShowPlan(plan);
            }
            catch (Exception ex) when (ex is PolicyLifecycleException or System.IO.IOException or UnauthorizedAccessException)
            {
                Status = "Planul nu a putut fi calculat: " + ErrorText.Of(ex);
            }
            finally { IsBusy = false; }
        }

        /// <summary>The name of the setting; a title written by the author of the policy is followed by the setting itself, which it may not describe.</summary>
        internal static string SettingName(PolicyDocument p, string controlId, string otherwise = "")
        {
            var c = p.Controls.FirstOrDefault(x => x.Id == controlId);
            if (c is null) return otherwise.Length > 0 ? otherwise : controlId;
            var name = LogAnalyzer.UI.Views.PolicyPlanTitleConverter.Title(new ControlPlan(c.Id, c.Title, c.Setting, c.Desired.Display, c.Desired.RemediationValue,
                null, null, ControlState.Unreadable, PlannedAction.None, "", c.Severity, c.Impact));
            return name == c.Title && !name.Contains(c.Setting.Display, StringComparison.OrdinalIgnoreCase) ? $"{name} ({c.Setting.Display})" : name;
        }

        /// <summary>The question before a cancellation: the day of the application and the settings, by name, with the value each returns to.</summary>
        internal static string RollbackQuestion(PolicyDocument p, ExecutionRecord last)
        {
            var written = last.Results.Where(r => r.Before is not null && (r.Outcome is ControlOutcome.Verified or ControlOutcome.NotVerified
                                                  || (r.Outcome == ControlOutcome.Failed && r.After is not null))).ToList();
            return $"Se anulează aplicarea din {StationClock.Shown(last.StartedUtc, "dd.MM.yyyy HH:mm")}. "
                + $"Revin la valoarea de dinainte {RoText.Count(written.Count, "setare", "setări")}:\n"
                + string.Join("\n", written.Take(15).Select(r => $"• {SettingName(p, r.ControlId, r.Setting)}: {r.Before!.Display}"))
                + (written.Count > 15 ? $"\n… și încă {written.Count - 15}" : "") + "\n\nContinuați?";
        }

        internal static string Verdict(LogAnalyzer.Dfir.Compliance.ComplianceAssessment a, bool againstPolicy)
        {
            var of = againstPolicy
                ? $"{RoText.Count(a.Controls.Count, "setare", "setări")} ale politicii"
                : $"{RoText.Count(a.Controls.Count, "cerință", "cerințe")} din „{a.BenchmarkName}”";
            var unknown = a.NotAssessed == 0 ? "" : $" Neverificate: {a.NotAssessed}.";
            return $"Stația respectă {a.Satisfied} din {of}, verificat la {StationClock.Shown(a.AssessedUtc, "dd.MM.yyyy HH:mm")}.{unknown}";
        }
    }
}
