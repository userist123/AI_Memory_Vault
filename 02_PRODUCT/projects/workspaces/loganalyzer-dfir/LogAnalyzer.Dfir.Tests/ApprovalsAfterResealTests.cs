using System.Security.Cryptography;
using System.Text.Json;
using LogAnalyzer.Dfir.Auth;
using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.IO;
using LogAnalyzer.Dfir.Policy;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>
/// Review R18A, finding 1: an approval appended to the audit by hand (the chain itself needs no key) counted again as soon as the key was deleted and the primary administrator resealed the
/// audit. The key is a real file here, so what is deleted is what a Windows administrator deletes. Only what was written after the reseal vouches for a step of a policy.
/// </summary>
[Collection("ChainTiming")]
public sealed class ApprovalsAfterResealTests : IDisposable
{
    private const string Pw = "Corect-Cal-Baterie-Agrafa-77", Primary = @"STATIE\principal", Maker = @"STATIE\registrator", Boss = @"STATIE\sef", Applier = @"STATIE\admin2";
    private readonly string _root = Path.Combine(Path.GetTempPath(), "la-reseal-" + Guid.NewGuid().ToString("N"));
    private readonly DateTimeOffset _now = new(2026, 12, 23, 2, 41, 0, TimeSpan.Zero);
    private readonly FakeSettings _fake = new();
    private AuthService _auth;

    private string AuthDir => Path.Combine(_root, "auth");
    private string AuditPath => Path.Combine(AuthDir, AuthService.AuditFileName);
    private string KeyPath => Path.Combine(AuthDir, AuthStoreProtection.KeyFileName);
    private string StorePath => Path.Combine(_root, "store.json");
    private string EvidenceDir => Path.Combine(_root, "evidence");
    private PolicyExecutor Executor => new([_fake], EvidenceDir);

    public ApprovalsAfterResealTests()
    {
        Directory.CreateDirectory(AuthDir);
        _auth = Start();
        Assert.True(_auth.CreatePrimaryAdmin(Primary, "Ion Popescu", Pw).Ok);
    }

    public void Dispose() { try { Directory.Delete(_root, true); } catch (IOException) { } }

    private AuthService Start() => new(AuthDir, clock: () => _now, security: new AuthStoreSecurity
    {
        CheckAcl = _ => StoreAclResult.Ok,
        ChainKey = _ =>
        {
            if (File.Exists(KeyPath)) return (File.ReadAllBytes(KeyPath), false);
            var key = RandomNumberGenerator.GetBytes(32);
            File.WriteAllBytes(KeyPath, key);
            return (key, true);
        },
        Witness = log => new FileHeadWitness(Path.Combine(_root, "witness"), log),
    }) { Settle = () => { } };

    private static PolicyDocument Policy(string version = "1.0.0", string id = "LA-RESEAL-TEST") => PolicyLoader.Parse($$"""
        policy:
          id: {{id}}
          version: '{{version}}'
          title: Test de resigilare
          author: 'STATIE\autor'
        controls:
          - id: R1
            title: DWORD care lipsește
            detection: { type: registry, hive: HKLM, key: 'Software\LaResealTest', value: Enabled, value_type: dword }
            desired_state: { equals: '1' }
            remediation: set
            verification: reread
        """);

    private T As<T>(string account, Func<PolicyStore, T> step)
    {
        using var _ = OperatorIdentity.Scope(new AuthSession(account, "Admin Test", AuthRole.Administrator, false, SignInMode.Card, null, null, _now), authenticationRequired: true);
        using var __ = PolicyApprovals.Scope(_auth);
        return step(new PolicyStore(StorePath));
    }

    private PolicyDocument Tested(PolicyDocument p)
    {
        As(Maker, s => { s.Register(p, Maker); s.Validate(p, Maker); return s.MarkTested(p, Maker, 1, 0); });
        return p;
    }

