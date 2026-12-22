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

    public static string JournalIgnoredDetail(int count) => $"ignored={count}; source=device_monitor.json (fișier care poate fi modificat de orice cont)";

    private sealed class FileModel
    {
        [JsonPropertyName("entries")] public List<PendingSeal?>? Entries { get; set; }
    }

    private readonly string _dir;
    private readonly Func<string, StoreAclResult> _check;

    public PendingSealStore(string dir, Func<string, StoreAclResult> checkFolder) { _dir = dir; _check = checkFolder; }

    /// <summary>The store of the station: the folder of the sealed auth audit, checked like that store.</summary>
    public static PendingSealStore ForStation() => new(AuthService.DefaultDir,
        d => OperatingSystem.IsWindows() ? AuthStoreProtection.CheckDirectory(d) : new StoreAclResult(false, ["drepturile folderului nu pot fi verificate pe acest sistem"]));

    public string FilePath => Path.Combine(_dir, FileName);

    private string Untrusted()
    {
        var acl = _check(_dir);
        if (!acl.Protected) return "folderul " + _dir + " nu este protejat (" + string.Join("; ", acl.Problems.Take(3)) + ")";
        if (File.Exists(FilePath) && File.GetAttributes(FilePath).HasFlag(FileAttributes.ReparsePoint)) return FilePath + " este o legătură";
        return "";
    }

    /// <summary>The pending records, marked as restored from disk; <c>Problem</c> says why some or all were not read. <paramref name="setAsideDamaged"/>: the owner of the monitor keeps a damaged file under another name.</summary>
    public (IReadOnlyList<PendingSeal> Entries, string Problem) Load(bool setAsideDamaged = false)
    {
        const string Head = "Înregistrările în așteptare ale monitorului de dispozitive nu au fost citite: ";
        try
        {
            if (!File.Exists(FilePath)) return ([], "");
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
                    kept = " A fost păstrat ca „" + Path.GetFileName(aside) + "”.";
                }
                return ([], Head + (length > MaxBytes ? "fișierul depășește " + MaxBytes + " octeți." : "fișierul este deteriorat.") + kept);
            }
            var good = model.Entries.Where(p => p is { Event: not null, Detail: not null, Id: not null }
                && p.Event.StartsWith("device.", StringComparison.Ordinal) && Guid.TryParseExact(p.Id, "N", out _)).Select(p => p!).ToList();
            var problem = good.Count < model.Entries.Count ? $"{model.Entries.Count - good.Count} înregistrări în așteptare nevalide au fost ignorate." : "";
            if (good.Count > MaxEntries)
            {
                problem = $"Se păstrează primele {MaxEntries} din {good.Count} înregistrări în așteptare.";
                good = good.Take(MaxEntries).ToList();
            }
            foreach (var p in good) { p.Restored = true; p.Persisted = true; }
            return (good, problem);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return ([], Head + ex.Message); }
    }

    /// <summary>
    /// Writes the pending records crash-safely (temporary file, flush, replace) and removes the file when there are none. Returns the reason when something was not
    /// kept (null = all kept) and how many of the first records are on disk.
    /// </summary>
    public (string? Problem, int Kept) Save(IReadOnlyList<PendingSeal> entries)
    {
        try
        {
            if (entries.Count == 0 && !File.Exists(FilePath)) return (null, 0);
            if (Untrusted() is { Length: > 0 } why) return (why, 0);
            if (entries.Count == 0) { File.Delete(FilePath); return (null, 0); }
            int keep = Math.Min(entries.Count, MaxEntries);
            byte[] bytes;
            while (true)
            {
                bytes = JsonSerializer.SerializeToUtf8Bytes(new FileModel { Entries = [.. entries.Take(keep)] }, LogAnalyzer.Dfir.IO.Json.Options);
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
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return (ex.Message, 0); }
    }
}
