using System.Text.Json;
using LogAnalyzer.Dfir.Auth;

namespace LogAnalyzer.Dfir.IO;

/// <summary>
/// The records of the start-up check. What was accepted or restricted is also kept in a file of the data folder until the sealed audit holds it: the audit opens only
/// after the licence step, and a start can end before that (the activation window is closed, a crash, an audit that cannot be written).
/// </summary>
public sealed class DataRootRecords(IDataRootSystem system)
{
    /// <summary>Administrators and SYSTEM only, in the data folder itself: the auth folder may be one that the administrator still has to delete.</summary>
    public const string FileName = "data_root_records.json";
    private const string Unfinished = ".nou";

    private sealed record Kept(string Event, string Detail);

    private readonly List<(string Event, string Detail)> _all = [];

    /// <summary>What this start has to write into the audit, with what an earlier one could not.</summary>
    public IReadOnlyList<(string Event, string Detail)> All => _all;

    /// <summary>The name belongs to the application: content that another account put under it is neither read nor taken over.</summary>
    internal static bool IsOwn(string path) =>
        path.Equals(FileName, StringComparison.OrdinalIgnoreCase) || path.Equals(FileName + Unfinished, StringComparison.OrdinalIgnoreCase);

    /// <summary>A record of this start only: a check that failed is said again at every start.</summary>
    internal void Note(string ev, string detail) { if (!_all.Contains((ev, detail))) _all.Add((ev, detail)); }

    /// <summary>Takes over what an earlier start kept. Throws when the file is there and cannot be read.</summary>
    internal void Load(string root) { foreach (var (ev, detail) in Read(root)) Note(ev, detail); }

    /// <summary>A record that has to reach the audit: on the disk when the call returns. Throws when it could not be kept (it is still in <see cref="All"/>); a file that cannot be
    /// read is not overwritten.</summary>
    internal void Keep(string root, string ev, string detail)
    {
        Note(ev, detail);
        if (Read(root).Contains((ev, detail))) return;
        var path = Path.Combine(root, FileName);
        var fresh = path + Unfinished;
        if (DataRootTakeOver.Exists(fresh)) system.Delete(fresh);
        using (var file = system.CreateFile(fresh, DataRootRights.AdministratorsOnly))      // nobody else can open or delete it meanwhile: a second start of the application waits here
        {
            JsonSerializer.Serialize(file, Read(root).Append((ev, detail)).Select(r => new Kept(r.Item1, r.Item2)), Json.Options);
            file.Flush(flushToDisk: true);
        }
        File.Move(fresh, path, overwrite: true);
    }

    private List<(string Event, string Detail)> Read(string root)
    {
        var path = Path.Combine(root, FileName);
        if (DataRootTakeOver.Attributes(path) is not { } attributes) return [];
        if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0) return [];
        var facts = system.Read(path);
        // not the application's own file: the check asks about it (DataRootGuard.Decide), nothing is read from it
        if (facts.HardLinks > 1 || AuthStoreProtection.Evaluate(FileName, facts.OwnerSid, facts.AllowAces).Count > 0) return [];
        try
        {
            return [.. (JsonSerializer.Deserialize<List<Kept?>>(File.ReadAllText(path), Json.Options) ?? []).OfType<Kept>()
                .Where(k => k.Event is not null && k.Detail is not null).Select(k => (k.Event, k.Detail))];
        }
        catch (JsonException) { throw new IOException(FileName + " este deteriorat"); }
    }

    /// <summary>
    /// Writes into the sealed audit the records it does not hold yet. The file is deleted only when the audit has them all and nobody else can change that audit: one that
    /// belongs to another account is going to be deleted by the administrator, and the next one has to say what was accepted as well.
    /// </summary>
    /// <param name="record">Writes one record; false = refused.</param>
    public static void Deliver(string root, IReadOnlyList<(string Event, string Detail)> records, string auditPath, Func<bool> storeProtected, Func<string, string, bool> record)
    {
        if (records.Count == 0) return;
        var known = new HashSet<(string, string)>();
        try
        {
            foreach (var e in Json.ReadLines<AuthAuditEntry>(auditPath))
                if (e.Event?.StartsWith("data_root.", StringComparison.Ordinal) == true) known.Add((e.Event, e.Detail));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException) { }   // written twice rather than lost
        bool all = true;
        foreach (var (ev, detail) in records)
            if (!known.Contains((ev, detail))) all &= record(ev, detail);
        if (!all || !storeProtected()) return;
        try { File.Delete(Path.Combine(root, FileName)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }      // the next start finds them in the audit and deletes the file then
    }
}
