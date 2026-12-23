using System.Text.Json;
using System.Text.Json.Serialization;
using LogAnalyzer.Dfir.Language;

namespace LogAnalyzer.Dfir.Policy;

public sealed record PolicyTransition(PolicyStatus From, PolicyStatus To, string Operator, DateTimeOffset AtUtc, string Reason, string PolicySha256)
{
    [JsonIgnore] public string FromText => PolicyWords.State(From);
    [JsonIgnore] public string ToText => PolicyWords.State(To);
}

public sealed class PolicyRecord
{
    public required string Id { get; init; }
    public required string Version { get; init; }
    public required string Sha256 { get; init; }
    public required string Author { get; init; }
    public required string RegisteredBy { get; init; }
    public PolicyStatus Status { get; set; }
    public List<PolicyTransition> History { get; init; } = [];
    public List<string> ValidationErrors { get; set; } = [];
}

public sealed class PolicyLifecycleException(string message) : InvalidOperationException(message);

/// <summary>
/// Lifecycle of owner policies (master spec §12): DRAFT → VALIDATED → TESTED → APPROVED → DEPLOYED → VERIFIED, RETIRED from any
/// state. Every step names the operator and the policy SHA-256; a policy whose text changed since registration is blocked
/// (a changed policy is a new DRAFT). Approval by the author or by whoever registered the policy is refused. Nothing
/// can be applied from DRAFT, VALIDATED or TESTED.
/// </summary>
public sealed class PolicyStore
{
    private readonly string _path;
    private readonly Dictionary<string, PolicyRecord> _records;

    public PolicyStore(string path)
    {
        _path = path;
        _records = File.Exists(path)
            ? JsonSerializer.Deserialize<List<PolicyRecord>>(File.ReadAllText(path))!.ToDictionary(r => Key(r.Id, r.Version))
            : [];
    }

    public static string DefaultPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LogAnalyzer", "Policies", "store.json");

    private static string Key(string id, string version) => $"{id}@{version}";

    /// <summary>Every registered policy, newest activity first (read-only listing for the library page; the lifecycle is unchanged).</summary>
    public IReadOnlyList<PolicyRecord> All() =>
        _records.Values.OrderByDescending(r => r.History.Count > 0 ? r.History[^1].AtUtc : DateTimeOffset.MinValue).ToList();

    public PolicyRecord? Get(PolicyDocument p) => _records.GetValueOrDefault(Key(p.Id, p.Version));

