using System.Text.Json;
using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.IO;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Policy;

namespace LogAnalyzer.Dfir.Auth;

/// <summary>
/// Policy lifecycle in the sealed authentication audit (independent review, finding 2; review of the remediations, findings 1-3). The auth folder
/// is writable only by administrators and its audit head is sealed with a machine key, so a registration, approval, application, rollback or
/// retirement cannot be forged by editing the per-user policy store, execution records or their .sha256 sidecars.
/// What was written before a reseal (<see cref="ResealAudit"/>) vouches for nothing: whoever broke the audit may have written it (review R18A, finding 1).
/// </summary>
public sealed partial class AuthService : IPolicyApprovalLedger
{
    public const string PolicyApprovedEvent = "policy.approved";
    public const string PolicyRegisteredEvent = "policy.registered";
    public const string PolicyRetiredEvent = "policy.retired";
    public const string PolicyAppliedEvent = "policy.applied";
    public const string PolicyRolledBackEvent = "policy.rolled_back";

    internal static string ApprovalKey(string policyId, string version, string sha256) => $"{policyId}@{version} sha256:{sha256.ToUpperInvariant()}";

    private static string RegistrationDetail(string policyId, string version, string sha256, string author) =>
        $"{ApprovalKey(policyId, version, sha256)} author:{author.Trim()}";

    private static string AppliedDetail(string policyId, string version, string sha256, string executionId, string recordSha256, string valuesSha256) =>
        $"{ApprovalKey(policyId, version, sha256)} exec:{executionId} record:{recordSha256.ToUpperInvariant()} values:{valuesSha256.ToUpperInvariant()}";

    public void RecordApproval(string policyId, string version, string policySha256, string approver)
    {
        lock (_gate) Audit(PolicyApprovedEvent, approver, approver, "ok", "policy_approved", ApprovalKey(policyId, version, policySha256));
    }

    public void RecordRegistration(string policyId, string version, string policySha256, string author, string account)
    {
        lock (_gate) Audit(PolicyRegisteredEvent, account, account, "ok", "policy_registered", RegistrationDetail(policyId, version, policySha256, author));
    }

    public void RecordRetirement(string policyId, string version, string policySha256, string account)
    {
        lock (_gate) Audit(PolicyRetiredEvent, account, account, "ok", "policy_retired", ApprovalKey(policyId, version, policySha256));
    }

    public void RecordApplied(string policyId, string version, string policySha256, string executionId, string recordSha256, string valuesSha256, string account)
    {
        lock (_gate) Audit(PolicyAppliedEvent, account, account, "ok", "policy_applied", AppliedDetail(policyId, version, policySha256, executionId, recordSha256, valuesSha256));
    }

    public void RecordRolledBack(string policyId, string version, string policySha256, string rollbackId, string sourceExecutionId, string recordSha256, string account)
    {
        lock (_gate) Audit(PolicyRolledBackEvent, account, account, "ok", "policy_rolled_back",
            $"{ApprovalKey(policyId, version, policySha256)} exec:{rollbackId} of:{sourceExecutionId} record:{recordSha256.ToUpperInvariant()}");
    }

    public IReadOnlyList<PolicyApprovalEntry> Approvals(string policyId, string version, string policySha256)
    {
        lock (_gate)
        {
            var key = ApprovalKey(policyId, version, policySha256);
            var list = new List<PolicyApprovalEntry>();
            (PolicyApprovalEntry Approval, DateTimeOffset ResealedAt)? tooOld = null;
            // In audit order: a retirement of this text cancels every approval written before it (a new approval is needed after it), and so does a reseal of the audit.
            foreach (var e in TrustedEntries())
            {
                if (e.Result != "ok") continue;
                if (e.Event == AuditResealedEvent)
                {
                    if (list.Count > 0) tooOld = (list[^1], e.WhenUtc);
                    list.Clear();
                }
                if (e.Detail != key) continue;
                if (e.Event == PolicyRetiredEvent) { list.Clear(); tooOld = null; }
                else if (e.Event == PolicyApprovedEvent) list.Add(new PolicyApprovalEntry(e.Account, e.WhenUtc));
            }
            // Said, not only missing: the page then tells why a policy that it shows as approved cannot be applied, and the way out.
            if (list.Count == 0 && tooOld is { } old)
                throw new PolicyLifecycleException($"Aprobarea acestei politici{(Ordinary(old.Approval.Approver) ? $", scrisă pe numele contului {old.Approval.Approver}," : "")} este dinaintea resigilării jurnalului de audit din "
                    + $"{StationClock.Shown(old.ResealedAt, "dd.MM.yyyy HH:mm")} și nu mai contează: ce s-a scris până atunci nu se mai poate deosebi de o intrare falsă. "
                    + "Politica nu se poate aplica, iar o aplicare făcută înainte nu se poate anula din aplicație. Nu s-a schimbat nimic. "
                    + "Dați politicii o versiune nouă (rândul „version” din fișierul ei), deschideți fișierul și treceți-o din nou prin toți pașii, până la aprobare.");
            return list;
        }
    }

