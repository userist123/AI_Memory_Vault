using System.IO;
using System.Xml.Linq;
using LogAnalyzer.Dfir.Auth;
using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.IO;
using LogAnalyzer.UI.Services;
using LogAnalyzer.UI.ViewModels;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>„Autentificare și conturi” (tester T2, 22.12.2026): a change names the account and asks, an edited list is accepted only by a person who has read what differs and typed his password, and the open pages follow the role.</summary>
[Collection("Global authentication state")]
public sealed class AccountsPageDecisionsTests : IDisposable
{
    private const string Pw = "Corect-Cal-Baterie-Agrafa-77", Admin = @"CORP\admin", Ion = @"CORP\ion";
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "la-accounts-page-" + Guid.NewGuid().ToString("N"));
    private readonly bool _required = OperatorIdentity.AuthenticationRequired;
    private readonly LogAnalyzer.Dfir.Policy.IPolicyApprovalLedger? _ledger = LogAnalyzer.Dfir.Policy.PolicyApprovals.Ledger;
    private readonly SessionListeners _listeners = new();
    private readonly AuthSession _session;

    public AccountsPageDecisionsTests()
    {
        AuthApp.Initialize(Path.Combine(_dir, "auth"));
        AuthApp.Service.Settle = () => { };
        Assert.True(AuthApp.Service.CreatePrimaryAdmin(Admin, "Administrator Principal", Pw).Ok);
        _session = AuthApp.Service.SignInWithPassword(Admin, Pw, notice: new AuthService.NoticeAcceptance("test", "implicit")).Session!;
        AuthApp.SetSession(_session);
        Assert.True(AuthApp.Service.CreateAccount(_session, Ion, "Ion Popescu", AuthRole.Operator).Ok);
    }

    public void Dispose()
    {
        using (var clear = new SessionListeners()) AuthApp.SetSession(null);
        _listeners.Dispose();
        OperatorIdentity.AuthenticationRequired = _required;
        LogAnalyzer.Dfir.Policy.PolicyApprovals.Ledger = _ledger;
        try { Directory.Delete(_dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    /// <summary>The page, with „Da” to every question unless a test answers otherwise. It is taken off the list of the listeners: without a window there is no thread to tell it on.</summary>
    private static AuthViewModel Page()
    {
        using var alone = new SessionListeners();
        return new() { Ask = (_, _) => true, AskAuthority = _ => null, AgreesToLoseWork = () => true };
    }

    private static AuthViewModel PageWith(string account)
    {
        var page = Page();
        page.SelectedAccount = page.Accounts.Single(a => a.Account == account);
        return page;
    }

    private static string AccountsPath => Path.Combine(AuthApp.Service.Dir, AuthService.AccountsFileName);
    private static List<AuthAuditEntry> Entries(string ev) => Json.ReadLines<AuthAuditEntry>(AuthApp.Service.AuditPath).Where(e => e.Event == ev).ToList();

    private static void Edit(Action<AuthAccount> change)
    {
        var list = Json.Read<AccountsFile>(AccountsPath);
        change(list.Accounts.Single(a => a.Account == Ion));
        Json.Write(AccountsPath, list);
    }

    private static string Root()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "LogAnalyzer.slnx"))) return d.FullName;
        throw new DirectoryNotFoundException("LogAnalyzer.slnx");
    }

    [Fact]
    public void Disabling_an_account_names_it_asks_and_after_Nu_changes_nothing()
    {
        var page = PageWith(Ion);
        var asked = new List<string>();
        page.Ask = (q, _) => { asked.Add(q); return false; };
        page.ToggleAccountDisabledCommand.Execute(null);
        Assert.StartsWith($"Dezactivați contul {Ion} (Ion Popescu)?", Assert.Single(asked));
        Assert.False(AuthApp.Service.Find(Ion)!.Disabled);
        Assert.Empty(Entries("auth.account_disabled"));

        page.Ask = (q, _) => { asked.Add(q); return true; };
        page.ToggleAccountDisabledCommand.Execute(null);
        Assert.Equal($"Contul {Ion} a fost dezactivat.", page.Status);
        Assert.True(AuthApp.Service.Find(Ion)!.Disabled);
        Assert.Equal((Ion, "dezactivat"), (page.SelectedAccount!.Account, page.SelectedAccount.State));                   // the row stays chosen, with the state of now

        page.ToggleAccountDisabledCommand.Execute(null);
        Assert.StartsWith($"Reactivați contul {Ion} (Ion Popescu)?", asked[^1]);
        Assert.Equal($"Contul {Ion} a fost reactivat.", page.Status);
        Assert.False(AuthApp.Service.Find(Ion)!.Disabled);
    }

    [Fact]
    public void Changing_a_role_names_the_account_asks_and_after_Nu_changes_nothing()
    {
        var page = PageWith(Ion);
        var asked = "";
        page.Ask = (q, _) => { asked = q; return false; };
        page.ToggleRoleCommand.Execute(null);
        Assert.StartsWith($"Schimbați rolul contului {Ion} (Ion Popescu) din operator în administrator global?", asked);
        Assert.Equal(AuthRole.Operator, AuthApp.Service.Find(Ion)!.Role);

        page.Ask = (_, _) => true;
        page.ToggleRoleCommand.Execute(null);
        Assert.Equal($"Contul {Ion} are acum rolul de administrator global.", page.Status);
        Assert.Equal(AuthRole.Administrator, AuthApp.Service.Find(Ion)!.Role);
        page.Ask = (q, _) => { asked = q; return true; };
        page.ToggleRoleCommand.Execute(null);
        Assert.StartsWith($"Schimbați rolul contului {Ion} (Ion Popescu) din administrator global în operator?", asked);
        Assert.Equal($"Contul {Ion} are acum rolul de operator.", page.Status);
    }

    [Fact]
    public void Without_a_chosen_row_the_buttons_are_off_and_nothing_is_asked()
    {
        var page = Page();
        page.Ask = (q, _) => throw new InvalidOperationException(q);
        Assert.Equal((false, false), (page.HasSelectedAccount, page.HasSelectedCard));
        Assert.StartsWith("Niciun cont ales", page.SelectedAccountLine);
        page.ToggleAccountDisabledCommand.Execute(null);
        page.ToggleRoleCommand.Execute(null);
        Assert.Equal("Alegeți întâi contul din tabel.", page.Status);

        var told = new List<string?>();
        page.PropertyChanged += (_, e) => told.Add(e.PropertyName);
        page.SelectedAccount = page.Accounts.Single(a => a.Account == Ion);
        Assert.Contains(nameof(page.HasSelectedAccount), told);
        Assert.Equal($"Contul ales: {Ion} (Ion Popescu), operator, activ.", page.SelectedAccountLine);

        var buttons = XDocument.Load(Path.Combine(Root(), "LogAnalyzer.App", "Views", "AuthView.xaml")).Descendants().Where(e => e.Name.LocalName == "Button")
            .ToLookup(b => (string?)b.Attribute("Command"), b => (string?)b.Attribute("IsEnabled"));
        foreach (var command in new[] { "ToggleRoleCommand", "ToggleAccountDisabledCommand", "CorrectPersonCommand", "EnrollForSelectedCommand" })
            Assert.Equal("{Binding HasSelectedAccount}", Assert.Single(buttons["{Binding " + command + "}"]));
        Assert.Equal("{Binding HasSelectedCard}", Assert.Single(buttons["{Binding ToggleCardDisabledCommand}"]));
    }

    [Fact]
    public void What_the_service_refuses_anyway_is_refused_without_a_question()
    {
        var page = PageWith(Admin);
        page.Ask = (q, _) => throw new InvalidOperationException(q);
        page.ToggleAccountDisabledCommand.Execute(null);
        Assert.StartsWith("Refuzat: ", page.Status);
        page.ToggleRoleCommand.Execute(null);
        Assert.StartsWith("Refuzat: ", page.Status);

        page.SelectedAccount = page.Accounts.Single(a => a.Account == Ion);
        Edit(a => a.Role = AuthRole.Administrator);
        var edited = File.ReadAllBytes(AccountsPath);
        page.ToggleAccountDisabledCommand.Execute(null);
        Assert.StartsWith("Refuzat: lista conturilor (accounts.json) nu mai este cea din ultima schimbare", page.Status);
        Assert.Equal(edited, File.ReadAllBytes(AccountsPath));
        Assert.True(page.IntegrityBroken);                                                                               // the red panel is there at once, not at the next opening of the page
    }

    [Fact]
    public void An_account_without_the_name_of_the_person_is_not_created_and_an_old_one_is_said()
    {
        var page = Page();
        Assert.Equal("", page.PersonGap);
        page.NewAccount = @"CORP\maria"; page.NewPerson = " ";
        page.CreateAccountCommand.Execute(null);
        Assert.StartsWith("Refuzat: ", page.Status);
        Assert.Contains("numele și prenumele", page.Status);
        Assert.Equal(@"CORP\maria", page.NewAccount);                                                                    // what was typed is not lost
        Assert.Null(AuthApp.Service.Find(@"CORP\maria"));

        Edit(a => a.Person = "");                                                                                        // an account of the versions that did not ask for it
        Assert.StartsWith($"Conturi fără numele persoanei: {Ion}. ", Page().PersonGap);
    }

    [Fact]
    public void The_answer_stands_beside_the_button_that_was_pressed_and_the_one_before_goes_away()
    {
        var page = Page();
        var told = new List<string?>();
        page.PropertyChanged += (_, e) => told.Add(e.PropertyName);
        void Pressed(System.Windows.Input.ICommand command, string property, string starts)
        {
            told.Clear();
            command.Execute(null);
            Answered(property, starts);
        }
        void Answered(string property, string starts)
        {
            var answers = typeof(AuthViewModel).GetProperties().Where(p => p.Name.EndsWith("Answer", StringComparison.Ordinal)).ToDictionary(p => p.Name, p => (string)p.GetValue(page)!);
            Assert.Equal(8, answers.Count);
            Assert.StartsWith(starts, answers[property]);
            Assert.Equal(page.Status, answers[property]);
            Assert.All(answers.Where(a => a.Key != property), a => Assert.Equal("", a.Value));
            Assert.Superset(answers.Keys.ToHashSet(), told.OfType<string>().ToHashSet());                                // the same words in another place are told too
        }
        Pressed(page.ToggleRoleCommand, nameof(page.AccountsAnswer), "Alegeți întâi contul din tabel.");
        Pressed(page.CorrectPersonCommand, nameof(page.PersonNameAnswer), "Alegeți întâi contul din tabel.");
        Pressed(page.ToggleCardDisabledCommand, nameof(page.CardAnswer), "Alegeți întâi contul și cardul");
        Pressed(page.EnrollForMeCommand, nameof(page.OwnCardsAnswer), "Alegeți un card detectat.");
        Pressed(page.AcceptIntegrityCommand, nameof(page.AuditAnswer), "Nu este nimic de acceptat");
        page.NewAccount = @"CORP\maria"; page.NewPerson = "Maria Ionescu";
        Pressed(page.CreateAccountCommand, nameof(page.NewAccountAnswer), @"Cont creat: CORP\maria");
        told.Clear();
        page.ChangePassword("a", "b", "c");
        Answered(nameof(page.PasswordAnswer), "Parolele noi nu coincid.");
    }

    [Fact]
    public void Each_button_has_its_answer_next_to_it_and_the_red_frame_comes_before_everything_that_can_be_pressed()
    {
        var elements = XDocument.Load(Path.Combine(Root(), "LogAnalyzer.App", "Views", "AuthView.xaml")).Descendants().ToList();
        static string Of(XElement e, string a) => (string?)e.Attribute(a) ?? "";
        foreach (var (button, answer) in new[]
        {
            ("{Binding DetectCardsCommand}", "OwnCardsAnswer"), ("{Binding EnrollForMeCommand}", "OwnCardsAnswer"), ("ChangePassword_Click", "PasswordAnswer"),
            ("{Binding ToggleRoleCommand}", "AccountsAnswer"), ("{Binding ToggleAccountDisabledCommand}", "AccountsAnswer"), ("{Binding EnrollForSelectedCommand}", "AccountsAnswer"),
            ("{Binding CorrectPersonCommand}", "PersonNameAnswer"), ("{Binding ToggleCardDisabledCommand}", "CardAnswer"), ("{Binding CreateAccountCommand}", "NewAccountAnswer"),
            ("{Binding ImportCaCommand}", "TrustAnswer"), ("{Binding ImportCrlCommand}", "TrustAnswer"), ("{Binding AcceptIntegrityCommand}", "AuditAnswer"), ("{Binding ResealAuditCommand}", "AuditAnswer"),
        })
        {
            var after = elements.SkipWhile(e => e.Name.LocalName != "Button" || Of(e, "Command") != button && Of(e, "Click") != button).Skip(1).ToList();
            var between = after.TakeWhile(e => !Of(e, "Text").EndsWith("Answer}", StringComparison.Ordinal)).ToList();
            Assert.Equal("{Binding " + answer + "}", Of(after[between.Count], "Text"));
            Assert.All(between, e => Assert.Equal("Button", e.Name.LocalName));                                          // only the other buttons of the same row stand between them
        }
        int frame = elements.FindIndex(e => e.Name.LocalName == "Border" && Of(e, "Visibility").Contains("IntegrityBroken"));
        Assert.InRange(frame, 1, elements.FindIndex(e => e.Name.LocalName == "Button"));
        Assert.DoesNotContain(elements, e => Of(e, "Text") == "{Binding Status}");
    }

    [Fact]
    public void The_accounts_without_a_row_in_the_users_register_are_read_again_each_time_the_page_is_opened()
    {
        var path = Path.Combine(_dir, "users.json");
        var page = Page();
        page.LoadUsers = () => LogAnalyzer.Dfir.Registers.RegisterStore.Load<LogAnalyzer.Dfir.Registers.UsersRegister>(path);
        page.ReadRegisterGap();
        Assert.EndsWith($": {Admin}, {Ion}", page.RegisterGap);

        Json.Write(path, new LogAnalyzer.Dfir.Registers.UsersRegister { Rows = [new() { Person = "Ion Popescu", Accounts = Ion }, new() { Person = "Administrator Principal", Accounts = Admin }] });
        page.ReadRegisterGap();
        Assert.Equal("", page.RegisterGap);

        File.WriteAllText(path, "{");                                                                                    // a register that cannot be read is not one without rows
        page.ReadRegisterGap();
        Assert.StartsWith("Nu se poate spune ce conturi nu au rând în Registrul utilizatori: ", page.RegisterGap);
        Assert.DoesNotContain(Ion, page.RegisterGap);
        Assert.Contains("IsVisibleChanged += (_, e) => { if (e.NewValue is true) (DataContext as AuthViewModel)?.ReadRegisterGap(); };",
            File.ReadAllText(Path.Combine(Root(), "LogAnalyzer.App", "Views", "AuthView.xaml.cs")));
    }

    [Fact]
    public void An_edited_list_is_accepted_only_after_the_differences_were_shown_and_the_password_typed()
    {
        Edit(a => a.Role = AuthRole.Administrator);
        var page = Page();
        Assert.Equal((true, true, false), (page.IntegrityBroken, page.MayAccept, page.MayReseal));
        Assert.Contains($"contul {Ion}: rolul, din operator în administrator", page.IntegrityDetails);

        AuthorityQuestion? shown = null;
        page.AskAuthority = q => { shown = q; return null; };
        page.AcceptIntegrityCommand.Execute(null);
        Assert.Contains($"contul {Ion}: rolul, din operator în administrator", shown!.Facts);
        Assert.Contains($"{Admin} (Administrator Principal)", shown.Responsibility);
        Assert.StartsWith("Nu s-a acceptat nimic", page.Status);
        Assert.True(page.IntegrityBroken);

        page.AskAuthority = _ => "gresita-gresita-gresita";
        page.AcceptIntegrityCommand.Execute(null);
        Assert.Equal("Refuzat: parola curentă este incorectă", page.Status);
        Assert.True(page.IntegrityBroken);

        page.AskAuthority = _ => Pw;
        page.AcceptIntegrityCommand.Execute(null);
        Assert.StartsWith("Lista conturilor a fost acceptată", page.Status);
        Assert.Equal((false, false, false), (page.IntegrityBroken, page.MayAccept, page.MayReseal));
        Assert.Equal("", page.IntegrityDetails);
        page.AskAuthority = q => throw new InvalidOperationException(q.Heading);
        page.AcceptIntegrityCommand.Execute(null);
        page.ResealAuditCommand.Execute(null);
        Assert.Equal("Jurnalul de audit nu este rupt: nu este nimic de resigilat.", page.Status);
    }

    [Fact]
    public void A_broken_audit_is_said_separately_and_has_its_own_question()
    {
        var log = AuthApp.Service.AuditPath;
        File.WriteAllText(log, File.ReadAllText(log).Replace("Ion Popescu", "Ion Altul").Replace("\"password\"", "\"card\""));
        Assert.Equal(ChainStatus.Broken, AuthApp.Service.VerifyAudit().Status);
        var page = Page();
        Assert.Equal((true, true, true), (page.IntegrityBroken, page.MayAccept, page.MayReseal));
        Assert.Contains("rupt", page.Integrity);

        AuthorityQuestion? shown = null;
        page.AskAuthority = q => { shown = q; return Pw; };
        page.AcceptIntegrityCommand.Execute(null);
        Assert.Contains("jurnalul de audit rămâne rupt și după acceptare", shown!.Facts);
        Assert.Contains("rămâne însă rupt", page.Status);
        Assert.Equal((true, false, true), (page.IntegrityBroken, page.MayAccept, page.MayReseal));
        Assert.Empty(Entries(AuthService.AuditResealedEvent));

        page.ResealAuditCommand.Execute(null);
        Assert.StartsWith("Resigilați jurnalul de audit", shown.Heading);
        Assert.StartsWith("Refuzat: jurnalul nu poate fi resigilat", page.Status);                                        // an entry was changed: this cannot be sealed over
    }

    [Fact]
    public void Ending_the_session_asks_first_when_work_would_be_lost_and_Nu_keeps_it()
    {
        var page = Page();
        page.AgreesToLoseWork = () => false;
        page.SignOutCommand.Execute(null);
        Assert.Same(_session, AuthApp.Session);
        Assert.Empty(Entries("auth.signout"));
        // the question is the one of the window: the page asks the window, the window asks what would be lost
        Assert.Contains("window.ConfirmLeaving()", File.ReadAllText(Path.Combine(Root(), "LogAnalyzer.App", "ViewModels", "AuthViewModel.cs")));
        Assert.Contains("vm.LostByClosing() is not { } lost", File.ReadAllText(Path.Combine(Root(), "LogAnalyzer.App", "MainWindow.xaml.cs")));
    }

    [Fact]
    public void The_open_pages_are_told_when_the_role_changes_and_only_then()
    {
        int told = 0;
        AuthApp.SessionChanged += () => told++;
        AuthApp.SetSession(_session);
        Assert.Equal(1, told);
        AuthApp.NotifyIfChanged();
        Assert.Equal(1, told);
        _session.Role = AuthRole.Operator;
        AuthApp.NotifyIfChanged();
        AuthApp.NotifyIfChanged();
        Assert.Equal(2, told);

        Edit(a => a.Person = "Ion Altul");
        Assert.Equal(SessionStatus.Active, AuthApp.Service.CheckSession(_session, null));                                 // what the guard does every two seconds
        AuthApp.NotifyIfChanged();
        Assert.Equal(3, told);
        Assert.Single(Entries(AuthService.AccountsMismatchEvent));
    }
}
