using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using LogAnalyzer.Dfir.Auth;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.UI.Services;

namespace LogAnalyzer.UI.Views
{
    public enum SignInWindowMode { SignIn, FirstRun, Recovery, Unlock, Ended }

    /// <summary>
    /// Sign-in before the main window (decision 33): card + PIN by default; account + password only for the primary administrator. The same window
    /// creates the primary administrator on first run, sets a new password after the documented offline recovery, unlocks a locked session, and says that a
    /// session was ended by the administrator (nothing but closing the application is left then).
    /// </summary>
    public partial class SignInWindow : Window
    {
        private readonly SignInWindowMode _mode;
        private readonly AuthSession? _locked;
        private List<CardCertificate> _choices = [];

        private LogAnalyzer.Dfir.Profile.SignInNoticeChoice _notice = new("", LogAnalyzer.Dfir.Profile.SignInNoticeResolver.SourceDefault, null);

        public AuthSession? Session { get; private set; }

        /// <summary>Unlock re-authenticates an open session and does not ask again; every other mode needs the box ticked (the service refuses otherwise).</summary>
        public static bool SignInEnabled(SignInWindowMode mode, bool noticeAccepted) => mode == SignInWindowMode.Unlock || noticeAccepted;

        private bool NoticeAccepted => SignInEnabled(_mode, NoticeAck.IsChecked == true);

        private LogAnalyzer.Dfir.Auth.AuthService.NoticeAcceptance? Acceptance() =>
            _mode == SignInWindowMode.Unlock ? null : new(_notice.Text, _notice.Source);

        private void UpdateSignInButtons()
        {
            CardButton.IsEnabled = NoticeAccepted; PasswordButton.IsEnabled = NoticeAccepted;
            NoticeReason.Text = SignInHelp.NoticeReason(NoticeAccepted || _mode == SignInWindowMode.Ended);
            NoticeReason.Visibility = NoticeReason.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        }

        private void NoticeAck_Changed(object sender, RoutedEventArgs e) => UpdateSignInButtons();

        /// <summary>The most of the left column that the station's identity may take: under it the frame of the notice keeps its title and four lines of text on every screen.</summary>
        internal static double IdentityHeight(double column) => Math.Max(0, column - 110);

        public SignInWindow(SignInWindowMode mode, AuthSession? lockedSession = null)
        {
            InitializeComponent();
            Controls.TableWheel.Register();   // this window comes before the first table
            LeftColumn.SizeChanged += (_, e) => IdentityScroll.MaxHeight = IdentityHeight(e.NewSize.Height);
            _mode = mode; _locked = lockedSession;
            Closed += (_, _) => _answered = true;
            ShowIdentity();
            Configure();
            ShowStoreProtection();
            NoticeAck.Visibility = _mode is SignInWindowMode.Unlock or SignInWindowMode.Ended ? Visibility.Collapsed : Visibility.Visible;
            UpdateSignInButtons();
            Loaded += async (_, _) => await RefreshCardsAsync();
            // T9-17: what is typed right away at the locked screen goes into the password field
            ContentRendered += (_, _) => { if (_mode == SignInWindowMode.Unlock && PasswordPanel.Visibility == Visibility.Visible) { Activate(); PasswordBox.Focus(); } };
            // Enter in the password field signs in / unlocks (lab VM 2026-11-06: only the mouse could); while a new password is set, Enter first
            // moves to the confirmation and submits from there.
            PasswordBox.KeyDown += (_, e) => OnPasswordEnter(e, fromConfirm: false);
            ConfirmBox.KeyDown += (_, e) => OnPasswordEnter(e, fromConfirm: true);
        }

        /// <summary>What Enter does in a password field: true = submit, false = move on to the confirmation field.</summary>
        public static bool EnterSubmits(SignInWindowMode mode, bool fromConfirm) =>
            fromConfirm || mode is not (SignInWindowMode.FirstRun or SignInWindowMode.Recovery);

        private void OnPasswordEnter(System.Windows.Input.KeyEventArgs e, bool fromConfirm)
        {
            if (e.Key != System.Windows.Input.Key.Enter) return;
            e.Handled = true;
            if (!EnterSubmits(_mode, fromConfirm)) { ConfirmBox.Focus(); return; }
            if (PasswordButton.IsEnabled && PasswordButton.IsVisible) Password_Click(PasswordButton, new RoutedEventArgs());
        }

        public sealed record IdentityRow(string Label, string Value)
        {
            /// <summary>What a screen reader announces for the row (the list item's name): never the record's „IdentityRow { Label = … }” form.</summary>
            public override string ToString() => $"{Label}: {Value}";
        }

