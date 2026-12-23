using System;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LogAnalyzer.Dfir.Auth;
using LogAnalyzer.UI.Services;

namespace LogAnalyzer.UI.ViewModels
{
    /// <summary>What the primary administrator is asked to take on himself.</summary>
    internal sealed record AuthorityQuestion(string Heading, string Facts, string Responsibility, string Confirm);

    /// <summary>The list of accounts and its audit when they no longer agree: what is wrong, what differs, and the two separate decisions of the primary administrator.</summary>
    public sealed partial class AuthViewModel
    {
        [ObservableProperty] private string _integrity = "";
        [ObservableProperty] private bool _integrityBroken;
        /// <summary>What differs from the last sealed list, or why it cannot be said.</summary>
        [ObservableProperty] private string _integrityDetails = "";
        [ObservableProperty] private bool _mayAccept;
        [ObservableProperty] private bool _mayReseal;

        /// <summary>Shows the question and returns the password typed; null = the person gave up. A window in the application, an answer in a test.</summary>
        internal Func<AuthorityQuestion, string?> AskAuthority { get; set; } = question => Views.AuthorityQuestionWindow.Ask(question);

        private void ShowIntegrity(AccountsCheck check)
        {
            AuditSummary = $"Audit autentificare: {check.Audit.Message}" + string.Concat(AuthApp.Service.EarlierAudits.Select(e => "\n" + e.Sentence));
            IntegrityBroken = !check.Ok;
            MayAccept = !check.MayAdminister && check.Unusable is null;
            MayReseal = check.AuditBroken;
            Integrity = check.Ok ? "accounts.json corespunde ultimei modificări auditate."
                : check.State is AccountsState.Unreadable or AccountsState.AuditUnreadable ? check.Problem
                : check.Accepted ? "Lista conturilor de acum a fost acceptată de administratorul principal. Jurnalul de audit este însă rupt: până când este resigilat, autentificarea cu card rămâne refuzată, iar la următoarea pornire lista trebuie acceptată din nou."
                : check.Problem + " Până hotărăște administratorul principal, autentificarea cu card este refuzată, lista nu dă nimănui drepturi noi și nimic nu se schimbă în administrarea conturilor.";
            IntegrityDetails = MayAccept ? Differences(check) + "\nDacă nu știți de unde vine schimbarea, puneți la loc accounts.json din copia de siguranță." : "";
        }

        private static string Differences(AccountsCheck check) => check.Differences is { } differences
            ? "Ce diferă față de ultima listă sigilată:\n" + string.Join("\n", differences.Select(d => "•  " + d))
            : "Nu se poate spune ce diferă: nu există o copie sigură a ultimei liste sigilate. Verificați în tabel fiecare cont, cu rolul, starea și cardurile lui.";

        private static string Person(AuthSession s) => string.IsNullOrWhiteSpace(s.Person) ? s.Account : $"{s.Account} ({s.Person})";

        private bool MayDecide(AuthSession s)
        {
            if (s.IsPrimaryAdmin) return true;
            Say(Place.Audit, "Refuzat: numai administratorul principal poate lua această hotărâre.");
            return false;
        }

        /// <summary>The list of accounts as it is now becomes the good one only after the person has read what differs, has taken it on himself and has typed his password.</summary>
        private void AcceptAccounts()
        {
            if (Session is not { } s || !MayDecide(s)) return;
            var check = AuthApp.Service.CheckAccounts();
            ShowIntegrity(check);
            if (!MayAccept) { Say(Place.Audit, check.Ok ? "Nu este nimic de acceptat: lista conturilor corespunde jurnalului de audit." : Integrity); return; }
            var facts = check.Problem + "\n\n" + Differences(check);
            if (check.AuditBroken) facts += "\n\nSeparat de lista conturilor: jurnalul de audit rămâne rupt și după acceptare. Pentru el este butonul „Resigilează jurnalul de audit”.";
            var password = AskAuthority(new("Acceptați lista conturilor așa cum este acum?", facts,
                $"Răspunderea este a administratorului principal, {Person(s)}. După acceptare, rolurile și cardurile din listă dau drepturi, iar hotărârea rămâne în jurnalul de audit pe numele dumneavoastră.",
                "Accept pe răspunderea mea"));
            if (password is null) { Say(Place.Audit, "Nu s-a acceptat nimic: lista conturilor rămâne neconfirmată."); return; }
            Report(Place.Audit, AuthApp.Service.AcceptCurrentAccountsState(s, password, check.CurrentSha256), "Lista conturilor a fost acceptată, iar hotărârea este în jurnalul de audit.");
        }

        /// <summary>The second decision, never taken together with the first: a broken audit is sealed again as it is now.</summary>
        [RelayCommand]
        private void ResealAudit()
        {
            if (!LogAnalyzer.Core.Services.LicenseGate.RequireWritable(out var licenseRefusal)) { Say(Place.Audit, licenseRefusal); return; }
            if (Session is not { } s || !MayDecide(s)) return;
            var check = AuthApp.Service.CheckAccounts();
            ShowIntegrity(check);
            if (!MayReseal) { Say(Place.Audit, "Jurnalul de audit nu este rupt: nu este nimic de resigilat."); return; }
            var password = AskAuthority(new("Resigilați jurnalul de audit așa cum este acum?",
                $"Jurnalul de audit al autentificării: {check.Audit.Message}.\n\nCe s-a scris în el fără cheia aplicației nu se mai poate deosebi de restul. După resigilare jurnalul se verifică din nou ca întreg, iar locul rupturii rămâne scris în el."
                    + "\n\nÎnregistrările și aprobările de politici, controalele și comenzile aplicației scrise până acum nu mai contează după resigilare."
                    + (check.Accepted ? "" : "\n\nLista conturilor nu este acceptată prin aceasta: pentru ea este butonul „Acceptă starea curentă a conturilor”."),
                $"Răspunderea este a administratorului principal, {Person(s)}. Faceți întâi o copie a folderului {AuthDirectory}: este dovada a ceea ce s-a întâmplat.",
                "Resigilez pe răspunderea mea"));
            if (password is null) { Say(Place.Audit, "Nu s-a resigilat nimic: jurnalul de audit rămâne rupt."); return; }
            Report(Place.Audit, AuthApp.Service.ResealAudit(s, password), "Jurnalul de audit a fost resigilat, iar hotărârea este scrisă în el.");
        }
    }
}
