using System.Security.Cryptography;
using LogAnalyzer.Dfir.Auth;
using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.IO;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>
/// Tester T6, 23.12.2026, finding 2: whoever deleted the data folder got „Prima pornire” and a clean station, and the application itself wrote over the witness that knew of 53 entries. The
/// key and the witness are real files here, so what is deleted is what a Windows administrator deletes.
/// </summary>
[Collection("ChainTiming")]
public sealed class EarlierAuditTests : IDisposable
{
    private const string Pw = "Corect-Cal-Baterie-Agrafa-77", Admin = @"CORP\admin";
    private readonly string _root = Path.Combine(Path.GetTempPath(), "la-earlier-" + Guid.NewGuid().ToString("N"));
    private DateTimeOffset _now = new(2026, 12, 23, 2, 41, 0, TimeSpan.Zero);

    private string AuthDir => Path.Combine(_root, "auth");
    private string WitnessDir => Path.Combine(_root, "witness");
    private string AuditPath => Path.Combine(AuthDir, AuthService.AuditFileName);
    private string AccountsPath => Path.Combine(AuthDir, AuthService.AccountsFileName);
    private string KeyPath => Path.Combine(AuthDir, AuthStoreProtection.KeyFileName);

    public EarlierAuditTests() => Directory.CreateDirectory(_root);
    public void Dispose() { try { Directory.Delete(_root, true); } catch (IOException) { } }

    /// <summary>A start of the application, as App does it: the first entry is written before the licence and before the key, then the accounts are opened.</summary>
    private AuthService Start(bool witnessHeld = false)
    {
        if (!File.Exists(AuditPath))
        {
            // written elsewhere and put in place: in this process the path is still registered with the key of the start before
            var first = Path.Combine(_root, "first-" + Guid.NewGuid().ToString("N") + ".jsonl");
            Assert.True(AppInstallDate.RecordFirstStart(first, _now));
            Directory.CreateDirectory(AuthDir);
            File.Move(first, AuditPath);
        }
        return new AuthService(AuthDir, clock: () => _now, security: new AuthStoreSecurity
        {
            CheckAcl = _ => StoreAclResult.Ok,
            ChainKey = _ =>
            {
                if (File.Exists(KeyPath)) return (File.ReadAllBytes(KeyPath), false);
                var key = RandomNumberGenerator.GetBytes(32);
                File.WriteAllBytes(KeyPath, key);
                return (key, true);
            },
            Witness = log => witnessHeld ? new HeldWitness(new FileHeadWitness(WitnessDir, log)) : new FileHeadWitness(WitnessDir, log),
        }) { Settle = () => { } };
    }

    /// <summary>Another program holds the witness file: it can be read and not renamed.</summary>
    private sealed class HeldWitness(FileHeadWitness file) : IHeadWitness
    {
        public (long Seq, string Hash, string Mac)? Read() => file.Read();
        public void Write(long seq, string hash, string mac) => file.Write(seq, hash, mac);
        public IReadOnlyList<WitnessTrace> Traces() => file.Traces();
        public void KeepAside(bool changedOutside) => throw new IOException("held");
    }

    /// <summary>A station used for a while: the primary administrator exists and the audit has exactly <paramref name="entries"/> entries.</summary>
    private void Used(int entries = 53)
    {
        var svc = Start();
        Assert.Null(svc.EarlierUseNotice);                                                             // a new station: nothing is said
        Assert.True(svc.CreatePrimaryAdmin(Admin, "Ion Popescu", Pw).Ok);
        Assert.DoesNotContain(Audit, e => e.Event == AppInstallDate.StoreReinitialisedEvent);          // nor written: it was the first administrator
        for (long i = new HashChain(AuditPath).Head().Seq; i < entries; i++) svc.AuditOperation(null, "test.op", "x");
        Assert.Equal(ChainStatus.Valid, svc.VerifyAudit().Status);
        Assert.Equal(entries, new HashChain(AuditPath).Head().Seq);
        File.SetLastWriteTimeUtc(Witness, _now.UtcDateTime);
        _now = _now.AddHours(3);
    }

