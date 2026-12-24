using System;
using System.Security.Cryptography;
using System.Threading.Tasks;
using System.Windows;
using LogAnalyzer.Dfir.Reporting;
using LogAnalyzer.UI.Services;

namespace LogAnalyzer.UI.Views
{
    /// <summary>
    /// Asks for the password of the signature key each time a report is signed, and gives back the opened key: the password itself stays in this window and is held by no property.
    /// Set as <see cref="ReportSignature.AskToOpen"/>, so every page that signs asks in the same way.
    /// </summary>
    public partial class SigningPasswordWindow : Window
    {
        private readonly string _keyText;
        private ECDsa? _key;
        private bool _working;

        private SigningPasswordWindow(string keyText, string fileToSign)
        {
            InitializeComponent();
            _keyText = keyText;
            Question.Text = fileToSign.Length > 0 ? $"Semnați „{fileToSign}”?" : "Semnați fișierul pe care tocmai l-ați cerut?";
            Closing += (_, e) => e.Cancel = _working;
            Loaded += (_, _) => PasswordInput.Focus();
        }

        /// <summary>The opened key; null = the person chose not to sign, or there is nobody to ask (nobody signed in, the session locked, no main window).</summary>
        public static ECDsa? Ask(string keyText, string fileToSign)
        {
            if (!OperatingSystem.IsWindows() || AuthApp.Session is not { Locked: false, Ended: false } || Application.Current is not { } app) return null;
            ECDsa? Show()
            {
                if (app.MainWindow is not { IsLoaded: true } owner) return null;
                var window = new SigningPasswordWindow(keyText, fileToSign) { Owner = owner };
                return window.ShowDialog() == true ? window._key : null;
            }
            return app.Dispatcher.CheckAccess() ? Show() : app.Dispatcher.Invoke(Show);
        }

        private async void Sign_Click(object sender, RoutedEventArgs e)
        {
            if (_working) return;
            var password = PasswordInput.Password;
            if (password.Length == 0) { Answer.Text = "Scrieți parola cheii."; return; }
            Working(true);
            Answer.Text = "Se deschide cheia…";
            try { _key = await Task.Run(() => ReportSignature.LoadPrivateKey(_keyText, password)); }
            catch (Exception ex) when (ex is CryptographicException or FormatException or ArgumentException)
            {
                Answer.Text = "Cheia nu s-a deschis: parola nu este cea bună sau fișierul cheii este deteriorat. Scrieți din nou parola.";
            }
            finally { PasswordInput.Clear(); Working(false); }
            if (_key is not null) DialogResult = true; else PasswordInput.Focus();
        }

        private void Working(bool now)
        {
            _working = now;
            SignButton.IsEnabled = CancelButton.IsEnabled = !now;
        }

        private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
    }
}
