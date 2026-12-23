using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LogAnalyzer.Core.Services;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Windows.Audit;
using LogAnalyzer.UI.Services;

namespace LogAnalyzer.UI.ViewModels
{
    /// <summary>
    /// The measures of the non-conformities in a few clicks, without the application deciding anything silently: proposals from the checks' own
    /// recommendations (marked until accepted), one responsible person and deadline for many rows, and the printable working list.
    /// </summary>
    public partial class StationControlViewModel
    {
        /// <summary>The sealed audit of an acceptance of proposed measures; returns the reason when it could not be written. Replaceable by tests.</summary>
        internal Func<string, string, string?> AuditMeasures { get; set; } = AuthApp.TryRecord;
        public const string MeasuresAcceptedEvent = "control.measures_accepted";

        [ObservableProperty] private string _responsibleForAll = "";
        [ObservableProperty] private string _deadlineForAll = "";
        [ObservableProperty] private string _measuresStatus = "";
        /// <summary>Raised to make the page scroll to the table; the number only has to change.</summary>
        [ObservableProperty] private int _measuresFocusRequest;

        public bool HasMissingMeasures => CorrectiveActionItems.Any(a => a.IsIncomplete);
        public bool HasProposals => CorrectiveActionItems.Any(a => a.State == CorrectiveState.Deschisa && a.Proposed);
        public bool HasMeasures => CorrectiveActionItems.Count > 0;

        private void HookMeasures() => CorrectiveActionItems.CollectionChanged += (_, e) =>
        {
            if (e.Action == NotifyCollectionChangedAction.Add)
                foreach (CorrectiveAction a in e.NewItems!) { a.PropertyChanged -= OnMeasureChanged; a.PropertyChanged += OnMeasureChanged; }   // once, also for a row taken out and put back
            RaiseMeasures();
        };

        /// <summary>
        /// The state of a measure, its note and the officer who closed it do not announce their change, and a table keeps the cells of a row replaced with the
        /// same object: the row is taken out and put back, so the page shows what the report will print (T10-4: the row said „Deschisă” after „a fost închisă”).
        /// </summary>
        private void RedrawMeasure(CorrectiveAction row)
        {
            var at = CorrectiveActionItems.IndexOf(row);
            if (at < 0) return;
            CorrectiveActionItems.RemoveAt(at);
            CorrectiveActionItems.Insert(at, row);
        }

        /// <summary>The answers of the controller in the register of measures; the rows it opened or closed are drawn again.</summary>
        private void SyncManualMeasures(DateTimeOffset collectedUtc, string? nowNo = null)
        {
            var before = CorrectiveActionItems.Select(a => (Row: a, a.State, a.Note)).ToList();
            CorrectiveActions.SyncManual(CorrectiveActionItems, ManualItems.Select(x => x.ToResult()).ToList(), collectedUtc);
            if (CorrectiveActionItems.FirstOrDefault(a => a.CheckId == nowNo) is { } row) ReopenForNewNo(row);
            foreach (var b in before.Where(b => b.State != b.Row.State || b.Note != b.Row.Note)) RedrawMeasure(b.Row);
        }

        public const string MeasureReopenedEvent = "control.measure_reopened_by_answer";

        /// <summary>
        /// A new „NU” undoes the closing of the officer: the line above the table tells it, in place of „a fost închisă”, and the audit has it next to the closing (R20B-4). The answer is given, so the
        /// measure is due again also when the audit cannot be written; the line then says that.
        /// </summary>
        private void ReopenForNewNo(CorrectiveAction row)
        {
            var closedBy = row.ClosedBy;
            bool expired = ManualItems.Any(m => m.Check.Id == row.CheckId && m.Answer != LogAnalyzer.Dfir.Flow.ManualAnswer.No);   // a „Da” with an accreditation that had expired
            if (!CorrectiveActions.ReopenForNewNo(row, expired)) return;
            var detail = $"check={row.CheckId}; by={LogAnalyzer.Dfir.Auth.OperatorIdentity.WhoNamed}; closed_by={closedBy}; answer={(expired ? "Da, acreditare expirată" : "NU")}";
            var error = AuditMeasures(MeasureReopenedEvent, detail);
            if (LiveCase.ScopeConfirmedThisSession) LiveCase.GetConfirmed()?.Audit(MeasureReopenedEvent, detail);
            MeasuresStatus = $"Măsura {row.CheckId}, închisă de {closedBy}, este din nou deschisă, pentru că {(expired ? "acreditarea scrisă la întrebarea ei a expirat" : "la întrebarea ei s-a răspuns iar „NU”")}"
                + (error is null ? "; redeschiderea este trecută în jurnalul de audit și apare în raport." : $". Redeschiderea apare în raport, dar nu a putut fi trecută în jurnalul de audit ({error}).");
        }

