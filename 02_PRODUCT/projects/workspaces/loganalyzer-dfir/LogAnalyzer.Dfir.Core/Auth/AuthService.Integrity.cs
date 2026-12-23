using System.Text.Json;
using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.IO;
using LogAnalyzer.Dfir.Language;

namespace LogAnalyzer.Dfir.Auth;

/// <summary>Whether the sealed audit vouches for the list of accounts; if not, why.</summary>
public enum AccountsState
{
    /// <summary>The file is exactly the one of the last audited change and the audit is intact (or there is no list yet).</summary>
    Sealed,
    /// <summary>The audit is intact and its last list is another one.</summary>
    NotTheSealedList,
    /// <summary>The audit is intact and vouches for no list: it was emptied, replaced, or resealed after a break.</summary>
    NoneVouchedFor,
    /// <summary>The chain of the audit is broken: it cannot vouch for anything.</summary>
    AuditBroken,
    /// <summary>The file cannot be read now (<see cref="AccountsCheck.Unusable"/>).</summary>
    Unreadable,
    /// <summary>The audit cannot be read now, so nothing vouches for the list and no decision about it could be recorded.</summary>
    AuditUnreadable,
}

/// <summary>The list of accounts (accounts.json) against the last state the sealed audit vouches for.</summary>
/// <param name="CurrentSha256">Fingerprint of the file as it was read for this answer; empty when it could not be read.</param>
/// <param name="Audit">The state of the audit itself.</param>
/// <param name="Differences">What differs from the last sealed list, one sentence each; null when it cannot be said.</param>
/// <param name="Accepted">The primary administrator accepted exactly this list since the application was started, while the audit was broken.</param>
/// <param name="Unusable">Why the file cannot be used at all; null when it can.</param>
public sealed record AccountsCheck(AccountsState State, string CurrentSha256, ChainVerification Audit, IReadOnlyList<string>? Differences = null, bool Accepted = false, string? Unusable = null)
{
    public bool Ok => State == AccountsState.Sealed;
    public bool AuditBroken => State == AccountsState.AuditBroken;
    public bool MayAdminister => Ok || Accepted;

    /// <summary>What is wrong, for the page and for a refusal. It does not say who changed the file: nobody can know that from the file.</summary>
    public string Problem => State switch
    {
        AccountsState.Sealed => "",
        AccountsState.AuditBroken => $"Jurnalul de audit al autentificării este rupt ({Audit.Reason}), deci nu mai poate confirma lista conturilor.",
        AccountsState.NoneVouchedFor => "Jurnalul de audit al autentificării nu confirmă nicio listă a conturilor: a fost golit, înlocuit sau resigilat după o ruptură.",
        AccountsState.Unreadable => $"Lista conturilor (accounts.json) nu poate fi citită acum: {Unusable}",
        AccountsState.AuditUnreadable => $"Jurnalul de audit al autentificării nu poate fi citit acum ({Unusable}), deci nu poate confirma lista conturilor.",
        _ => "Lista conturilor (accounts.json) nu mai este cea din ultima schimbare trecută în jurnalul de audit: a fost schimbată în afara aplicației sau o schimbare s-a întrerupt la jumătate.",
    };
}

/// <summary>
/// Nobody gives himself rights by editing accounts.json (tester T2, 22.12.2026). The application cannot stop the edit of a person with administrator rights in Windows. It never acts on it,
/// it says it, and no action but the acceptance of the primary administrator makes the audit vouch for the edited list.
/// </summary>
public sealed partial class AuthService
{
    /// <summary>The last list the audit vouches for, kept next to it so that the application can say what differs. An edited copy has another fingerprint and is not used.</summary>
    public const string SealedCopyFileName = "accounts.sealed.json";
    public const string AccountsMismatchEvent = "auth.accounts_mismatch", AuditResealedEvent = "auth.audit_resealed", IntegrityAcceptedEvent = "auth.integrity_accepted";
    /// <summary>The reason of an administration action refused because the list is not the sealed one.</summary>
    public const string AccountsMismatchReason = "accounts_mismatch";

    /// <summary>Stands for the fingerprint in the entry that reseals a broken audit: from there on no list is vouched for until the primary administrator accepts one.</summary>
    private const string NoListVouchedFor = "(neacceptat)";

    /// <summary>The accounts file, read once: what is compared with the audit is what is used.</summary>
    private readonly record struct AccountsRead(byte[]? Bytes, string Sha256, AccountsFile? File, string? Problem);

