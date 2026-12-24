using System;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LogAnalyzer.Dfir.Auth;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.UI.Services;
using Microsoft.Win32;

namespace LogAnalyzer.UI.ViewModels
{
    public sealed record AccountRow(string Account, string Person, string Role, string State, int Cards, string Mode);
    public sealed record CardRow(string Thumbprint, string ShortThumbprint, string Subject, string Serial, string Issuer, string State, string EnrolledBy);
    public sealed record DetectedCardRow(CardCertificate Card, string Subject, string Reader, string Serial);

    /// <summary>
    /// "Autentificare și conturi" (decision 33): the signed-in user, own card enrolment, and - for the global administrator - users and their cards,
    /// the trust store (CA certificates), CRLs and the authentication parameters. Every action goes through <see cref="AuthService"/>, which checks the
    /// role itself and writes the hash-chained auth audit; hiding a button here is convenience, not the gate.
    /// </summary>
    public sealed partial class AuthViewModel : ObservableObject
    {
        public AuthViewModel()
        {
            AuthApp.SessionChanged += () => System.Windows.Application.Current?.Dispatcher.Invoke(Refresh);
            Refresh();
        }

        public ObservableCollection<AccountRow> Accounts { get; } = new();
        public ObservableCollection<CardRow> Cards { get; } = new();
        public ObservableCollection<DetectedCardRow> Detected { get; } = new();
        public ObservableCollection<string> TrustAnchors { get; } = new();
        public ObservableCollection<string> Crls { get; } = new();

        [ObservableProperty] private string _currentUser = "";
        [ObservableProperty] private bool _isAdministrator;
        [ObservableProperty] private bool _isPrimaryAdmin;
        /// <summary>The answer of the last button pressed. The page shows it beside that button, through one of the properties below.</summary>
        [ObservableProperty] private string _status = "";

        // The page is longer than the screen: an answer under its title was not seen from the button that asked for it (T6-19).
        private enum Place { None, OwnCards, Password, Accounts, PersonName, Card, NewAccount, Trust, Audit }
        private Place _answeredAt;

        public string OwnCardsAnswer => AnswerAt(Place.OwnCards);
        public string PasswordAnswer => AnswerAt(Place.Password);
        public string AccountsAnswer => AnswerAt(Place.Accounts);
        public string PersonNameAnswer => AnswerAt(Place.PersonName);
        public string CardAnswer => AnswerAt(Place.Card);
        public string NewAccountAnswer => AnswerAt(Place.NewAccount);
        public string TrustAnswer => AnswerAt(Place.Trust);
        public string AuditAnswer => AnswerAt(Place.Audit);
        private static readonly string[] Answers = [nameof(OwnCardsAnswer), nameof(PasswordAnswer), nameof(AccountsAnswer), nameof(PersonNameAnswer), nameof(CardAnswer),
            nameof(NewAccountAnswer), nameof(TrustAnswer), nameof(AuditAnswer)];

        private string AnswerAt(Place place) => _answeredAt == place ? Status : "";

        /// <summary>The answer of a button, beside it; the answer of the button pressed before goes away.</summary>
        private void Say(Place place, string answer)
        {
            _answeredAt = place;
            Status = answer;
            foreach (var name in Answers) OnPropertyChanged(name);
        }

        // Offline update of the detection lists (signed data pack brought on a registered medium); administrator only.
        public string DataPackLine => "Liste de detecție folosite: " + LogAnalyzer.Dfir.Analysis.ShippedData.Description +
                                      (LogAnalyzer.Dfir.Analysis.ShippedData.Problem is { Length: > 0 } p ? " — " + p : "") + ".";
        [ObservableProperty] private string _dataPackStatus = "";

