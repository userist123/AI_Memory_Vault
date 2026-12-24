using System;
using System.Windows;
using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.Model;

namespace LogAnalyzer.UI.Views
{
    /// <summary>The sentence of the scope dialog about what is missing; apart from the window so it can be tested.</summary>
    internal static class ScopeMissingText
    {
        /// <summary>The missing fields under the names the dialog shows beside them (lab VM 2026-11-06: it showed internal keys; T9-30: other names than on the screen).</summary>
        internal static string Of(System.Collections.Generic.IReadOnlyList<string> missing) => missing.Count == 0 ? "" :
            "Câmpuri lipsă sau inconsistente: " + string.Join(", ", System.Linq.Enumerable.Select(missing, key => key switch
            {
                "purpose" => "„Scop”",
                "approver" => "„Aprobator”",
                "systems in scope" => "„Sisteme în scop”",
                "period.from" => "„Perioada de la”",
                "period.to" => "„până la”",
                "period (to precedes from)" => "„până la” (data de sfârșit e înaintea celei de început)",
                "legal basis" => "„Motivul”",
                "system category (network)" => "„Categoria sistemului”",
                "system category (classified/unclassified)" => "„Clasificare”",
                _ => key,
            }));
    }

    /// <summary>T13 row 23: the isolated edition does not run on a station connected to the Internet, so „Conectat” (the last category) is not offered there.</summary>
    internal static class ScopeNetworkChoices
    {
        internal static string[] For(LogAnalyzer.Core.Services.Edition.StationPosture posture) =>
            posture == LogAnalyzer.Core.Services.Edition.StationPosture.Standalone ? ScopeForm.NetworkCategories[..2] : ScopeForm.NetworkCategories;
    }

    /// <summary>
    /// Owner decision 28: the scope of the station's LIVE case, confirmed by the operator before the first LIVE use after each start (or right after an emergency
    /// containment that started on the provisional scope), and again from „Schimbă scopul…”. Only for this station's case: evidence brought from another station has its scope in
    /// the form of the investigation. The dialog only returns a complete scope; the missing fields are listed and it stays open.
    /// </summary>
    public partial class ScopeDialog : Window
    {
        private readonly ScopeForm _form;

        /// <summary>The scope the operator confirmed; null if the dialog was closed without confirming.</summary>
        public CaseScope? Result { get; private set; }

        /// <summary>What was typed before „Mai târziu”: kept in memory for this run of the program, so it is not typed twice.</summary>
        private static ScopeForm? _draft;

        public ScopeDialog(CaseScope? current, bool afterEmergency = false)
        {
            InitializeComponent();
            _form = _draft ?? ScopeForm.FromScope(current);
            if (string.IsNullOrWhiteSpace(_form.Systems)) _form.Systems = Environment.MachineName;   // default: the station being checked
            // T10-23: the level the reports would take is written in the field, to be seen and changed before it is confirmed; one emptied by hand before „Mai târziu” stays empty
            if (_draft is null && string.IsNullOrWhiteSpace(_form.Marking)) _form.Marking = LogAnalyzer.UI.Services.ReportMarking.Proposed;
            if (afterEmergency)
                Intro.Text = "Izolarea a pornit pe scopul provizoriu. Completați acum scopul cazului: de ce, pentru ce perioadă, pe ce sisteme, cine aprobă. Până la confirmare, rapoartele și exporturile poartă mențiunea „scop provizoriu, neconfirmat”.";
            else if (LogAnalyzer.UI.Services.LiveCase.ScopeConfirmedThisSession)
                Intro.Text = "Schimbați scopul confirmat al acestei stații. Ce confirmați acum se scrie în cazul stației, cu valorile vechi și noi în jurnalul de audit, și apare pe rapoartele făcute de acum; cele salvate înainte rămân așa cum au fost tipărite. Cu „Mai târziu” rămâne scopul confirmat înainte. Câmpurile marcate cu * sunt obligatorii.";
            LegalBox.ItemsSource = ScopeForm.LegalBases; NetworkBox.ItemsSource = ScopeNetworkChoices.For(LogAnalyzer.Core.Services.Edition.StationPostureContext.Current); ClassBox.ItemsSource = ScopeForm.ClassificationLevels;
            PurposeBox.Text = _form.Purpose; ApproverBox.Text = _form.Approver; SystemsBox.Text = _form.Systems; NotesBox.Text = _form.Notes; ActBox.Text = _form.AuthorizingAct; MarkingBox.Text = _form.Marking;
            FromPicker.SelectedDate = _form.PeriodFrom; ToPicker.SelectedDate = _form.PeriodTo;
            LegalBox.SelectedIndex = _form.LegalBasisIndex; NetworkBox.SelectedIndex = _form.NetworkIndex < NetworkBox.Items.Count ? _form.NetworkIndex : -1; ClassBox.SelectedIndex = _form.ClassificationIndex;
            ShowPeriodWarning();
            ToPicker.SelectedDateChanged += (_, _) => ShowPeriodWarning();
            foreach (var box in new[] { PurposeBox, ApproverBox, SystemsBox, MarkingBox }) box.TextChanged += (_, _) => ShowMissingAgain();
            foreach (var list in new[] { LegalBox, NetworkBox, ClassBox }) list.SelectionChanged += (_, _) => ShowMissingAgain();
            foreach (var picker in new[] { FromPicker, ToPicker }) picker.SelectedDateChanged += (_, _) => ShowMissingAgain();
        }

