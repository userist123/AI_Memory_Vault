using System.Security.Cryptography;
using System.Text.Json;
using LogAnalyzer.Dfir.Auth;
using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.IO;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>
/// Tester T2, 22.12.2026, findings 1, 16 and 24: a person who is an operator in the application and has administrator rights in Windows edits accounts.json. The edit gives him nothing, it is
/// said, and no ordinary action makes the sealed audit vouch for it.
/// </summary>
public sealed class AccountsEditedOutsideTests : IDisposable
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);
    private const string Pw = "Corect-Cal-Baterie-Agrafa-77", Admin = @"CORP\admin", Ion = @"CORP\ion";
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "la-edited-" + Guid.NewGuid().ToString("N"));
    private readonly TestCa _ca = new("Test Org CA", T0.AddYears(-2), T0.AddYears(5));
    private readonly SoftwareCardProvider _card = new();
    private readonly byte[] _key = RandomNumberGenerator.GetBytes(32);
    private DateTimeOffset _now = T0;

    public AccountsEditedOutsideTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        _ca.Dispose();
        foreach (var f in Directory.EnumerateFiles(_dir, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private AuthService Svc() => new(_dir, false, () => _now, AuthStoreSecurity.ForTests(StoreAclResult.Ok, _key), monotonicMs: () => _now.ToUnixTimeMilliseconds()) { Settle = () => { } };

    private string AccountsPath => Path.Combine(_dir, AuthService.AccountsFileName);
    private string AuditPath => Path.Combine(_dir, AuthService.AuditFileName);
    private List<AuthAuditEntry> Entries(string ev) => Json.ReadLines<AuthAuditEntry>(AuditPath).Where(e => e.Event == ev).ToList();
    private string LastVouched => Json.ReadLines<AuthAuditEntry>(AuditPath).Last(e => e.AccountsSha256.Length > 0).AccountsSha256;

    /// <summary>The administrator signed in with the password, and the operator „ion” signed in with his card.</summary>
    private (AuthService Svc, AuthSession Admin, AuthSession Ion) Station()
    {
        var svc = Svc();
        Assert.True(svc.CreatePrimaryAdmin(Admin, "Administrator Principal", Pw).Ok);
        var admin = svc.SignInWithPassword(Admin, Pw).Session!;
        Assert.True(svc.ImportTrustCertificate(admin, _ca.PublicDer, "ca.cer").Ok);
        Assert.True(svc.ImportCrl(admin, _ca.Crl(T0.AddDays(-1), T0.AddDays(30), 1), "ca.crl").Ok);
        Assert.True(svc.CreateAccount(admin, Ion, "Ion Popescu", AuthRole.Operator).Ok);
        _card.Insert(_ca.Issue("Ion Popescu", T0.AddYears(-1), T0.AddYears(2)));
        Assert.True(svc.EnrollCard(admin, Ion, _card.Enumerate()[0], _card).Ok);
        return (svc, admin, svc.SignInWithCard(_card).Session!);
    }

    /// <summary>What the text editor does: the list is read, changed and written back; the audit knows nothing of it.</summary>
    private void Edit(Action<AccountsFile> change)
    {
        var list = Json.Read<AccountsFile>(AccountsPath);
        change(list);
        Json.Write(AccountsPath, list);
    }

    private static AuthAccount Of(AccountsFile list, string account) => list.Accounts.Single(a => a.Account == account);

    [Fact]
    public void An_operator_who_raises_his_role_in_the_file_stays_an_operator_and_the_audit_says_once_what_differs()
    {
        var (svc, _, ion) = Station();
        Edit(l => Of(l, Ion).Role = AuthRole.Administrator);

        for (int i = 0; i < 3; i++) { Assert.Equal(SessionStatus.Active, svc.CheckSession(ion, _card)); _now = _now.AddSeconds(2); }
        Assert.False(ion.IsAdministrator);
        Assert.Equal(AuthRole.Operator, ion.Role);
        Assert.True(ion.AccountsMismatch);
        Assert.Equal("not_authorized", svc.AuthorizeAdministrator(ion).Reason);
        Assert.Equal("not_authorized", svc.CreateAccount(ion, "x", "X", AuthRole.Administrator).Reason);

        var said = Assert.Single(Entries(AuthService.AccountsMismatchEvent));
        Assert.Contains($"contul {Ion}: rolul, din operator în administrator", said.Detail);
        Assert.Equal((Ion, "warning", "aplicație", ""), (said.Account, said.Result, said.Who, said.AccountsSha256));      // seen by his session; nobody knows from a file who edited it
        Assert.False(svc.AccountsIntegrityOk);
        Assert.Equal(ChainStatus.Valid, svc.VerifyAudit().Status);

        _now = _now.AddMinutes(2); ion.Touch();
        Assert.Equal(SessionStatus.Active, svc.CheckSession(ion, _card));                                                 // verified again: still the edited list, still one record
        Assert.Equal(AuthRole.Operator, ion.Role);
        Assert.Single(Entries(AuthService.AccountsMismatchEvent));
    }

    public static TheoryData<string> Actions => new() { "create", "role", "person", "disable", "enable", "card off", "enrol for another", "ca", "crl", "policy" };

    [Theory]
    [MemberData(nameof(Actions))]
    public void While_the_list_is_an_edited_one_every_administration_action_is_refused_with_the_reason_and_neither_writes_nor_seals_it(string action)
    {
        var (svc, admin, _) = Station();
        var vouched = LastVouched;
        var policy = svc.Policy;
        Edit(l => Of(l, Ion).Role = AuthRole.Administrator);
        var edited = File.ReadAllBytes(AccountsPath);
        var other = new SoftwareCardProvider(); other.Insert(_ca.Issue("Ion rezerva", T0.AddYears(-1), T0.AddYears(1)));

        var r = action switch
        {
            "create" => svc.CreateAccount(admin, @"CORP\maria", "Maria", AuthRole.Operator),
            "role" => svc.SetRole(admin, Ion, AuthRole.Operator),
            "person" => svc.SetPerson(admin, Ion, "Ion Altul"),
            "disable" => svc.SetAccountDisabled(admin, Ion, true),
            "enable" => svc.SetAccountDisabled(admin, Ion, false),
            "card off" => svc.SetCardDisabled(admin, Ion, svc.Find(Ion)!.Cards[0].Sha256Thumbprint, true),
            "enrol for another" => svc.EnrollCard(admin, Ion, other.Enumerate()[0], other),
            "ca" => svc.ImportTrustCertificate(admin, _ca.PublicDer, "ca.cer"),
            "crl" => svc.ImportCrl(admin, _ca.Crl(T0, T0.AddDays(60), 2), "nou.crl"),
            _ => svc.SetPolicy(admin, new AuthPolicy { IdleLockMinutes = 480, LockoutThreshold = 20 }),
        };

        Assert.Equal(AuthService.AccountsMismatchReason, r.Reason);
        Assert.Contains("accounts.json", r.Message);
        Assert.Contains("„Acceptă starea curentă a conturilor”", r.Message);
        Assert.Equal(edited, File.ReadAllBytes(AccountsPath));
        Assert.Equal(vouched, LastVouched);
        Assert.False(svc.AccountsIntegrityOk);
        Assert.Equal((policy.IdleLockMinutes, policy.LockoutThreshold), (svc.Policy.IdleLockMinutes, svc.Policy.LockoutThreshold));
        Assert.Single(Entries(AuthService.AccountsMismatchEvent));                                                       // seen by the action before any periodic check
        Assert.Contains(Entries("auth.denied"), e => e.Reason == AuthService.AccountsMismatchReason);
    }

    /// <summary>A card for himself needs no administrator, but it also writes the list and seals it.</summary>
    [Fact]
    public void An_operator_who_enrols_a_card_for_himself_does_not_seal_the_edited_list()
    {
        var (svc, _, ion) = Station();
        var vouched = LastVouched;
        Edit(l => Of(l, Ion).Role = AuthRole.Administrator);
        var spare = new SoftwareCardProvider(); spare.Insert(_ca.Issue("Ion rezerva", T0.AddYears(-1), T0.AddYears(1)));

        Assert.Equal(AuthService.AccountsMismatchReason, svc.EnrollCard(ion, Ion, spare.Enumerate()[0], spare).Reason);

        Assert.Equal(0, spare.SignCalls);                                                                                // refused before the PIN
        Assert.Equal(vouched, LastVouched);
        Assert.Single(svc.Find(Ion)!.Cards);
        Assert.False(svc.AccountsIntegrityOk);
    }

    /// <summary>The list edited while the PIN window is open: what was checked before the PIN is checked again after it.</summary>
    [Fact]
    public void A_list_edited_while_the_PIN_window_is_open_is_not_sealed_either()
    {
        var (svc, admin, _) = Station();
        var vouched = LastVouched;
        var spare = new SoftwareCardProvider(); spare.Insert(_ca.Issue("Ion rezerva", T0.AddYears(-1), T0.AddYears(1)));
        var r = svc.EnrollCard(admin, Ion, spare.Enumerate()[0], new DuringPin(spare, () => Edit(l => Of(l, Ion).Role = AuthRole.Administrator)));
        Assert.Equal(AuthService.AccountsMismatchReason, r.Reason);
        Assert.Equal(vouched, LastVouched);
        Assert.False(svc.AccountsIntegrityOk);
    }

    private sealed class DuringPin(ICardProvider card, Action now) : ICardProvider
    {
        public IReadOnlyList<CardCertificate> Enumerate() => card.Enumerate();
        public byte[] Sign(CardCertificate c, byte[] data) { now(); return card.Sign(c, data); }
        public bool IsPresent(string sha256Thumbprint) => card.IsPresent(sha256Thumbprint);
    }

    [Fact]
    public void An_edit_can_take_a_right_away_but_never_give_it_back_until_the_sealed_list_is_there_again()
    {
        var (svc, admin, ion) = Station();
        Assert.True(svc.SetRole(admin, Ion, AuthRole.Administrator).Ok);
        Assert.True(ion.IsAdministrator);
        var good = File.ReadAllBytes(AccountsPath);

        Edit(l => Of(l, Ion).Role = AuthRole.Operator);
        svc.CheckSession(ion, _card);
        Assert.False(ion.IsAdministrator);
        Edit(l => { Of(l, Ion).Role = AuthRole.Administrator; Of(l, Ion).Person = "Ion Altul"; });
        svc.CheckSession(ion, _card);
        Assert.False(ion.IsAdministrator);
        Assert.Equal(2, Entries(AuthService.AccountsMismatchEvent).Count);                                               // two different lists, one record for each

        File.WriteAllBytes(AccountsPath, good);                                                                          // the backup copy is put back
        svc.CheckSession(ion, _card);
        Assert.True(ion.IsAdministrator);
        Assert.False(ion.AccountsMismatch);
        Assert.True(svc.SetPerson(admin, Ion, "Ion Corectat").Ok);
    }

    /// <summary>The list of yesterday, when he was an administrator, was sealed too; it is not the last one.</summary>
    [Fact]
    public void An_older_list_put_back_is_an_edited_one()
    {
        var (svc, admin, ion) = Station();
        Assert.True(svc.SetRole(admin, Ion, AuthRole.Administrator).Ok);
        var yesterday = File.ReadAllBytes(AccountsPath);
        Assert.True(svc.SetRole(admin, Ion, AuthRole.Operator).Ok);

        File.WriteAllBytes(AccountsPath, yesterday);
        svc.CheckSession(ion, _card);

        Assert.False(ion.IsAdministrator);
        Assert.Equal(AuthService.AccountsMismatchReason, svc.SetAccountDisabled(admin, Ion, true).Reason);
        var said = Entries(AuthService.AccountsMismatchEvent);
        Assert.Equal([Ion, Admin], said.Select(e => e.Account));                                                         // each session that sees it says it once
        Assert.All(said, e => Assert.Contains("rolul, din operator în administrator", e.Detail));
        Assert.Equal("integrity", svc.SignInWithCard(_card).Reason);
    }

    [Fact]
    public void A_list_edited_before_the_start_is_said_at_sign_in_and_accepted_only_with_the_password_and_for_the_list_that_was_shown()
    {
        var before = Station();
        before.Svc.SignOut(before.Admin); before.Svc.SignOut(before.Ion);
        Edit(l =>
        {
            Of(l, Ion).Role = AuthRole.Administrator; Of(l, Ion).Disabled = true; Of(l, Ion).Person = "Ion\r\nAltul";
            l.Accounts.Add(new AuthAccount { Account = @"CORP\nou", Person = "Nou", Role = AuthRole.Administrator, CreatedUtc = T0 });
        });

        var svc = Svc();
        Assert.Equal("integrity", svc.SignInWithCard(_card).Reason);
        var signedIn = svc.SignInWithPassword(Admin, Pw);
        Assert.Contains(signedIn.AllWarnings, w => w.Contains("accounts.json"));
        var admin = signedIn.Session!;
        var said = Assert.Single(Entries(AuthService.AccountsMismatchEvent)).Detail;
        var check = svc.CheckAccounts();
        Assert.Equal(AccountsState.NotTheSealedList, check.State);
        Assert.Equal([$"contul {Ion}: rolul, din operator în administrator", $"contul {Ion}: starea, din activ în dezactivat", $"contul {Ion}: numele persoanei, din „Ion Popescu” în „Ion  Altul”",
            @"cont adăugat: CORP\nou (administrator, activ, 0 carduri)"], check.Differences);
        Assert.All(check.Differences!, d => Assert.Contains(d, said));

        Assert.Equal("wrong_current_password", svc.AcceptCurrentAccountsState(admin, "gresita-gresita-gresita", check.CurrentSha256).Reason);
        Assert.Equal("not_authorized", svc.AcceptCurrentAccountsState(new AuthSessionOf(svc, admin).NotPrimary, Pw, check.CurrentSha256).Reason);
        Edit(l => Of(l, Ion).Disabled = false);                                                                          // changed once more behind the open question
        Assert.Equal("changed_again", svc.AcceptCurrentAccountsState(admin, Pw, check.CurrentSha256).Reason);
        Assert.DoesNotContain(Entries(AuthService.IntegrityAcceptedEvent), e => e.Result == "ok");
        Assert.False(svc.AccountsIntegrityOk);

        var now = svc.CheckAccounts();
        Assert.True(svc.AcceptCurrentAccountsState(admin, Pw, now.CurrentSha256).Ok);
        Assert.True(svc.AccountsIntegrityOk);
        var accepted = Entries(AuthService.IntegrityAcceptedEvent).Single(e => e.Result == "ok");
        Assert.Equal((Admin, now.CurrentSha256), (accepted.Who, accepted.AccountsSha256));
        Assert.Contains(@"cont adăugat: CORP\nou", accepted.Detail);
        Assert.DoesNotContain(Pw, File.ReadAllText(AuditPath));
        Assert.True(svc.SetRole(admin, Ion, AuthRole.Operator).Ok);                                                      // and the ordinary work goes on
        Assert.True(svc.SignInWithCard(_card).Ok);
    }

    /// <summary>The same administrator, in a session that is not the one of the primary administrator.</summary>
    private sealed class AuthSessionOf
    {
        public AuthSession NotPrimary { get; }
        public AuthSessionOf(AuthService svc, AuthSession admin)
        {
            NotPrimary = new(admin.Account, admin.Person, AuthRole.Administrator, false, SignInMode.Card, new string('a', 64), "cititor", T0);
            ((System.Collections.IDictionary)typeof(AuthService).GetField("_sessions", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(svc)!).Add(NotPrimary.Id, NotPrimary);
        }
    }

    [Fact]
    public void Wrong_passwords_at_the_acceptance_are_counted_and_block_like_at_sign_in()
    {
        var (svc, admin, _) = Station();
        Edit(l => Of(l, Ion).Role = AuthRole.Administrator);
        var sha = svc.CheckAccounts().CurrentSha256;
        for (int i = 1; i < svc.Policy.LockoutThreshold; i++) Assert.Equal("wrong_current_password", svc.AcceptCurrentAccountsState(admin, "gresita-gresita-gresita", sha).Reason);
        Assert.Equal("locked_out", svc.AcceptCurrentAccountsState(admin, "gresita-gresita-gresita", sha).Reason);
        Assert.Equal("locked_out", svc.AcceptCurrentAccountsState(admin, Pw, sha).Reason);
        Assert.False(svc.AccountsIntegrityOk);
    }

    [Fact]
    public void A_list_in_which_nobody_is_left_an_administrator_is_not_accepted()
    {
        var (svc, admin, _) = Station();
        var good = File.ReadAllBytes(AccountsPath);
        Edit(l => Of(l, Admin).Role = AuthRole.Operator);
        var r = svc.AcceptCurrentAccountsState(admin, Pw, svc.CheckAccounts().CurrentSha256);
        Assert.Equal("primary_lowered", r.Reason);
        Assert.Contains("copia de siguranță", r.Message);
        File.WriteAllBytes(AccountsPath, good);
        Assert.True(svc.AccountsIntegrityOk);
    }

    /// <summary>The copy the differences are told from is itself a file: an edited one has another fingerprint than the audit has, and is not used.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Without_a_trustworthy_copy_the_application_says_that_it_cannot_tell_what_differs(bool edited)
    {
        var (svc, _, ion) = Station();
        var copy = Path.Combine(_dir, AuthService.SealedCopyFileName);
        Edit(l => Of(l, Ion).Role = AuthRole.Administrator);
        if (edited) File.Copy(AccountsPath, copy, overwrite: true); else File.Delete(copy);
        svc.CheckSession(ion, _card);
        Assert.Null(svc.CheckAccounts().Differences);
        Assert.Contains("nu se poate spune ce diferă", Assert.Single(Entries(AuthService.AccountsMismatchEvent)).Detail);
        Assert.False(ion.IsAdministrator);
    }

    [Fact]
    public void A_list_rewritten_without_any_change_says_so_and_a_store_without_the_copy_makes_it_at_the_first_good_check()
    {
        var (svc, admin, _) = Station();
        var copy = Path.Combine(_dir, AuthService.SealedCopyFileName);
        File.Delete(copy);                                                                                               // a store made before this version
        Assert.True(Svc().AccountsIntegrityOk);
        Assert.Equal(File.ReadAllBytes(AccountsPath), File.ReadAllBytes(copy));
        File.AppendAllText(AccountsPath, "\n");
        Assert.Equal("conturile, rolurile, stările și cardurile sunt aceleași; diferă numai scrierea fișierului", Assert.Single(svc.CheckAccounts().Differences!));
        Assert.Equal(AuthService.AccountsMismatchReason, svc.SetPerson(admin, Ion, "Altul").Reason);
    }

    /// <summary>Another copy of the application has sealed a newer list, and the one this copy knew as good was put back: it is an old one, for the actions and then for the periodic check.</summary>
    [Fact]
    public void The_list_this_copy_sealed_is_not_good_any_more_when_another_copy_sealed_a_newer_one()
    {
        var (svc, admin, ion) = Station();
        var known = File.ReadAllBytes(AccountsPath);
        var other = Svc();
        Assert.True(other.SetPerson(other.SignInWithPassword(Admin, Pw).Session!, Ion, "Ion Corectat").Ok);
        File.WriteAllBytes(AccountsPath, known);

        Assert.Equal(AuthService.AccountsMismatchReason, svc.SetRole(admin, Ion, AuthRole.Administrator).Reason);
        Assert.Equal(known, File.ReadAllBytes(AccountsPath));
        Assert.Equal(SessionStatus.Active, svc.CheckSession(ion, _card));
        Assert.True(ion.AccountsMismatch);
    }

    /// <summary>A copy of the application under another Windows account writes the list a moment before it seals it: that is not an edit, and no record says that it was.</summary>
    [Fact]
    public void A_list_being_written_by_another_copy_of_the_application_is_not_taken_for_an_edit()
    {
        var (svc, _, ion) = Station();
        Edit(l => Of(l, Ion).Role = AuthRole.Administrator);
        svc.Settle = () => new HashChain(AuditPath).Append(new AuthAuditEntry("auth.role_changed", Admin, Ion, "", "", "ok", "role_change", _now, "", Hashing.Sha256File(AccountsPath)));
        Assert.Equal(SessionStatus.Active, svc.CheckSession(ion, _card));
        Assert.True(ion.IsAdministrator);                                                                                // changed by an administrator there, sealed there
        Assert.Empty(Entries(AuthService.AccountsMismatchEvent));
    }

    [Theory]
    [InlineData("""{"accounts":[null]}""")]
    [InlineData("""{"accounts":null}""")]
    [InlineData("""{"accounts":[{"account":null,"isPrimaryAdmin":true,"role":"ADMINISTRATOR"}]}""")]
    [InlineData("""{"accounts":[{"account":"CORP\\admin","isPrimaryAdmin":true,"role":"ADMINISTRATOR","cards":[null]}]}""")]
    public void A_list_with_holes_is_damaged_and_gives_nothing(string text)
    {
        var (svc, admin, _) = Station();
        File.WriteAllText(AccountsPath, text);
        Assert.Equal("conținutul este deteriorat", svc.AccountsProblem);
        Assert.Equal(AuthService.AccountsUnreadableReason, svc.SetRole(admin, Ion, AuthRole.Administrator).Reason);
        Assert.Equal(text, File.ReadAllText(AccountsPath));
        Assert.Equal(SessionStatus.Active, svc.CheckSession(admin, null));
        Assert.False(svc.AccountsIntegrityOk);
    }

    // ───────────── the ordinary day, with a file nobody touched ─────────────

    [Fact]
    public void An_ordinary_day_creates_signs_in_changes_the_role_and_disables_without_a_single_warning()
    {
        var (svc, admin, ion) = Station();
        Assert.Equal(SessionStatus.Active, svc.CheckSession(admin, null));
        Assert.True(svc.SetRole(admin, Ion, AuthRole.Administrator).Ok);
        Assert.Equal(SessionStatus.Active, svc.CheckSession(ion, _card));
        Assert.True(ion.IsAdministrator);
        Assert.True(svc.CreateAccount(ion, @"CORP\maria", "Maria", AuthRole.Operator).Ok);                                // the second administrator works too
        Assert.True(svc.SetPerson(ion, @"CORP\maria", "Maria Ionescu").Ok);
        Assert.True(svc.SetRole(admin, Ion, AuthRole.Operator).Ok);
        Assert.Equal(SessionStatus.Active, svc.CheckSession(ion, _card));
        Assert.False(ion.IsAdministrator);
        Assert.True(svc.SetAccountDisabled(admin, Ion, true).Ok);
        Assert.Equal(SessionStatus.Ended, svc.CheckSession(ion, _card));
        Assert.Equal("account_disabled", svc.SignInWithCard(_card).Reason);
        Assert.True(svc.SetAccountDisabled(admin, Ion, false).Ok);
        Assert.True(svc.SignInWithCard(_card).Ok);
        Assert.True(svc.AccountsIntegrityOk);
        Assert.Empty(Entries(AuthService.AccountsMismatchEvent));
        Assert.Equal(Hashing.Sha256File(AccountsPath), LastVouched);
        Assert.Equal(ChainStatus.Valid, svc.VerifyAudit().Status);
        var again = Svc();                                                                                               // the next start
        Assert.Empty(again.SignInWithPassword(Admin, Pw).AllWarnings);
        Assert.True(again.SignInWithCard(_card).Ok);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void An_account_without_the_name_of_the_person_is_not_created(string person)
    {
        var svc = Svc();
        Assert.Equal("bad_person", svc.CreatePrimaryAdmin(Admin, person, Pw).Reason);
        Assert.Equal(AuthSetupState.FirstRun, svc.SetupState);
        Assert.True(svc.CreatePrimaryAdmin(Admin, "Administrator Principal", Pw).Ok);
        var admin = svc.SignInWithPassword(Admin, Pw).Session!;
        var r = svc.CreateAccount(admin, Ion, person, AuthRole.Operator);
        Assert.Equal("bad_person", r.Reason);
        Assert.Contains("numele și prenumele", r.Message);
        Assert.Null(svc.Find(Ion));
    }

    // ───────────── the audit itself is broken: a separate decision ─────────────

    /// <summary>What a person without the sealing key can do: edit the list and add an entry with a correctly computed chain that vouches for it.</summary>
    private void ForgeAnEntryFor(Action<AccountsFile> change)
    {
        Edit(change);
        var copy = Path.Combine(_dir, "fals.jsonl");
        File.Copy(AuditPath, copy);
        new HashChain(copy).Append(new AuthAuditEntry("auth.role_changed", Admin, Ion, "", "", "ok", "role_change", _now, "", Hashing.Sha256File(AccountsPath)));
        File.Copy(copy, AuditPath, overwrite: true);
        File.Delete(copy);
    }

    [Fact]
    public void Accepting_the_accounts_does_not_reseal_a_broken_audit_and_the_second_decision_does()
    {
        var (svc, admin, ion) = Station();
        ForgeAnEntryFor(l => Of(l, Ion).Role = AuthRole.Administrator);
        svc.CheckSession(ion, _card);
        Assert.False(ion.IsAdministrator);
        var check = svc.CheckAccounts();
        Assert.Equal((AccountsState.AuditBroken, false, true), (check.State, check.Ok, check.Differences is null));
        Assert.Contains("jurnalul de audit al autentificării este rupt", svc.SetAccountDisabled(admin, Ion, true).Message);

        var accepted = svc.AcceptCurrentAccountsState(admin, Pw, check.CurrentSha256);
        Assert.True(accepted.Ok);
        Assert.Contains("rămâne însă rupt", accepted.Message);
        Assert.Equal(ChainStatus.Broken, svc.VerifyAudit().Status);                                                       // not with the same click
        Assert.False(svc.AccountsIntegrityOk);
        Assert.Equal("integrity", svc.SignInWithCard(_card).Reason);
        Assert.True(svc.CheckAccounts().Accepted);
        Assert.True(svc.SetRole(admin, Ion, AuthRole.Operator).Ok);                                                      // he may correct the list he answers for
        Assert.True(svc.CheckAccounts().Accepted);

        Assert.Equal("wrong_current_password", svc.ResealAudit(admin, "gresita-gresita-gresita").Reason);
        Assert.Equal(ChainStatus.Broken, svc.VerifyAudit().Status);
        Assert.True(svc.ResealAudit(admin, Pw).Ok);
        Assert.Equal(ChainStatus.Valid, svc.VerifyAudit().Status);
        Assert.True(svc.AccountsIntegrityOk);
        Assert.Contains("lanț rupt la Seq", Assert.Single(Entries(AuthService.AuditResealedEvent), e => e.Result == "ok").Detail);
        Assert.True(svc.SignInWithCard(_card).Ok);
    }

    /// <summary>The forged entry vouches for the edited list. Resealing the audit alone must not turn it into the truth.</summary>
    [Fact]
    public void Resealing_the_audit_alone_accepts_no_list()
    {
        var (svc, admin, ion) = Station();
        ForgeAnEntryFor(l => Of(l, Ion).Role = AuthRole.Administrator);

        var resealed = svc.ResealAudit(admin, Pw);
        Assert.True(resealed.Ok, resealed.Message);
        Assert.Contains("Lista conturilor nu este acceptată prin aceasta", resealed.Message);
        Assert.Equal(ChainStatus.Valid, svc.VerifyAudit().Status);
        Assert.False(svc.AccountsIntegrityOk);
        Assert.Equal(AccountsState.NoneVouchedFor, svc.CheckAccounts().State);
        svc.CheckSession(ion, _card);
        Assert.False(ion.IsAdministrator);
        Assert.Equal(AuthService.AccountsMismatchReason, svc.SetAccountDisabled(admin, Ion, true).Reason);
        Assert.Equal("integrity", svc.SignInWithCard(_card).Reason);

        Assert.True(svc.AcceptCurrentAccountsState(admin, Pw, svc.CheckAccounts().CurrentSha256).Ok);
        Assert.True(svc.AccountsIntegrityOk);
        Assert.True(svc.SignInWithCard(_card).Ok);
    }

    [Fact]
    public void An_audit_with_an_entry_changed_in_the_middle_cannot_be_resealed_and_the_accepted_list_can_still_be_administered()
    {
        var (svc, admin, _) = Station();
        File.WriteAllText(AuditPath, File.ReadAllText(AuditPath).Replace("Ion Popescu", "Ion Altul").Replace("\"password\"", "\"card\""));
        Assert.Equal(ChainStatus.Broken, svc.VerifyAudit().Status);
        var before = File.ReadAllLines(AuditPath).Length;
        var r = svc.ResealAudit(admin, Pw);
        Assert.Equal("chain_broken", r.Reason);
        Assert.Equal(before, File.ReadAllLines(AuditPath).Length);                                                        // nothing is written that says it was
        Assert.True(svc.AcceptCurrentAccountsState(admin, Pw, svc.CheckAccounts().CurrentSha256).Ok);
        Assert.True(svc.CreateAccount(admin, @"CORP\maria", "Maria", AuthRole.Operator).Ok);
        Edit(l => Of(l, @"CORP\maria").Role = AuthRole.Administrator);
        Assert.Equal(AuthService.AccountsMismatchReason, svc.SetPerson(admin, Ion, "Altul").Reason);                      // an edit after the acceptance is an edit again
        Assert.False(svc.AccountsIntegrityOk);
    }

    [Fact]
    public void The_differences_are_told_for_accounts_cards_and_the_primary_administrator_and_cut_when_too_many()
    {
        CardBinding Card(char c, bool disabled = false, string by = "x") => new() { Sha256Thumbprint = new string(c, 64), Disabled = disabled, EnrolledBy = by };
        var before = new AccountsFile { Accounts = [new() { Account = "a", Person = "A", Role = AuthRole.Administrator, IsPrimaryAdmin = true, Cards = [Card('1'), Card('2'), Card('3')] }, new() { Account = "b", Person = "B" }] };
        var now = new AccountsFile
        {
            Accounts = [new() { Account = "A", Person = "A", Role = AuthRole.Administrator, Cards = [Card('1', true), Card('3', by: "y"), Card('4')] }, new() { Account = "a", Person = null!, IsPrimaryAdmin = true },
                        new() { Account = "c", Person = new string('x', 500), CreatedUtc = T0 }],
        };
        Assert.Equal(["contul A: numele contului era scris „a”", "contul A: nu mai este administrator principal", "contul A: cardul amprenta 1111111111111111, din activ în dezactivat",
            "contul A: datele cardului amprenta 3333333333333333", "contul A: card adăugat (amprenta 4444444444444444)", "contul A: card scos (amprenta 2222222222222222)",
            "cont adăugat: a (operator, activ, 0 carduri)", "cont adăugat: c (operator, activ, 0 carduri)", "cont scos din listă: b (operator)"], AccountsDifferences.Between(before, now));

        var many = AccountsDifferences.Between(new AccountsFile(), new AccountsFile { Accounts = [.. Enumerable.Range(1, 65).Select(i => new AuthAccount { Account = "cont" + i })] });
        Assert.Equal(AccountsDifferences.MostSentences + 1, many.Count);
        Assert.Equal("și încă 25 de diferențe", many[^1]);
        Assert.Equal("conturile, rolurile, stările și cardurile sunt aceleași; diferă ordinea lor sau versiunea listei",
            Assert.Single(AccountsDifferences.Between(before, new AccountsFile { Accounts = [before.Accounts[1], before.Accounts[0]] })));
        var longName = Assert.Single(AccountsDifferences.Between(new AccountsFile { Accounts = [new() { Account = "c", Person = "scurt" }] }, new AccountsFile { Accounts = [new() { Account = "c", Person = new string('x', 500) }] }));
        Assert.True(longName.Length < 130, longName);
    }

    [Fact]
    public void An_audit_that_cannot_be_read_now_is_an_answer_for_the_page_and_nothing_can_be_accepted()
    {
        var (svc, admin, _) = Station();
        File.Delete(AuditPath);
        Directory.CreateDirectory(AuditPath);                    // as with a folder or rights that Windows refuses to open
        var check = svc.CheckAccounts();
        Assert.Equal((AccountsState.AuditUnreadable, false, false, false), (check.State, check.Ok, check.MayAdminister, check.AuditBroken));
        Assert.StartsWith("Jurnalul de audit al autentificării nu poate fi citit acum (", check.Problem);
        Assert.EndsWith("), deci nu poate confirma lista conturilor.", check.Problem);
        Assert.StartsWith("nu poate fi citit acum (", check.Audit.Message);
        Assert.NotNull(check.Unusable);
        Assert.ThrowsAny<Exception>(() => svc.AcceptCurrentAccountsState(admin, Pw, check.CurrentSha256));     // a decision that cannot be recorded is not taken
        Directory.Delete(AuditPath);
    }
}