    public IReadOnlyList<string> RegisteringAccounts(string policyId, string version, string policySha256, string author)
    {
        lock (_gate)
        {
            var detail = RegistrationDetail(policyId, version, policySha256, author);
            bool Registers(AuthAuditEntry e) => e.Event == PolicyRegisteredEvent && e.Result == "ok" && e.Detail == detail;
            var entries = TrustedEntries();
            // Without a registration after the last reseal nobody is known to have registered it. With one, the earlier accounts stay: they can only refuse an approval.
            return SinceTheLastReseal(entries).Any(Registers) ? entries.Where(Registers).Select(e => e.Account).ToList() : [];
        }
    }

    public bool WasApplied(string policyId, string version, string policySha256, string executionId, string recordSha256, string valuesSha256, string account)
    {
        lock (_gate)
        {
            var detail = AppliedDetail(policyId, version, policySha256, executionId, recordSha256, valuesSha256);
            return SinceTheLastReseal(TrustedEntries()).Any(e => e.Event == PolicyAppliedEvent && e.Result == "ok" && e.Detail == detail && SameName(e.Account, account));
        }
    }

    /// <summary>
    /// The part of the audit that the key sealed entry by entry. What is before the last reseal was taken over as it was found: the chain needs no key, so it proves only the order of the lines.
    /// </summary>
    private static IEnumerable<AuthAuditEntry> SinceTheLastReseal(IReadOnlyList<AuthAuditEntry> entries)
    {
        int from = entries.Count;
        while (from > 0 && entries[from - 1] is not { Event: AuditResealedEvent, Result: "ok" }) from--;
        return entries.Skip(from);
    }

    /// <summary>
    /// For the person who reseals the audit: which policies were waiting for their second person (registered or approved, not applied or retired since), because these steps no longer count after it.
    /// Empty when there is none.
    /// </summary>
    private string PoliciesThatStartAgain()
    {
        const string general = "Înregistrările și aprobările de politici scrise înainte de resigilare nu mai contează";
        const string wayOut = " O politică neaprobată se înregistrează din nou, apoi o aprobă alt administrator; una aprobată primește o versiune nouă și trece din nou prin toți pașii.";
        var waiting = new List<string>();
        try
        {
            foreach (var e in Json.ReadLines<AuthAuditEntry>(AuditPath))
            {
                if (e.Result != "ok") continue;
                if (e.Event == AuditResealedEvent) waiting.Clear();          // told at that reseal
                if (e.Event is not (PolicyRegisteredEvent or PolicyApprovedEvent or PolicyAppliedEvent or PolicyRetiredEvent) || (e.Detail ?? "").Split(" sha256:")[0] is not { Length: > 0 } policy) continue;
                waiting.Remove(policy);
                if (e.Event is PolicyRegisteredEvent or PolicyApprovedEvent) waiting.Add(policy);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException) { return general + "." + wayOut; }
        if (waiting.Count == 0) return "";
        var named = waiting.Where(Ordinary).Take(3).Select(p => p.Replace("@", " ")).ToList();
        var more = waiting.Count - named.Count;
        return $"{general}, iar {RoText.CountFem(waiting.Count, "politică aștepta", "politici așteptau")} a doua persoană"
            + (named.Count > 0 ? ": " + string.Join(", ", named) + (more > 0 ? $" și încă {more}" : "") : "") + "." + wayOut;
    }

    /// <summary>What was written before a reseal may be forged: a name from there is repeated on a page only when it is made of the characters of a name.</summary>
    private static bool Ordinary(string? name) => name is { Length: > 0 and <= 100 } && name.All(c => char.IsLetterOrDigit(c) || c is '@' or '\\' or '.' or '-' or '_' or ' ');

    /// <summary>The audit lines, after the keyed chain verified; a broken chain cannot vouch for any policy step.</summary>
    private IReadOnlyList<AuthAuditEntry> TrustedEntries()
    {
        if (!File.Exists(AuditPath)) return [];
        if (VerifyAudit().Status == ChainStatus.Broken)
            throw new PolicyLifecycleException("Jurnalul de autentificare sigilat este deteriorat sau modificat: pașii politicii nu pot fi verificați. Nu s-a schimbat nimic.");
        return Json.ReadLines<AuthAuditEntry>(AuditPath).ToList();
    }
}
