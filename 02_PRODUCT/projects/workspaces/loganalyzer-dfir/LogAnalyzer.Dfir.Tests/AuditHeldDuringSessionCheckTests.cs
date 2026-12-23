using System.Security.Cryptography;
using LogAnalyzer.Dfir.Auth;
using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.IO;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>
/// R15A-3, review of 22.12.2026: the list of accounts has changed and another program (a backup, an antivirus) holds the sealed audit. The periodic check of the session threw, the guard fails
/// closed, and the application ended with the unsaved work. A check that could not be made is now counted and made again, as for a list that cannot be read; it never says „yes”.
/// </summary>
[Collection("ChainTiming")]     // it lowers how long a held file is waited for, which is one value for the whole process
public sealed class AuditHeldDuringSessionCheckTests : IDisposable
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 23, 9, 0, 0, TimeSpan.Zero);
    private const string Pw = "Corect-Cal-Baterie-Agrafa-77", Admin = @"CORP\admin", Ion = @"CORP\ion";
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "la-audit-held-" + Guid.NewGuid().ToString("N"));
    private readonly TestCa _ca = new("Test Org CA", T0.AddYears(-2), T0.AddYears(5));
    private readonly SoftwareCardProvider _card = new();
    private readonly byte[] _key = RandomNumberGenerator.GetBytes(32);
    private readonly int _attempts = HashChain.SharingAttempts;

    public AuditHeldDuringSessionCheckTests()
    {
        Directory.CreateDirectory(_dir);
        HashChain.SharingAttempts = 2;
    }

    public void Dispose()
    {
        HashChain.SharingAttempts = _attempts;
        _ca.Dispose();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private AuthService Svc() => new(_dir, false, () => T0, AuthStoreSecurity.ForTests(StoreAclResult.Ok, _key), monotonicMs: () => 0) { Settle = () => { } };
    private string AccountsPath => Path.Combine(_dir, AuthService.AccountsFileName);
    private string AuditPath => Path.Combine(_dir, AuthService.AuditFileName);
    private FileStream HoldTheAudit() => new(AuditPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

    /// <summary>The program that held the audit lets it go once this has happened to the session, so that the record of it can be written.</summary>
    private static Task LetGo(FileStream held, Func<bool> when) => Task.Run(async () =>
    {
        for (int i = 0; i < 4000 && !when(); i++) await Task.Delay(5);
        held.Dispose();
    });

    private AuthAuditEntry LastRecord => Json.ReadLines<AuthAuditEntry>(AuditPath).Last();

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

    private void Edit(Action<AuthAccount> change, string account = Ion)
    {
        var list = Json.Read<AccountsFile>(AccountsPath);
        change(list.Accounts.Single(a => a.Account == account));
        Json.Write(AccountsPath, list);
    }

    [Fact]
    public void The_check_is_made_again_the_session_goes_on_and_a_right_comes_only_when_the_audit_has_answered()
    {
        var (svc, _, ion) = Station();
        var other = Svc();                                                                     // the copy of the application under another Windows account
        Assert.True(other.SetRole(other.SignInWithPassword(Admin, Pw).Session!, Ion, AuthRole.Administrator).Ok);

        for (int round = 0; round < 2; round++)                                                // an answer in between starts the count over
        {
            using (HoldTheAudit())
                for (int i = 1; i < AuthService.MaxUnreadableChecks; i++)
                {
                    Assert.Equal(SessionStatus.Active, svc.CheckSession(ion, _card));
                    if (round == 0) Assert.Equal(AuthRole.Operator, ion.Role);                 // the list says administrator, the audit could not be asked
                }
            Assert.Equal(SessionStatus.Active, svc.CheckSession(ion, _card));
            Assert.Equal(AuthRole.Administrator, ion.Role);
            Assert.True(other.SetPerson(other.SignInWithPassword(Admin, Pw).Session!, Ion, "Ion Popescu " + round).Ok);
        }
        Assert.False(ion.Locked || ion.Ended);
        Assert.Equal(ChainStatus.Valid, svc.VerifyAudit().Status);
    }

    [Fact]
    public void Lock_now_is_the_same_lock_with_its_own_reason_and_opens_only_by_unlocking()
    {
        var (svc, _, ion) = Station();
        svc.LockNow(ion);
        Assert.True(ion.Locked);
        Assert.Equal(("auth.session_locked", AuthService.ManualLockReason, AuthService.ManualLockReason), (LastRecord.Event, LastRecord.Reason, ion.LockReason));
        Assert.Equal(SessionStatus.Locked, svc.CheckSession(ion, _card));
        Assert.Equal("not_signed_in", svc.CreateAccount(ion, "x", "X", AuthRole.Administrator).Reason);
        svc.LockNow(ion);                                                     // already locked: nothing changes
        Assert.Equal(AuthService.ManualLockReason, ion.LockReason);
        Assert.Equal(ChainStatus.Valid, svc.VerifyAudit().Status);
    }

    [Fact]
    public async Task A_held_audit_that_lasts_locks_the_session_says_why_and_never_ends_it()
    {
        var (svc, _, ion) = Station();
        Edit(a => a.Role = AuthRole.Administrator);
        using (var held = HoldTheAudit())
        {
            for (int i = 1; i < AuthService.MaxUnreadableChecks; i++) Assert.Equal(SessionStatus.Active, svc.CheckSession(ion, _card));
            var freed = LetGo(held, () => ion.Locked);
            Assert.Equal(SessionStatus.Locked, svc.CheckSession(ion, _card));
            await freed;
        }
        Assert.False(ion.Ended);
        Assert.Equal(("auth.session_locked", AuthService.AuditUnreadableReason, AuthService.AuditUnreadableReason), (LastRecord.Event, LastRecord.Reason, ion.LockReason));
        Assert.Equal("not_signed_in", svc.CreateAccount(ion, "x", "X", AuthRole.Administrator).Reason);
        Assert.Equal(SessionStatus.Locked, svc.CheckSession(ion, _card));                      // it does not open by itself
        Assert.Equal(AuthRole.Operator, ion.Role);
        Assert.True(ion.AccountsMismatch);                                                     // the audit, asked again, says no
    }

    [Fact]
    public async Task A_right_taken_away_counts_at_once_even_while_the_audit_is_held()
    {
        var (svc, admin, ion) = Station();
        Assert.True(svc.SetRole(admin, Ion, AuthRole.Administrator).Ok);
        Assert.Equal(SessionStatus.Active, svc.CheckSession(ion, _card));
        Assert.True(ion.IsAdministrator);

        Edit(a => a.Role = AuthRole.Operator);
        using var held = HoldTheAudit();
        Assert.Equal(SessionStatus.Active, svc.CheckSession(ion, _card));
        Assert.Equal(AuthRole.Operator, ion.Role);
        Edit(a => a.Disabled = true);
        var freed = LetGo(held, () => ion.Ended);
        Assert.Equal(SessionStatus.Ended, svc.CheckSession(ion, _card));
        await freed;
        Assert.Equal(("auth.session_ended", "account_disabled"), (LastRecord.Event, LastRecord.Reason));
    }
}