    private ExecutionRecord Apply(PolicyDocument p) { var plan = Executor.Plan(p); return As(Applier, s => Executor.Apply(p, plan, s, Applier, plan.Sha256)); }

    /// <summary>What a person without the key can write: an entry with a correctly computed chain, and the same state in the per-user store.</summary>
    private void Forge(string ev, string account, string detail)
    {
        var copy = Path.Combine(_root, "fals.jsonl");
        File.Copy(AuditPath, copy);
        new HashChain(copy).Append(new AuthAuditEntry(ev, account, account, "", "", "ok", "forged", _now, detail, ""));
        File.Copy(copy, AuditPath, overwrite: true);
        foreach (var f in Directory.GetFiles(_root, "fals.jsonl*")) File.Delete(f);
    }

    private void SetApprovedInTheStore(string approver)
    {
        var records = JsonSerializer.Deserialize<List<PolicyRecord>>(File.ReadAllText(StorePath))!;
        var r = records.Single();
        r.Status = PolicyStatus.Approved;
        r.History.Add(new PolicyTransition(PolicyStatus.Tested, PolicyStatus.Approved, approver, _now, "revizuită", r.Sha256));
        File.WriteAllText(StorePath, JsonSerializer.Serialize(records));
    }

    /// <summary>The key deleted, the application started again (it makes another one and the audit is broken), and the primary administrator reseals. Returns what the page tells him.</summary>
    private string DeleteTheKeyAndReseal()
    {
        File.Delete(KeyPath);
        _auth = Start();
        Assert.Equal(ChainStatus.Broken, _auth.VerifyAudit().Status);
        var answer = _auth.ResealAudit(_auth.SignInWithPassword(Primary, Pw).Session!, Pw);
        Assert.True(answer.Ok, answer.Message);
        Assert.Equal(ChainStatus.Valid, _auth.VerifyAudit().Status);
        return answer.Message;
    }

    private const string Accounts = "Lista conturilor nu este acceptată prin aceasta: hotărâți separat, cu „Acceptă starea curentă a conturilor”.";
    private const string NoLonger = "Înregistrările și aprobările de politici scrise înainte de resigilare nu mai contează";

    [Fact]
    public void A_forged_approval_does_not_count_after_the_key_is_deleted_and_the_audit_is_resealed()
    {
        var p = Tested(Policy());
        Forge(AuthService.PolicyApprovedEvent, Boss, AuthService.ApprovalKey(p.Id, p.Version, p.Sha256));
        SetApprovedInTheStore(Boss);
        DeleteTheKeyAndReseal();

        var refusal = As(Applier, s => Executor.ApplyRefusal(p, s, Applier));
        Assert.StartsWith(@"Aprobarea acestei politici, scrisă pe numele contului STATIE\sef, este dinaintea resigilării jurnalului de audit din 23.12.2026 04:41", refusal);
        Assert.Contains("Nu s-a schimbat nimic. Dați politicii o versiune nouă", refusal);
        Assert.Equal(refusal, Assert.Throws<PolicyLifecycleException>(() => Apply(p)).Message);
        Assert.Empty(_fake.Values);
        Assert.False(Directory.Exists(Path.Combine(EvidenceDir, "executions")));

        // the way out that the refusal names
        var next = Tested(Policy("1.0.1"));
        As(Boss, s => s.Approve(next, Boss, "revizuită"));
        Assert.Null(As(Applier, s => Executor.ApplyRefusal(next, s, Applier)));
        Assert.Equal(ExecutionStatus.Verified, Apply(next).Status);
    }

