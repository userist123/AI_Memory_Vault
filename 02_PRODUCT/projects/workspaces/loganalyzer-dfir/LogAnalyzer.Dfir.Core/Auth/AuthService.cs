using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.IO;

namespace LogAnalyzer.Dfir.Auth;

public enum AuthSetupState
{
    /// <summary>No account exists: the primary administrator is created with account + password.</summary>
    FirstRun,
    /// <summary>The accounts exist but the password file was removed (documented offline recovery): a new primary password is set.</summary>
    PasswordRecovery,
    /// <summary>
    /// The accounts file exists and cannot be used (<see cref="AuthService.AccountsProblem"/>): another program holds it, it is damaged, or the primary
    /// administrator is missing from it. Never a first run: that would write a list with one account over everybody else's.
    /// </summary>
    AccountsUnreadable,
    Ready,
}

/// <summary>One line of the hash-chained authentication audit (who, card thumbprint, reader, result, reason). Never a password or PIN.</summary>
public sealed record AuthAuditEntry(string Event, string Who, string Account, string CardThumbprint, string Reader, string Result, string Reason,
    DateTimeOffset WhenUtc, string Detail, string AccountsSha256);

/// <summary>
/// Sign-in, roles, card enrolment and the administrator operations (decision 33).
/// Card: certificate on a contact smart card in the keyboard slot + PIN handled by Windows / SafeNet; the application verifies a signed challenge.
/// Password: ONLY the primary administrator, always allowed, also after a card is enrolled; time-limited lockout that always expires.
/// Every other account: card only. Everything is written to the hash-chained auth audit.
/// </summary>
public sealed partial class AuthService
{
    public const string AccountsFileName = "accounts.json", PasswordFileName = "primary_password.json", PolicyFileName = "policy.json", AuditFileName = "auth_audit.jsonl";
    public const string ChallengePrefix = "LogAnalyzer-card-signin-v1";

    private readonly object _gate = new();
    private readonly Func<DateTimeOffset> _clock;
    private readonly Func<long> _ticks;
    private readonly bool _classified;
    private readonly Dictionary<Guid, AuthSession> _sessions = [];
    private readonly AuthStoreSecurity _security;
    private readonly bool _requireNotice;

    public const string NoticeNotAcceptedReason = "notice_not_accepted";
    public const string NoticeAcceptedEvent = "notice.accepted";

    /// <summary>The exact notice text the person was shown and accepted, and where it came from ("profil" or "implicit").</summary>
    public sealed record NoticeAcceptance(string Text, string Source);

    /// <summary>Private marker for Unlock (re-authentication of an open session, which was already accepted at sign-in): not asked again, not recorded again.</summary>
    private static readonly NoticeAcceptance UnlockReauth = new("", "unlock");

