using System.Windows;
using LogAnalyzer.Dfir.Windows.Audit;

namespace LogAnalyzer.UI.Views
{
    /// <summary>The reason and the confirmation of a measure closed by a person. Enter does nothing by itself; Esc and the X give up.</summary>
    public partial class OfficerCloseWindow : Window
    {
        private OfficerCloseWindow(CorrectiveAction measure, string name)
        {
            InitializeComponent();
            Question.Text = $"Închideți măsura {measure.CheckId} {measure.Title}? Programul nu a constatat remedierea: închiderea se face pe răspunderea dumneavoastră, se scrie cu numele {name} și rămâne în jurnalul de audit.";
            Loaded += (_, _) => ReasonInput.Focus();
        }

        /// <summary>The reason typed; null = the person gave up.</summary>
        internal static string? Ask(CorrectiveAction measure, string name)
        {
            var window = new OfficerCloseWindow(measure, name);
            if (Application.Current?.MainWindow is { IsLoaded: true } owner) window.Owner = owner;
            return window.ShowDialog() == true ? window.ReasonInput.Text : null;
        }

        private void OnCancel(object sender, RoutedEventArgs e) => DialogResult = false;

        private void OnConfirm(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(ReasonInput.Text)) { Answer.Text = "Scrieți motivul închiderii."; ReasonInput.Focus(); return; }
            DialogResult = true;
        }
    }
}