    [Fact]
    public void The_person_who_reseals_is_told_which_policies_were_waiting_for_their_second_person()
    {
        var approved = Tested(Policy());
        As(Boss, s => s.Approve(approved, Boss, "revizuită"));
        Assert.Single(_auth.Approvals(approved.Id, approved.Version, approved.Sha256));
        Tested(Policy(id: "LA-DOI"));
        Forge(AuthService.PolicyRegisteredEvent, Maker, AuthService.ApprovalKey("Citiți\nnumărul de telefon", "1", new string('A', 64)) + " author:x");   // not a name: counted, not repeated

        Assert.Equal($"{Accounts} {NoLonger}, iar 3 politici așteptau a doua persoană: LA-RESEAL-TEST 1.0.0, LA-DOI 1.0.0 și încă 1. O politică neaprobată se înregistrează din nou, apoi o aprobă "
            + "alt administrator; una aprobată primește o versiune nouă și trece din nou prin toți pașii.", DeleteTheKeyAndReseal());
        Assert.Contains("nu mai contează", As(Applier, s => Executor.ApplyRefusal(approved, s, Applier)));       // a real one is not told from a forged one either

        Assert.Equal(Accounts, DeleteTheKeyAndReseal());                                                        // told once
    }

    [Fact]
    public void A_registration_from_before_the_reseal_is_made_again_and_who_registered_first_still_may_not_approve()
    {
        var p = Tested(Policy());
        Forge(AuthService.PolicyRegisteredEvent, @"STATIE\altul", $"{AuthService.ApprovalKey(p.Id, p.Version, p.Sha256)} author:{p.Author}");      // hides who registered it
        DeleteTheKeyAndReseal();

        Assert.Contains("Înregistrați din nou politica", Assert.Throws<PolicyLifecycleException>(() => As(Boss, s => s.Approve(p, Boss, "revizuită"))).Message);
        As(Applier, s => s.Register(p, Applier));
        File.WriteAllText(StorePath, File.ReadAllText(StorePath).Replace("registrator", "altul"));
        Assert.Contains("Auto-aprobarea nu este permisă", Assert.Throws<PolicyLifecycleException>(() => As(Maker, s => s.Approve(p, Maker, "revizuită"))).Message);
        Assert.Contains("Auto-aprobarea nu este permisă", Assert.Throws<PolicyLifecycleException>(() => As(Applier, s => s.Approve(p, Applier, "revizuită"))).Message);
        As(Boss, s => s.Approve(p, Boss, "revizuită"));
        Assert.Equal(Boss, Assert.Single(_auth.Approvals(p.Id, p.Version, p.Sha256)).Approver);
        Assert.Equal(ExecutionStatus.Verified, Apply(p).Status);
    }

    [Fact]
    public void An_application_from_before_the_reseal_is_not_undone_from_a_record_that_could_be_forged()
    {
        var p = Tested(Policy());
        As(Boss, s => s.Approve(p, Boss, "revizuită"));
        var exec = Apply(p);
        Assert.Equal(Accounts, DeleteTheKeyAndReseal());                                                        // applied: it was waiting for nobody

        var refusal = Assert.Throws<PolicyLifecycleException>(() => As(Applier, s => Executor.Rollback(p, exec.ExecutionId, Applier, s))).Message;
        Assert.Contains("o aplicare făcută înainte nu se poate anula din aplicație. Nu s-a schimbat nimic.", refusal);
        Assert.Equal("1", _fake.Values.Single().Value.Value);

        // the same text approved again after it (the per-user store edited back): the application itself still has no entry of the sealed part
        var records = JsonSerializer.Deserialize<List<PolicyRecord>>(File.ReadAllText(StorePath))!;
        records.Single().Status = PolicyStatus.Tested;
        File.WriteAllText(StorePath, JsonSerializer.Serialize(records));
        As(Maker, s => s.Register(p, Maker));
        As(Boss, s => s.Approve(p, Boss, "revizuită"));
        Assert.Contains("nu corespunde unei aplicări consemnate", Assert.Throws<PolicyLifecycleException>(() => As(Applier, s => Executor.Rollback(p, exec.ExecutionId, Applier, s))).Message);
        Assert.Equal("1", _fake.Values.Single().Value.Value);
    }
}
