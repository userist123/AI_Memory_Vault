using System.Text.Json;
using System.Text.Json.Serialization;
using LogAnalyzer.Dfir.Auth;

namespace LogAnalyzer.Dfir.Devices;

/// <summary>
/// The records the monitor could not seal yet, kept in the folder of the sealed store (Administrators / SYSTEM only), never in the journal: the journal may be
/// modified by every account, so a record read from it would let a standard user write into the sealed audit. The folder is checked with the same rule as the
/// sealed store before the file is read or written; when it is not trusted the file is not read and the reason is returned.
/// </summary>
public sealed class PendingSealStore
{
    public const string FileName = "device_pending_seals.json";
    public const int MaxEntries = 2000;
    public const long MaxBytes = 2 * 1024 * 1024;

    /// <summary>The sealed record that says how many entries of the unprotected journal were ignored (count only, none of their text).</summary>
    public const string JournalIgnoredEvent = "device.journal_pending_ignored";

    public static string JournalIgnoredDetail(int count) => $"ignored={count}; source=device_monitor.json (fișier nesigilat: îl pot modifica Administratorii și SYSTEM, iar înainte de actualizare îl putea modifica orice cont)";

    private sealed class FileModel
    {
        [JsonPropertyName("entries")] public List<PendingSeal?>? Entries { get; set; }
    }

    private const string Head = "Înregistrările în așteptare ale monitorului de dispozitive nu au fost citite: ";

    private readonly string _dir;
    private readonly Func<string, StoreAclResult> _check;

    /// <summary>False until the file was read, was found missing or was set aside as damaged: until then nothing is written over it.</summary>
    public bool Loaded { get; private set; }

    /// <summary>What the last load had to say ("" = everything was read).</summary>
    public string LoadProblem { get; private set; } = "";

    public PendingSealStore(string dir, Func<string, StoreAclResult> checkFolder) { _dir = dir; _check = checkFolder; }

    /// <summary>The store of the station: the folder of the sealed auth audit, checked like that store.</summary>
    public static PendingSealStore ForStation() => new(AuthService.DefaultDir,
        d => OperatingSystem.IsWindows() ? AuthStoreProtection.CheckDirectory(d) : new StoreAclResult(false, ["drepturile folderului nu pot fi verificate pe acest sistem"]));

    public string FilePath => Path.Combine(_dir, FileName);