        /// <summary>
        /// Plan 2026-11-04 (R3): the left column says what the person signs in to before anything else. Only facts the application knows at this point:
        /// the licence was verified before this window opens (App startup order), the level comes from the procedure profile ("nedefinit" otherwise).
        /// </summary>
        internal static IReadOnlyList<IdentityRow> IdentityRows(string station, string stationLevelText, string version, string? signatureText = null)
        {
            List<IdentityRow> rows =
            [
                new("Stația", station),
                new("Nivelul stației", stationLevelText),
                new("Versiunea", version),
                new("Licența", "verificată la pornire"),
            ];
            // Only what the start-up self-check really established (ReleaseSignature.DisplayText); no result, no row.
            if (signatureText is not null) rows.Add(new("Semnătura programului", signatureText));
            return rows;
        }

        private void ShowIdentity()
        {
            var posture = LogAnalyzer.Core.Services.Edition.StationPostureContext.Current;
            ModuleText.Text = LogAnalyzer.Core.Services.Edition.ModuleCatalog.DisplayName(posture);
            ModulePurposeText.Text = LogAnalyzer.Core.Services.Edition.ModuleCatalog.Purpose(posture);
            // HG 585 ID-03: the officer's text from the profile, else the module default; shown as is and hashed as is when accepted.
            _notice = LogAnalyzer.Dfir.Profile.SignInNoticeResolver.Resolve(LogAnalyzer.Dfir.Profile.ProfileProvider.Shared,
                LogAnalyzer.Core.Services.Edition.ModuleCatalog.DefaultNotice(posture, LogAnalyzer.UI.Services.ReportMarking.Proposed.Length > 0));
            NoticeText.Text = _notice.Text;
            if (_notice.Remark is { } remark) { NoticeRemark.Text = remark; NoticeRemark.Visibility = Visibility.Visible; }
            string level = LogAnalyzer.Dfir.Profile.StationLevelRules.UndefinedText;
            try { level = LogAnalyzer.Dfir.Profile.StationLevelRules.Describe(LogAnalyzer.Dfir.Profile.ProfileProvider.Shared.Current?.StationLevel); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { }
            IdentityList.ItemsSource = IdentityRows(Environment.MachineName, level, LogAnalyzer.Dfir.Model.DfirInfo.ApplicationVersion,
                LogAnalyzer.Dfir.Integrity.ReleaseSignature.Current?.DisplayText);
        }

        private void Configure()
        {
            bool setup = _mode is SignInWindowMode.FirstRun or SignInWindowMode.Recovery;
            CardPanel.Visibility = setup ? Visibility.Collapsed : Visibility.Visible;
            PersonLabel.Visibility = PersonBox.Visibility = _mode == SignInWindowMode.FirstRun ? Visibility.Visible : Visibility.Collapsed;
            ConfirmLabel.Visibility = ConfirmBox.Visibility = setup ? Visibility.Visible : Visibility.Collapsed;
            AccountLabel.Visibility = AccountBox.Visibility = _mode is SignInWindowMode.SignIn or SignInWindowMode.FirstRun ? Visibility.Visible : Visibility.Collapsed;
            switch (_mode)
            {
                case SignInWindowMode.FirstRun:
                    TitleText.Text = "Prima pornire: administratorul principal";
                    IntroText.Text = "Nu există niciun cont. Creați administratorul principal cu cont și parolă (cel puțin 14 caractere, diferită de nume, nu o parolă obișnuită). " +
                                     "Parola rămâne valabilă și după ce înrolați un card; ceilalți utilizatori se creează apoi de către administrator și folosesc numai card și PIN.";
                    PasswordTitle.Text = "Creare administrator principal"; PasswordHint.Text = ""; PasswordButton.Content = "Creează administratorul principal";
                    break;
                case SignInWindowMode.Recovery:
                    TitleText.Text = "Recuperare parolă (procedura offline)";
                    IntroText.Text = "Fișierul parolei administratorului principal a fost șters offline (Ghidul de instalare și activare, secțiunea 11). Setați o parolă nouă; evenimentul este înregistrat în auditul autentificării.";
                    PasswordTitle.Text = "Parolă nouă pentru administratorul principal"; PasswordHint.Text = ""; PasswordButton.Content = "Setează parola";
                    break;
                case SignInWindowMode.Unlock:
                    TitleText.Text = "Sesiune blocată";
                    IntroText.Text = SessionTexts.LockedText(_locked?.LockReason);
                    if (_locked is not null) IntroText.Text = SessionTexts.LockedHeading(_locked.Account, _locked.Person, DateTimeOffset.UtcNow) + " " + IntroText.Text;
                    if (_locked?.Mode == SignInMode.Card) PasswordPanel.Visibility = Visibility.Collapsed;
                    else { CardPanel.Visibility = Visibility.Collapsed; AccountLabel.Visibility = AccountBox.Visibility = Visibility.Collapsed; PasswordTitle.Text = "Parola administratorului principal"; PasswordHint.Text = ""; PasswordButton.Content = "Deblochează"; PasswordButton.SetResourceReference(StyleProperty, "AccentButtonStyle"); }
                    ExitButton.Content = "Încheie și închide aplicația";
                    break;
                case SignInWindowMode.Ended:
                    TitleText.Text = "Sesiunea s-a încheiat";
                    IntroText.Text = SessionTexts.EndedText(_locked?.LockReason);
                    CardPanel.Visibility = PasswordPanel.Visibility = Visibility.Collapsed;
                    ExitButton.Content = "Închide aplicația";
                    break;
                default:
                    TitleText.Text = "Autentificare";
                    PasswordHint.Text += " " + SignInHelp.ForgottenPassword;
                    IntroText.Text = "Aplicația cere autentificare înaintea oricărei lucrări. Utilizatorii folosesc cardul și PIN-ul; administratorul principal poate folosi și contul cu parola.";
                    break;
            }
        }

        /// <summary>Security audit #4: "magazia de conturi neprotejată" is shown before anyone signs in; only an administrator may continue, after ticking the box.</summary>
        private void ShowStoreProtection()
        {
            if (_mode is SignInWindowMode.Unlock or SignInWindowMode.Ended) return;
            try
            {
                var warnings = StartWarnings(AuthApp.Service);
                if (warnings.Count > 0)
                {
                    SealText.Text = string.Join(Environment.NewLine, warnings.Select(UiSentence.Start));
                    SealText.Visibility = Visibility.Visible;
                }
            }
            catch (InvalidOperationException) { /* service not initialised: the store check below reports it */ }
            StoreAclResult store;
            try { store = AuthApp.Service.StoreProtection; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { store = new StoreAclResult(false, [ErrorText.Of(ex).TrimEnd('.')]); }
            if (store.Protected) return;
            StorePanel.Visibility = Visibility.Visible;
            StoreText.Text = UiSentence.Start(store.Message);
        }

        /// <summary>What this start found about the accounts and their audit. An earlier use of the station comes first: a window that says „Prima pornire” must not be the only one to speak.</summary>
        internal static IReadOnlyList<string> StartWarnings(AuthService service)
        {
            var warnings = new List<string>();
            if (service.EarlierUseNotice is { } earlier) warnings.Add(earlier);
            if (service.SealNotRecorded is not null) warnings.Add(AuthService.SealNotRecordedMessage);
            if (service.WitnessMovedAside is not null) warnings.Add(AuthService.WitnessMovedMessage);
            return warnings;
        }

        private bool Acknowledged => StorePanel.Visibility == Visibility.Visible && StoreAck.IsChecked == true;

        private static string Describe(CardCertificate c) => $"{c.Certificate.GetNameInfo(System.Security.Cryptography.X509Certificates.X509NameType.SimpleName, false)}  |  {c.Reader}  |  seria {c.SerialHex}";

        private async Task RefreshCardsAsync()
        {
            if (CardPanel.Visibility != Visibility.Visible) return;
            try
            {
                _choices = (await Task.Run(() => AuthApp.Cards.Enumerate())).ToList();
                CardList.ItemsSource = _choices.Count == 0
                    ? new[] { "Niciun card cu certificat găsit. Introduceți cardul în slotul tastaturii (un badge RFID doar cu UID nu este acceptat)." }
                    : _choices.Select(Describe).ToArray();
            }
            catch (CardException ex) { StatusText.Text = UiSentence.Start(ex.Message); }
        }

        private async void Refresh_Click(object sender, RoutedEventArgs e) => await RefreshCardsAsync();

        private async void Card_Click(object sender, RoutedEventArgs e)
        {
            StatusText.Text = "";
            CardButton.IsEnabled = false;
            try
            {
                string? thumb = CardList.SelectedIndex >= 0 && CardList.SelectedIndex < _choices.Count ? _choices[CardList.SelectedIndex].Sha256Thumbprint : null;
                if (_mode == SignInWindowMode.Unlock)
                {
                    var u = await Task.Run(() => AuthApp.Service.Unlock(_locked!, AuthApp.Cards));
                    if (u.Ok) { CloseWith(true); return; }
                    StatusText.Text = UiSentence.Start(u.Message);
                    return;
                }
                var ack = Acknowledged;
                var acceptance = Acceptance();
                var r = await Task.Run(() => AuthApp.Service.SignInWithCard(AuthApp.Cards, thumb, ack, acceptance));
                if (r.Reason == "choose_card" && r.Choices is { Count: > 0 } ch)
                {
                    _choices = ch.ToList();
                    CardList.ItemsSource = _choices.Select(Describe).ToArray();
                    StatusText.Text = "Sunt mai multe carduri înrolate: alegeți unul din listă și apăsați din nou.";
                    return;
                }
                Finish(r);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { StatusText.Text = StoreUnwritable(ex); }
            finally { CardButton.IsEnabled = NoticeAccepted; }
        }

        private async void Password_Click(object sender, RoutedEventArgs e)
        {
            StatusText.Text = "";
            PasswordButton.IsEnabled = false;
            try
            {
                var pw = PasswordBox.Password;
                // Controls belong to the window's thread: read them here, never inside Task.Run (the background thread would throw).
                var accountText = AccountBox.Text;
                var personText = PersonBox.Text;
                var ack = Acknowledged;
                var acceptance = Acceptance();
                switch (_mode)
                {
                    case SignInWindowMode.FirstRun:
                    case SignInWindowMode.Recovery:
                    {
                        if (pw != ConfirmBox.Password) { StatusText.Text = "Parolele nu coincid."; return; }
                        var r = _mode == SignInWindowMode.FirstRun
                            ? await Task.Run(() => AuthApp.Service.CreatePrimaryAdmin(accountText, personText, pw))
                            : await Task.Run(() => AuthApp.Service.RecoverPrimaryPassword(pw));
                        if (!r.Ok) { StatusText.Text = UiSentence.Start(r.Message); return; }
                        var account = _mode == SignInWindowMode.FirstRun ? accountText : AuthApp.Service.PrimaryAdmin!.Account;
                        Finish(await Task.Run(() => AuthApp.Service.SignInWithPassword(account, pw, ack, acceptance)));
                        break;
                    }
                    case SignInWindowMode.Unlock:
                    {
                        var u = await Task.Run(() => AuthApp.Service.Unlock(_locked!, null, pw));
                        if (u.Ok) CloseWith(true); else StatusText.Text = UiSentence.Start(u.Message);
                        break;
                    }
                    default:
                        Finish(await Task.Run(() => AuthApp.Service.SignInWithPassword(accountText, pw, ack, acceptance)));
                        break;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { StatusText.Text = StoreUnwritable(ex); }
            finally
            {
                PasswordBox.Clear(); ConfirmBox.Clear(); PasswordButton.IsEnabled = NoticeAccepted;
                if (!_answered) PasswordBox.Focus();   // T10-30: refused, so the password is typed again
            }
        }

        /// <summary>The auth store or its audit cannot be written: nobody is signed in (fail closed) and the cause is shown instead of crashing.</summary>
        private static string StoreUnwritable(Exception ex) =>
            "Autentificarea nu poate fi înregistrată: folderul de autentificare nu poate fi scris (" + ErrorText.Of(ex).TrimEnd('.') + "). " +
            "Nimeni nu a fost autentificat. Porniți LogAnalyzer dintr-un cont de administrator Windows (Ghidul de instalare și activare, secțiunea 11).";

        private void Finish(SignInResult r)
        {
            if (!r.Ok) { StatusText.Text = UiSentence.Start(r.Message); return; }
            if (_answered) return;                               // „Închide” was pressed while the card or the password was being checked
            if (r.AllWarnings.Count > 0) Warn(string.Join("\n\n", r.AllWarnings), "Avertismente autentificare");
            Session = r.Session;
            CloseWith(true);
        }

        /// <summary>As in the activation window (T6-10): the message belongs to this window and nothing here can be pressed until it is answered.</summary>
        private void Warn(string text, string title)
        {
            var page = (UIElement)Content;
            page.IsEnabled = false;
            try { MessageBox.Show(this, text, title, MessageBoxButton.OK, MessageBoxImage.Warning); }
            finally { page.IsEnabled = true; }
        }

        // The window has given its answer, or is gone: WPF refuses a second DialogResult with an exception.
        private bool _answered;

        private void CloseWith(bool result)
        {
            if (_answered) return;
            _answered = true;
            DialogResult = result;
        }

        private void Exit_Click(object sender, RoutedEventArgs e) => CloseWith(false);
    }
}