        private void OnMeasureChanged(object? sender, PropertyChangedEventArgs e)
        {
            TypedChanged();
            RefreshCorrectiveActionsMissing();
        }

        /// <summary>What the page says when something printed in the report changed after it was saved.</summary>
        internal const string ReportOutdatedStatus = "Ce este pe ecran s-a schimbat după salvarea raportului; raportul se generează din nou la următoarea deschidere, semnare sau copiere.";
        private const string ReportOutdatedNote = "ATENȚIE: fișierul de mai jos NU mai corespunde cu ce este pe ecran și nicio semnătură de pe el nu acoperă schimbarea. Salvați raportul din nou.";

        /// <summary>
        /// A report saved before anything printed in it changed no longer matches: it is generated again (through the same gate) when needed, and no
        /// signature of the old file is shown for what is on the screen now.
        /// </summary>
        private void InvalidateSavedReport()
        {
            if (_lastReportPdf is null) return;
            _lastReportPdf = null;
            Status = ReportOutdatedStatus;
            if (SavedReportInfo.Length > 0) SavedReportInfo = ReportOutdatedNote + Environment.NewLine + SavedReportInfo;
            OfficerStatus = UnsignedOfficerStatus;
            OfficerInfo = "";
        }

        partial void OnNotesChanged(string value) => TypedChanged();
        partial void OnInspectorChanged(string value) => InvalidateSavedReport();
        partial void OnInspectorFunctionChanged(string value) => InvalidateSavedReport();
        partial void OnRegistrationNumberChanged(string value) => TypedChanged();
        partial void OnMarkingLevelChanged(string value) => MarkingChanged();

        private void RaiseMeasures()
        {
            OnPropertyChanged(nameof(HasMissingMeasures));
            OnPropertyChanged(nameof(HasProposals));
            OnPropertyChanged(nameof(HasMeasures));
        }

        [RelayCommand]
        private void ProposeMeasures()
        {
            if (!LicenseGate.Require(LicenseFeatures.ReportPv, out var refusal)) { MeasuresStatus = refusal; return; }
            if (_report is null) { MeasuresStatus = "Rulați întâi controlul."; return; }
            var (filled, remaining) = CorrectiveActions.Propose(CorrectiveActionItems, _report.Checks);
            MeasuresStatus = (filled == 0 ? "Nu s-a completat nicio propunere: măsurile scrise nu se înlocuiesc."
                                          : $"{RoText.Capitalize(RoText.CountFem(filled, "măsură propusă completată", "măsuri propuse completate"))}. Citiți-le, schimbați ce nu se potrivește, apoi apăsați „Acceptă propunerile”.")
                + (remaining > 0 ? $" {RoText.Capitalize(RoText.CountFem(remaining, "măsură rămâne de scris", "măsuri rămân de scris"))}." : "");
        }

