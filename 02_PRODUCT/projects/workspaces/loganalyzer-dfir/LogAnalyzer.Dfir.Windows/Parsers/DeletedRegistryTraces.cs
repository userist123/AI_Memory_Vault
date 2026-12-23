extern alias ezregistry;

using System.Buffers.Binary;
using System.Globalization;
using System.Runtime.ExceptionServices;
using System.Text.RegularExpressions;
using LogAnalyzer.Dfir.IO;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Parsing;
using LogAnalyzer.Dfir.Language;
using ezregistry::Registry;

namespace LogAnalyzer.Dfir.Windows.Parsers;

/// <summary>
/// Deleted keys and values of device history recovered from an offline hive (D18): Enum\USBSTOR, Enum\USB, MountedDevices (SYSTEM), Windows Portable
/// Devices and EMDMgmt (SOFTWARE), MountPoints2 (NTUSER). Uses the Registry library (Eric Zimmerman, MIT) in recover-deleted mode, which reads the
/// free cells of the hive that our own <c>RawRegistry</c> reader does not look at. The hive is only read; the recovered record is whatever bytes
/// survived in free space, so every item is an observation of a past record, not proof of who deleted it or why.
/// </summary>
public static class DeletedRegistryTraces
{
    public const string EventSource = "DeletedRegistryKey";

    /// <summary>One recovered deleted key or value under a watched area.</summary>
    public sealed record Entry(string Hive, string Area, string KeyPath, string ValueName, DateTimeOffset? LastWriteUtc, string Serial, string VolumeGuid);

    private sealed record Watch(string Hive, string Area, Regex Path);

