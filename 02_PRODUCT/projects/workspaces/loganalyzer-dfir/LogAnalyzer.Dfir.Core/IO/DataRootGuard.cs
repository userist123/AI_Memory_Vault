using System.Security.Cryptography;
using LogAnalyzer.Dfir.Auth;

namespace LogAnalyzer.Dfir.IO;

/// <summary>What Windows says about one file or folder: the owner, the allow-ACEs (SID, rights mask; inherit-only ones included) and the number of hard links.</summary>
public sealed record EntryFacts(string OwnerSid, IReadOnlyList<(string Sid, int Rights)> AllowAces, int HardLinks = 1);

/// <summary>One item under the data folder; <c>Path</c> is relative with "/" ("" = the data folder itself).</summary>
public sealed record DataRootEntry(string Path, bool IsDirectory, bool IsLink, EntryFacts? Facts);

public sealed record DataRootScan(IReadOnlyList<DataRootEntry> Entries, IReadOnlyList<string> Failures);

public enum DataRootAction { Ok, Tighten, Ask, NotVerified }

/// <summary><c>Foreign</c>: owned by an account that is not trusted. <c>Links</c>: junctions, symbolic links and files with more than one hard link. <c>Writable</c>: trusted owner, but the rights let others change it.</summary>
public sealed record DataRootDecision(DataRootAction Action, IReadOnlyList<DataRootEntry> Foreign, IReadOnlyList<DataRootEntry> Links,
    IReadOnlyList<DataRootEntry> Writable, IReadOnlyList<string> Failures);

/// <summary>One change of rights. <c>TakeOwnership</c>: Administrators become the owner and the item's own rules are dropped (it inherits again).</summary>
public sealed record DataRootChange(string Path, bool IsDirectory, bool TakeOwnership);

/// <summary>The thin operating-system part of the check.</summary>
public interface IDataRootSystem
{
    /// <summary>Runs <paramref name="work"/> with the rights that let an administrator look at and take back what an ACL keeps from him; they end with the call.</summary>
    void Privileged(Action work);
    EntryFacts Read(string fullPath);
    /// <summary>Creates the data folder: owner Administrators, SYSTEM and Administrators full control, Users read and execute, all inherited.</summary>
    void CreateRoot(string fullPath);
    /// <summary>Restricts one item without following links; throws when it is a link, has several hard links or is held open for writing.</summary>
    void Apply(string root, DataRootChange change);
}

/// <summary>What the administrator is asked about. <c>Failure</c> is why the previous take-over did not succeed ("" = first question).</summary>
public sealed record DataRootQuestion(string Root, DataRootDecision Decision, string Failure)
{
    /// <summary>A link is never taken over: it can only be removed by hand.</summary>
    public bool CanTakeOver => Decision.Links.Count == 0;
}

/// <summary><c>Continue</c> false = the application closes. <c>Audit</c> is written to the sealed audit once it is open; <c>Notice</c> ("" = none) is shown to the user.</summary>
public sealed record DataRootOutcome(bool Continue, IReadOnlyList<(string Event, string Detail)> Audit, string Notice);

/// <summary>
/// The one start-up check of the application's machine-wide data folder (%ProgramData%\LogAnalyzer), before anything is read from it. A folder made by a standard
/// user, or a file added by one, is never used silently. The auth folder keeps its own rule (<see cref="AuthStoreProtection"/>, checked at sign-in) and the device
/// monitor's journal file stays writable by every account; links are refused everywhere.
/// </summary>
public static class DataRootGuard
{
    public const string RestrictedEvent = "data_root.restricted", AcceptedEvent = "data_root.accepted", NotVerifiedEvent = "data_root.not_verified";
    public const int MaxListed = 100;
    private const string Auth = "auth", Monitor = "device_monitor", Journal = "device_monitor/device_monitor.json";