        /// <summary>One explicit act for every proposal (or for one row), written to the sealed audit first; without the audit nothing is accepted.</summary>
        [RelayCommand]
        private void AcceptProposals(CorrectiveAction? one)
        {
            if (!LicenseGate.Require(LicenseFeatures.ReportPv, out var refusal)) { MeasuresStatus = refusal; return; }
            var rows = CorrectiveActionItems.Where(a => a.State == CorrectiveState.Deschisa && a.Proposed && (one is null || ReferenceEquals(a, one))).ToList();
            if (rows.Count == 0) { MeasuresStatus = "Nu există propuneri de acceptat."; return; }
            var detail = $"count={rows.Count.ToString(CultureInfo.InvariantCulture)}; checks={string.Join(",", rows.Select(a => a.CheckId))}";
            if (AuditMeasures(MeasuresAcceptedEvent, detail) is { } error) { MeasuresStatus = "Propunerile nu au fost acceptate: acceptarea nu a putut fi trecută în jurnalul de audit (" + error + ")."; return; }
            if (LiveCase.ScopeConfirmedThisSession) LiveCase.GetConfirmed()?.Audit(MeasuresAcceptedEvent, detail);
            foreach (var a in rows) a.Proposed = false;
            MeasuresStatus = $"{RoText.Capitalize(RoText.CountFem(rows.Count, "propunere acceptată", "propuneri acceptate"))}; acceptarea este trecută în jurnalul de audit.";
        }

        public const string MeasureClosedEvent = "control.measure_closed_by_officer";

        /// <summary>The window that asks for the reason and confirms; null = the person gave up. Replaceable by tests.</summary>
        internal Func<CorrectiveAction, string, string?> AskCloseReason { get; set; } = (measure, name) => LogAnalyzer.UI.Views.OfficerCloseWindow.Ask(measure, name);

        /// <summary>What that window asks. The title of a measure of the controller is itself a question: one question mark, not two (T10-30).</summary>
        internal static string CloseQuestion(CorrectiveAction measure, string name) =>
            $"Închideți măsura {measure.CheckId} {measure.Title.TrimEnd('?', ' ')}? Programul nu a constatat remedierea: închiderea se face pe răspunderea dumneavoastră, se scrie cu numele {name} și rămâne în jurnalul de audit.";

        /// <summary>A measure the program cannot close (DE VERIFICAT, or a question of the controller) is closed by a person, with a reason, a name and an audit entry.</summary>
        [RelayCommand]
        private void CloseByOfficer(IList? selected)
        {
            if (!LicenseGate.Require(LicenseFeatures.ReportPv, out var refusal)) { MeasuresStatus = refusal; return; }
            if (_report is null) { MeasuresStatus = "Rulați întâi controlul."; return; }
            var rows = selected?.OfType<CorrectiveAction>().ToList() ?? new List<CorrectiveAction>();
            if (rows.Count != 1) { MeasuresStatus = "Selectați în tabel un singur rând: măsura pe care o închideți."; return; }
            var row = rows[0];
            var name = LogAnalyzer.Dfir.Auth.OperatorIdentity.WhoNamed;
            if (name == "(neautentificat)") { MeasuresStatus = "Autentificați-vă întâi: închiderea poartă numele celui care o face."; return; }
            // asked on a copy first: a measure that cannot be closed gets its reason without any question
            var probe = new CorrectiveAction { CheckId = row.CheckId, State = row.State };
            if (CorrectiveActions.CloseByOfficer(probe, _report.Checks, "motiv", name, DateTimeOffset.UtcNow) is { } no) { MeasuresStatus = no; return; }
            if (AskCloseReason(row, name) is not { } reason) { MeasuresStatus = "Măsura a rămas deschisă."; return; }
            if (string.IsNullOrWhiteSpace(reason)) { MeasuresStatus = "Scrieți motivul închiderii."; return; }
            var detail = $"check={row.CheckId}; by={name}; reason={reason.Trim()}";
            if (AuditMeasures(MeasureClosedEvent, detail) is { } error) { MeasuresStatus = "Măsura nu a fost închisă: închiderea nu a putut fi trecută în jurnalul de audit (" + error + ")."; return; }
            if (LiveCase.ScopeConfirmedThisSession) LiveCase.GetConfirmed()?.Audit(MeasureClosedEvent, detail);
            if (CorrectiveActions.CloseByOfficer(row, _report.Checks, reason, name, DateTimeOffset.UtcNow) is { } refused) { MeasuresStatus = refused; return; }
            RedrawMeasure(row);
            TypedChanged();
            RefreshCorrectiveActionsMissing();
            MeasuresStatus = $"Măsura {row.CheckId} a fost închisă de {name}; închiderea este trecută în jurnalul de audit și apare în raport.";
        }