    // While the file is exactly the list this process sealed, or found sealed, the periodic check has nothing to verify again.
    private volatile string _sealedSha = "";
    // The list accepted while the audit was broken, followed through the changes made here. It counts only as long as the audit is broken.
    private volatile string _acceptedSha = "";
    private volatile string _mismatchSha = "";
    private long _mismatchAt;

    /// <summary>
    /// Another copy of the application (under another Windows account) writes the list a moment before it seals it: a difference counts when it is still there after this pause.
    /// </summary>
    internal Action Settle { get; set; } = () => Thread.Sleep(500);

    /// <summary>A list that is not the sealed one is verified again this often by the periodic check: the other copy may have accepted it meanwhile.</summary>
    internal const long MismatchRecheckMs = 30_000;

    private string SealedCopyPath => Path.Combine(Dir, SealedCopyFileName);

    /// <summary>The list as it is now against the last sealed state (one reading of each), for the page: an audit that cannot be read now is an answer, not an error.</summary>
    public AccountsCheck CheckAccounts()
    {
        try { return Compare(out _); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            var why = ErrorText.Of(ex).TrimEnd('.');
            return new(AccountsState.AuditUnreadable, "", new ChainVerification(AuditFileName, ChainStatus.Broken, 0, 0, null, why, $"nu poate fi citit acum ({why})"), Unusable: why);
        }
    }

    private AccountsCheck Compare(out AccountsRead list)
    {
        for (bool settled = false; ; settled = true)
        {
            list = ReadList();
            var (last, audit) = LastSealed();
            if (list.Bytes is null) return new(list.Problem is null ? AccountsState.Sealed : AccountsState.Unreadable, "", audit, Unusable: list.Problem);
            var state = audit.Status == ChainStatus.Broken ? AccountsState.AuditBroken : last == list.Sha256 ? AccountsState.Sealed
                : last is "" or NoListVouchedFor ? AccountsState.NoneVouchedFor : AccountsState.NotTheSealedList;
            if (state == AccountsState.Sealed)
            {
                _acceptedSha = "";
                Sealed(list.Bytes, list.Sha256);
                return new(state, list.Sha256, audit, [], Unusable: list.Problem);
            }
            if (state != AccountsState.AuditBroken && !settled && list.Sha256 != _mismatchSha) { Settle(); continue; }
            _mismatchSha = list.Sha256; _mismatchAt = _ticks();
            if (list.Sha256 == _sealedSha) _sealedSha = "";              // it was the sealed one; another copy of the application has sealed a newer list since
            return new(state, list.Sha256, audit, state == AccountsState.NotTheSealedList ? DifferencesFrom(last, list.File) : null,
                state == AccountsState.AuditBroken && list.Sha256 == _acceptedSha, list.Problem);
        }
    }

    /// <summary>The fingerprint in the last audit entry that carries one, and the state of the audit, from one reading of it.</summary>
    private (string Last, ChainVerification Audit) LastSealed()
    {
        var audit = VerifyAuditSnapshot(out var content);
        if (audit.Status == ChainStatus.Broken) return ("", audit);                 // a forged or broken audit cannot vouch for accounts.json
        var lines = HashChain.Lines(content);
        for (int i = lines.Count - 1; i >= 0; i--)
            if (!string.IsNullOrWhiteSpace(lines[i]) && !lines[i].Contains("\"accountsSha256\":\"\"", StringComparison.Ordinal)
                && JsonSerializer.Deserialize<AuthAuditEntry>(lines[i], Json.Line)?.AccountsSha256 is { Length: > 0 } sha) return (sha, audit);
        return ("", audit);
    }

    private IReadOnlyList<string>? DifferencesFrom(string sealedSha, AccountsFile? now)
    {
        try
        {
            if (now is null || !File.Exists(SealedCopyPath)) return null;
            var bytes = File.ReadAllBytes(SealedCopyPath);
            return Hashing.Sha256(bytes) == sealedSha ? AccountsDifferences.Between(ParseAccounts(bytes), now) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException) { return null; }
    }