    public static DataRootScan Scan(string root, IDataRootSystem system)
    {
        var entries = new List<DataRootEntry>();
        var failures = new List<string>();
        var pending = new Stack<string>();
        var options = new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false };
        void Visit(string full, string relative)
        {
            try
            {
                var attributes = File.GetAttributes(full);
                bool directory = attributes.HasFlag(FileAttributes.Directory), link = attributes.HasFlag(FileAttributes.ReparsePoint);
                entries.Add(new(relative, directory, link, link ? null : system.Read(full)));
                if (directory && !link) pending.Push(full);        // a link is never entered
            }
            catch (Exception ex) when (ex is not OutOfMemoryException) { failures.Add((relative.Length == 0 ? "." : relative) + ": " + ex.Message); }
        }
        Visit(root, "");
        while (pending.Count > 0)
        {
            var folder = pending.Pop();
            try
            {
                foreach (var child in Directory.EnumerateFileSystemEntries(folder, "*", options))
                    Visit(child, System.IO.Path.GetRelativePath(root, child).Replace('\\', '/'));
            }
            catch (Exception ex) when (ex is not OutOfMemoryException) { failures.Add(folder == root ? ".: " + ex.Message : System.IO.Path.GetRelativePath(root, folder) + ": " + ex.Message); }
        }
        return new(entries, failures);
    }

    private static bool Under(string path, string folder) =>
        path.Equals(folder, StringComparison.OrdinalIgnoreCase) || path.StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase);

    public static DataRootDecision Decide(DataRootScan scan)
    {
        var foreign = new List<DataRootEntry>();
        var links = new List<DataRootEntry>();
        var writable = new List<DataRootEntry>();
        foreach (var e in scan.Entries)
        {
            if (e.IsLink || !e.IsDirectory && e.Facts is { HardLinks: > 1 }) { links.Add(e); continue; }
            if (e.Facts is not { } facts) continue;
            if (Under(e.Path, Auth) || e.Path.StartsWith(Journal, StringComparison.OrdinalIgnoreCase)) continue;
            if (!AuthStoreProtection.IsTrusted(facts.OwnerSid)) foreign.Add(e);
            // the same rule as the sealed store: the owner is trusted here, so what is left are the write rights of other accounts
            else if (!Under(e.Path, Monitor) && AuthStoreProtection.Evaluate(e.Path, facts.OwnerSid, facts.AllowAces).Count > 0) writable.Add(e);
        }
        var action = foreign.Count > 0 || links.Count > 0 ? DataRootAction.Ask
            : scan.Failures.Count > 0 ? DataRootAction.NotVerified
            : writable.Count > 0 ? DataRootAction.Tighten
            : DataRootAction.Ok;
        return new(action, foreign, links, writable, scan.Failures);
    }

    private static int Depth(string path) => path.Length == 0 ? 0 : path.Count(c => c == '/') + 1;

    /// <summary>The changes, parents before children (once a parent is restricted nothing below it can be replaced). A take-over restricts the data folder first.</summary>
    public static IReadOnlyList<DataRootChange> Plan(DataRootDecision d, bool takeOver)
    {
        if (takeOver && d.Links.Count > 0) return [];
        var changes = d.Writable.Select(e => new DataRootChange(e.Path, e.IsDirectory, false)).ToList();
        if (takeOver)
        {
            changes.AddRange(d.Foreign.Select(e => new DataRootChange(e.Path, e.IsDirectory, true)));
            if (!changes.Any(c => c.Path.Length == 0)) changes.Add(new DataRootChange("", true, false));
        }
        return [.. changes.OrderBy(c => Depth(c.Path))];
    }

    /// <summary>The files a take-over accepts: the foreign ones and everything inside a foreign folder.</summary>
    public static IReadOnlyList<string> TakenFiles(DataRootScan scan, DataRootDecision d) =>
        [.. scan.Entries.Where(e => !e.IsDirectory && !e.IsLink && !Under(e.Path, Auth)
                && d.Foreign.Any(f => f.Path.Length == 0 || Under(e.Path, f.Path)))
            .Select(e => e.Path).Order(StringComparer.OrdinalIgnoreCase)];

    private static string Field(string s) => s.Replace(';', ',').Replace('|', '/').ReplaceLineEndings(" ");

    private static string AcceptedDetail(string root, IReadOnlyList<string> files, int items)
    {
        var listed = files.Take(MaxListed).Select(f =>
        {
            try
            {
                using var stream = File.OpenRead(System.IO.Path.Combine(root, f));
                return Field(f) + "=" + Convert.ToHexStringLower(SHA256.HashData(stream));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return Field(f) + "=necitit"; }
        });
        return $"items={items}; files_total={files.Count}; files_listed={Math.Min(files.Count, MaxListed)}; files={string.Join(" | ", listed)}";
    }

    private const string NotVerifiedHead = "Protecția folderului de date al aplicației NU a fost verificată: ";

    /// <param name="ask">The window: true = „preia folderul”, false = close the application.</param>
    public static DataRootOutcome Run(string root, IDataRootSystem system, bool elevated, Func<DataRootQuestion, bool> ask)
    {
        var audit = new List<(string, string)>();
        DataRootOutcome NotVerified(string why)
        {
            audit.Add((NotVerifiedEvent, "reason=" + Field(why.Length > 600 ? why[..600] : why)));
            return new(true, audit, NotVerifiedHead + why);
        }
        try
        {
            root = System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(root));
            if (!Directory.Exists(root) && !File.Exists(root))
            {
                if (!elevated) return new(true, audit, "");
                system.Privileged(() => system.CreateRoot(root));
            }
            var failure = "";
            bool tightened = false;
            for (int round = 0; round < 8; round++)
            {
                DataRootScan scan = null!;
                system.Privileged(() => scan = Scan(root, system));
                var d = Decide(scan);
                void Apply(bool takeOver) => system.Privileged(() => { foreach (var change in Plan(d, takeOver)) system.Apply(root, change); });
                switch (d.Action)
                {
                    case DataRootAction.Ok: return new(true, audit, "");
                    case DataRootAction.NotVerified: return NotVerified(string.Join("; ", d.Failures.Take(3)));
                    case DataRootAction.Tighten:
                        if (!elevated) return NotVerified("alte conturi pot modifica folderul, iar aplicația nu rulează ca administrator.");
                        if (tightened) return NotVerified("drepturile nu au putut fi restrânse.");
                        tightened = true;
                        Apply(takeOver: false);
                        var folders = d.Writable.Where(e => e.IsDirectory).Select(e => e.Path.Length == 0 ? "." : e.Path).ToList();
                        audit.Add((RestrictedEvent, $"folders={string.Join(" | ", folders.Take(MaxListed).Select(Field))}; folders_total={folders.Count}; items={d.Writable.Count}"));
                        continue;
                    default:
                        if (!ask(new DataRootQuestion(root, d, failure)) || d.Links.Count > 0 || !elevated) return new(false, audit, "");
                        try
                        {
                            Apply(takeOver: true);
                            // hashed after the rights are restricted: what is recorded is what stays
                            audit.Add((AcceptedEvent, AcceptedDetail(root, TakenFiles(scan, d), d.Foreign.Count)));
                            failure = "";
                        }
                        catch (Exception ex) when (ex is not OutOfMemoryException) { failure = ex.Message; }
                        continue;
                }
            }
            return new(false, audit, "");     // still foreign content after repeated take-overs: it is not used
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return NotVerified(ex.GetType().Name + ": " + ex.Message); }
    }

    // ── rights arithmetic (pure) ──

    private const int ReadBits = 0x1 | 0x8 | 0x20 | 0x80 | 0x20000 | 0x100000 | unchecked((int)0x80000000) | 0x20000000;
    private const int ReadAndExecute = 0x1200A9, GenericAll = 0x10000000;

    /// <summary>The rights an account that is not trusted keeps: whatever let it read, nothing that lets it change (0 = the rule is dropped).</summary>
    public static int ReadOnlyRights(int rights)
    {
        if ((rights & GenericAll) != 0) return ReadAndExecute;
        var kept = rights & ReadBits;
        return (kept & ~0x100000) == 0 ? 0 : kept;
    }
}