    public PolicyRecord Register(PolicyDocument p, string op)
    {
        // Review of the remediations #3: the registration is sealed in the authentication audit (who registered which text, which author), so the
        // self-approval check does not rely on the Author / RegisteredBy fields of this per-user file.
        var ledger = PolicyApprovals.Ledger;
        if (ledger is not null || LogAnalyzer.Dfir.Auth.OperatorIdentity.AuthenticationRequired)
        {
            op = PolicyApprovals.ActingAccount(op);
            ledger = PolicyApprovals.RequiredLedger();
        }
        if (Get(p) is { } existing)
        {
            if (!existing.Sha256.Equals(p.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new PolicyLifecycleException($"Politica {p.Id} versiunea {p.Version} există deja cu alt conținut (SHA-256 {existing.Sha256[..12]}…). Creșteți versiunea.");
            // Registered earlier outside the application (or before sealing existed): registering again from the application seals it.
            if (ledger is not null && ledger.RegisteringAccounts(p.Id, p.Version, p.Sha256, p.Author).Count == 0)
                ledger.RecordRegistration(p.Id, p.Version, p.Sha256, p.Author, op);
            return existing;
        }
        ledger?.RecordRegistration(p.Id, p.Version, p.Sha256, p.Author, op); // written first: if it fails, nothing is registered
        var r = new PolicyRecord { Id = p.Id, Version = p.Version, Sha256 = p.Sha256, Author = p.Author, RegisteredBy = op, Status = PolicyStatus.Draft };
        r.History.Add(new PolicyTransition(PolicyStatus.Draft, PolicyStatus.Draft, op, DateTimeOffset.UtcNow, "înregistrată", p.Sha256));
        _records[Key(p.Id, p.Version)] = r;
        Save();
        return r;
    }

    public PolicyRecord Validate(PolicyDocument p, string op)
    {
        var r = Require(p, PolicyStatus.Draft);
        var errors = PolicyValidator.Validate(p);
        r.ValidationErrors = errors;
        if (errors.Count > 0) { Save(); throw new PolicyLifecycleException($"Politica nu trece validarea ({errors.Count} erori): {string.Join("; ", errors.Take(5))}"); }
        return Move(r, p, PolicyStatus.Validated, op, "validare structurală trecută");
    }

    /// <summary>TESTED only after a dry run that read every control without error on a station.</summary>
    public PolicyRecord MarkTested(PolicyDocument p, string op, int controlsRead, int readErrors)
    {
        var r = Require(p, PolicyStatus.Validated);
        if (readErrors > 0 || controlsRead != p.Controls.Count)
            throw new PolicyLifecycleException($"Rularea de probă: {controlsRead} din {RoText.Count(p.Controls.Count, "setare citită", "setări citite")}, {RoText.Count(readErrors, "eroare de citire", "erori de citire")}. Politica rămâne „Validată”; motivul fiecărei setări necitite este în tabelul „Plan”.");
        return Move(r, p, PolicyStatus.Tested, op, $"rulare de probă: {RoText.Count(controlsRead, "setare citită", "setări citite")} fără erori");
    }

    public PolicyRecord Approve(PolicyDocument p, string approver, string reason)
    {
        LogAnalyzer.Dfir.Auth.OperatorIdentity.RequireHostChange(); // approving authorises a change of the station
        approver = PolicyApprovals.ActingAccount(approver);          // review #2: the signed-in account, never a typed name
        var ledger = PolicyApprovals.RequiredLedger();
        var r = Require(p, PolicyStatus.Tested);
        // Review of the remediations #3: the author is the one inside the hashed policy text, and the registering account is the one sealed in the
        // authentication audit; the store fields are checked too, but an edit of them can no longer make a self-approval pass.
        if (Same(approver, p.Author) || Same(approver, r.Author) || Same(approver, r.RegisteredBy))
            throw new PolicyLifecycleException($"Auto-aprobarea nu este permisă: {approver} este autorul sau cel care a înregistrat politica.");
        if (ledger is not null)
        {
            var registering = ledger.RegisteringAccounts(p.Id, p.Version, p.Sha256, p.Author);
            if (registering.Count == 0 && LogAnalyzer.Dfir.Auth.OperatorIdentity.AuthenticationRequired)
                throw new PolicyLifecycleException("Înregistrarea acestei politici (acest SHA-256) nu apare în jurnalul de autentificare sigilat, deci nu se poate verifica cine a înregistrat-o. " +
                    "Nu s-a schimbat nimic. Înregistrați din nou politica din aplicație, apoi cereți aprobarea altui administrator.");
            if (registering.Any(a => Same(approver, a)))
                throw new PolicyLifecycleException($"Auto-aprobarea nu este permisă: {approver} este autorul sau cel care a înregistrat politica.");
        }
        if (reason.Trim().Length == 0) throw new PolicyLifecycleException("Aprobarea cere o justificare.");
        // The sealed audit is the authority for the approval; this store is the lifecycle cache. Written first: if it fails, nothing is approved.
        ledger?.RecordApproval(p.Id, p.Version, p.Sha256, approver);
        return Move(r, p, PolicyStatus.Approved, approver, reason);
    }

    public PolicyRecord MarkDeployed(PolicyDocument p, string op, string executionId) =>
        Move(RequireUndoneOrApproved(p), p, PolicyStatus.Deployed, op, $"aplicată (execuția {executionId})");

    /// <summary>
    /// The history row of a cancellation, and the state it leaves: <paramref name="back"/> of <paramref name="written"/> written settings are as
    /// before. When none came back the state stays, except „Verificată” with a value changed since (<paramref name="changedSince"/>).
    /// </summary>
    public PolicyRecord MarkRolledBack(PolicyDocument p, string op, int back, int written, bool changedSince, string reason)
    {
        var r = Get(p) ?? throw new PolicyLifecycleException($"Politica {p.Id} {p.Version} nu este înregistrată.");
        CheckHash(r, p);
        var to = r.Status == PolicyStatus.Retired ? r.Status
            : written > 0 && back == written ? PolicyStatus.RolledBack
            : back > 0 ? PolicyStatus.PartlyRolledBack
            : changedSince && r.Status == PolicyStatus.Verified ? PolicyStatus.Deployed
            : r.Status;
        return Move(r, p, to, op, reason);
    }

    private PolicyRecord RequireUndoneOrApproved(PolicyDocument p) =>
        Get(p) is { Status: PolicyStatus.RolledBack or PolicyStatus.PartlyRolledBack } undone ? Require(p, undone.Status) : Require(p, PolicyStatus.Approved);

    public PolicyRecord MarkVerified(PolicyDocument p, string op, string executionId) =>
        Move(Require(p, PolicyStatus.Deployed), p, PolicyStatus.Verified, op, $"toate controalele verificate (execuția {executionId})");

    public PolicyRecord Retire(PolicyDocument p, string op, string reason)
    {
        var r = Get(p) ?? throw new PolicyLifecycleException($"Politica {p.Id} {p.Version} nu este înregistrată.");
        // Review of the remediations #2: the retirement is sealed; it cancels every earlier sealed approval of this text, so setting the
        // status back to APPROVED in this file does not make the policy applicable again (a new sealed approval would be needed).
        var ledger = PolicyApprovals.Ledger;
        if (ledger is not null || LogAnalyzer.Dfir.Auth.OperatorIdentity.AuthenticationRequired)
        {
            op = PolicyApprovals.ActingAccount(op);
            ledger = PolicyApprovals.RequiredLedger();
        }
        ledger?.RecordRetirement(p.Id, p.Version, p.Sha256, op);   // written first: if it fails, the store is not changed either
        return Move(r, p, PolicyStatus.Retired, op, reason);
    }

    /// <summary>Throws unless the policy may change the station now: APPROVED (first deployment) or DEPLOYED/VERIFIED (re-apply), same hash.</summary>
    public PolicyRecord RequireApplicable(PolicyDocument p)
    {
        var r = Get(p) ?? throw new PolicyLifecycleException($"Politica {p.Id} {p.Version} nu este înregistrată: nu se aplică.");
        CheckHash(r, p);
        if (r.Status is not (PolicyStatus.Approved or PolicyStatus.Deployed or PolicyStatus.Verified or PolicyStatus.RolledBack or PolicyStatus.PartlyRolledBack))
            throw new PolicyLifecycleException($"Politica este în starea „{PolicyWords.State(r.Status)}”: se poate aplica numai o politică aprobată.");
        return r;
    }

    private PolicyRecord Require(PolicyDocument p, PolicyStatus expected)
    {
        var r = Get(p) ?? throw new PolicyLifecycleException($"Politica {p.Id} {p.Version} nu este înregistrată.");
        CheckHash(r, p);
        if (r.Status != expected) throw new PolicyLifecycleException($"Pasul cere starea „{PolicyWords.State(expected)}”, iar politica este în starea „{PolicyWords.State(r.Status)}”.");
        return r;
    }

    private static void CheckHash(PolicyRecord r, PolicyDocument p)
    {
        if (!r.Sha256.Equals(p.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new PolicyLifecycleException($"SHA-256 al politicii s-a schimbat ({r.Sha256[..12]}… → {p.Sha256[..12]}…): pașii aprobați nu se mai aplică textului modificat.");
    }

    private PolicyRecord Move(PolicyRecord r, PolicyDocument p, PolicyStatus to, string op, string reason)
    {
        r.History.Add(new PolicyTransition(r.Status, to, op, DateTimeOffset.UtcNow, reason, p.Sha256));
        r.Status = to;
        Save();
        return r;
    }

    private static bool Same(string a, string b) => string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);

    private void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
        var tmp = _path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(_records.Values.ToList(), new JsonSerializerOptions { WriteIndented = true }));
        File.Move(tmp, _path, overwrite: true);
    }
}