    private static Regex Rx(string p) => new(p, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    private static readonly Watch[] Watches =
    [
        new("SYSTEM", "Enum\\USBSTOR", Rx(@"^ControlSet\d+\\Enum\\USBSTOR(\\|$)")),
        new("SYSTEM", "Enum\\USB", Rx(@"^ControlSet\d+\\Enum\\USB(\\|$)")),
        new("SYSTEM", "MountedDevices", Rx(@"^MountedDevices(\\|$)")),
        new("SOFTWARE", "Windows Portable Devices", Rx(@"^Microsoft\\Windows Portable Devices(\\|$)")),
        new("SOFTWARE", "EMDMgmt", Rx(@"^Microsoft\\Windows NT\\CurrentVersion\\EMDMgmt(\\|$)")),
        new("NTUSER", "MountPoints2", Rx(@"^Software\\Microsoft\\Windows\\CurrentVersion\\Explorer\\MountPoints2(\\|$)")),
    ];

    private static readonly Regex SerialRx = Rx(@"USBSTOR[#\\][^#\\]+[#\\](?<s>[^#\\]+)");
    private static readonly Regex VolumeRx = Rx(@"Volume(?<g>\{[0-9A-F]{8}-[0-9A-F]{4}-[0-9A-F]{4}-[0-9A-F]{4}-[0-9A-F]{12}\})|^(?<g>\{[0-9A-F]{8}-[0-9A-F]{4}-[0-9A-F]{4}-[0-9A-F]{4}-[0-9A-F]{12}\})(?=\s|$)");

    /// <summary>
    /// The levels of keys Windows accepts. The library's time grows with the square of the depth: 0.7 s for 512 nested keys, 11 s for 3,000, 98 s for 6,000, and a hive of 2 MB made
    /// of 20,000 nested deleted keys takes 9 GB of memory (measured 2026-12-23).
    /// </summary>
    internal const int MaxLevels = 512;
    /// <summary>The characters of all key paths together: the library keeps every path. A synthetic hive of 300,000 keys on six levels (117 MB) has 16 million; the worst
    /// hive the limits let through (160 chains of 512 keys, 8 MB) keeps the library busy for 29 s with 600 MB of memory (measured 2026-12-23).</summary>
    internal const long MaxPathCharacters = 100_000_000;
    /// <summary>The key records in the whole file, deleted ones included; the library takes 13 s and 5 GB of memory for 300,000 keys with three values each.</summary>
    internal const int MaxKeys = 1_000_000;
    /// <summary>How long the analysis waits for the library.</summary>
    internal static readonly TimeSpan MaxTime = TimeSpan.FromMinutes(3);

    /// <summary>The deleted keys were not looked for, or not to the end, by our own decision; the text says why.</summary>
    internal sealed class NotLookedForException(string why) : Exception(why);

    /// <summary>
    /// Reads the hive and returns the deleted keys and values that sit under the areas watched for <paramref name="hive"/>. Throws when the library cannot
    /// read the file: the caller reports that as a gap, never as "nothing was deleted".
    /// </summary>
    /// <remarks>
    /// The library cannot be cancelled and its time is decided by whoever made the hive, so it works on a thread of its own: „Oprește” is answered at once, and the wait has an end. A hive
    /// that would keep the thread busy long after that (<see cref="MaxLevels"/>, <see cref="MaxPathCharacters"/>) is not given to the library at all.
    /// </remarks>
    public static IReadOnlyList<Entry> Read(string hivePath, string hive, CancellationToken ct = default) =>
        Within(MaxTime, token => Recover(hivePath, hive, token), ct);

    /// <summary>The answer of <paramref name="work"/>, waited for no longer than <paramref name="limit"/> and no longer than the operator wants it.</summary>
    internal static T Within<T>(TimeSpan limit, Func<CancellationToken, T> work, CancellationToken ct)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var token = stop.Token;
        var done = new TaskCompletionSource<T>();
        var worker = new Thread(() =>
        {
            try { done.SetResult(work(token)); }
            catch (Exception ex) { done.SetException(ex); _ = done.Task.Exception; }   // seen here: nobody may be waiting for it any more
        }) { IsBackground = true, Name = "deleted-registry" };
        worker.Start();
        try
        {
            if (done.Task.Wait((int)limit.TotalMilliseconds, ct)) return done.Task.Result;
            throw new NotLookedForException($"căutarea nu s-a încheiat în {RoText.Count((int)limit.TotalMinutes, "minut", "minute")} și a fost oprită.");
        }
        catch (AggregateException ex) when (ex.InnerException is { } cause) { ExceptionDispatchInfo.Capture(cause).Throw(); throw; }
        finally
        {
            stop.Cancel();
            if (!done.Task.IsCompleted) try { worker.Priority = ThreadPriority.Lowest; } catch (ThreadStateException) { /* it has just ended */ }
        }
    }

    /// <summary>Refuses, before the library sees it, a hive that Windows did not write or that would fill the memory. The tree is measured by the lists of subkeys, and the deleted keys, which
    /// no list leads to, by the parent written in each of them: that is how the library hangs them together.</summary>
    private static void Measure(byte[] hive, CancellationToken ct)
    {
        void Check(int levels, long characters, int keys = 0)
        {
            if (levels > MaxLevels) throw new NotLookedForException($"are peste {RoText.Count(MaxLevels, "nivel", "niveluri")} de chei puse una în alta, mai multe decât permite Windows; fișierul nu a fost scris de Windows sau este deteriorat.");
            if (characters > MaxPathCharacters || keys > MaxKeys) throw new NotLookedForException("are prea multe chei sau nume de chei prea lungi pentru această căutare, care ar umple memoria calculatorului.");
        }
        var (levels, characters) = new RawRegistry(new MemoryStream(hive, writable: false)).Extent(MaxLevels, MaxPathCharacters, ct);
        Check(levels, characters);

        const int Base = 0x1004, NameEnds = 0x4C;   // the first cell's payload; where the name of a key begins
        var keys = new Dictionary<int, (int Parent, int Name)>();
        for (int at = Base, hit; at < hive.Length && (hit = hive.AsSpan(at).IndexOf("nk"u8)) >= 0; at += hit + 2)
        {
            int nk = at + hit;
            if (nk + NameEnds > hive.Length) break;
            Check(0, 0, keys.Count);
            keys[nk - Base] = (BinaryPrimitives.ReadInt32LittleEndian(hive.AsSpan(nk + 0x10)), BinaryPrimitives.ReadUInt16LittleEndian(hive.AsSpan(nk + 0x48)));
        }
        var measured = new Dictionary<int, (int Levels, long Path)>();
        var way = new Stack<int>();
        long all = 0;
        foreach (var key in keys.Keys)
        {
            ct.ThrowIfCancellationRequested();
            int at = key;
            // a key that is its own ancestor ends the way too: it has been given a measure on the way up
            for (; keys.TryGetValue(at, out var k) && measured.TryAdd(at, default); at = k.Parent) way.Push(at);
            var (depth, path) = measured.GetValueOrDefault(at);
            while (way.TryPop(out var below))
            {
                measured[below] = (++depth, path += 1 + keys[below].Name);
                all += path;
                Check(depth - 1, all);   // the root is not a level
            }
        }
    }

