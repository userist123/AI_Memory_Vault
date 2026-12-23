using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.IO;

namespace LogAnalyzer.Dfir.Auth;

public enum SessionStatus { Active, Locked, Ended }

public sealed partial class AuthService
{
    // ───────────────────────── sessions ─────────────────────────

    private AuthSession NewSession(AuthAccount acc, SignInMode mode, string? thumb, string? reader)
    {
        var s = new AuthSession(acc.Account, acc.Person, acc.Role, acc.IsPrimaryAdmin, mode, thumb, reader, _clock(), _ticks) { IdleLimitMs = IdleLimitMs() };
        _sessions[s.Id] = s;
        return s;
    }

    private long IdleLimitMs() => (long)TimeSpan.FromMinutes(Policy.IdleLockMinutes).TotalMilliseconds;

    private bool Valid(AuthSession? s) => s is not null && !s.Ended && !s.Locked && _sessions.TryGetValue(s.Id, out var x) && ReferenceEquals(x, s);

    public AuthResult AuthorizeAdministrator(AuthSession? s)
    {
        lock (_gate)
        {
            if (!Valid(s)) return AuthResult.Fail("not_signed_in", "nu există o sesiune autentificată activă");
            var acc = Find(s!.Account);
            if (acc is null || acc.Disabled) return AuthResult.Fail("not_signed_in", "contul nu mai este activ");
            // both: the file alone gives nothing, because it can be an edited one
            return s.Role == AuthRole.Administrator && acc.Role == AuthRole.Administrator ? AuthResult.Success() : AuthResult.Fail("not_authorized", OperatorIdentity.AdministratorOnlyMessage);
        }
    }

    public void SignOut(AuthSession session)
    {
        lock (_gate)
        {
            if (session.Ended) return;
            session.Ended = true; session.LockReason = "signout";
            _sessions.Remove(session.Id);
            Audit("auth.signout", session.Account, session.Account, "ok", "signout", card: Short(session.CardThumbprint), reader: session.CardReader ?? "");
        }
    }