        // Non-blocking: the operator may confirm a past period (an audit of an earlier interval); the pipeline also records it in the case audit.
        private void ShowPeriodWarning() => PeriodWarningText.Text = ScopeForm.PeriodEndsBeforeWarning(ToPicker.SelectedDate, DateTime.UtcNow) ?? "";

        private void ReadFields()
        {
            _form.Purpose = PurposeBox.Text; _form.Approver = ApproverBox.Text; _form.Systems = SystemsBox.Text; _form.Notes = NotesBox.Text; _form.AuthorizingAct = ActBox.Text; _form.Marking = MarkingBox.Text;
            _form.PeriodFrom = FromPicker.SelectedDate; _form.PeriodTo = ToPicker.SelectedDate;
            _form.LegalBasisIndex = LegalBox.SelectedIndex; _form.NetworkIndex = NetworkBox.SelectedIndex; _form.ClassificationIndex = ClassBox.SelectedIndex;
        }

        /// <summary>„Mai târziu”, Esc and the close button keep what was typed.</summary>
        protected override void OnClosed(EventArgs e)
        {
            if (Result is null) { ReadFields(); _draft = _form; }
            else _draft = null;
            base.OnClosed(e);
        }

        private void Confirm_Click(object sender, RoutedEventArgs e)
        {
            ReadFields();
            if (!_form.TryBuild(out var scope, out var missing))
            {
                ShowMissing(missing);
                return;
            }
            Result = scope;
            DialogResult = true;
        }

        /// <summary>After a refused confirmation the sentence and the borders follow what is typed (T9-30).</summary>
        private void ShowMissingAgain()
        {
            if (ErrorText.Text.Length == 0) return;
            ReadFields();
            ShowMissing(_form.TryBuild(out _, out var missing) ? [] : missing);
        }

        private void ShowMissing(System.Collections.Generic.IReadOnlyList<string> missing)
        {
            ErrorText.Text = ScopeMissingText.Of(missing);
            foreach (var field in new System.Windows.Controls.Control[] { PurposeBox, ApproverBox, SystemsBox, LegalBox, NetworkBox, ClassBox }) field.ClearValue(BorderBrushProperty);
            foreach (var frame in new[] { FromFrame, ToFrame }) frame.BorderBrush = System.Windows.Media.Brushes.Transparent;
            foreach (var key in missing)
            {
                FrameworkElement? field = key switch
                {
                    "purpose" => PurposeBox, "approver" => ApproverBox, "systems in scope" => SystemsBox, "period.from" => FromFrame,
                    "period.to" or "period (to precedes from)" => ToFrame, "legal basis" => LegalBox,
                    "system category (network)" => NetworkBox, "system category (classified/unclassified)" => ClassBox, _ => null,
                };
                field?.SetResourceReference(field is System.Windows.Controls.Border ? System.Windows.Controls.Border.BorderBrushProperty : BorderBrushProperty, "CriticalBrush");
            }
        }

        private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;

        /// <summary>Shows the dialog on the UI thread and returns the confirmed scope, or null.</summary>
        public static CaseScope? Ask(CaseScope? current, bool afterEmergency)
        {
            CaseScope? Show() => new ScopeDialog(current, afterEmergency) { Owner = Application.Current?.MainWindow } is var d && d.ShowDialog() == true ? d.Result : null;
            var app = Application.Current;
            return app is null ? null : app.Dispatcher.CheckAccess() ? Show() : app.Dispatcher.Invoke(Show);
        }
    }
}
