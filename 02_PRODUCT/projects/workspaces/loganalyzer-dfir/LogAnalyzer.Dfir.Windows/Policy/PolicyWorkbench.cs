using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using LogAnalyzer.Dfir.Policy;

namespace LogAnalyzer.Dfir.Windows.Policy;

/// <summary>A policy opened in the workbench: the native policy, its library copy and what the import could not take.</summary>
public sealed record OpenedPolicy(PolicyDocument Policy, string LibraryPath, IReadOnlyList<string> Unsupported, IReadOnlyList<string> Metadata);

/// <summary>A registered policy as the library page lists it; <see cref="LibraryPath"/> is null when its library copy is missing (it can then not be reopened).</summary>
public sealed record PolicyLibraryEntry(string Id, string Version, string Title, PolicyStatus Status, DateTimeOffset? LastChangeUtc, string? LibraryPath);

/// <summary>
/// What the application uses to work with owner policies: open (native or imported), register, validate, dry-run, approve,
/// plan, apply, roll back. Every step is done as the signed-in application account (or, with no sign-in, the Windows account
/// running the process) — there is no typed operator or approver name — so approving needs a different account than the
/// registrar, and applying a different one than the approver (spec: no self-approval; security audit #2). Approve, apply
/// and roll back also need an administrator session (core gate in PolicyStore / PolicyExecutor).
/// Imported policies are written to the library as native YAML; that exact text is what the SHA-256 binds.
/// </summary>
public sealed class PolicyWorkbench
{
    private readonly Func<string> _identity;
    public string Root { get; }
    public PolicyStore Store { get; }
    public PolicyExecutor Executor { get; }
    public string LibraryDir => Path.Combine(Root, "library");
    public string EvidenceDir => Path.Combine(Root, "evidence");

    public PolicyWorkbench(string? root = null, IEnumerable<ISettingProvider>? providers = null, Func<string>? identity = null)
    {
        Root = root ?? DefaultRoot;
        // The signed-in application account when there is one (so a card-signed operator and an administrator on the same
        // Windows session are different people for approve/apply), otherwise the Windows account running the process.
        _identity = identity ?? (() => LogAnalyzer.Dfir.Auth.OperatorIdentity.SignedInAccount ?? CurrentWindowsAccount());
        Store = new PolicyStore(Path.Combine(Root, "store.json"));
        Executor = new PolicyExecutor(providers ?? WindowsSettingProviders.All(), EvidenceDir);
    }

    private static string CurrentWindowsAccount() { using var id = WindowsIdentity.GetCurrent(); return id.Name; }

    public static string DefaultRoot =>Path.GetDirectoryName(PolicyStore.DefaultPath)!;

    public string Operator => _identity();

    /// <summary>Opens a native policy (.lapolicy/.yaml/.yml/.json) or imports Registry.pol, .inf, audit.csv, LGPO text, a GPO backup zip or folder.</summary>
    public OpenedPolicy Open(string path)
    {
        if (Directory.Exists(path)) return Keep(PolicyImport.FromGpoBackup(GpoBackup.FromFolder(path), "1.0.0", path));
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext is ".lapolicy" or ".yaml" or ".yml" or ".json")
        {
            var p = PolicyLoader.LoadFile(path);
            return new OpenedPolicy(p, path, [], []);
        }
        var bytes = ReadCapped(path);
        var id = "IMPORT-" + Convert.ToHexString(SHA256.HashData(bytes))[..12];
        ImportReport r = ext switch
        {
            ".pol" => PolicyImport.FromRegistryPol(bytes, path.Contains(@"\User\", StringComparison.OrdinalIgnoreCase) ? "HKCU" : "HKLM", id, "1.0.0", Operator, path),
            ".inf" => PolicyImport.FromSecurityTemplate(SecurityTemplate.Decode(bytes), id, "1.0.0", Operator, path),
            ".csv" => PolicyImport.FromAuditCsv(SecurityTemplate.Decode(bytes), id, "1.0.0", Operator, path),
            ".txt" => PolicyImport.FromLgpoText(SecurityTemplate.Decode(bytes), id, "1.0.0", Operator, path),
            ".zip" => PolicyImport.FromGpoBackup(GpoBackup.FromZip(new MemoryStream(bytes)), "1.0.0", path),
            _ => throw new NotSupportedException($"Formatul „{ext}” nu este cunoscut (lapolicy, yaml, json, pol, inf, csv, txt LGPO, zip/folder backup GPO)."),
        };
        return Keep(r);
    }

    /// <summary>Largest policy file taken in (Registry.pol, .inf, audit.csv, LGPO text, a zipped GPO backup); real ones are far below it.</summary>
    public const int MaxImportBytes = 64 * 1024 * 1024;

    /// <summary>The whole file, read through one handle with the limit checked while reading (the length of a file on a stick or a share can change).</summary>
    internal static byte[] ReadCapped(string path, int max = MaxImportBytes)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length > max) throw TooLarge(path, max);
        using var copy = new MemoryStream((int)stream.Length);
        var buffer = new byte[81920];
        int n;
        while ((n = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            if (copy.Length + n > max) throw TooLarge(path, max);
            copy.Write(buffer, 0, n);
        }
        return copy.ToArray();
    }

