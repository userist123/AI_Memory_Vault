using System;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LogAnalyzer.Dfir.Auth;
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
        [ObservableProperty] private string _status = "";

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
        [ObservableProperty] private AccountRow? _selectedAccount;
        [ObservableProperty] private CardRow? _selectedCard;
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
        [ObservableProperty] private string _integrity = "";
        [ObservableProperty] private bool _integrityBroken;
        [ObservableProperty] private string _registerGap = "";

        public string AuthDirectory => AuthApp.Service.Dir;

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
            Accounts.Clear();
            foreach (var a in svc.Accounts())
                Accounts.Add(new AccountRow(a.Account, a.Person, a.Role == AuthRole.Administrator ? "administrator" : "operator", a.Disabled ? "dezactivat" : "activ", a.Cards.Count,
                    a.IsPrimaryAdmin ? "card sau cont + parolă (principal)" : "numai card + PIN"));
            LoadCards();
            TrustAnchors.Clear();
            foreach (var c in svc.Trust.LoadAnchors()) TrustAnchors.Add($"{c.Subject}  (valabil până la {c.NotAfter:yyyy-MM-dd}, SHA-256 {Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(c.RawData))[..16]})");
            Crls.Clear();
            foreach (var c in svc.Trust.LoadCrls()) Crls.Add($"thisUpdate {c.ThisUpdate:yyyy-MM-dd HH:mm}Z, nextUpdate {(c.NextUpdate is { } n ? n.ToString("yyyy-MM-dd HH:mm") + "Z" : "-")}, {c.RevokedSerials.Count} certificate revocate");
            ReadPolicy();
            var v = svc.VerifyAudit();
            AuditSummary = $"Audit autentificare: {v.Message}";
            IntegrityBroken = !svc.AccountsIntegrityOk;
            Integrity = IntegrityBroken ? "accounts.json a fost modificat în afara aplicației: autentificarea cu card este refuzată până când administratorul principal acceptă starea curentă." : "accounts.json corespunde ultimei modificări auditate.";
            var users = Dfir.Registers.RegisterStore.Load<Dfir.Registers.UsersRegister>().Register;
            var missing = users is null ? svc.Accounts().Select(a => a.Account).ToList() : svc.AccountsMissingFromRegister(users).ToList();
            RegisterGap = missing.Count == 0 ? "" : "Conturi fără rând în Registrul utilizatori (abilitările se introduc acolo): " + string.Join(", ", missing);
        }

        private void LoadCards()
        {
            Cards.Clear();
            if (SelectedAccount is null) return;
            var acc = AuthApp.Service.Find(SelectedAccount.Account);
            if (acc is null) return;
            foreach (var c in acc.Cards)
                Cards.Add(new CardRow(c.Sha256Thumbprint, c.Sha256Thumbprint[..Math.Min(16, c.Sha256Thumbprint.Length)], c.Subject, c.Serial, c.Issuer, c.Disabled ? "dezactivat" : "activ", c.EnrolledBy));
        }

        private bool Report(AuthResult r, string ok)
        {
            Status = r.Ok ? ok + (string.IsNullOrEmpty(r.Message) ? "" : " " + r.Message) : "Refuzat: " + r.Message;
            Refresh();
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
                Status = found.Count == 0 ? "Niciun card cu certificat și cheie privată în cititor (un badge RFID doar cu UID nu este acceptat)." : $"{found.Count} certificate pe card.";
            }
            catch (CardException ex) { Status = LogAnalyzer.UI.Views.UiSentence.Start(ex.Message); }
        }

        /// <summary>Enrols the selected detected card for the signed-in user (a replacement or an additional card). The card signs a challenge (PIN prompt).</summary>
        [RelayCommand]
        private async Task EnrollForMeAsync()
        {
            if (!LogAnalyzer.Core.Services.LicenseGate.RequireWritable(out var licenseRefusal)) { Status = licenseRefusal; return; }
            if (Session is not { } s || SelectedDetected is not { } d) { Status = "Alegeți un card detectat."; return; }
            Status = "Introduceți PIN-ul în fereastra Windows / SafeNet…";
            Report(await Task.Run(() => AuthApp.Service.EnrollCard(s, s.Account, d.Card, AuthApp.Cards)), "Card înrolat pentru contul dumneavoastră.");
        }

        [RelayCommand]
        private async Task EnrollForSelectedAsync()
        {
            if (!LogAnalyzer.Core.Services.LicenseGate.RequireWritable(out var licenseRefusal)) { Status = licenseRefusal; return; }
            if (Session is not { } s || SelectedAccount is not { } a || SelectedDetected is not { } d) { Status = "Alegeți un cont și un card detectat."; return; }
            Status = "Utilizatorul introduce PIN-ul în fereastra Windows / SafeNet…";
            Report(await Task.Run(() => AuthApp.Service.EnrollCard(s, a.Account, d.Card, AuthApp.Cards)), $"Card înrolat pentru {a.Account}.");
        }

        [RelayCommand]
        private void CreateAccount()
        {
            if (!LogAnalyzer.Core.Services.LicenseGate.RequireWritable(out var licenseRefusal)) { Status = licenseRefusal; return; }
            if (Session is not { } s) return;
            if (Report(AuthApp.Service.CreateAccount(s, NewAccount, NewPerson, NewIsAdministrator ? AuthRole.Administrator : AuthRole.Operator), $"Cont creat: {NewAccount} (numai card + PIN)."))
            { NewAccount = ""; NewPerson = ""; NewIsAdministrator = false; }
        }

        [RelayCommand]
        private void ToggleRole()
        {
            if (!LogAnalyzer.Core.Services.LicenseGate.RequireWritable(out var licenseRefusal)) { Status = licenseRefusal; return; }
            if (Session is not { } s || SelectedAccount is not { } a) return;
            Report(AuthApp.Service.SetRole(s, a.Account, a.Role == "administrator" ? AuthRole.Operator : AuthRole.Administrator), "Rol schimbat.");
        }

        [ObservableProperty] private string _correctedPerson = "";

        /// <summary>A misspelt name is corrected by the administrator; the account name stays.</summary>
        [RelayCommand]
        private void CorrectPerson()
        {
            if (!LogAnalyzer.Core.Services.LicenseGate.RequireWritable(out var licenseRefusal)) { Status = licenseRefusal; return; }
            if (Session is not { } s || SelectedAccount is not { } a) { Status = "Alegeți întâi contul din tabel."; return; }
            if (Report(AuthApp.Service.SetPerson(s, a.Account, CorrectedPerson), $"Numele persoanei pentru contul {a.Account} a fost corectat. O sesiune deja deschisă îl folosește de la următoarea autentificare.")) CorrectedPerson = "";
        }

        /// <summary>Taking an access away is a protective action: an expired licence never stops it. Giving it back is a write like any other.</summary>
        [RelayCommand]
        private void ToggleAccountDisabled()
        {
            if (Session is not { } s || SelectedAccount is not { } a) return;
            bool disable = a.State == "activ";
            if (!disable && !LogAnalyzer.Core.Services.LicenseGate.RequireWritable(out var licenseRefusal)) { Status = licenseRefusal; return; }
            Report(AuthApp.Service.SetAccountDisabled(s, a.Account, disable), disable ? "Cont dezactivat (imediat)." : "Cont reactivat.");
        }

        /// <summary>As <see cref="ToggleAccountDisabled"/>: a lost card is disabled whatever the state of the licence.</summary>
        [RelayCommand]
        private void ToggleCardDisabled()
        {
            if (Session is not { } s || SelectedAccount is not { } a || SelectedCard is not { } c) return;
            bool disable = c.State == "activ";
            if (!disable && !LogAnalyzer.Core.Services.LicenseGate.RequireWritable(out var licenseRefusal)) { Status = licenseRefusal; return; }
            Report(AuthApp.Service.SetCardDisabled(s, a.Account, c.Thumbprint, disable), disable ? "Card dezactivat (imediat)." : "Card reactivat.");
        }

        [RelayCommand]
        private void ImportCa()
        {
            if (!LogAnalyzer.Core.Services.LicenseGate.RequireWritable(out var licenseRefusal)) { Status = licenseRefusal; return; }
            if (Session is not { } s) return;
            var dlg = new OpenFileDialog { Title = "Certificat CA al organizației (DER sau PEM)", Filter = "Certificate (*.cer;*.crt;*.pem;*.der)|*.cer;*.crt;*.pem;*.der|Toate fișierele|*.*" };
            if (dlg.ShowDialog() == true) Report(AuthApp.Service.ImportTrustCertificate(s, File.ReadAllBytes(dlg.FileName), dlg.FileName), "Certificat CA importat.");
        }

        /// <summary>No licence gate: a revocation list only takes accesses away, and with "refuse on missing CRL" a stale one would lock everybody out.</summary>
        [RelayCommand]
        private void ImportCrl()
        {
            if (Session is not { } s) return;
            var dlg = new OpenFileDialog { Title = "Listă de revocare (CRL, DER sau PEM) obținută offline", Filter = "CRL (*.crl;*.pem)|*.crl;*.pem|Toate fișierele|*.*" };
            if (dlg.ShowDialog() == true) Report(AuthApp.Service.ImportCrl(s, File.ReadAllBytes(dlg.FileName), dlg.FileName), "CRL importat.");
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
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { PolicyStatus = "Salvarea nu s-a încheiat: " + ex.Message + " Pe pagină sunt valorile care se aplică acum."; }
            ReadPolicy();
        }

        private static bool Whole(string text, int least, int most, out int value) =>
            int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out value) && value >= least && value <= most;

        [RelayCommand]
        private void AcceptIntegrity()
        {
            if (!LogAnalyzer.Core.Services.LicenseGate.RequireWritable(out var licenseRefusal)) { Status = licenseRefusal; return; }
            if (Session is not { } s) return;
            Report(AuthApp.Service.AcceptCurrentAccountsState(s), "Starea curentă a conturilor a fost acceptată și auditată.");
        }

        /// <summary>Called by the view with the three password boxes (primary administrator only).</summary>
        public void ChangePassword(string current, string next, string confirm)
        {
            if (Session is not { } s) return;
            if (next != confirm) { Status = "Parolele noi nu coincid."; return; }
            Report(AuthApp.Service.ChangePassword(s, current, next), "Parola a fost schimbată.");
        }

        [RelayCommand]
        private void SignOut()
        {
            if (Session is { } s) AuthApp.Service.SignOut(s);
            AuthApp.SetSession(null);
            System.Windows.Application.Current.Shutdown();
        }
    }
}