        [RelayCommand]
        private void ImportDataPack()
        {
            if (!LogAnalyzer.Core.Services.LicenseGate.RequireWritable(out var licenseRefusal)) { DataPackStatus = licenseRefusal; return; }
            if (!LogAnalyzer.Dfir.Auth.OperatorIdentity.MayEditAdministration) { DataPackStatus = LogAnalyzer.Dfir.Auth.OperatorIdentity.AdministratorOnlyMessage + "."; return; }
            var dlg = new Microsoft.Win32.OpenFileDialog { Title = "Pachetul de date semnat (.zip)", Filter = "Pachet de date (*.zip)|*.zip" };
            if (dlg.ShowDialog() != true) return;
            var r = LogAnalyzer.Dfir.Analysis.DataPack.Import(dlg.FileName);
            DataPackStatus = r.Message;
            if (r.Ok && Services.AuthApp.Session is { } session) Services.AuthApp.Service.AuditSessionContext(session, $"datapack.import {r.Manifest!.PackId} v{r.Manifest.Version}");
        }
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(HasSelectedAccount))]
        [NotifyPropertyChangedFor(nameof(SelectedAccountLine))]
        private AccountRow? _selectedAccount;
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(HasSelectedCard))]
        private CardRow? _selectedCard;
        [ObservableProperty] private DetectedCardRow? _selectedDetected;
        [ObservableProperty] private string _newAccount = "";
        [ObservableProperty] private string _newPerson = "";
        [ObservableProperty] private bool _newIsAdministrator;
        // The parameters of the authentication, shown and changed on „Setări” („Securitate”). The two numbers are kept as typed and are checked when they are saved.
        [ObservableProperty] private bool _missingCrlRefuse;
        [ObservableProperty] private string _idleLockMinutes = "";
        [ObservableProperty] private string _lockoutThreshold = "";
        /// <summary>The answer of „Salvează parametrii”.</summary>
        [ObservableProperty] private string _policyStatus = "";
        [ObservableProperty] private string _auditSummary = "";
        [ObservableProperty] private string _registerGap = "";
        /// <summary>Accounts made before the name of the person was asked for.</summary>
        [ObservableProperty] private string _personGap = "";

        public string AuthDirectory => AuthApp.Service.Dir;

        /// <summary>The buttons under the table work on the chosen row; without one they are off.</summary>
        public bool HasSelectedAccount => SelectedAccount is not null;
        public bool HasSelectedCard => SelectedCard is not null;
        /// <summary>The account the buttons work on, by its name: the colour of a row is not enough to know whose access is taken away.</summary>
        public string SelectedAccountLine => SelectedAccount is { } a ? $"Contul ales: {Named(a)}, {a.Role}, {a.State}." : "Niciun cont ales: alegeți întâi un rând din tabel.";

        private static string Named(AccountRow a) => string.IsNullOrWhiteSpace(a.Person) ? a.Account : $"{a.Account} ({a.Person})";

        /// <summary>A question with „Da” and „Nu”, where Enter means „Nu”. A message box in the application, an answer in a test.</summary>
        internal Func<string, string, bool> Ask { get; set; } = (question, title) =>
            System.Windows.MessageBox.Show(question, title, System.Windows.MessageBoxButton.YesNo, System.Windows.MessageBoxImage.Question, System.Windows.MessageBoxResult.No) == System.Windows.MessageBoxResult.Yes;

        /// <summary>Asks about a change of the chosen account. What the service refuses anyway is not asked about: its answer comes at once.</summary>
        private bool Agreed(AccountRow a, string question) =>
            AuthApp.Service.Find(a.Account) is not { IsPrimaryAdmin: false } || !AuthApp.Service.CheckAccounts().MayAdminister || Ask(question, "Conturi");

        partial void OnSelectedAccountChanged(AccountRow? value) => LoadCards();

        private AuthSession? Session => AuthApp.Session;

        private void Refresh()
        {
            var s = Session;
            CurrentUser = s is null ? "(nicio sesiune)" : $"{s.Account} - {(s.Role == AuthRole.Administrator ? "administrator global" : "operator")}{(s.IsPrimaryAdmin ? " (principal)" : "")} - " +
                          (s.Mode == SignInMode.Card ? $"card {s.CardThumbprint?[..Math.Min(12, s.CardThumbprint.Length)]} în {s.CardReader}" : "cont + parolă") + $" - din {LogAnalyzer.Dfir.Language.StationClock.Romanian(s.SignedInUtc, "HH:mm:ss")}, ora României";
            IsAdministrator = s?.IsAdministrator == true;
            IsPrimaryAdmin = s?.IsPrimaryAdmin == true;
            var svc = AuthApp.Service;
            var chosen = SelectedAccount?.Account;                  // the table forgets its row when it is filled again
            var accounts = svc.Accounts();
            Accounts.Clear();
            foreach (var a in accounts)
                Accounts.Add(new AccountRow(a.Account, a.Person, a.Role == AuthRole.Administrator ? "administrator" : "operator", a.Disabled ? "dezactivat" : "activ", a.Cards.Count,
                    a.IsPrimaryAdmin ? "card sau cont + parolă (principal)" : "numai card + PIN"));
            SelectedAccount = Accounts.FirstOrDefault(r => r.Account == chosen);
            LoadCards();
            var unnamed = accounts.Where(a => string.IsNullOrWhiteSpace(a.Person)).Select(a => a.Account).ToList();
            PersonGap = unnamed.Count == 0 ? "" : "Conturi fără numele persoanei: " + string.Join(", ", unnamed) + ". Alegeți contul din tabel și scrieți numele în „Numele corect al persoanei din contul ales”.";
            TrustAnchors.Clear();
            foreach (var c in svc.Trust.LoadAnchors()) TrustAnchors.Add($"{c.Subject}  (valabil până la {c.NotAfter:yyyy-MM-dd}, SHA-256 {Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(c.RawData))[..16]})");
            Crls.Clear();
            foreach (var c in svc.Trust.LoadCrls()) Crls.Add($"thisUpdate {c.ThisUpdate:yyyy-MM-dd HH:mm}Z, nextUpdate {(c.NextUpdate is { } n ? n.ToString("yyyy-MM-dd HH:mm") + "Z" : "-")}, {RoText.Count(c.RevokedSerials.Count, "certificat revocat", "certificate revocate")}");
            ReadPolicy();
            ShowIntegrity(svc.CheckAccounts());
            ReadRegisterGap();
        }

        /// <summary>The users register of this station; another file in a test.</summary>
        internal Func<Dfir.Registers.RegisterImportResult<Dfir.Registers.UsersRegister>> LoadUsers { get; set; } = () => Dfir.Registers.RegisterStore.Load<Dfir.Registers.UsersRegister>();

        /// <summary>Also called each time the page is opened: the users register is filled in on its own page, and a line read earlier went on asking for a row that was already there (T6-15).</summary>
        public void ReadRegisterGap()
        {
            var svc = AuthApp.Service;
            var register = LoadUsers();
            var missing = register.Register is { } users ? svc.AccountsMissingFromRegister(users).ToList() : svc.Accounts().Select(a => a.Account).ToList();
            RegisterGap = register is { Register: null, HasErrors: true } ? "Nu se poate spune ce conturi nu au rând în Registrul utilizatori: " + register.Issues[0].Message.TrimEnd('.') + "."
                : missing.Count == 0 ? "" : "Conturi fără rând în Registrul utilizatori (abilitările se introduc acolo): " + string.Join(", ", missing);
        }

        private void LoadCards()
        {
            var chosen = SelectedCard?.Thumbprint;
            Cards.Clear();
            SelectedCard = null;
            if (SelectedAccount is null) return;
            var acc = AuthApp.Service.Find(SelectedAccount.Account);
            if (acc is null) return;
            foreach (var c in acc.Cards)
                Cards.Add(new CardRow(c.Sha256Thumbprint, c.Sha256Thumbprint[..Math.Min(16, c.Sha256Thumbprint.Length)], c.Subject, c.Serial, c.Issuer, c.Disabled ? "dezactivat" : "activ", c.EnrolledBy));
            SelectedCard = Cards.FirstOrDefault(c => c.Thumbprint == chosen);
        }

        private bool Report(Place place, AuthResult r, string ok)
        {
            Say(place, r.Ok ? ok + (string.IsNullOrEmpty(r.Message) ? "" : " " + r.Message) : "Refuzat: " + r.Message);
            Refresh();
            if (!IsAdministrator && place != Place.Password) Say(Place.OwnCards, Status);   // who took his own administrator role away no longer sees the accounts: the answer stays on the page
            AuthApp.NotifyIfChanged();                              // an administrator can change his own role: the other open pages follow
            return r.Ok;
        }

        [RelayCommand]
        private async Task DetectCardsAsync()
        {
            try
            {
                var found = await Task.Run(() => AuthApp.Cards.Enumerate());
                Detected.Clear();
                foreach (var c in found) Detected.Add(new DetectedCardRow(c, c.Certificate.Subject, c.Reader, c.SerialHex));
                Say(Place.OwnCards, found.Count == 0 ? "Niciun card cu certificat și cheie privată în cititor (un badge RFID doar cu UID nu este acceptat)." : $"Pe card: {RoText.Count(found.Count, "certificat", "certificate")}.");
            }
            catch (CardException ex) { Say(Place.OwnCards, LogAnalyzer.UI.Views.UiSentence.Start(ErrorText.Of(ex))); }
        }

        /// <summary>Enrols the selected detected card for the signed-in user (a replacement or an additional card). The card signs a challenge (PIN prompt).</summary>
        [RelayCommand]
        private async Task EnrollForMeAsync()
        {
            if (!LogAnalyzer.Core.Services.LicenseGate.RequireWritable(out var licenseRefusal)) { Say(Place.OwnCards, licenseRefusal); return; }
            if (Session is not { } s || SelectedDetected is not { } d) { Say(Place.OwnCards, "Alegeți un card detectat."); return; }
            Say(Place.OwnCards, "Introduceți PIN-ul în fereastra Windows / SafeNet…");
            Report(Place.OwnCards, await Task.Run(() => AuthApp.Service.EnrollCard(s, s.Account, d.Card, AuthApp.Cards)), "Card înrolat pentru contul dumneavoastră.");
        }

        [RelayCommand]
        private async Task EnrollForSelectedAsync()
        {
            if (!LogAnalyzer.Core.Services.LicenseGate.RequireWritable(out var licenseRefusal)) { Say(Place.Accounts, licenseRefusal); return; }
            if (Session is not { } s || SelectedAccount is not { } a || SelectedDetected is not { } d) { Say(Place.Accounts, "Alegeți un cont și un card detectat."); return; }
            Say(Place.Accounts, "Utilizatorul introduce PIN-ul în fereastra Windows / SafeNet…");
            Report(Place.Accounts, await Task.Run(() => AuthApp.Service.EnrollCard(s, a.Account, d.Card, AuthApp.Cards)), $"Card înrolat pentru {a.Account}.");
        }

        [RelayCommand]
        private void CreateAccount()
        {
            if (!LogAnalyzer.Core.Services.LicenseGate.RequireWritable(out var licenseRefusal)) { Say(Place.NewAccount, licenseRefusal); return; }
            if (Session is not { } s) return;
            if (Report(Place.NewAccount, AuthApp.Service.CreateAccount(s, NewAccount, NewPerson, NewIsAdministrator ? AuthRole.Administrator : AuthRole.Operator), $"Cont creat: {NewAccount} (numai card + PIN). Pasul următor: puneți cardul persoanei în cititor, apăsați „Detectează cardul”, alegeți cardul și contul în tabele, apoi „Înregistrează cardul ales (secțiunea de sus) pentru persoana selectată”; PIN-ul îl introduce persoana. Până atunci nu se poate autentifica."))
            { NewAccount = ""; NewPerson = ""; NewIsAdministrator = false; }
        }

        [RelayCommand]
        private void ToggleRole()
        {
            if (!LogAnalyzer.Core.Services.LicenseGate.RequireWritable(out var licenseRefusal)) { Say(Place.Accounts, licenseRefusal); return; }
            if (Session is not { } s || SelectedAccount is not { } a) { Say(Place.Accounts, "Alegeți întâi contul din tabel."); return; }
            bool lower = a.Role == "administrator";
            if (!Agreed(a, lower ? $"Schimbați rolul contului {Named(a)} din administrator global în operator?\n\nNu va mai putea schimba conturile, registrele și setările."
                    : $"Schimbați rolul contului {Named(a)} din operator în administrator global?\n\nVa putea schimba conturile, registrele și setările.")) return;
            Report(Place.Accounts, AuthApp.Service.SetRole(s, a.Account, lower ? AuthRole.Operator : AuthRole.Administrator), $"Contul {a.Account} are acum rolul de {(lower ? "operator" : "administrator global")}.");
        }

        [ObservableProperty] private string _correctedPerson = "";

        /// <summary>A misspelt name is corrected by the administrator; the account name stays.</summary>
        [RelayCommand]
        private void CorrectPerson()
        {
            if (!LogAnalyzer.Core.Services.LicenseGate.RequireWritable(out var licenseRefusal)) { Say(Place.PersonName, licenseRefusal); return; }
            if (Session is not { } s || SelectedAccount is not { } a) { Say(Place.PersonName, "Alegeți întâi contul din tabel."); return; }
            if (Report(Place.PersonName, AuthApp.Service.SetPerson(s, a.Account, CorrectedPerson), $"Numele persoanei pentru contul {a.Account} a fost corectat. O sesiune deja deschisă îl folosește de la următoarea autentificare.")) CorrectedPerson = "";
        }

        /// <summary>Taking an access away is a protective action: an expired licence never stops it. Giving it back is a write like any other.</summary>
        [RelayCommand]
        private void ToggleAccountDisabled()
        {
            if (Session is not { } s || SelectedAccount is not { } a) { Say(Place.Accounts, "Alegeți întâi contul din tabel."); return; }
            bool disable = a.State == "activ";
            if (!disable && !LogAnalyzer.Core.Services.LicenseGate.RequireWritable(out var licenseRefusal)) { Say(Place.Accounts, licenseRefusal); return; }
            if (!Agreed(a, disable ? $"Dezactivați contul {Named(a)}?\n\nPersoana nu se mai poate autentifica, iar dacă lucrează acum în aplicație, sesiunea i se încheie."
                    : $"Reactivați contul {Named(a)}?\n\nPersoana se va putea autentifica din nou, cu rolul de {a.Role}.")) return;
            Report(Place.Accounts, AuthApp.Service.SetAccountDisabled(s, a.Account, disable), $"Contul {a.Account} a fost {(disable ? "dezactivat" : "reactivat")}.");
        }

        /// <summary>As <see cref="ToggleAccountDisabled"/>: a lost card is disabled whatever the state of the licence.</summary>
        [RelayCommand]
        private void ToggleCardDisabled()
        {
            if (Session is not { } s || SelectedAccount is not { } a || SelectedCard is not { } c) { Say(Place.Card, "Alegeți întâi contul și cardul din tabele."); return; }
            bool disable = c.State == "activ";
            if (!disable && !LogAnalyzer.Core.Services.LicenseGate.RequireWritable(out var licenseRefusal)) { Say(Place.Card, licenseRefusal); return; }
            Report(Place.Card, AuthApp.Service.SetCardDisabled(s, a.Account, c.Thumbprint, disable), $"Cardul {c.ShortThumbprint} al contului {a.Account} a fost {(disable ? "dezactivat" : "reactivat")}.");
        }

        [RelayCommand]
        private void ImportCa()
        {
            if (!LogAnalyzer.Core.Services.LicenseGate.RequireWritable(out var licenseRefusal)) { Say(Place.Trust, licenseRefusal); return; }
            if (Session is not { } s) return;
            var dlg = new OpenFileDialog { Title = "Certificat CA al organizației (DER sau PEM)", Filter = "Certificate (*.cer;*.crt;*.pem;*.der)|*.cer;*.crt;*.pem;*.der|Toate fișierele|*.*" };
            if (dlg.ShowDialog() == true) Report(Place.Trust, AuthApp.Service.ImportTrustCertificate(s, File.ReadAllBytes(dlg.FileName), dlg.FileName), "Certificat CA importat.");
        }

        /// <summary>No licence gate: a revocation list only takes accesses away, and with "refuse on missing CRL" a stale one would lock everybody out.</summary>
        [RelayCommand]
        private void ImportCrl()
        {
            if (Session is not { } s) return;
            var dlg = new OpenFileDialog { Title = "Listă de revocare (CRL, DER sau PEM) obținută offline", Filter = "CRL (*.crl;*.pem)|*.crl;*.pem|Toate fișierele|*.*" };
            if (dlg.ShowDialog() == true) Report(Place.Trust, AuthApp.Service.ImportCrl(s, File.ReadAllBytes(dlg.FileName), dlg.FileName), "CRL importat.");
        }

        /// <summary>The limits the service applies, read from it: what the page says about them stays true.</summary>
        private static readonly AuthPolicy Least = new AuthPolicy { IdleLockMinutes = int.MinValue, LockoutThreshold = int.MinValue }.Normalised(),
            Most = new AuthPolicy { IdleLockMinutes = int.MaxValue, LockoutThreshold = int.MaxValue }.Normalised();
        public string IdleLockLimits => $"între {Least.IdleLockMinutes} și {Most.IdleLockMinutes}";
        public string LockoutLimits => $"între {Least.LockoutThreshold} și {Most.LockoutThreshold}";

        /// <summary>Called each time „Setări” is opened: the values that apply now, without what was typed and not saved and without the answer of an earlier click.</summary>
        public void ReloadPolicy()
        {
            ReadPolicy();
            PolicyStatus = ""; DataPackStatus = "";
        }

        private void ReadPolicy()
        {
            var p = AuthApp.Service.Policy;
            MissingCrlRefuse = p.MissingCrl == MissingCrlPolicy.Refuse;
            IdleLockMinutes = p.IdleLockMinutes.ToString(CultureInfo.InvariantCulture);
            LockoutThreshold = p.LockoutThreshold.ToString(CultureInfo.InvariantCulture);
        }

        [RelayCommand]
        private void SavePolicy()
        {
            if (!LogAnalyzer.Core.Services.LicenseGate.RequireWritable(out var licenseRefusal)) { PolicyStatus = licenseRefusal; return; }
            if (Session is not { } s) { PolicyStatus = "Refuzat: nu există o sesiune autentificată."; return; }
            // a number out of the limits is refused, not changed in silence into the nearest one that is allowed
            if (!Whole(IdleLockMinutes, Least.IdleLockMinutes, Most.IdleLockMinutes, out var idle))
            { PolicyStatus = $"Nu s-a salvat nimic: minutele până la blocare sunt un număr întreg {IdleLockLimits}."; return; }
            if (!Whole(LockoutThreshold, Least.LockoutThreshold, Most.LockoutThreshold, out var attempts))
            { PolicyStatus = $"Nu s-a salvat nimic: încercările greșite sunt un număr întreg {LockoutLimits}."; return; }
            try
            {
                var r = AuthApp.Service.SetPolicy(s, new AuthPolicy
                {
                    MissingCrl = MissingCrlRefuse ? MissingCrlPolicy.Refuse : MissingCrlPolicy.Warn, IdleLockMinutes = idle, LockoutThreshold = attempts,
                });
                PolicyStatus = r.Ok ? "Parametrii au fost salvați; schimbarea este în jurnalul de audit." : "Refuzat: " + r.Message;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { PolicyStatus = "Salvarea nu s-a încheiat: " + ErrorText.Of(ex) + " Pe pagină sunt valorile care se aplică acum."; }
            ReadPolicy();
        }

        private static bool Whole(string text, int least, int most, out int value) =>
            int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out value) && value >= least && value <= most;

        /// <summary>Called by the view with the three password boxes (primary administrator only).</summary>
        public void ChangePassword(string current, string next, string confirm)
        {
            if (Session is not { } s) return;
            if (next != confirm) { Say(Place.Password, "Parolele noi nu coincid."); return; }
            Report(Place.Password, AuthApp.Service.ChangePassword(s, current, next), "Parola a fost schimbată.");
        }

        [RelayCommand]
        private void AcceptIntegrity()
        {
            if (!LogAnalyzer.Core.Services.LicenseGate.RequireWritable(out var licenseRefusal)) { Say(Place.Audit, licenseRefusal); return; }
            AcceptAccounts();
        }

        /// <summary>
        /// The question of the closing of the main window, while something runs whose result would be lost. True = nothing would be, or the person agreed. When the application itself ends, the
        /// window closes without its own question, so it is asked here, before the session is over.
        /// </summary>
        internal Func<bool> AgreesToLoseWork { get; set; } = () =>
            System.Windows.Application.Current?.MainWindow is not Views.MainWindow window || window.ConfirmLeaving();

        [RelayCommand]
        private void SignOut()
        {
            if (!AgreesToLoseWork()) return;
            if (Session is { } s) AuthApp.Service.SignOut(s);
            AuthApp.SetSession(null);
            System.Windows.Application.Current.Shutdown();
        }
    }
}