    /// <summary>Null = there is no file. Any other failure is thrown: a file that cannot be looked at is not a missing one.</summary>
    private FileAttributes? Attributes()
    {
        try { return File.GetAttributes(FilePath); }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return null; }
    }

    private string Untrusted()
    {
        var acl = _check(_dir);
        if (!acl.Protected) return "folderul " + _dir + " nu este protejat (" + string.Join("; ", acl.Problems.Take(3)) + ")";
        if (Attributes() is { } a && a.HasFlag(FileAttributes.ReparsePoint)) return FilePath + " este o legătură";
        return "";
    }

    /// <summary>The pending records, marked as restored from disk; <c>Problem</c> says why some or all were not read. <paramref name="setAsideDamaged"/>: the owner of the monitor keeps a damaged file under another name.</summary>
    public (IReadOnlyList<PendingSeal> Entries, string Problem) Load(bool setAsideDamaged = false)
    {
        Loaded = false;
        var (entries, problem) = Read(setAsideDamaged);
        LoadProblem = problem;
        return (entries, problem);
    }

    private (IReadOnlyList<PendingSeal> Entries, string Problem) Read(bool setAsideDamaged)
    {
        try
        {
            if (Attributes() is null) { Loaded = true; return ([], ""); }
            if (Untrusted() is { Length: > 0 } why) return ([], Head + why + ".");
            var length = new FileInfo(FilePath).Length;
            FileModel? model = null;
            if (length <= MaxBytes)
                try { model = JsonSerializer.Deserialize<FileModel>(File.ReadAllBytes(FilePath), LogAnalyzer.Dfir.IO.Json.Options); }
                catch (JsonException) { }
            if (model?.Entries is null)
            {
                var kept = "";
                if (setAsideDamaged)
                {
                    var aside = FilePath + ".deteriorat-" + DateTime.UtcNow.ToString("yyyyMMddHHmmss", System.Globalization.CultureInfo.InvariantCulture);
                    File.Move(FilePath, aside);
                    Loaded = true;
                    kept = " A fost păstrat ca „" + Path.GetFileName(aside) + "”.";
                }
                return ([], Head + (length > MaxBytes ? "fișierul depășește " + MaxBytes + " octeți." : "fișierul este deteriorat.") + kept);
            }
            var good = model.Entries.Where(p => p is { Event: not null, Detail: not null, Id: not null }
                && p.Event.StartsWith("device.", StringComparison.Ordinal) && !NeverWaits(p.Event) && Guid.TryParseExact(p.Id, "N", out _)).Select(p => p!).ToList();
            var problem = good.Count < model.Entries.Count ? $"{model.Entries.Count - good.Count} înregistrări în așteptare nevalide au fost ignorate." : "";
            if (good.Count > MaxEntries)
            {
                problem = $"Se păstrează primele {MaxEntries} din {good.Count} înregistrări în așteptare.";
                good = good.Take(MaxEntries).ToList();
            }
            foreach (var p in good) { p.Restored = true; p.Persisted = true; }
            Loaded = true;
            return (good, problem);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return ([], Head + LogAnalyzer.Dfir.Language.ErrorText.Of(ex)); }
    }

    /// <summary>
    /// The records no run leaves to a later one. The audit dates a record when it is written, so the start, a heartbeat or the stop of a finished run, sealed later, would stretch that run over
    /// the time in between and prove a watch nobody kept; a registration number that cannot be sealed is refused on the page. One found in the file did not come from the monitor.
    /// </summary>
    private static bool NeverWaits(string ev) =>
        ev is OperationAudit.DeviceMonitorStarted or OperationAudit.DeviceMonitorHeartbeat or OperationAudit.DeviceMonitorStopped or OperationAudit.DeviceRegistrationChanged;

    /// <summary>What the file keeps of a waiting record: the start of the running monitor is written as what a later run may say about it, that this run was there and its start was never sealed.</summary>
    private static PendingSeal ForALaterRun(PendingSeal p)
    {
        const string Key = "mon=";
        if (p.Event != OperationAudit.DeviceMonitorStarted) return p;
        var run = p.Detail.StartsWith(Key, StringComparison.Ordinal) ? p.Detail[Key.Length..].Split("; ")[0] : "";
        var now = DateTimeOffset.UtcNow;
        return new PendingSeal { Id = p.Id, Event = OperationAudit.DeviceMonitorGap, Detail = OperationAudit.DeviceMonitorGapDetail(run, now, now, StartNotSealed) };
    }

    /// <summary>The reason of the record that takes the place of the start of a finished run.</summary>
    public const string StartNotSealed = "pornirea unei rulări a monitorului nu a putut fi trecută în jurnalul de audit cât a rulat, deci timpul ei nu se socotește acoperit";

    /// <summary>
    /// Writes the pending records crash-safely (temporary file, flush, replace) and removes the file when there are none. Returns the reason when something was not
    /// kept (null = all kept) and how many of the first records are on disk. While the file has not been read (another program held it at the first load) it is read
    /// first: what an earlier run kept there is put in front of <paramref name="entries"/>, and when it still cannot be read nothing is written.
    /// </summary>
    public (string? Problem, int Kept) Save(List<PendingSeal> entries)
    {
        try
        {
            if (!Loaded)
            {
                var (found, unread) = Load(setAsideDamaged: true);
                if (!Loaded) return ("fișierul lor nu a putut fi citit, iar peste un fișier necitit nu se scrie: " + unread[Head.Length..], 0);
                entries.InsertRange(0, found.Where(f => entries.All(e => e.Id != f.Id)).ToList());
            }
            if (entries.Count == 0 && Attributes() is null) return (null, 0);
            if (Untrusted() is { Length: > 0 } why) return (why, 0);
            if (entries.Count == 0) { File.Delete(FilePath); return (null, 0); }
            int keep = Math.Min(entries.Count, MaxEntries);
            byte[] bytes;
            while (true)
            {
                bytes = JsonSerializer.SerializeToUtf8Bytes(new FileModel { Entries = [.. entries.Take(keep).Select(ForALaterRun)] }, LogAnalyzer.Dfir.IO.Json.Options);
                if (bytes.Length <= MaxBytes || keep == 0) break;
                keep /= 2;
            }
            var temp = FilePath + ".tmp";
            using (var fs = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                fs.Write(bytes);
                fs.Flush(true);
            }
            if (File.Exists(FilePath)) File.Replace(temp, FilePath, null, ignoreMetadataErrors: true);
            else File.Move(temp, FilePath);
            return (keep < entries.Count ? $"limita fișierului: se păstrează {keep} din {entries.Count} înregistrări" : null, keep);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return (LogAnalyzer.Dfir.Language.ErrorText.Of(ex).TrimEnd('.'), 0); }
    }
}
