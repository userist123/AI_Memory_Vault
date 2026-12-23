using System;
using System.Windows;
using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.Model;

namespace LogAnalyzer.UI.Views
{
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
            if (afterEmergency)
                Intro.Text = "Izolarea a pornit pe scopul provizoriu. Completați acum scopul cazului: de ce, pentru ce perioadă, pe ce sisteme, cine aprobă. Până la confirmare, rapoartele și exporturile poartă mențiunea „scop provizoriu, neconfirmat”.";
            else if (LogAnalyzer.UI.Services.LiveCase.ScopeConfirmedThisSession)
                Intro.Text = "Schimbați scopul confirmat al acestei stații. Ce confirmați acum se scrie în cazul stației, cu valorile vechi și noi în jurnalul de audit, și apare pe rapoartele făcute de acum; cele salvate înainte rămân așa cum au fost tipărite. Cu „Mai târziu” rămâne scopul confirmat înainte. Câmpurile marcate cu * sunt obligatorii.";
            LegalBox.ItemsSource = ScopeForm.LegalBases; NetworkBox.ItemsSource = ScopeForm.NetworkCategories; ClassBox.ItemsSource = ScopeForm.ClassificationLevels;
            PurposeBox.Text = _form.Purpose; ApproverBox.Text = _form.Approver; SystemsBox.Text = _form.Systems; NotesBox.Text = _form.Notes; ActBox.Text = _form.AuthorizingAct; MarkingBox.Text = _form.Marking;
            FromPicker.SelectedDate = _form.PeriodFrom; ToPicker.SelectedDate = _form.PeriodTo;
            LegalBox.SelectedIndex = _form.LegalBasisIndex; NetworkBox.SelectedIndex = _form.NetworkIndex; ClassBox.SelectedIndex = _form.ClassificationIndex;
            ShowPeriodWarning();
            ToPicker.SelectedDateChanged += (_, _) => ShowPeriodWarning();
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
                // in Romanian, as the wizard says them (lab VM 2026-11-06: the dialog showed the internal key „period.to”)
                ErrorText.Text = "Câmpuri lipsă sau inconsistente: " + string.Join(", ", System.Linq.Enumerable.Select(missing, LogAnalyzer.UI.ViewModels.InvestigationViewModel.ScopeFieldRo));
                return;
            }
            Result = scope;
            DialogResult = true;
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