    private string Witness => Assert.Single(Directory.GetFiles(WitnessDir, "*.witness"));
    private string[] Kept => Directory.GetFiles(WitnessDir, "*.anterior-*");
    private List<AuthAuditEntry> Audit => Json.ReadLines<AuthAuditEntry>(AuditPath).ToList();

    private const string Was53 = "Pe această stație a existat un jurnal de audit cu cel puțin 53 de intrări, ultima din 23.12.2026 04:41, ora României. Acum lipsește, în întregime sau în parte.";

    [Fact]
    public void Everything_deleted_is_said_on_the_first_window_written_first_under_the_new_seal_and_the_old_witness_is_kept()
    {
        Used();
        var old = File.ReadAllBytes(Witness);
        Directory.Delete(AuthDir, true);

        var svc = Start();
        Assert.Equal(AuthSetupState.FirstRun, svc.SetupState);
        Assert.StartsWith(Was53, svc.EarlierUseNotice);
        Assert.Contains("de exemplu la o reinstalare, puteți continua", svc.EarlierUseNotice);
        Assert.EndsWith("Constatarea este scrisă în jurnalul de audit.", svc.EarlierUseNotice);
        Assert.DoesNotContain("a mai avut conturi", svc.EarlierUseNotice);                             // not known from a witness
        Assert.Equal([AppInstallDate.FirstStartEvent, EarlierAudit.Event, "auth.chain_sealed"], Audit.Select(e => e.Event));
        Assert.Contains("cel puțin 53 de intrări, ultima din 2026-12-23 02:41 UTC", Audit[1].Detail);
        Assert.Equal(old, File.ReadAllBytes(Assert.Single(Kept)));
        Assert.Contains(Path.GetFileName(Kept[0]), Audit[1].Detail);
        Assert.Equal(ChainStatus.Valid, svc.VerifyAudit().Status);
        Assert.StartsWith("Pe această stație a existat un jurnal de audit cu cel puțin 53 de intrări", Assert.Single(EarlierAudit.WrittenIn(AuditPath)));

        // the window was closed without an administrator: the next one says it again, the audit does not
        svc = Start();
        Assert.StartsWith(Was53, svc.EarlierUseNotice);
        Assert.Single(Audit, e => e.Event == EarlierAudit.Event);

        // not a lock: the new administrator works, and the next starts say it no more at sign-in, but the account page still has it
        Assert.True(svc.CreatePrimaryAdmin("altcineva", "Alt Administrator", Pw).Ok);
        Assert.True(svc.SignInWithPassword("altcineva", Pw).Ok);
        svc = Start();
        Assert.Null(svc.EarlierUseNotice);
        Assert.Equal(Was53, Assert.Single(svc.EarlierAudits).Sentence);
        Assert.Single(Audit, e => e.Event == EarlierAudit.Event);
        Assert.Single(Kept);
        Assert.Equal(ChainStatus.Valid, svc.VerifyAudit().Status);
    }

    [Fact]
    public void Deleting_everything_twice_keeps_both_witnesses_and_the_third_audit_names_both()
    {
        Used();
        Directory.Delete(AuthDir, true);
        var second = Start();
        Assert.True(second.CreatePrimaryAdmin("altcineva", "Alt Administrator", Pw).Ok);
        var entries = new HashChain(AuditPath).Head().Seq;
        Directory.Delete(AuthDir, true);

        var third = Start();
        Assert.Equal([entries, 53L], third.EarlierAudits.Select(e => e.Entries).Order());
        Assert.Equal(2, Audit.Count(e => e.Event == EarlierAudit.Event));
        Assert.Equal(2, Kept.Length);
    }

    [Fact]
    public void Only_the_accounts_deleted_is_said_and_the_last_list_is_kept()
    {
        Used();
        var sealedCopy = File.ReadAllBytes(Path.Combine(AuthDir, AuthService.SealedCopyFileName));
        File.Delete(AccountsPath);
        File.Delete(Path.Combine(AuthDir, AuthService.PasswordFileName));

        var svc = Start();
        Assert.StartsWith("Pe această stație aplicația a mai avut conturi, dar lista lor nu mai este aici.", svc.EarlierUseNotice);
        Assert.DoesNotContain("a existat un jurnal", svc.EarlierUseNotice);                            // the audit is here, whole
        Assert.DoesNotContain("Constatarea este scrisă", svc.EarlierUseNotice);                        // nothing was written yet
        Assert.Empty(svc.EarlierAudits);
        Assert.True(svc.CreatePrimaryAdmin("altcineva", "Alt Administrator", Pw).Ok);
        Assert.Single(Audit, e => e.Event == AppInstallDate.StoreReinitialisedEvent);
        Assert.Equal(sealedCopy, File.ReadAllBytes(Assert.Single(Directory.GetFiles(AuthDir, "accounts.sealed.anterior-*.json"))));
        Assert.Equal(ChainStatus.Valid, svc.VerifyAudit().Status);
        Assert.Empty(Kept);
    }

