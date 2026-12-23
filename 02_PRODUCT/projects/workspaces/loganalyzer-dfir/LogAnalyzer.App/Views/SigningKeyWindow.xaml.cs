using System.Windows;
using LogAnalyzer.Dfir.Auth;
using LogAnalyzer.UI.ViewModels;

namespace LogAnalyzer.UI.Views
{
    /// <summary>
    /// „Creează cheia de semnare…”: the folder offered or another one, and the password, typed twice. What is done with them is in <see cref="SettingsViewModel.MakeSigningKeyAsync"/>. The password is
    /// read from its two fields when „Creează cheia” is pressed, is given over once and is held by no property; the fields are emptied after every attempt.
    /// </summary>
    public partial class SigningKeyWindow : Window
    {
        private readonly SettingsViewModel _page;
        private readonly string _offered;
        private bool _working;

        private SigningKeyWindow(SettingsViewModel page)
        {
            InitializeComponent();
            _page = page;
            _offered = page.OfferedKeyFolder();
            FolderText.Text = _offered.Length > 0 ? _offered : "Nu s-a găsit un folder al dumneavoastră potrivit: îl alegeți după ce apăsați „Creează cheia”.";
            ElsewhereBox.Visibility = _offered.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            KeyInUse.Text = page.KeyInUseNote();
            KeyInUse.Visibility = KeyInUse.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            PasswordLabel.Text = $"Parola cheii (cel puțin {PasswordRules.MinLength} caractere)";
            Closing += (_, e) => e.Cancel = _working;   // the files are being written: the window closes when it knows what became of them
            Loaded += (_, _) => PasswordInput.Focus();
        }

        /// <summary>Shows the window over the main one; the page says what was made.</summary>
        public static void Ask(SettingsViewModel page) => new SigningKeyWindow(page) { Owner = Application.Current?.MainWindow }.ShowDialog();

        private async void Create_Click(object sender, RoutedEventArgs e)
        {
            if (_working) return;
            Working(true);
            Answer.Text = "Se creează cheia…";
            string? refused;
            var folder = _offered.Length > 0 && ElsewhereBox.IsChecked != true ? _offered : null;   // null = it is chosen now
            try { refused = await _page.MakeSigningKeyAsync(folder, PasswordInput.Password, RepeatInput.Password); }
            finally { PasswordInput.Clear(); RepeatInput.Clear(); Working(false); }
            if (refused is null) { DialogResult = true; return; }
            Answer.Text = refused;
            PasswordInput.Focus();
        }

        private void Working(bool now)
        {
            _working = now;
            CreateButton.IsEnabled = CancelButton.IsEnabled = !now;
        }

        private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
    }
}