    /// <summary>The audit vouches for this list (written or accepted here, or found sealed): it is remembered and its copy is kept.</summary>
    private void Sealed(byte[] list, string sha)
    {
        _sealedSha = sha;
        try
        {
            if (File.Exists(SealedCopyPath) && Hashing.Sha256File(SealedCopyPath) == sha) return;
            File.WriteAllBytes(SealedCopyPath + ".tmp", list);
            File.Move(SealedCopyPath + ".tmp", SealedCopyPath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }      // the page then says that it cannot tell what differs
    }

    /// <summary>Whether the audit vouches for the list the periodic check has just read; when it does not, the audit gets the record of it (once per session and list).</summary>
    private bool IsVouchedFor(AuthSession session, ref AccountsRead list)
    {
        if (list.Sha256 == _sealedSha) { session.AccountsMismatch = false; return true; }
        if (list.Sha256 == _mismatchSha && _ticks() - _mismatchAt < MismatchRecheckMs && session.MismatchesRecorded.Contains(list.Sha256)) return false;
        var check = Compare(out list);
        if (check.MayAdminister) { session.AccountsMismatch = false; return true; }
        if (list.File is not null) RecordMismatch(session, check);
        return false;
    }

    private void RecordMismatch(AuthSession session, AccountsCheck check)
    {
        session.AccountsMismatch = true;
        if (!session.MismatchesRecorded.Add(check.CurrentSha256)) return;
        var (reason, detail) = check.State switch
        {
            AccountsState.AuditBroken => ("audit_broken", "jurnalul de audit este rupt și nu mai poate confirma lista conturilor; " + check.Audit.Message),
            AccountsState.NoneVouchedFor => ("no_list_vouched_for", "jurnalul de audit nu confirmă nicio listă a conturilor"),
            _ => ("not_the_sealed_list", "lista conturilor nu este cea din ultima schimbare auditată; " + SaidDifferences(check)),
        };
        try { Audit(AccountsMismatchEvent, "aplicație", session.Account, "warning", reason, $"{detail}; sha256={check.CurrentSha256}"); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { session.MismatchesRecorded.Remove(check.CurrentSha256); }   // tried again at the next check
    }

    private static string SaidDifferences(AccountsCheck check) => check.Differences is { } d ? "diferă: " + string.Join("; ", d) : "nu se poate spune ce diferă (nu există o copie sigură a ultimei liste sigilate)";

    /// <summary>
    /// The list a change may start from, or why there is none. While the file is not the sealed list nothing is written over it and nothing is sealed: a change would put the edit of somebody else
    /// under the fingerprint of an ordinary action.
    /// </summary>
    private AuthResult? RefuseUnlessVouchedFor(AuthSession actor, out AccountsFile? file)
    {
        var check = Compare(out var list);
        file = list.File;
        if (list.Problem is { } problem) return AuthResult.Fail(AccountsUnreadableReason, $"lista conturilor nu poate fi folosită acum ({problem.TrimEnd('.')}); nu s-a schimbat nimic");
        if (list.File is null || check.MayAdminister) return null;
        RecordMismatch(actor, check);
        file = null;
        return AuthResult.Fail(AccountsMismatchReason, char.ToLowerInvariant(check.Problem[0]) + check.Problem[1..] + " Nu s-a schimbat nimic. "
            + "Administratorul principal hotărăște pe pagina „Autentificare și conturi”, cu „Acceptă starea curentă a conturilor”.");
    }

    // ───────────────────────── what only the primary administrator decides, with his password ─────────────────────────

    /// <summary>
    /// The primary administrator takes the list as it is now on himself: recorded with what differs. A broken audit is not repaired by it (<see cref="ResealAudit"/>).
    /// </summary>
    /// <param name="shownSha256">The list whose differences the person was shown (<see cref="AccountsCheck.CurrentSha256"/>): another one is not accepted.</param>
    public AuthResult AcceptCurrentAccountsState(AuthSession session, string password, string shownSha256)
    {
        lock (_gate)
        {
            if (RefuseUnlessPrimary(session, password, IntegrityAcceptedEvent) is { } refused) return refused;
            var check = Compare(out var list);
            if (list.Problem is { } problem) return AuthResult.Fail(AccountsUnreadableReason, $"lista conturilor nu poate fi folosită acum ({problem.TrimEnd('.')}); nu s-a acceptat nimic");
            if (check.Ok) return AuthResult.Success("Nu era nimic de acceptat.");
            if (check.CurrentSha256 != shownSha256)
                return AuthResult.Fail("changed_again", "lista conturilor s-a schimbat din nou după ce vi s-a arătat; nu s-a acceptat nimic. Apăsați din nou butonul și citiți ce diferă acum");
            if (list.File!.Accounts.First(a => a.IsPrimaryAdmin) is not { Role: AuthRole.Administrator, Disabled: false })
                return AuthResult.Fail("primary_lowered", "în această listă administratorul principal nu mai este un administrator activ, iar acceptată ar lăsa aplicația fără administrator; "
                    + "nu s-a acceptat nimic. Puneți la loc accounts.json din copia de siguranță");
            Audit(IntegrityAcceptedEvent, session.Account, session.Account, "ok", "accepted", $"{SaidDifferences(check)}; hash curent {check.CurrentSha256}; audit: {check.Audit.Message}", accounts: list.Bytes);
            if (!check.AuditBroken) return AuthResult.Success();
            _acceptedSha = check.CurrentSha256;
            return AuthResult.Success("Jurnalul de audit rămâne însă rupt: se resigilează separat, cu „Resigilează jurnalul de audit”.");
        }
    }

    /// <summary>
    /// The primary administrator reseals a broken audit as it is now: what was written in it without the key can no longer be told from the rest, and the entry keeps the place of the break.
    /// The list of accounts is not accepted by this: a forged entry of the broken audit may vouch for an edited one. The new entry vouches only for the list he accepted himself meanwhile.
    /// The policy steps written until now count no longer either (<see cref="Approvals"/>); the answer names the policies that were waiting for their second person.
    /// </summary>
    public AuthResult ResealAudit(AuthSession session, string password)
    {
        lock (_gate)
        {
            if (RefuseUnlessPrimary(session, password, AuditResealedEvent) is { } refused) return refused;
            var check = Compare(out var list);
            if (!check.AuditBroken) return AuthResult.Success("Jurnalul nu era rupt.");
            var log = new HashChain(AuditPath);
            if (log.VerifyPlainChain() is { Status: ChainStatus.Broken } plain)
                return AuthResult.Fail("chain_broken", $"jurnalul nu poate fi resigilat: o intrare a lui a fost schimbată, ștearsă sau scrisă pe jumătate ({plain.Message}), iar aplicația nu rescrie istoria. "
                    + "Păstrați folderul așa cum este pentru verificare; cardurile rămân refuzate cât timp jurnalul este rupt");
            var policies = PoliciesThatStartAgain();
            Audit(AuditResealedEvent, session.Account, session.Account, "ok", "reseal", "resigilare cerută de administratorul principal; starea dinainte: " + check.Audit.Message,
                accounts: check.Accepted ? list.Bytes : null, noList: check.Accepted ? "" : NoListVouchedFor);
            try { log.Reseal(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.Security.SecurityException)
            {
                Audit(AuditResealedEvent, session.Account, session.Account, "failed", "reseal", "jurnalul a rămas rupt");
                return AuthResult.Fail("chain_broken", "jurnalul nu a putut fi resigilat: " + ErrorText.Of(ex));
            }
            LookForEarlierAudits();                 // entries that the resealed audit does not have, by the witness that was just kept aside
            return AuthResult.Success(((check.Accepted ? "" : "Lista conturilor nu este acceptată prin aceasta: hotărâți separat, cu „Acceptă starea curentă a conturilor”. ") + policies).Trim());
        }
    }

    private AuthResult? RefuseUnlessPrimary(AuthSession session, string? password, string ev)
    {
        if (!Valid(session)) return AuthResult.Fail("not_signed_in", "nu există o sesiune autentificată activă");
        if (!session.IsPrimaryAdmin) return AuthResult.Fail("not_authorized", "numai administratorul principal poate lua această hotărâre");
        return RefuseWrongPassword(session, password, ev);
    }

    /// <summary>The primary administrator types his password again in an open session: a wrong one is counted and blocks like at sign-in. Null = it is the right one.</summary>
    private AuthResult? RefuseWrongPassword(AuthSession session, string? password, string ev)
    {
        var rec = ReadPassword();
        var now = _clock();
        if (rec?.LockedUntilUtc is { } until && now < until)
        {
            Audit(ev, session.Account, session.Account, "refused", "locked_out", $"blocat încă {Math.Ceiling((until - now).TotalSeconds)} s");
            return AuthResult.Fail("locked_out", $"parola nu poate fi folosită încă {FormatWait(until - now)}, după prea multe încercări greșite. Blocarea expiră singură.");
        }
        if (rec is not null && PasswordRules.Verify(rec, password ?? "")) return null;
        if (rec is not null && CountWrongPassword(rec, session.Account, session.Account, now) is { } delay)
            return AuthResult.Fail("locked_out", $"prea multe încercări greșite: parola nu poate fi folosită {FormatWait(delay)}. Blocarea expiră singură.");
        Audit(ev, session.Account, session.Account, "refused", "wrong_current_password");
        return AuthResult.Fail("wrong_current_password", "parola curentă este incorectă");
    }
}