    [Fact]
    public void Only_the_key_deleted_is_said_as_such_never_as_a_lost_audit()
    {
        Used();
        File.Delete(KeyPath);

        var svc = Start();
        Assert.Equal("Cheia cu care se sigilează jurnalul de audit lipsea și a fost făcută din nou. Dacă nu știți de ce, anunțați persoana care răspunde de securitatea stației. "
            + "Constatarea este scrisă în jurnalul de audit.", svc.EarlierUseNotice);
        Assert.Empty(svc.EarlierAudits);
        Assert.Equal("auth.chain_key_made_again", Audit[^1].Event);
        Assert.Equal(ChainStatus.Broken, svc.VerifyAudit().Status);                                    // as before: nobody but the primary administrator makes it good
        Assert.Empty(Kept);

        var admin = svc.SignInWithPassword(Admin, Pw).Session!;
        Assert.True(svc.AcceptCurrentAccountsState(admin, Pw, svc.CheckAccounts().CurrentSha256).Ok);
        Assert.True(svc.ResealAudit(admin, Pw).Ok);
        Assert.Equal(ChainStatus.Valid, svc.VerifyAudit().Status);
        Assert.Empty(svc.EarlierAudits);
        Assert.Null(Start().EarlierUseNotice);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Only_the_audit_deleted_is_said_at_the_sign_in_and_after_the_reseal_the_old_witness_is_still_there(bool withItsSeal)
    {
        Used();
        var old = File.ReadAllBytes(Witness);
        File.Delete(AuditPath);
        if (withItsSeal) File.Delete(HashChain.HeadPath(AuditPath));

        var svc = Start();
        Assert.Equal(AuthSetupState.Ready, svc.SetupState);
        Assert.StartsWith(Was53 + " Dacă nu știți de ce", svc.EarlierUseNotice);
        Assert.Single(Audit, e => e.Event == EarlierAudit.Event);
        Assert.Equal(ChainStatus.Broken, svc.VerifyAudit().Status);
        Assert.Equal(old, File.ReadAllBytes(Witness));

        var admin = svc.SignInWithPassword(Admin, Pw).Session!;
        Assert.True(svc.AcceptCurrentAccountsState(admin, Pw, svc.CheckAccounts().CurrentSha256).Ok);
        Assert.True(svc.ResealAudit(admin, Pw).Ok);
        Assert.Equal(ChainStatus.Valid, svc.VerifyAudit().Status);
        Assert.Equal(old, File.ReadAllBytes(Assert.Single(Kept)));
        Assert.Equal(Was53, Assert.Single(svc.EarlierAudits).Sentence);
        Assert.Single(Audit, e => e.Event == EarlierAudit.Event);                                      // the same one: written once
    }

    [Fact]
    public void Everything_deleted_with_the_witness_too_says_nothing_because_nothing_is_known()
    {
        Used();
        Directory.Delete(AuthDir, true);
        Directory.Delete(WitnessDir, true);

        var svc = Start();
        Assert.Null(svc.EarlierUseNotice);
        Assert.Empty(svc.EarlierAudits);
        Assert.Equal([AppInstallDate.FirstStartEvent, "auth.chain_sealed"], Audit.Select(e => e.Event));
        Assert.True(svc.CreatePrimaryAdmin(Admin, "Ion Popescu", Pw).Ok);
        Assert.DoesNotContain(Audit, e => e.Event == AppInstallDate.StoreReinitialisedEvent);
        Assert.Equal(ChainStatus.Valid, svc.VerifyAudit().Status);
    }

    [Fact]
    public void A_witness_that_cannot_be_put_aside_is_told_all_the_same_and_is_never_written_over()
    {
        Used();
        var old = File.ReadAllBytes(Witness);
        Directory.Delete(AuthDir, true);

        var svc = Start(witnessHeld: true);
        Assert.StartsWith(Was53, svc.EarlierUseNotice);
        Assert.Single(Audit, e => e.Event == EarlierAudit.Event);
        Assert.True(svc.CreatePrimaryAdmin("altcineva", "Alt Administrator", Pw).Ok);
        Assert.Equal(old, File.ReadAllBytes(Witness));
        Assert.Equal(ChainStatus.Broken, svc.VerifyAudit().Status);                                    // not sealed over it: the primary administrator decides, as for any broken audit
        Assert.Empty(Kept);

        svc = Start();
        var admin = svc.SignInWithPassword("altcineva", Pw).Session!;
        Assert.True(svc.AcceptCurrentAccountsState(admin, Pw, svc.CheckAccounts().CurrentSha256).Ok);
        Assert.True(svc.ResealAudit(admin, Pw).Ok);
        Assert.Equal(ChainStatus.Valid, svc.VerifyAudit().Status);
        Assert.Equal(old, File.ReadAllBytes(Assert.Single(Directory.GetFiles(WitnessDir, "*.*-*"))));  // kept beside the new one after all
    }

    /// <summary>The way around the seal: cut the audit, delete the key and the seal, start. The start used to seal what it found, as at the first key.</summary>
    [Fact]
    public void An_audit_cut_short_is_not_made_good_by_deleting_its_key()
    {
        Used();
        File.WriteAllLines(AuditPath, File.ReadAllLines(AuditPath).Take(20));
        File.Delete(KeyPath);
        File.Delete(HashChain.HeadPath(AuditPath));

        var svc = Start();
        Assert.StartsWith(Was53, svc.EarlierUseNotice);
        Assert.Equal(ChainStatus.Broken, svc.VerifyAudit().Status);
        Assert.DoesNotContain(Audit, e => e.Event == "auth.chain_sealed" && e.WhenUtc == _now);
        Assert.False(svc.AccountsIntegrityOk);
    }

    /// <summary>The key and the seal lost, the audit whole: the start says so and seals nothing; the primary administrator does, with his password.</summary>
    [Fact]
    public void A_whole_audit_that_lost_its_key_and_its_seal_waits_for_the_primary_administrator()
    {
        Used();
        File.Delete(KeyPath);
        File.Delete(HashChain.HeadPath(AuditPath));

        var svc = Start();
        Assert.StartsWith(KeyMadeAgain, svc.EarlierUseNotice);
        Assert.StartsWith("cheia de sigilare a auditului lipsea și a fost creată din nou", Audit[^1].Detail);
        Assert.Equal(ChainStatus.Broken, svc.VerifyAudit().Status);
        Assert.Empty(svc.EarlierAudits);
        Assert.Equal(ChainStatus.Broken, Start().VerifyAudit().Status);                                // nor does the next start

        svc = Start();
        var admin = svc.SignInWithPassword(Admin, Pw).Session!;
        Assert.True(svc.AcceptCurrentAccountsState(admin, Pw, svc.CheckAccounts().CurrentSha256).Ok);
        Assert.True(svc.ResealAudit(admin, Pw).Ok);
        Assert.Equal(ChainStatus.Valid, svc.VerifyAudit().Status);
        Assert.True(svc.AccountsIntegrityOk);
    }

    private const string KeyMadeAgain = "Cheia cu care se sigilează jurnalul de audit lipsea și a fost făcută din nou.";

    /// <summary>
    /// R17A: a Windows administrator adds an administrator of his own to the list, chains an entry with the fingerprint of the edited list (the plain chain needs no key), then deletes the key
    /// and the seal. The start sealed all of it and the edited list was the vouched one.
    /// </summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]                                                                          // the witness deleted too: there is nothing to compare with
    [InlineData(false, true)]                                                                          // the list set aside during the first start, so that the audit looks alone
    [InlineData(true, true)]
    public void A_forged_list_with_its_forged_entry_is_not_made_good_by_deleting_the_key(bool withoutWitness, bool listSetAside)
    {
        Used();
        File.Delete(KeyPath);
        File.Delete(HashChain.HeadPath(AuditPath));
        var list = File.ReadAllText(Path.Combine(AuthDir, "accounts.json"));
        var forged = list.Replace("\"accounts\": [", "\"accounts\": [ { \"account\": \"intrus\", \"person\": \"Intrus\", \"role\": \"Administrator\", \"cards\": [] },");
        Assert.NotEqual(list, forged);
        File.WriteAllText(Path.Combine(AuthDir, "accounts.json"), forged);
        // the entry is chained in a copy: in this process the audit's own path still has the key of the start before
        var plain = Path.Combine(_root, "forged.jsonl");
        File.Copy(AuditPath, plain);
        new HashChain(plain).Append(new AuthAuditEntry("auth.integrity_accepted", Admin, Admin, "", "", "ok", "accepted", _now, "", Hashing.Sha256File(Path.Combine(AuthDir, "accounts.json"))));
        File.Copy(plain, AuditPath, overwrite: true);
        if (withoutWitness) File.Delete(Witness);
        var aside = Path.Combine(_root, "accounts.aside");
        if (listSetAside) File.Move(Path.Combine(AuthDir, "accounts.json"), aside);

        var svc = Start();
        Assert.Contains(KeyMadeAgain, svc.EarlierUseNotice);
        Assert.Equal(ChainStatus.Broken, svc.VerifyAudit().Status);
        if (listSetAside) { File.Move(aside, Path.Combine(AuthDir, "accounts.json")); svc = Start(); }
        Assert.Equal(ChainStatus.Broken, svc.VerifyAudit().Status);
        Assert.False(svc.AccountsIntegrityOk);
        // sealed by the primary administrator, the audit still vouches for no list: he is asked about it separately
        var admin = svc.SignInWithPassword(Admin, Pw).Session!;
        Assert.True(svc.ResealAudit(admin, Pw).Ok);
        Assert.Equal(ChainStatus.Valid, svc.VerifyAudit().Status);
        Assert.False(svc.AccountsIntegrityOk);
    }

    /// <summary>A witness changed by hand is reported by the verification; its number is never repeated as a fact, not even after the reseal.</summary>
    [Fact]
    public void The_number_of_a_witness_changed_outside_is_never_told()
    {
        Used();
        File.WriteAllText(Witness, File.ReadAllText(Witness).Replace("\"seq\":53", "\"seq\":1000"));

        var svc = Start();
        Assert.Null(svc.EarlierUseNotice);
        Assert.Contains("martorul anti-revenire nu este valid", svc.VerifyAudit().Reason);
        var admin = svc.SignInWithPassword(Admin, Pw).Session!;
        Assert.True(svc.AcceptCurrentAccountsState(admin, Pw, svc.CheckAccounts().CurrentSha256).Ok);
        Assert.True(svc.ResealAudit(admin, Pw).Ok);
        Assert.Equal(ChainStatus.Valid, svc.VerifyAudit().Status);
        Assert.Empty(svc.EarlierAudits);
        Assert.Single(Directory.GetFiles(WitnessDir, "*.nevalid-*"));                                  // kept all the same
    }

    /// <summary>The honest cases that must stay silent: a restart, a second start before anybody works, and a whole station put back with its witness.</summary>
    [Fact]
    public void An_ordinary_restart_and_a_station_restored_whole_say_nothing()
    {
        Used();
        Assert.Null(Start().EarlierUseNotice);
        var copy = Path.Combine(_root, "copy");
        foreach (var f in Directory.GetFiles(_root, "*", SearchOption.AllDirectories))
        {
            var to = Path.Combine(copy, Path.GetRelativePath(_root, f));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(f, to);
        }
        Start().AuditOperation(null, "test.op", "later");
        foreach (var f in Directory.GetFiles(copy, "*", SearchOption.AllDirectories)) File.Copy(f, Path.Combine(_root, Path.GetRelativePath(copy, f)), overwrite: true);

        var svc = Start();
        Assert.Null(svc.EarlierUseNotice);
        Assert.Empty(svc.EarlierAudits);
        Assert.Equal(ChainStatus.Valid, svc.VerifyAudit().Status);
        Assert.Empty(Kept);
    }
}