    private static IReadOnlyList<Entry> Recover(string hivePath, string hive, CancellationToken ct)
    {
        var watches = Watches.Where(w => w.Hive.Equals(hive, StringComparison.OrdinalIgnoreCase)).ToList();
        var result = new List<Entry>();
        // The library takes the whole file into memory; the file is opened read-only and shared with writers.
        byte[] bytes;
        using (var fs = new FileStream(hivePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            bytes = new byte[fs.Length];
            fs.ReadExactly(bytes);
        }
        Measure(bytes, ct);
        var h = new RegistryHive(bytes, hivePath) { RecoverDeleted = true };
        if (!h.ParseHive()) throw new InvalidDataException("biblioteca Registry nu a putut interpreta hive-ul");

        // A deleted key comes with the deleted subkeys that hung under it, so the tree is walked; a key can also be listed on its own.
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Walk(ezregistry::Registry.Abstractions.RegistryKey k, int depth)
        {
            var path = Normalize(k.KeyPath);
            if (watches.FirstOrDefault(w => w.Path.IsMatch(path)) is { } w && seen.Add(path + "|"))
            {
                var leaf = path[(path.LastIndexOf('\\') + 1)..];
                result.Add(Make(w, path, "", k.LastWriteTime, leaf + " " + path));
                foreach (var v in k.Values)
                    if (seen.Add(path + "|" + v.ValueName))
                        result.Add(Make(w, path, v.ValueName, k.LastWriteTime, v.ValueName + " " + leaf));
            }
            if (depth < 64)
                foreach (var child in k.SubKeys) Walk(child, depth + 1);
        }
        foreach (var k in h.DeletedRegistryKeys) Walk(k, 0);
        // Deleted values whose key could not be matched: only the value name tells where they belonged. MountedDevices values are the recognisable ones.
        foreach (var v in h.UnassociatedRegistryValues)
        {
            var name = v.ValueName ?? "";
            if (watches.FirstOrDefault(w => w.Area == "MountedDevices") is not { } w) continue;
            if (!(name.StartsWith(@"\DosDevices\", StringComparison.OrdinalIgnoreCase) || name.StartsWith(@"\??\Volume", StringComparison.OrdinalIgnoreCase))) continue;
            var text = v.ValueDataRaw is { Length: > 8 } raw ? System.Text.Encoding.Unicode.GetString(raw) : "";
            result.Add(Make(w, "MountedDevices", name, null, name + " " + text));
        }
        return result.OrderBy(e => e.KeyPath, StringComparer.OrdinalIgnoreCase).ThenBy(e => e.ValueName, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static Entry Make(Watch w, string path, string valueName, DateTimeOffset? lastWrite, string text)
    {
        var s = SerialRx.Match(text);
        var serial = s.Success ? s.Groups["s"].Value : w.Area is "Enum\\USBSTOR" or "Enum\\USB" ? SerialFromEnumPath(path) : "";
        var vol = VolumeRx.Match(text);
        return new(w.Hive, w.Area, path, valueName, lastWrite, StripInstanceSuffix(serial), vol.Success ? vol.Groups["g"].Value.ToUpperInvariant() : "");
    }

    /// <summary>"ControlSet001\Enum\USBSTOR\Disk&amp;Ven_X\AA11&amp;0" -> "AA11&amp;0"; a class key (no instance) has no serial.</summary>
    private static string SerialFromEnumPath(string path)
    {
        var parts = path.Split('\\');
        return parts.Length >= 5 ? parts[4] : "";
    }

    /// <summary>The instance suffix Windows appends ("AA11&amp;0") is not part of the serial.</summary>
    private static string StripInstanceSuffix(string s) => s.Length > 2 && s[^2] == '&' && char.IsDigit(s[^1]) ? s[..^2] : s;

    /// <summary>Drops the hive's root key name (it differs between tools) and the control-set alias.</summary>
    private static string Normalize(string keyPath)
    {
        var i = keyPath.IndexOf('\\');
        return i < 0 ? "" : keyPath[(i + 1)..];
    }

    /// <summary>Emits one timeline event per recovered entry. A hive the library cannot read becomes a gap, not an empty result.</summary>
    internal static void Emit(string fullPath, string hive, EvidenceItem item, IEventSink sink, ParseResult result, CancellationToken ct)
    {
        IReadOnlyList<Entry> entries;
        try { entries = Read(fullPath, hive, ct); }
        // The library parses untrusted bytes and signals damage with many exception types (key lookups, bounds, overflow). Any failure is reported as a gap below.
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            result.Gaps.Add(new EvidenceGap("Chei șterse din registry", EvidenceStatus.Partial,
                ex is NotLookedForException ? $"cheile șterse nu au fost căutate în hive-ul {hive}: {ex.Message}" : $"recuperarea cheilor șterse din hive-ul {hive} a eșuat: {ErrorText.Of(ex)}",
                "Nu se poate spune dacă urmele de dispozitive au fost șterse; lipsa rezultatului nu înseamnă că nimic nu a fost șters",
                "Hive-ul cu jurnalele de tranzacții (.LOG1/.LOG2), copie a hive-ului luată cu o altă unealtă", "Parțial"));
            return;
        }
        var owner = hive == "NTUSER" ? UserHiveParser.OwnerOf(item) : "";
        foreach (var e in entries)
        {
            ct.ThrowIfCancellationRequested();
            var what = e.ValueName.Length > 0 ? $"valoarea „{e.ValueName}” a cheii ștearse" : "cheia ștearsă";
            var when = e.LastWriteUtc;
            var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["Hive"] = e.Hive, ["Area"] = e.Area, ["KeyPath"] = e.KeyPath, ["ValueName"] = e.ValueName,
                ["Serial"] = e.Serial, ["VolumeGuid"] = e.VolumeGuid, ["Deleted"] = e.ValueName.Length > 0 ? "value" : "key",
                ["LastWriteUtc"] = when?.UtcDateTime.ToString("o", CultureInfo.InvariantCulture) ?? "",
            };
            if (owner.Length > 0) fields["Account"] = owner;   // whose profile it was in, as for the live keys; never the User of the event: the hive does not say who deleted it
            sink.Add(new TimelineEvent
            {
                Time = when is { } t ? Timestamp.FromUtc(t.UtcDateTime, t.ToString("o", CultureInfo.InvariantCulture), "deleted registry key last write (before deletion)") : Timestamp.Unknown(),
                TimeSemantics = "last write of the key before it was deleted (not the time of deletion, which the hive does not keep)",
                Source = EventSource, EvidenceId = item.EvidenceId, Path = "", Process = "",
                Summary = $"Registry ({e.Hive}): {what} din {e.Area}: {e.KeyPath}",
                TemporalType = TemporalType.Historical, Classification = Classification.Direct, Confidence = Confidence.Medium,
                Locator = $@"{e.Hive}\{e.KeyPath}#deleted{(e.ValueName.Length > 0 ? "\\" + e.ValueName : "")}",
                Fields = fields,
            });
            result.Records++;
        }
    }
}