        [RelayCommand] private void ApplyToIncomplete() => ApplyFields(CorrectiveActionItems.ToList(), onlyEmpty: true);

        /// <param name="selected">The rows selected in the table (DataGrid.SelectedItems).</param>
        [RelayCommand]
        private void ApplyToSelected(IList? selected)
        {
            var rows = selected?.OfType<CorrectiveAction>().ToList() ?? new List<CorrectiveAction>();
            if (rows.Count == 0) { MeasuresStatus = "Selectați întâi rândurile din tabel (clic, apoi Ctrl+clic sau Shift+clic)."; return; }
            ApplyFields(rows, onlyEmpty: false);
        }

        private void ApplyFields(IReadOnlyList<CorrectiveAction> rows, bool onlyEmpty)
        {
            if (!LicenseGate.Require(LicenseFeatures.ReportPv, out var refusal)) { MeasuresStatus = refusal; return; }
            var (error, changed, replaced) = CorrectiveActions.Apply(rows, ResponsibleForAll, DeadlineForAll, onlyEmpty, DateOnly.FromDateTime(DateTime.Now));
            MeasuresStatus = error ?? (changed == 0 ? "Niciun rând de completat." : $"{RoText.Capitalize(RoText.CountMasc(changed, "rând completat", "rânduri completate"))}."
                + (replaced > 0 ? $" La {RoText.CountMasc(replaced, "rând", "rânduri")} s-a înlocuit ce era scris." : ""));
        }

        /// <summary>„30 / 60 / 90 de zile”: fills the deadline field; it is applied only by one of the two apply buttons.</summary>
        [RelayCommand]
        private void DeadlinePreset(string? days)
        {
            if (int.TryParse(days, NumberStyles.None, CultureInfo.InvariantCulture, out var n))
                DeadlineForAll = DateTime.Now.AddDays(n).ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);
        }

        /// <summary>„Completează măsurile”: brings the table into view.</summary>
        [RelayCommand]
        public void ShowMissingMeasures() => MeasuresFocusRequest++;

        /// <summary>
        /// „Lista neconformităților pentru stabilirea măsurilor (document de lucru)”: saved in the case apart from the reports, never remembered as a report
        /// (it cannot be signed, copied or exported as one) and audited like every export.
        /// </summary>
        [RelayCommand]
        private void PrintWorkList()
        {
            if (!LicenseGate.Require(LicenseFeatures.ReportPv, out var refusal)) { MeasuresStatus = refusal; return; }
            if (_report is null) { MeasuresStatus = "Rulați întâi controlul."; return; }
            if (!CorrectiveActionItems.Any(a => a.State == CorrectiveState.Deschisa)) { MeasuresStatus = "Nu există neconformități deschise de listat."; return; }
            var ws = LiveCase.GetConfirmed();
            ScopeAsked();   // the window of the scope may have come only now
            if (ws is null) { MeasuresStatus = LiveCase.ScopeRequiredMessage; return; }
            var path = ControlWorkListPdf.PathFor(ws.Root, _report.Facts.Host, DateTimeOffset.Now);
            try
            {
                var refused = ExportAudit.Run(Path.GetFileName(ws.Root.TrimEnd('\\', '/')), "pdf-lista-de-lucru", CorrectiveActionItems.Count, path,
                    () => ControlWorkListPdf.Write(path, _report, CorrectiveActionItems.ToList(), MarkingLevel, LogAnalyzer.Dfir.Case.ReportSeal.For(ws)));
                if (refused is not null) { MeasuresStatus = "Lista nu a fost salvată: " + refused; return; }
                ws.Audit("control.worklist", path);
                MeasuresStatus = $"Lista de lucru a fost salvată (nu este raportul pentru procesul-verbal): {path}";
                OpenFile(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { MeasuresStatus = "Lista nu a fost salvată: " + ErrorText.Of(ex); }
        }
    }
}