    /// <summary>"sha256=…; sursa=…" of an accepted notice, or null (none / unlock).</summary>
    private static string? NoticeFacts(NoticeAcceptance? notice)
    {
        if (notice is null || string.IsNullOrWhiteSpace(notice.Text)) return null;
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(notice.Text)));
        return $"sha256={hash}; sursa={(notice.Source == "profil" ? "profil" : "implicit")}";
    }

    /// <summary>Review L1: the auth.signin ok line itself carries the acceptance, so a failed notice.accepted write cannot leave a sign-in without it.</summary>
    private static string WithNotice(string detail, NoticeAcceptance? notice) => NoticeFacts(notice) is { } f ? $"{detail}; notificare acceptată {f}" : detail;

    private SignInResult? RefuseWithoutNotice(NoticeAcceptance? notice, string account, string mode)
    {
        if (!_requireNotice || ReferenceEquals(notice, UnlockReauth) || !string.IsNullOrWhiteSpace(notice?.Text)) return null;
        // review L3: the typed name is kept only as a hash, as for an unknown account (it may be a password typed in the wrong box)
        Audit("auth.signin", "(neautentificat)", "(nevalidat) sha256:" + Short(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(account.ToLowerInvariant())))), "refused", NoticeNotAcceptedReason, mode + "; notificarea de utilizare nu a fost acceptată");
        return new SignInResult(false, NoticeNotAcceptedReason, "notificarea de utilizare trebuie citită și acceptată înainte de autentificare");
    }

    /// <summary>Writes <c>notice.accepted</c> (SHA-256 of the exact text + its source) for a sign-in that succeeded. Facts only, no notice text in the audit.</summary>
    private void AuditNoticeAccepted(AuthAccount acc, NoticeAcceptance? notice, string card = "", string reader = "")
    {
        if (NoticeFacts(notice) is not { } facts) return;
        Audit(NoticeAcceptedEvent, acc.Account, acc.Account, "ok", "", facts, card, reader);
    }

    /// <param name="security">
    /// DACL check of the folder and the key sealing the audit head (security audit #4). Default: the real Windows checks for the production folder
    /// (<paramref name="dir"/> null), none for an explicit folder (tests, tools) unless given.
    /// </param>
    /// <param name="requireNoticeAcceptance">
    /// HG 585 ID-03: when true, every sign-in must carry a <see cref="NoticeAcceptance"/>; without it the service itself refuses (reason
    /// <see cref="NoticeNotAcceptedReason"/>, audited). The application turns it on in one place (AuthApp), so no sign-in path can skip the notice.
    /// </param>
    public AuthService(string? dir = null, bool classifiedEdition = false, Func<DateTimeOffset>? clock = null, AuthStoreSecurity? security = null, bool requireNoticeAcceptance = false,
        Func<long>? monotonicMs = null)
    {
        _ticks = monotonicMs ?? MonotonicMs;
        _requireNotice = requireNoticeAcceptance;
        Dir = dir ?? DefaultDir;
        _classified = classifiedEdition;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        Trust = new CertificateTrust(TrustDir, CrlDir, () => Policy.MissingCrl, _clock);
        _security = security ?? (dir is null && OperatingSystem.IsWindows() ? AuthStoreSecurity.Windows() : AuthStoreSecurity.None);
        if (!ReferenceEquals(_security, AuthStoreSecurity.None))
        {
            bool sealedNow = SealAudit();
            LookForEarlierAudits();                 // before anything else, so that it is the first entry under a new seal
            if (sealedNow) RecordFirstSeal();
            ReportWitnessMove(probe: true);
        }
    }

    /// <summary>
    /// Milliseconds since Windows started, for the inactivity lock. GetTickCount64 counts the time spent in sleep and hibernation, so that time is inactivity
    /// (QueryUnbiasedInterruptTime would not). Called directly, so that it does not depend on what Environment.TickCount64 counts in a given runtime.
    /// </summary>
    private static long MonotonicMs() => OperatingSystem.IsWindows() ? (long)GetTickCount64() : Environment.TickCount64;

    [System.Runtime.InteropServices.DllImport("kernel32.dll")] private static extern ulong GetTickCount64();

    private LogAnalyzer.Dfir.Case.IHeadWitness? _witness;
    private readonly HashSet<string> _reportedMoves = new(StringComparer.OrdinalIgnoreCase);   // planner #10 item 5: every move, not only the last one

    public const string WitnessMovedMessage =
        "Folderul martorului anti-revenire nu era protejat și a fost mutat deoparte; martorul a fost refăcut. O înlocuire a jurnalului cu o copie mai veche, " +
        "făcută înainte, nu mai poate fi detectată. Verificați cine a avut acces la stație.";

    /// <summary>
    /// Planner #9 item 3: the folder the anti-rollback witness moved aside because it was not protected (null = none). Moving it aside silently resets the
    /// witness, so it is written to the sealed auth audit (auth.witness_moved_aside, once per folder) and shown at sign-in.
    /// </summary>
    public string? WitnessMovedAside { get; private set; }

    /// <summary>Non-null when the move-aside could not be written to the audit (the reason, for the startup log).</summary>
    public string? WitnessMoveNotRecorded { get; private set; }

    /// <summary>Audits a witness folder moved aside, once per folder. <paramref name="probe"/>: read the witness first, so the folder is checked at start.</summary>
    private void ReportWitnessMove(bool probe = false)
    {
        if (_witness is null) return;
        if (probe)
        {
            try { _witness.Read(); }
            // an unreadable witness is reported by the chain verification (Broken), not here
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or InvalidOperationException) { }
        }
        // review 2026-11-19: Audit() runs on several threads (collector sink, session context) -> check-and-set under a lock, so one move is one line;
        // Monitor is re-entrant on the same thread, so the nested Audit() of the line below is stopped by _reportingMove.
        lock (_witnessGate)
        {
            if (_reportingMove) return;
            var pending = _witness.UntrustedFolders().Where(d => !_reportedMoves.Contains(d)).ToList();
            if (pending.Count == 0) return;
            // planner #10 item 5: a folder already named in the audit (an earlier start reported it) is not reported again
            string auditText = "";
            try { if (File.Exists(AuditPath)) { using var fs = new FileStream(AuditPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); using var sr = new StreamReader(fs); auditText = sr.ReadToEnd(); } }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            _reportingMove = true;
            try
            {
                foreach (var aside in pending)
                {
                    if (auditText.Contains(System.Text.Json.JsonEncodedText.Encode(aside).ToString(), StringComparison.OrdinalIgnoreCase) || auditText.Contains(aside, StringComparison.OrdinalIgnoreCase))
                    { _reportedMoves.Add(aside); continue; }
                    WitnessMovedAside = aside;
                    try
                    {
                        Audit("auth.witness_moved_aside", "aplicație", "", "warning", "witness_untrusted",
                              $"folderul martorului anti-revenire nu era protejat (Administrators/SYSTEM) și a fost mutat deoparte în {aside}, cu conținutul păstrat; martorul a fost refăcut");
                        _reportedMoves.Add(aside);   // only once written: a failed write is retried at the next audited operation or verification
                        WitnessMoveNotRecorded = null;
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
                    {
                        WitnessMoveNotRecorded = $"{ex.GetType().Name}: {Language.ErrorText.Of(ex)}";
                    }
                }
            }
            finally { _reportingMove = false; }
        }
    }

    private readonly object _witnessGate = new();
    private bool _reportingMove;

    /// <summary>
    /// Registers the audit head seal; when the key was just created, the audit that only the start itself has written in is sealed once: true. Any other audit without its key is left broken for
    /// the primary administrator (<see cref="ResealAudit"/>), and so is one next to a list of accounts: who deleted the key could have written the list, the entry that vouches for it and an
    /// approval (review R17A, 23.12.2026). A witness that saw an entry which this audit does not have belongs to another audit and is kept aside.
    /// </summary>
    private bool SealAudit()
    {
        var (key, created) = _security.ChainKey(Dir);
        _witness = _security.Witness(AuditPath);
        HashChain.RegisterHeadSeal(AuditPath, key, _witness);
        if (key is null || !created) return false;
        try
        {
            var chain = new HashChain(AuditPath);
            var seen = _witness?.Read();
            bool sameAudit = seen is { } w && chain.Contains(w.Seq, w.Hash), sealedBefore = File.Exists(HashChain.HeadPath(AuditPath)), used = File.Exists(AccountsPath) || !OnlyTheStartWrote();
            _keyMadeAgain = sealedBefore || sameAudit || used;
            _sealOfAnotherKey = sealedBefore || used;
            _witnessOfAnotherAudit = seen is not null && !sameAudit;
            if (_witnessOfAnotherAudit) _witness!.KeepAside(changedOutside: false);
            if (sealedBefore || used || chain.Head().Seq == 0) return false;     // left broken where there is something to break: VerifyAudit reports it
            chain.Reseal();
            return true;
        }
        catch (InvalidOperationException) { return false; /* plain chain broken: left broken, VerifyAudit reports it */ }
        // This process may not write the store (e.g. a standard user while the audit file was written by an administrator): the constructor must
        // not stop the application from starting. Nothing is hidden: the same write failure is raised by the first audited operation (sign-in).
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return false; }
    }

    /// <summary>What a start writes by itself, before anybody has an account.</summary>
    private static readonly string[] WrittenByTheStart =
        [AppInstallDate.FirstStartEvent, ClockMemory.Event, EditionPolicyVersionEvent, EarlierAudit.Event, "auth.chain_sealed", "auth.chain_key_made_again", "auth.witness_moved_aside"];

    private bool OnlyTheStartWrote()
    {
        if (!File.Exists(AuditPath)) return true;
        try
        {
            return HashChain.Lines(HashChain.ReadAllShared(AuditPath)).Where(l => !string.IsNullOrWhiteSpace(l))
                .All(l => System.Text.Json.JsonSerializer.Deserialize<AuthAuditEntry>(l, Json.Line) is { AccountsSha256: null or "" } e && WrittenByTheStart.Contains(e.Event));
        }
        catch (System.Text.Json.JsonException) { return false; }
    }

    private void RecordFirstSeal()
    {
        try
        {
            Audit("auth.chain_sealed", "aplicație", "", "ok", "first_key", (_keyMadeAgain ? "cheia de sigilare a auditului lipsea și a fost creată din nou" : "cheia de sigilare a auditului a fost creată")
                + "; lanțul existent, intact, a fost sigilat");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            // Review #5: the head is sealed but the record of the sealing is missing. Not silent: the sign-in window shows it, the startup log records it.
            SealNotRecorded = $"{ex.GetType().Name}: {Language.ErrorText.Of(ex)}";
        }
    }

    // ───────────────────────── an earlier use of this station ─────────────────────────

    private bool _keyMadeAgain, _sealOfAnotherKey, _witnessOfAnotherAudit;
    private IReadOnlyList<EarlierAudit> _foundNow = [];
    private string? _earlierNotWritten;

    /// <summary>The audits that were on this station and are not in the one here now, as far as their witnesses tell. Empty is not a proof that there was none.</summary>
    public IReadOnlyList<EarlierAudit> EarlierAudits { get; private set; } = [];

    /// <summary>Looks for them and writes each one once in the audit.</summary>
    private void LookForEarlierAudits()
    {
        try
        {
            var traces = _witness?.Traces() ?? [];                              // before the audit, which only grows: it then has whatever its own witness had seen
            var lines = traces.Count > 0 && File.Exists(AuditPath) ? HashChain.Lines(HashChain.ReadAllShared(AuditPath)) : [];
            EarlierAudits = EarlierAudit.Missing(traces, new HashChain(AuditPath), lines, _witnessOfAnotherAudit);
            _foundNow = EarlierAudits.Where(e => !e.IsWrittenIn(lines)).ToList();
            foreach (var e in _foundNow) Audit(EarlierAudit.Event, "aplicație", "", "warning", "earlier_audit", e.Detail);
            if (_sealOfAnotherKey)
            {
                Audit("auth.chain_key_made_again", "aplicație", "", "warning", "key_missing", "cheia de sigilare a auditului lipsea și a fost creată din nou; sigiliul vechi nu mai poate fi verificat");
                _sealOfAnotherKey = false;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.Security.SecurityException) { _earlierNotWritten = Language.ErrorText.Of(ex).TrimEnd('.'); }
    }

    /// <summary>
    /// What the first window says when this station is not as new as it looks, or when this start found the audit or its key gone; null when nothing tells of it. Not a lock: the person goes
    /// on if that is right, and what was found is in the audit.
    /// </summary>
    public string? EarlierUseNotice
    {
        get
        {
            bool first = SetupState == AuthSetupState.FirstRun;
            var said = (first ? EarlierAudits : _foundNow).Select(e => e.Sentence).ToList();
            if (_keyMadeAgain) said.Add("Cheia cu care se sigilează jurnalul de audit lipsea și a fost făcută din nou.");
            bool written = said.Count > 0;
            bool hadAccounts = false;
            try { hadAccounts = first && HadAccounts(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }                // not known: nothing is said
            if (hadAccounts) said.Add("Pe această stație aplicația a mai avut conturi, dar lista lor nu mai este aici. Alt administrator principal, creat acum, se trece în jurnalul de audit ca reinițializare.");
            if (said.Count == 0) return null;
            said.Add(first
                ? "Dacă datele au fost șterse cu știința dumneavoastră, de exemplu la o reinstalare, puteți continua. Dacă nu, nu creați alt administrator: închideți aplicația și anunțați persoana care răspunde de securitatea stației."
                : "Dacă nu știți de ce, anunțați persoana care răspunde de securitatea stației.");
            if (_earlierNotWritten is { } why) said.Add($"Constatarea nu a putut fi scrisă în jurnalul de audit: {why}.");
            else if (written) said.Add("Constatarea este scrisă în jurnalul de audit.");
            return string.Join(" ", said);
        }
    }

    /// <summary>Whether this store had accounts before: the audit here has the creation of a primary administrator, or the copy of a sealed list is left.</summary>
    private bool HadAccounts() => File.Exists(SealedCopyPath)
        || File.Exists(AuditPath) && HashChain.Lines(HashChain.ReadAllShared(AuditPath)).Any(l => l.Contains($"\"event\":\"{AppInstallDate.StoreCreatedEvent}\"", StringComparison.Ordinal));

    public const string SealNotRecordedMessage = "Sigilarea jurnalului nu a putut fi consemnată; verificați drepturile folderului.";

    /// <summary>
    /// Non-null when this start sealed the audit head but could not append the auth.chain_sealed line (the reason, for the startup log).
    /// The sign-in window shows <see cref="SealNotRecordedMessage"/>.
    /// </summary>
    public string? SealNotRecorded { get; private set; }

    /// <summary>Whether only Administrators / SYSTEM can change the auth folder (checked at every call; the state is shown at sign-in).</summary>
    public StoreAclResult StoreProtection => _security.CheckAcl(Dir);

    private const string UnprotectedRefusal = "store_unprotected";

    /// <summary>%PROGRAMDATA%\LogAnalyzer\auth</summary>
    public static string DefaultDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "LogAnalyzer", "auth");

    public string Dir { get; }
    public string TrustDir => Path.Combine(Dir, "trust");
    public string CrlDir => Path.Combine(Dir, "crl");
    public string AccountsPath => Path.Combine(Dir, AccountsFileName);
    public string PasswordPath => Path.Combine(Dir, PasswordFileName);
    public string PolicyPath => Path.Combine(Dir, PolicyFileName);
    public string AuditPath => Path.Combine(Dir, AuditFileName);
    public CertificateTrust Trust { get; }

    // ───────────────────────── state ─────────────────────────

    public AuthPolicy Policy
    {
        get
        {
            try { if (File.Exists(PolicyPath)) return Json.Read<AuthPolicy>(PolicyPath).Normalised(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidDataException) { }
            return AuthPolicy.DefaultFor(_classified);     // an unreadable policy file falls back to the edition default, never to a weaker value
        }
    }

    public AuthSetupState SetupState
    {
        get
        {
            if (!File.Exists(AccountsPath)) return AuthSetupState.FirstRun;
            if (AccountsProblem is not null) return AuthSetupState.AccountsUnreadable;
            return File.Exists(PasswordPath) ? AuthSetupState.Ready : AuthSetupState.PasswordRecovery;
        }
    }

    /// <summary>Why the existing accounts file cannot be used right now; null when it can be used and when there is none.</summary>
    public string? AccountsProblem { get { _ = ReadAccounts(out var problem); return problem; } }

    /// <summary>The reason a session is locked, or stays locked, because the accounts file cannot be read (<see cref="CheckSession"/>, <see cref="Unlock"/>).</summary>
    public const string AccountsUnreadableReason = "accounts_unreadable";

    public IReadOnlyList<AuthAccount> Accounts() => ReadAccounts()?.Accounts ?? [];
    public AuthAccount? Find(string account) => ReadAccounts()?.Accounts.FirstOrDefault(a => SameName(a.Account, account));
    public AuthAccount? PrimaryAdmin => ReadAccounts()?.Accounts.FirstOrDefault(a => a.IsPrimaryAdmin);
    public ChainVerification VerifyAudit()
    {
        var r = new HashChain(AuditPath).Verify();
        ReportWitnessMove();   // review 2026-11-19: reading the witness can move its folder aside; audited now, not only at the next operation
        return r;
    }

    /// <summary>
    /// Reads the audit file ONCE and verifies the chain on those bytes; the caller reads the records it needs from the same <paramref name="content"/>, so the
    /// verdict and the records cannot be about two different versions of the file (review finding m5). <paramref name="content"/> is empty when there is no file.
    /// </summary>
    public ChainVerification VerifyAuditSnapshot(out byte[] content)
    {
        var r = new HashChain(AuditPath).ReadVerified();   // bytes and sealed head from one snapshot
        ReportWitnessMove();   // appended after the snapshot: the caller's verdict and records stay about the bytes it got
        content = r.Content;
        return r.Verification;
    }
    public string AccountsSha256 => File.Exists(AccountsPath) ? Hashing.Sha256File(AccountsPath) : "";

    /// <summary>
    /// False when accounts.json is not what the last audited change left (edited outside the application). Card sign-in is then refused; the primary
    /// administrator can still sign in with the password and accept the current state (audited). A file that cannot be read now is an error, not an edit.
    /// </summary>
    public bool AccountsIntegrityOk => CheckReadableAccounts().Ok;

    private AccountsCheck CheckReadableAccounts() => CheckReadableAccounts(out _);

    private AccountsCheck CheckReadableAccounts(out AccountsRead list) =>
        Compare(out list) is { State: not AccountsState.Unreadable } check ? check : throw new IOException("lista conturilor nu poate fi citită acum");

    public static bool SameName(string a, string b) => a.Trim().Equals(b.Trim(), StringComparison.OrdinalIgnoreCase) && a.Trim().Length > 0;

    private AccountsFile? ReadAccounts() => ReadList().File;

    /// <summary>Reads the accounts file once. Null without a <paramref name="problem"/> means that there is none; null with one, that it exists and cannot be used.</summary>
    private AccountsFile? ReadAccounts(out string? problem)
    {
        var list = ReadList();
        problem = list.Problem;
        return list.File;
    }

    private AccountsRead ReadList()
    {
        byte[]? bytes = null;
        string? problem = null;
        AccountsFile? file = null;
        try
        {
            if (!File.Exists(AccountsPath)) return new(null, "", null, null);
            bytes = File.ReadAllBytes(AccountsPath);
            file = ParseAccounts(bytes);
            if (!file.Accounts.Any(a => a.IsPrimaryAdmin)) { file = null; problem = "administratorul principal lipsește din listă"; }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { problem = Language.ErrorText.Of(ex).TrimEnd('.'); }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidDataException) { problem = "conținutul este deteriorat"; }
        return new(bytes, bytes is null ? "" : Hashing.Sha256(bytes), file, problem);
    }

    private static AccountsFile ParseAccounts(byte[] bytes)
    {
        using var text = new StreamReader(new MemoryStream(bytes));
        var file = System.Text.Json.JsonSerializer.Deserialize<AccountsFile>(text.ReadToEnd(), Json.Options);
        // a list written by hand can hold null where an account or a card stands: damaged, not a crash of whoever reads it
        if (file?.Accounts is null || file.Accounts.Any(a => a?.Account is null || a.Cards is null || a.Cards.Any(c => c is null))) throw new InvalidDataException("accounts.json");
        return file;
    }

    private PasswordRecord? ReadPassword()
    {
        try { return File.Exists(PasswordPath) ? Json.Read<PasswordRecord>(PasswordPath) : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidDataException) { return null; }
    }

    /// <summary>Writes the list (as <see cref="Json.Write"/>, durable) and returns the bytes written: the audit vouches for exactly these, not for what the file holds a moment later.</summary>
    private byte[] WriteAccounts(AccountsFile f)
    {
        Directory.CreateDirectory(Dir);
        var bytes = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(f, Json.Options);
        var tmp = AccountsPath + ".tmp";
        using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.Read))
        {
            fs.Write(bytes);
            fs.Flush(flushToDisk: true);
        }
        File.Move(tmp, AccountsPath, overwrite: true);
        return bytes;
    }

    /// <param name="accounts">The list this entry vouches for, when it is about a change or an acceptance of the list.</param>
    /// <param name="noList">Written in place of a fingerprint: from this entry on no list is vouched for.</param>
    private void Audit(string ev, string who, string account, string result, string reason, string detail = "", string card = "", string reader = "", byte[]? accounts = null, string noList = "")
    {
        Directory.CreateDirectory(Dir);
        var sha = accounts is null ? noList : Hashing.Sha256(accounts);
        new HashChain(AuditPath).Append(new AuthAuditEntry(ev, who, account, card, reader, result, reason, _clock(), detail, sha));
        if (accounts is not null)
        {
            if (_acceptedSha.Length > 0) _acceptedSha = sha;
            Sealed(accounts, sha);
        }
        if (_witness?.MovedAside is { } moved && !_reportedMoves.Contains(moved)) ReportWitnessMove();   // the append itself may have moved the folder aside
    }

    private static string Short(string? thumb) => thumb is null ? "" : thumb[..Math.Min(16, thumb.Length)];

    /// <summary>Writes the context a session runs in (e.g. the station role decided at startup, WP18) to the hash-chained audit. Nothing is changed.</summary>
    public void AuditSessionContext(AuthSession session, string context) =>
        Audit("session.context", session.Account, session.Account, "ok", "", context, Short(session.CardThumbprint), session.CardReader ?? "");

    /// <summary>
    /// Appends an operator operation (control run, unmasked export, profile edit ...) to the hash-chained audit. The detail is facts only
    /// (hashes, counts, ids), never content or secrets. <paramref name="session"/> may be null when no session is open (the account is then the OS operator).
    /// </summary>
    public void AuditOperation(AuthSession? session, string ev, string detail)
    {
        var who = session?.Account ?? OperatorIdentity.Who;
        Audit(ev, who, who, OperationResult(ev, detail), "", detail.ReplaceLineEndings(" "), Short(session?.CardThumbprint), session?.CardReader ?? "");
    }

    /// <summary>
    /// An operation the caller reports as failed or refused is not written as „ok” (tester T1, 22.12.2026). The caller says it with the event, which is a constant of the
    /// application, and for an export with the field „phase” of its record; never with words found in the detail, where a folder or a signer can be named anything (R14C-1).
    /// </summary>
    internal static string OperationResult(string ev, string detail) => ev switch
    {
        OperationAudit.ControlFailed or OperationAudit.WorkspaceEmptyFailed => "failed",
        OperationAudit.MediaRegisterRefused or "licence.refused" => "refused",
        OperationAudit.ExportUnmasked when OperationAudit.PhaseOf(detail) == "failed" => "failed",
        _ => "ok",
    };

    // ───────────────────────── first run / recovery ─────────────────────────

    /// <summary>First run only: creates the primary administrator with account + password.</summary>
    public AuthResult CreatePrimaryAdmin(string account, string person, string password)
    {
        lock (_gate)
        {
            if (SetupState != AuthSetupState.FirstRun) return AuthResult.Fail("already_initialised", "administratorul principal există deja");
            account = account.Trim();
            if (account.Length == 0 || account.Count(c => c == '\\') > 1) return AuthResult.Fail("bad_account", "numele contului este invalid (DOMENIU\\utilizator sau utilizator)");
            if (string.IsNullOrWhiteSpace(person)) return AuthResult.Fail("bad_person", PersonMissing);
            var weak = PasswordRules.Check(password, account);
            if (weak is not null) return AuthResult.Fail("weak_password", weak);
            // not whenever the audit has entries: the start itself writes some before the first administrator, and a new station would be recorded as reinitialised
            bool reinit = HadAccounts();
            var now = _clock();
            Directory.CreateDirectory(Dir);
            // the last list of the accounts that are gone is kept: the copy of the new list would be written over it
            if (File.Exists(SealedCopyPath)) File.Move(SealedCopyPath, Path.Combine(Dir, $"accounts.sealed.anterior-{now.UtcDateTime:yyyyMMddHHmmss}-{Guid.NewGuid().ToString("N")[..8]}.json"));
            // The password first: a first start interrupted between the two files is a first start again, never an account without a password („recuperare parolă”).
            Json.Write(PasswordPath, PasswordRules.Create(account, password, now), durable: true);
            var written = WriteAccounts(new AccountsFile { Accounts = [new AuthAccount { Account = account, Person = person.Trim(), Role = AuthRole.Administrator, IsPrimaryAdmin = true, CreatedUtc = now }] });
            if (!File.Exists(PolicyPath)) Json.Write(PolicyPath, AuthPolicy.DefaultFor(_classified));
            if (reinit) Audit("auth.store_reinitialised", "(neautentificat)", account, "ok", "accounts.json absent; magazinul de autentificare a fost reinițializat offline", accounts: written);
            Audit("auth.primary_admin_created", "(neautentificat)", account, "ok", "creat cu cont + parolă la prima rulare", accounts: written);
            Audit("auth.password_set", "(neautentificat)", account, "ok", "parola administratorului principal setată (rămâne valabilă și după înrolarea unui card)");
            return AuthResult.Success();
        }
    }

    /// <summary>Documented recovery: primary_password.json was removed offline by an operating-system administrator; the primary administrator sets a new password.</summary>
    public AuthResult RecoverPrimaryPassword(string password)
    {
        lock (_gate)
        {
            if (SetupState != AuthSetupState.PasswordRecovery) return AuthResult.Fail("not_in_recovery", "recuperarea parolei nu este activă");
            var p = PrimaryAdmin!;
            var weak = PasswordRules.Check(password, p.Account);
            if (weak is not null) return AuthResult.Fail("weak_password", weak);
            Json.Write(PasswordPath, PasswordRules.Create(p.Account, password, _clock()), durable: true);
            Audit("auth.password_recovered", "(neautentificat)", p.Account, "ok", "parolă nouă după ștergerea offline a primary_password.json (procedura documentată)");
            return AuthResult.Success();
        }
    }

    // ───────────────────────── password sign-in (primary administrator only) ─────────────────────────

    public SignInResult SignInWithPassword(string account, string password, bool acknowledgeUnprotectedStore = false, NoticeAcceptance? notice = null)
    {
        lock (_gate)
        {
            account = (account ?? "").Trim();
            if (RefuseWithoutNotice(notice, account, "mod=parolă") is { } noNotice) return noNotice;
            var now = _clock();
            var store = StoreProtection;
            if (!store.Protected && !acknowledgeUnprotectedStore)
            {
                // the typed name is written only when it is an account: anything else may be a password typed in the wrong box
                Audit("auth.signin", "(neautentificat)", Find(account)?.Account ?? UnknownName(account), "refused", UnprotectedRefusal, "mod=parolă; " + string.Join("; ", store.Problems.Take(5)));
                return new SignInResult(false, UnprotectedRefusal, store.Message);
            }
            var acc = Find(account);
            if (acc is null)
            {
                PasswordRules.DummyVerify();
                Audit("auth.signin", "(neautentificat)", UnknownName(account), "refused", "invalid_credentials", "mod=parolă");
                return new SignInResult(false, "invalid_credentials", "cont sau parolă incorecte");
            }
            if (!acc.IsPrimaryAdmin)
            {
                Audit("auth.signin", "(neautentificat)", acc.Account, "refused", "password_mode_not_allowed", "mod=parolă; doar administratorul principal poate folosi parola");
                return new SignInResult(false, "password_mode_not_allowed", "acest cont se autentifică numai cu card și PIN; parola este permisă doar administratorului principal");
            }
            var rec = ReadPassword();
            if (rec is null)
            {
                Audit("auth.signin", "(neautentificat)", acc.Account, "refused", "no_primary_password", "parola nu este setată (recuperare)");
                return new SignInResult(false, "no_primary_password", "parola administratorului principal nu este setată; urmați procedura de recuperare");
            }
            if (rec.LockedUntilUtc is { } until && now < until)
            {
                var wait = until - now;
                Audit("auth.signin", "(neautentificat)", acc.Account, "refused", "locked_out", $"blocat încă {Math.Ceiling(wait.TotalSeconds)} s");
                return new SignInResult(false, "locked_out", $"autentificarea cu parolă este blocată temporar încă {FormatWait(wait)} după prea multe încercări greșite. Blocarea expiră singură; cardul (dacă este înrolat) rămâne utilizabil.");
            }
            if (!PasswordRules.Verify(rec, password ?? ""))
            {
                if (CountWrongPassword(rec, "(neautentificat)", acc.Account, now) is { } delay)
                    return new SignInResult(false, "locked_out", $"prea multe încercări greșite: autentificarea cu parolă este blocată {FormatWait(delay)}. Blocarea expiră singură.");
                Audit("auth.signin", "(neautentificat)", acc.Account, "failed", "invalid_credentials", $"mod=parolă; eșecuri consecutive {rec.FailedAttempts}/{Policy.LockoutThreshold}");
                return new SignInResult(false, "invalid_credentials", "cont sau parolă incorecte");
            }
            if (acc.Disabled)       // cannot normally happen (the primary administrator cannot be disabled); a hand-edited file is refused, and the integrity check reports it
            {
                Audit("auth.signin", acc.Account, acc.Account, "refused", "account_disabled", "mod=parolă");
                return new SignInResult(false, "account_disabled", "contul este dezactivat");
            }
            rec.FailedAttempts = 0; rec.Lockouts = 0; rec.LockedUntilUtc = null;
            Json.Write(PasswordPath, rec, durable: true);
            var warnings = new List<string>();
            var accounts = CheckReadableAccounts();
            if (!accounts.Ok) warnings.Add(accounts.Problem + " Autentificarea cu card este refuzată până când administratorul principal acceptă starea curentă (pagina „Autentificare și conturi”).");
            if (!store.Protected)
            {
                Audit("auth.store_unprotected_ack", acc.Account, acc.Account, "ok", "acknowledged", string.Join("; ", store.Problems.Take(10)));
                warnings.Add(store.Message);
            }
            var s = NewSession(acc, SignInMode.Password, null, null);
            s.StoreAcknowledged = !store.Protected;
            Audit("auth.signin", acc.Account, acc.Account, "ok", "password", WithNotice("mod=parolă", notice));
            AuditNoticeAccepted(acc, notice);
            if (!accounts.Ok && !ReferenceEquals(notice, UnlockReauth)) RecordMismatch(s, accounts);   // an unlock is the same session: it has its record
            return new SignInResult(true, "ok", "autentificat cu parolă", s, warnings);
        }
    }

    private static string UnknownName(string typed) => "(unknown) sha256:" + Short(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(typed.ToLowerInvariant()))));

    /// <summary>One wrong password, at sign-in or when changing it: counted in the password record; at the threshold password use is blocked (the delay is returned).</summary>
    private TimeSpan? CountWrongPassword(PasswordRecord rec, string actor, string account, DateTimeOffset now)
    {
        TimeSpan? delay = null;
        if (++rec.FailedAttempts >= Policy.LockoutThreshold)
        {
            rec.Lockouts++;
            delay = TimeSpan.FromSeconds(Math.Min(15 * 60, 30 * Math.Pow(2, Math.Min(rec.Lockouts - 1, 10))));
            rec.LockedUntilUtc = now + delay;
            rec.FailedAttempts = 0;
        }
        Json.Write(PasswordPath, rec, durable: true);
        if (delay is { } d) Audit("auth.lockout", actor, account, "locked", "too_many_failures", $"blocat {d.TotalSeconds:0} s (blocarea nr. {rec.Lockouts}); expiră singură");
        return delay;
    }

    private static string FormatWait(TimeSpan t) => t.TotalMinutes >= 1 ? $"{Math.Ceiling(t.TotalMinutes)} min" : $"{Math.Ceiling(t.TotalSeconds)} s";

    // ───────────────────────── card sign-in ─────────────────────────

    /// <summary>
    /// Card + PIN: lists certificates with a private key on inserted smart cards, validates the chain/revocation offline, asks the card to sign a random
    /// challenge (Windows / SafeNet shows the PIN prompt) and verifies the signature with the certificate's public key.
    /// </summary>
    public SignInResult SignInWithCard(ICardProvider provider, string? sha256Thumbprint = null, bool acknowledgeUnprotectedStore = false, NoticeAcceptance? notice = null)
    {
        lock (_gate)
        {
            if (RefuseWithoutNotice(notice, "", "mod=card+PIN") is { } noNotice) return noNotice;   // before the PIN prompt
            var picked = SelectCard(provider, sha256Thumbprint, out var early);
            if (early is not null) return early;
            var (card, acc, binding) = picked!.Value;
            // Unprotected store: an operator never signs in; an administrator only after an explicit acknowledgement. Refused before the PIN prompt.
            var store = StoreProtection;
            if (!store.Protected && (acc.Role != AuthRole.Administrator || !acknowledgeUnprotectedStore))
            {
                Audit("auth.signin", acc.Account, acc.Account, "refused", UnprotectedRefusal, "mod=card+PIN; " + string.Join("; ", store.Problems.Take(5)), Short(card.Sha256Thumbprint), card.Reader);
                return new SignInResult(false, UnprotectedRefusal, acc.Role == AuthRole.Administrator ? store.Message
                    : store.Message + " Un operator nu se poate autentifica până când IT nu restrânge drepturile folderului.");
            }
            var v = VerifyCard(provider, card, acc, binding, "auth.signin");
            if (!v.Ok) return new SignInResult(false, v.Reason, v.Message, Warnings: v.Warnings);
            var warnings = v.Warnings.ToList();
            if (!store.Protected)
            {
                Audit("auth.store_unprotected_ack", acc.Account, acc.Account, "ok", "acknowledged", string.Join("; ", store.Problems.Take(10)), Short(card.Sha256Thumbprint), card.Reader);
                warnings.Add(store.Message);
            }
            var s = NewSession(acc, SignInMode.Card, card.Sha256Thumbprint, card.Reader);
            s.StoreAcknowledged = !store.Protected;
            Audit("auth.signin", acc.Account, acc.Account, "ok", "card", WithNotice("mod=card+PIN", notice), Short(card.Sha256Thumbprint), card.Reader);
            AuditNoticeAccepted(acc, notice, Short(card.Sha256Thumbprint), card.Reader);
            return new SignInResult(true, "ok", "autentificat cu card", s, warnings);
        }
    }

    private (CardCertificate, AuthAccount, CardBinding)? SelectCard(ICardProvider provider, string? thumb, out SignInResult? early)
    {
        early = null;
        IReadOnlyList<CardCertificate> cards;
        try { cards = provider.Enumerate(); }
        catch (CardException ex) { early = Refuse("no_card", ex.Message, ""); return null; }
        if (cards.Count == 0) { early = Refuse("no_card", "nu s-a găsit niciun card cu certificat în cititor. Un badge RFID doar cu UID (fără cheie privată) nu este acceptat.", ""); return null; }
        var withKey = cards.Where(c => c.HasPrivateKey).ToList();
        if (withKey.Count == 0) { early = Refuse("no_private_key", "certificatul găsit nu are cheie privată pe card: un badge doar cu UID sau un certificat fără cheie nu este acceptat", ""); return null; }
        if (CheckReadableAccounts(out var list) is { Ok: false } check) { early = Refuse("integrity", check.Problem + " Autentificarea cu card este refuzată. Administratorul principal se poate autentifica cu parola și poate accepta starea curentă.", ""); return null; }
        var accounts = list.File?.Accounts ?? [];              // the list that was compared with the audit, not one read again after it
        var mapped = withKey.Select(c => (Card: c, Acc: accounts.FirstOrDefault(a => a.Cards.Any(b => b.Sha256Thumbprint == c.Sha256Thumbprint)))).Where(x => x.Acc is not null).ToList();
        if (thumb is not null) mapped = mapped.Where(x => x.Card.Sha256Thumbprint == thumb).ToList();
        if (mapped.Count == 0)
        {
            var first = (thumb is null ? withKey[0] : withKey.FirstOrDefault(c => c.Sha256Thumbprint == thumb) ?? withKey[0]);
            early = Refuse("unmapped_card", "cardul nu este înrolat pentru niciun cont; cereți administratorului să îl înroleze", Short(first.Sha256Thumbprint), first.Reader);
            return null;
        }
        if (mapped.Count > 1) { early = new SignInResult(false, "choose_card", "sunt mai multe carduri înrolate; alegeți unul", Choices: mapped.Select(m => m.Card).ToList()); return null; }
        var (card, acc) = mapped[0];
        return (card, acc!, acc!.Cards.First(b => b.Sha256Thumbprint == card.Sha256Thumbprint));
    }

    private SignInResult Refuse(string reason, string message, string thumb, string reader = "")
    {
        Audit("auth.signin", "(neautentificat)", "", "refused", reason, message, thumb, reader);
        return new SignInResult(false, reason, message);
    }

    private sealed record Verified(bool Ok, string Reason, string Message, IReadOnlyList<string> Warnings);

    /// <summary>Account/card flags, offline trust, then the signed challenge. The PIN prompt is shown only after the cheap checks pass.</summary>
    private Verified VerifyCard(ICardProvider provider, CardCertificate card, AuthAccount acc, CardBinding binding, string auditEvent)
    {
        Verified Deny(string reason, string message, IReadOnlyList<string>? w = null)
        {
            Audit(auditEvent, acc.Account, acc.Account, "refused", reason, message, Short(card.Sha256Thumbprint), card.Reader);
            return new Verified(false, reason, message, w ?? []);
        }
        if (acc.Disabled) return Deny("account_disabled", "contul este dezactivat");
        if (binding.Disabled) return Deny("card_disabled", "cardul este dezactivat");
        if (!string.Equals(binding.Serial, card.SerialHex, StringComparison.OrdinalIgnoreCase) || !string.Equals(binding.Issuer, card.Certificate.Issuer, StringComparison.Ordinal))
            return Deny("unmapped_card", "emitentul sau seria certificatului nu corespund înrolării");
        var trust = Trust.Validate(card.Certificate);
        if (!trust.Ok) return Deny(trust.Reason, trust.Message, trust.Warnings);
        var sig = SignChallenge(provider, card, out var failure);
        if (sig is null) return Deny(failure!.Value.Reason, failure.Value.Message, trust.Warnings);
        return new Verified(true, "ok", "", trust.Warnings);
    }

    /// <summary>Random challenge, signed by the card, verified with the public key of the certificate. Null with a reason on failure.</summary>
    private byte[]? SignChallenge(ICardProvider provider, CardCertificate card, out (string Reason, string Message)? failure)
    {
        failure = null;
        var challenge = Challenge(_clock());
        byte[] sig;
        try { sig = provider.Sign(card, challenge); }
        catch (CardException ex) { failure = (ex.Reason, ex.Message); return null; }
        catch (CryptographicException) { failure = ("sign_failed", "cardul nu a semnat (PIN greșit sau anulat, card scos sau blocat)"); return null; }
        if (!CardSignature.Verify(card.Certificate, challenge, sig)) { failure = ("bad_signature", "semnătura nu corespunde certificatului: cardul nu deține cheia privată a certificatului"); return null; }
        return sig;
    }

    internal static byte[] Challenge(DateTimeOffset now)
    {
        var prefix = Encoding.UTF8.GetBytes(ChallengePrefix + "\n");
        var nonce = RandomNumberGenerator.GetBytes(32);
        var ts = BitConverter.GetBytes(now.UtcTicks);
        return [.. prefix, .. nonce, .. ts];
    }
}