    private static FormatException TooLarge(string path, int max) =>
        new($"„{Path.GetFileName(path)}” este mai mare decât limita de {max / (1024 * 1024)} MB pentru un fișier de politică; nu a fost citit.");

    /// <summary>Writes an imported policy to the library. An existing file with other text is never overwritten.</summary>
    private OpenedPolicy Keep(ImportReport r)
    {
        Directory.CreateDirectory(LibraryDir);
        var file = Path.Combine(LibraryDir, $"{Safe(r.Policy.Id)}@{Safe(r.Policy.Version)}.lapolicy");
        if (File.Exists(file))
        {
            var existing = PolicyLoader.LoadFile(file);
            if (existing.Sha256 != r.Policy.Sha256)
                throw new PolicyLifecycleException($"Biblioteca are deja {Path.GetFileName(file)} cu alt conținut; nu se suprascrie.");
        }
        else File.WriteAllText(file, r.Yaml, new UTF8Encoding(false));
        return new OpenedPolicy(PolicyLoader.LoadFile(file), file, r.Unsupported, r.Metadata);
    }

    /// <summary>The policies registered in the store, each with its library copy when it still exists (so a restart does not hide an earlier import).</summary>
    public IReadOnlyList<PolicyLibraryEntry> LibraryEntries() => Store.All().Select(r =>
    {
        var file = Path.Combine(LibraryDir, $"{Safe(r.Id)}@{Safe(r.Version)}.lapolicy");
        string? path = File.Exists(file) ? file : null;
        string title = "";
        if (path is not null)
        {
            try { title = PolicyLoader.LoadFile(path).Title; } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException or YamlDotNet.Core.YamlException) { path = null; }
        }
        return new PolicyLibraryEntry(r.Id, r.Version, title, r.Status, r.History.Count > 0 ? r.History[^1].AtUtc : null, path);
    }).ToList();

    private static string Safe(string s) => string.Concat(s.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));

    public PolicyRecord Register(PolicyDocument p) => Store.Register(p, Operator);
    public PolicyRecord Validate(PolicyDocument p) => Store.Validate(p, Operator);

    /// <summary>Dry run: reads every control on this station without changing anything; TESTED only if all were read.</summary>
    public (PolicyPlan Plan, PolicyRecord Record) DryRun(PolicyDocument p)
    {
        var plan = Executor.Plan(p);
        return (plan, Store.MarkTested(p, Operator, plan.Controls.Count - plan.Unreadable, plan.Unreadable));
    }

    public string? ApplyRefusal(PolicyDocument p) => Executor.ApplyRefusal(p, Store, Operator);
    public PolicyRecord Approve(PolicyDocument p, string reason) => Store.Approve(p, Operator, reason);
    public PolicyPlan Plan(PolicyDocument p) => Executor.Plan(p);
    public ExecutionRecord Apply(PolicyDocument p, PolicyPlan plan, string confirmedPlanSha256) => Executor.Apply(p, plan, Store, Operator, confirmedPlanSha256);
    public ExecutionRecord Rollback(PolicyDocument p, string executionId) => Executor.Rollback(p, executionId, Operator, Store);
    public PolicyRecord Retire(PolicyDocument p, string reason) => Store.Retire(p, Operator, reason);

    public string ComplianceDir => Path.Combine(EvidenceDir, "compliance");

    /// <summary>Reads the policy on this station and assesses it against an owner benchmark mapping (or the policy itself as baseline).</summary>
    public (Compliance.ComplianceAssessment Assessment, string AssessmentPath, string OscalPath) Assess(PolicyDocument p, string? benchmarkMappingPath = null)
    {
        var b = benchmarkMappingPath is null ? Compliance.BenchmarkLoader.FromPolicy(p) : Compliance.BenchmarkLoader.LoadFile(benchmarkMappingPath, p);
        var a = Compliance.ComplianceAssessment.Assess(b, p, Executor.Plan(p));
        var (ap, op) = a.Save(ComplianceDir);
        return (a, ap, op);
    }

    /// <summary>Executions recorded for a policy, newest first.</summary>
    public IReadOnlyList<ExecutionRecord> Executions(PolicyDocument p)
    {
        var dir = Path.Combine(EvidenceDir, "executions");
        if (!Directory.Exists(dir)) return [];
        return Directory.GetFiles(dir, "*.json").Select(f => Executor.Load(Path.GetFileNameWithoutExtension(f)))
            .Where(e => e.PolicySha256 == p.Sha256).OrderByDescending(e => e.StartedUtc).ToList();
    }
}