    /// <summary>
    /// Called periodically by the UI. Ends the session if the account or the card was disabled (immediate), applies role changes, locks on inactivity
    /// (all sessions) and, for a card session only, when the card is no longer in the reader. A password session never locks on card removal.
    /// A list of accounts that cannot be read is not a disabled account: the session goes on for a few checks and is then locked, not ended. The same for an audit that
    /// another program holds when it has to be asked about a changed list (R15A-3): the check did not happen, and until one does the list only takes rights away.
    /// A list that the audit does not vouch for (edited outside the application) can only take a right away, never give one.
    /// </summary>
    public SessionStatus CheckSession(AuthSession session, ICardProvider? provider = null)
    {
        lock (_gate)
        {
            if (session.Ended) return SessionStatus.Ended;
            var list = ReadList();
            bool vouchedFor = false, auditUnread = false;
            try { vouchedFor = list.File is not null && IsVouchedFor(session, ref list); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { auditUnread = true; }
            session.UnreadableChecks = list.Problem is null && !auditUnread ? 0 : session.UnreadableChecks + 1;
            if (list.Problem is null)
            {
                var acc = list.File?.Accounts.FirstOrDefault(a => SameName(a.Account, session.Account));
                if (acc is null || acc.Disabled) return EndSession(session, "account_disabled");
                if (session.Mode == SignInMode.Card && acc.Cards.FirstOrDefault(c => c.Sha256Thumbprint == session.CardThumbprint) is not { Disabled: false }) return EndSession(session, "card_disabled");
                if (vouchedFor || acc.Role < session.Role) session.Role = acc.Role;
            }
            if (session.Locked) return SessionStatus.Locked;
            session.IdleLimitMs = IdleLimitMs();
            if (session.IdleMs >= session.IdleLimitMs) return LockSession(session, "idle");
            if (session.Mode == SignInMode.Card && provider is not null && !SafePresent(provider, session.CardThumbprint!)) return LockSession(session, "card_removed");
            if (session.UnreadableChecks >= MaxUnreadableChecks) return LockSession(session, auditUnread ? AuditUnreadableReason : AccountsUnreadableReason);
            return SessionStatus.Active;
        }
    }

    /// <summary>How many checks in a row may find the accounts file, or the audit that vouches for it, unreadable before the session is locked (a check comes every two seconds).</summary>
    internal const int MaxUnreadableChecks = 5;

    /// <summary>The reason a session is locked because the sealed audit could not be read when a changed list of accounts had to be compared with it.</summary>
    public const string AuditUnreadableReason = "audit_unreadable";

    private static bool SafePresent(ICardProvider p, string thumb)
    {
        try { return p.IsPresent(thumb); } catch (CardException) { return false; }
    }

    private SessionStatus EndSession(AuthSession s, string reason)
    {
        s.Ended = true; s.LockReason = reason; _sessions.Remove(s.Id);
        Audit("auth.session_ended", s.Account, s.Account, "ended", reason, card: Short(s.CardThumbprint), reader: s.CardReader ?? "");
        return SessionStatus.Ended;
    }

    private SessionStatus LockSession(AuthSession s, string reason)
    {
        s.Locked = true; s.LockReason = reason;
        Audit("auth.session_locked", s.Account, s.Account, "locked", reason, card: Short(s.CardThumbprint), reader: s.CardReader ?? "");
        return SessionStatus.Locked;
    }

    /// <summary>Unlocks with the same method as the session (card + PIN, or the primary administrator's password). Another account never unlocks it.</summary>
    public AuthResult Unlock(AuthSession session, ICardProvider? provider = null, string? password = null)
    {
        lock (_gate)
        {
            if (session.Ended) return AuthResult.Fail("ended", "sesiunea s-a încheiat; autentificați-vă din nou");
            if (!session.Locked) return AuthResult.Success();
            if (AccountsProblem is { } problem) return AuthResult.Fail(AccountsUnreadableReason, $"lista conturilor nu poate fi citită acum ({problem}); sesiunea rămâne blocată, încercați din nou");
            SignInResult r;
            if (session.Mode == SignInMode.Card)
            {
                if (provider is null) return AuthResult.Fail("no_card", "introduceți cardul");
                r = SignInWithCard(provider, session.CardThumbprint, session.StoreAcknowledged, UnlockReauth);
            }
            else r = SignInWithPassword(session.Account, password ?? "", session.StoreAcknowledged, UnlockReauth);
            if (!r.Ok) return AuthResult.Fail(r.Reason, r.Message);
            _sessions.Remove(r.Session!.Id); r.Session.Ended = true;      // the probe session is discarded; the original one is unlocked
            if (!SameName(r.Session.Account, session.Account)) return AuthResult.Fail("other_account", "altă persoană nu poate debloca sesiunea");
            session.Locked = false; session.LockReason = ""; session.RestartIdle();
            Audit("auth.session_unlocked", session.Account, session.Account, "ok", "unlock", card: Short(session.CardThumbprint), reader: session.CardReader ?? "");
            return AuthResult.Success();
        }
    }

    // ───────────────────────── accounts, cards, roles ─────────────────────────

    /// <summary>
    /// The gate of every administration action. The right is the one of the session AND of the list the audit vouches for; the action works on exactly that list
    /// (<paramref name="file"/>), so an edit made meanwhile is neither used nor sealed.
    /// </summary>
    private AuthResult Admin(AuthSession? actor, out AccountsFile? file)
    {
        file = null;
        if (!Valid(actor)) return AuthResult.Fail("not_signed_in", "nu există o sesiune autentificată activă");
        var role = AuthRole.Operator;
        if (actor!.Role == AuthRole.Administrator)
        {
            if (RefuseUnlessVouchedFor(actor, out file) is { } refused)
            {
                Audit("auth.denied", actor.Account, actor.Account, "refused", refused.Reason, "acțiune de administrare refuzată");
                return refused;
            }
            var acc = file?.Accounts.FirstOrDefault(a => SameName(a.Account, actor.Account));
            if (acc is null || acc.Disabled) return AuthResult.Fail("not_signed_in", "contul nu mai este activ");
            role = acc.Role;
        }
        if (role != AuthRole.Administrator)
        {
            Audit("auth.denied", actor.Account, actor.Account, "refused", "not_authorized", "acțiune rezervată administratorului");
            return AuthResult.Fail("not_authorized", OperatorIdentity.AdministratorOnlyMessage);
        }
        return AuthResult.Success();
    }

    /// <summary>An account without a person behind it says nothing in a register or in the audit, where the officer reads names.</summary>
    private const string PersonMissing = "scrieți numele și prenumele persoanei; contul nu a fost creat";

    public AuthResult CreateAccount(AuthSession actor, string account, string person, AuthRole role)
    {
        lock (_gate)
        {
            var a = Admin(actor, out var file); if (!a.Ok) return a;
            account = account.Trim();
            if (account.Length == 0 || account.Count(c => c == '\\') > 1 || account.StartsWith('\\') || account.EndsWith('\\')) return AuthResult.Fail("bad_account", "numele contului este invalid (DOMENIU\\utilizator sau utilizator)");
            if (string.IsNullOrWhiteSpace(person)) return AuthResult.Fail("bad_person", PersonMissing);
            if (file!.Accounts.Any(x => SameName(x.Account, account))) return AuthResult.Fail("exists", "contul există deja");
            file.Accounts.Add(new AuthAccount { Account = account, Person = person.Trim(), Role = role, CreatedUtc = _clock() });
            var written = WriteAccounts(file);
            Audit("auth.account_created", actor.Account, account, "ok", "created", $"rol={role}; autentificare numai cu card", accounts: written);
            return AuthResult.Success();
        }
    }

    public AuthResult SetRole(AuthSession actor, string account, AuthRole role)
    {
        lock (_gate)
        {
            var a = Admin(actor, out var file); if (!a.Ok) return a;
            var t = file?.Accounts.FirstOrDefault(x => SameName(x.Account, account));
            if (t is null) return AuthResult.Fail("not_found", "contul nu există");
            if (t.IsPrimaryAdmin) return AuthResult.Fail("primary_protected", "rolul administratorului principal nu se schimbă din aplicație");
            var old = t.Role; t.Role = role;
            var written = WriteAccounts(file!);
            foreach (var s in _sessions.Values.Where(x => SameName(x.Account, t.Account))) s.Role = role;
            Audit("auth.role_changed", actor.Account, t.Account, "ok", "role_change", $"{old} -> {role}", accounts: written);
            return AuthResult.Success();
        }
    }

    /// <summary>Corrects the name of the person behind an account; the account name stays. The audit keeps both names.</summary>
    public AuthResult SetPerson(AuthSession actor, string account, string person)
    {
        lock (_gate)
        {
            var a = Admin(actor, out var file); if (!a.Ok) return a;
            person = (person ?? "").Trim();
            if (person.Length == 0) return AuthResult.Fail("bad_person", "scrieți numele și prenumele corect");
            var t = file?.Accounts.FirstOrDefault(x => SameName(x.Account, account));
            if (t is null) return AuthResult.Fail("not_found", "contul nu există");
            if (t.Person == person) return AuthResult.Fail("unchanged", "numele este deja acesta");
            var old = t.Person; t.Person = person;
            var written = WriteAccounts(file!);
            Audit("auth.person_renamed", actor.Account, t.Account, "ok", "person_rename", $"{old} -> {person}", accounts: written);
            return AuthResult.Success();
        }
    }

    public AuthResult SetAccountDisabled(AuthSession actor, string account, bool disabled)
    {
        lock (_gate)
        {
            var a = Admin(actor, out var file); if (!a.Ok) return a;
            var t = file?.Accounts.FirstOrDefault(x => SameName(x.Account, account));
            if (t is null) return AuthResult.Fail("not_found", "contul nu există");
            if (t.IsPrimaryAdmin) return AuthResult.Fail("primary_protected", "administratorul principal nu poate fi dezactivat din aplicație (accesul cu parolă trebuie să rămână disponibil)");
            t.Disabled = disabled;
            var written = WriteAccounts(file!);
            foreach (var s in _sessions.Values.Where(x => SameName(x.Account, t.Account)).ToList()) if (disabled) EndSession(s, "account_disabled");
            Audit(disabled ? "auth.account_disabled" : "auth.account_enabled", actor.Account, t.Account, "ok", disabled ? "disabled" : "enabled", accounts: written);
            return AuthResult.Success();
        }
    }

    public AuthResult SetCardDisabled(AuthSession actor, string account, string sha256Thumbprint, bool disabled)
    {
        lock (_gate)
        {
            var a = Admin(actor, out var file); if (!a.Ok) return a;
            var t = file?.Accounts.FirstOrDefault(x => SameName(x.Account, account));
            var b = t?.Cards.FirstOrDefault(c => c.Sha256Thumbprint == sha256Thumbprint);
            if (t is null || b is null) return AuthResult.Fail("not_found", "contul sau cardul nu există");
            b.Disabled = disabled;
            var written = WriteAccounts(file!);
            foreach (var s in _sessions.Values.Where(x => x.CardThumbprint == sha256Thumbprint).ToList()) if (disabled) EndSession(s, "card_disabled");
            Audit(disabled ? "auth.card_disabled" : "auth.card_enabled", actor.Account, t.Account, "ok", disabled ? "disabled" : "enabled", card: Short(sha256Thumbprint), accounts: written);
            return AuthResult.Success();
        }
    }

    /// <summary>
    /// Binds a card certificate to an account (thumbprint, issuer, serial; never the key). The administrator may enrol any account; a signed-in user may
    /// enrol an additional card for their own account (replacement). The certificate must chain to an imported CA and the card must sign a challenge.
    /// </summary>
    public AuthResult EnrollCard(AuthSession actor, string account, CardCertificate card, ICardProvider provider)
    {
        lock (_gate)
        {
            if (CheckEnrolment(actor, account, card, out _, out _, out _) is { } refused) return refused;
        }
        // Outside the lock: the PIN window can stay open for minutes, and the periodic check (CheckSession) must still be able to lock the session.
        var sig = SignChallenge(provider, card, out var failure);
        lock (_gate)
        {
            if (sig is null) { Audit("auth.card_enrolled", actor.Account, account, "refused", failure!.Value.Reason, failure.Value.Message, Short(card.Sha256Thumbprint), card.Reader); return AuthResult.Fail(failure.Value.Reason, failure.Value.Message); }
            // Everything decided before the signature is decided again: the session, the account or the card may have changed meanwhile.
            if (!Valid(actor))
            {
                const string why = "sesiunea s-a blocat sau s-a încheiat cât timp era deschisă fereastra pentru PIN; cardul nu a fost înrolat";
                Audit("auth.card_enrolled", actor.Account, account, "refused", "not_signed_in", why, Short(card.Sha256Thumbprint), card.Reader);
                return AuthResult.Fail("not_signed_in", why);
            }
            if (CheckEnrolment(actor, account, card, out var file, out var t, out var warnings) is { } refused) return refused;
            t!.Cards.Add(new CardBinding
            {
                Sha256Thumbprint = card.Sha256Thumbprint, Issuer = card.Certificate.Issuer, Serial = card.SerialHex, Subject = card.Certificate.Subject,
                EnrolledUtc = _clock(), EnrolledBy = actor.Account,
            });
            var written = WriteAccounts(file!);
            Audit("auth.card_enrolled", actor.Account, t.Account, "ok", "enrolled", $"subiect={card.Certificate.Subject}; serie={card.SerialHex}", Short(card.Sha256Thumbprint), card.Reader, accounts: written);
            return AuthResult.Success(string.Join(" | ", warnings));
        }
    }

    /// <summary>Whether this actor may enrol this card for this account now; null when yes. Called under <c>_gate</c>.</summary>
    private AuthResult? CheckEnrolment(AuthSession actor, string account, CardCertificate card, out AccountsFile? file, out AuthAccount? t, out IReadOnlyList<string> warnings)
    {
        file = null; t = null; warnings = [];
        if (!Valid(actor)) return AuthResult.Fail("not_signed_in", "nu există o sesiune autentificată activă");
        if (!SameName(actor.Account, account))
        {
            var a = Admin(actor, out file); if (!a.Ok) return a;
        }
        else if (RefuseUnlessVouchedFor(actor, out file) is { } changed) return changed;     // his own card also writes the list and seals it
        t = file?.Accounts.FirstOrDefault(x => SameName(x.Account, account));
        if (t is null) return AuthResult.Fail("not_found", "contul nu există");
        if (t.Disabled) return AuthResult.Fail("account_disabled", "contul este dezactivat");
        if (!card.HasPrivateKey) return AuthResult.Fail("no_private_key", "certificatul nu are cheie privată pe card: un badge doar cu UID nu poate fi înrolat");
        if (file!.Accounts.Any(x => x.Cards.Any(c => c.Sha256Thumbprint == card.Sha256Thumbprint)))
            return AuthResult.Fail("already_enrolled", "cardul este deja înrolat");
        var trust = Trust.Validate(card.Certificate);
        if (!trust.Ok) { Audit("auth.card_enrolled", actor.Account, t.Account, "refused", trust.Reason, trust.Message, Short(card.Sha256Thumbprint), card.Reader); return AuthResult.Fail(trust.Reason, trust.Message); }
        warnings = trust.Warnings;
        return null;
    }

    // ───────────────────────── trust store, CRLs, policy ─────────────────────────

    public AuthResult ImportTrustCertificate(AuthSession actor, byte[] data, string sourceName)
    {
        lock (_gate)
        {
            var a = Admin(actor, out _); if (!a.Ok) return a;
            X509Certificate2 cert;
            try { cert = CertificateTrust.LoadCertificate(data); }
            catch (Exception ex) when (ex is CryptographicException or FormatException) { return AuthResult.Fail("bad_file", "fișierul nu este un certificat X.509 (DER sau PEM)"); }
            var bc = cert.Extensions.OfType<X509BasicConstraintsExtension>().FirstOrDefault();
            if (bc is null || !bc.CertificateAuthority) return AuthResult.Fail("not_ca", "certificatul nu este de autoritate de certificare (CA); se importă numai certificate CA");
            var thumb = Convert.ToHexStringLower(SHA256.HashData(cert.RawData));
            Directory.CreateDirectory(TrustDir);
            File.WriteAllBytes(Path.Combine(TrustDir, thumb + ".cer"), cert.RawData);
            var warn = DateTimeOffset.UtcNow > cert.NotAfter ? " (atenție: certificatul CA a expirat)" : "";
            Audit("auth.trust_imported", actor.Account, "", "ok", "trust_import", $"subiect={cert.Subject}; sha256={thumb}; fișier={Path.GetFileName(sourceName)}{warn}");
            return AuthResult.Success(cert.Subject + warn);
        }
    }

    public AuthResult ImportCrl(AuthSession actor, byte[] data, string sourceName)
    {
        lock (_gate)
        {
            var a = Admin(actor, out _); if (!a.Ok) return a;
            ParsedCrl crl;
            try { crl = ParsedCrl.Parse(data); } catch (FormatException ex) { return AuthResult.Fail("bad_file", Language.ErrorText.Of(ex)); }
            if (crl.IsDelta) return AuthResult.Fail("delta", "CRL-urile delta nu sunt acceptate; importați CRL-ul complet");
            var issuer = Trust.LoadAnchors().FirstOrDefault(c => c.SubjectName.RawData.AsSpan().SequenceEqual(crl.IssuerRaw) && crl.VerifySignature(c));
            if (issuer is null) return AuthResult.Fail("untrusted_crl", "CRL-ul nu este semnat de niciun CA importat (importați mai întâi CA-ul emitent)");
            var name = "crl-" + Convert.ToHexStringLower(SHA256.HashData(crl.IssuerRaw))[..16] + ".crl";
            var path = Path.Combine(CrlDir, name);
            if (File.Exists(path))
            {
                try
                {
                    var existing = ParsedCrl.Parse(File.ReadAllBytes(path));
                    if (crl.ThisUpdate < existing.ThisUpdate) return AuthResult.Fail("older", $"CRL-ul este mai vechi (thisUpdate {crl.ThisUpdate:u}) decât cel instalat ({existing.ThisUpdate:u}); nu se înlocuiește");
                }
                catch (Exception ex) when (ex is FormatException or IOException) { }
            }
            Directory.CreateDirectory(CrlDir);
            File.WriteAllBytes(path, crl.Der);
            Audit("auth.crl_imported", actor.Account, "", "ok", "crl_import",
                $"emitent={issuer.Subject}; thisUpdate={crl.ThisUpdate:u}; nextUpdate={(crl.NextUpdate is { } n ? n.ToString("u") : "-")}; revocate={crl.RevokedSerials.Count}; fișier={Path.GetFileName(sourceName)}");
            var warn = crl.NextUpdate is { } nu && nu < _clock() ? "CRL-ul importat este deja expirat (nextUpdate în trecut)" : "";
            return AuthResult.Success(warn);
        }
    }

    public AuthResult SetPolicy(AuthSession actor, AuthPolicy policy)
    {
        lock (_gate)
        {
            var a = Admin(actor, out _); if (!a.Ok) return a;
            var old = Policy; var neu = policy.Normalised();
            Json.Write(PolicyPath, neu);
            Audit("auth.policy_changed", actor.Account, "", "ok", "policy", $"crl lipsă: {old.MissingCrl} -> {neu.MissingCrl}; prag blocare {old.LockoutThreshold} -> {neu.LockoutThreshold}; inactivitate {old.IdleLockMinutes} -> {neu.IdleLockMinutes} min");
            return AuthResult.Success();
        }
    }

    // ───────────────────────── primary administrator password ─────────────────────────

    public AuthResult ChangePassword(AuthSession session, string current, string next)
    {
        lock (_gate)
        {
            if (!Valid(session)) return AuthResult.Fail("not_signed_in", "nu există o sesiune autentificată activă");
            if (!session.IsPrimaryAdmin) return AuthResult.Fail("password_mode_not_allowed", "numai administratorul principal are parolă");
            if (RefuseWrongPassword(session, current, "auth.password_changed") is { } refused) return refused;
            var weak = PasswordRules.Check(next, session.Account);
            if (weak is not null) return AuthResult.Fail("weak_password", weak);
            var neu = PasswordRules.Create(session.Account, next, _clock());
            Json.Write(PasswordPath, neu);
            Audit("auth.password_changed", session.Account, session.Account, "ok", "changed");
            return AuthResult.Success();
        }
    }

    /// <summary>Accounts of the auth store that have no entry in the users register (clearances are entered there by the administrator).</summary>
    public IEnumerable<string> AccountsMissingFromRegister(LogAnalyzer.Dfir.Registers.UsersRegister register) =>
        Accounts().Where(a => !register.ForAccount(a.Account).Any()).Select(a => a.Account);
}
