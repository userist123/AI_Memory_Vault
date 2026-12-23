using System;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.UI.Services;

namespace LogAnalyzer.UI.ViewModels
{
    /// <summary>
    /// What the report of the control will say about its authorisation: the scope of this station's case (act, approver, period) and the marking, shown on the page before and after the
    /// control, and changed from there. Lab T3, 22.12.2026: a report was printed with the act, the approver and the marking of another day or of another station.
    /// </summary>
    public partial class StationControlViewModel
    {
        internal const string ScopeNotAsked = "Scopul cazului stației nu este confirmat de la pornirea programului. Este cerut la începutul controlului și, dacă alegeți „Mai târziu”, la salvarea raportului; îl puteți confirma și acum, cu „Schimbă scopul…”.";
        private const string ScopeNotCompleted = "Scopul cazului nu a fost confirmat; veți fi întrebat din nou la salvarea raportului.";
        internal const string NoMarking = "Marcajul raportului: niciunul (raportul va purta mențiunea „" + LogAnalyzer.Dfir.Reporting.MarkingText.None + "”).";

        /// <summary>The marking last put in the field by the application: while the field still holds it, a new proposal replaces it. What a person wrote, or emptied, stays.</summary>
        private string _markingProposed = "";
        private bool _proposingMarking;

        /// <summary>The act the report of the control prints and the rest of the scope of the station's case, in one line; it says when nothing was confirmed in this session and when the case could not be written.</summary>
        public string ScopeLine
        {
            get
            {
                if (LiveCase.ScopeNotWritten is { Length: > 0 } problem) return problem;
                return LiveCase.ScopeConfirmedThisSession && LiveCase.CurrentScope is { } s ? ScopeText(s) : ScopeNotAsked;
            }
        }

        internal static string ScopeText(CaseScope s)
        {
            static string Or(string v) => string.IsNullOrWhiteSpace(v) ? "nespecificat" : $"„{v.Trim()}”";
            static string Day(DateTimeOffset? d) => d is { } x ? x.UtcDateTime.ToString("dd.MM.yyyy", System.Globalization.CultureInfo.InvariantCulture) : "nespecificat";
            return $"Actul care autorizează, tipărit pe raport: {Or(s.AuthorizingAct)}. Scopul cazului stației: {s.Purpose.Trim()} · Aprobator: {Or(s.Approver)} · Perioada: {Day(s.PeriodFromUtc)}–{Day(s.PeriodToUtc)}";
        }

        /// <summary>The marking the next report will carry, as the field holds it now.</summary>
        public string ReportMarkingLine => string.IsNullOrWhiteSpace(MarkingLevel) ? NoMarking
            : !MarkingTyped && !LiveCase.ScopeConfirmedThisSession ? $"Marcajul raportului (propus, până confirmați scopul): „{MarkingLevel.Trim()}”."
            : $"Marcajul raportului: „{MarkingLevel.Trim()}”.";

        /// <summary>The level of the station may have been written, or the scope confirmed on another page, since the page was made (T7-24, T10-7): the page and Acasă ask again when they are shown.</summary>
        public void RefreshMarkingProposal() => ScopeAsked();

        /// <summary>„Schimbă scopul…”: the window of the scope again. The reports made from now on carry what is confirmed there; the ones already saved stay as they are.</summary>
        [RelayCommand]
        private void ChangeScope()
        {
            if (IsBusy) { Status = "Controlul rulează: schimbați scopul după ce se termină."; return; }
            var before = LiveCase.CurrentScope;
            if (!LiveCase.ChangeScope()) { Status = LiveCase.ScopeConfirmedThisSession ? "Scopul a rămas neschimbat." : ScopeNotCompleted; return; }
            var now = LiveCase.CurrentScope!;
            InvalidateSavedReport();   // the act is printed
            // the period chosen at step 3 stays when only the act or the approver changed
            if (before is null || (before.PeriodFromUtc, before.PeriodToUtc) != (now.PeriodFromUtc, now.PeriodToUtc)) OfferScopePeriod(now, DateTimeOffset.UtcNow);
            ScopeAsked();
            Status = LiveCase.ScopeNotWritten is { Length: > 0 } problem ? problem
                : "Scopul este confirmat: rapoartele făcute de acum poartă actul din el; cele salvate înainte rămân așa cum au fost tipărite.";
        }

        /// <summary>The case the report goes to (null: the scope was not confirmed). False when it cannot be opened, or cannot hold the scope just confirmed: said in Status.</summary>
        private bool TryCase(string refused, out CaseWorkspace? ws)
        {
            ws = null;
            try { ws = ReportCase(); return true; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or InvalidDataException or System.Text.Json.JsonException)
            {
                Status = refused + LogAnalyzer.Dfir.Language.ErrorText.Of(ex);
                return false;
            }
        }

        /// <summary>After the window of the scope was shown (or was not needed): the page says what is in force, and the marking field gets what the scope proposes.</summary>
        private void ScopeAsked()
        {
            ProposeMarking();
            OnPropertyChanged(nameof(ScopeLine));
            OnPropertyChanged(nameof(ReportMarkingLine));   // „propus, până confirmați scopul” ends with the confirmation, also when the level in the field stays the same (T10-7)
            if (ScopeLine == _scopeTold) return;            // the period of the scope is the one already told: working it out reads the whole audit
            _scopeTold = ScopeLine;
            OnPropertyChanged(nameof(PlannedPeriod));
        }
        private string _scopeTold = ScopeNotAsked;

        /// <summary>Puts <see cref="ReportMarking.Proposed"/> in the marking field, unless a person wrote or emptied it.</summary>
        private void ProposeMarking()
        {
            if (!string.Equals(MarkingLevel, _markingProposed, StringComparison.Ordinal)) return;
            _markingProposed = ReportMarking.Proposed;
            _proposingMarking = true;
            try { MarkingLevel = _markingProposed; }
            finally { _proposingMarking = false; }
        }

        /// <summary>A marking the application proposed is not something a person typed: it is printed (a saved report is no longer the one on the screen), but nothing asks about keeping it.</summary>
        private void MarkingChanged()
        {
            if (_proposingMarking) InvalidateSavedReport(); else TypedChanged();
            OnPropertyChanged(nameof(ReportMarkingLine));
            _onlyMarkingChanged = true;
            try { OnPropertyChanged(nameof(PlannedPeriod)); }
            finally { _onlyMarkingChanged = false; }
        }

        /// <summary>The person wrote or emptied the marking: the field no longer holds what the application proposed.</summary>
        private bool MarkingTyped => !string.Equals(MarkingLevel, _markingProposed, StringComparison.Ordinal);

        /// <summary>The marking goes with the control it was written for: the field starts again from the proposal.</summary>
        private void ForgetMarking()
        {
            _markingProposed = MarkingLevel;
            ProposeMarking();
        }
    }
}
