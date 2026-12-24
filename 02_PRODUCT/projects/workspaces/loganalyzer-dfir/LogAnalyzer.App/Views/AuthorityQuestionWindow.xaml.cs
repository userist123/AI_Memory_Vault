using System.Windows;
using LogAnalyzer.UI.ViewModels;

namespace LogAnalyzer.UI.Views
{
    /// <summary>
    /// Shows what the primary administrator is about to take on himself and asks for his password again. Enter does nothing, Esc and the X give up: such a decision is taken only with the button.
    /// </summary>
    public partial class AuthorityQuestionWindow : Window
    {
        private string? _password;

        private AuthorityQuestionWindow(AuthorityQuestion question)
        {
            InitializeComponent();
            Heading.Text = question.Heading;
            Facts.Text = question.Facts;
            Responsibility.Text = question.Responsibility;
            ConfirmButton.Content = question.Confirm;
            Loaded += (_, _) => PasswordInput.Focus();
        }

        /// <summary>The password typed; null = the person gave up.</summary>
        internal static string? Ask(AuthorityQuestion question)
        {
            var window = new AuthorityQuestionWindow(question);
            if (Application.Current?.MainWindow is { IsLoaded: true } owner) window.Owner = owner;
            return window.ShowDialog() == true ? window._password : null;
        }

        private void Confirm_Click(object sender, RoutedEventArgs e)
        {
            if (PasswordInput.Password.Length == 0) { Answer.Text = "Scrieți parola administratorului principal."; PasswordInput.Focus(); return; }
            _password = PasswordInput.Password;
            PasswordInput.Clear();
            DialogResult = true;
        }

        private void Refuse_Click(object sender, RoutedEventArgs e) => DialogResult = false;
    }
}
