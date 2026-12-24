using System.Security.Cryptography;
using System.Text.Json;
using LogAnalyzer.Dfir.Auth;

namespace LogAnalyzer.Dfir.IO;

/// <summary>
/// Replaces what another account put into the data folder and the administrator accepted. Changing the owner of such a file is not enough: the account that made it may hold a
/// handle opened earlier, with which it changes the content or gives itself the rights back. So every file is copied into a new one, the copy must have the hash the file had when
/// the question was asked, and only then the new item takes the place of the old one.
/// <para>Everything is prepared in a work folder for Administrators only, beside the data folder: „nou-0”, „nou-1”, … are the finished copies, „vechi-0”, … the items they replaced, and
/// „preluare.json”, written when all copies are complete, says where each belongs. An item is replaced by two renames, so at any moment the disk holds the old item or the new one,
/// and <see cref="Settle"/> reads from these names what is left to do: after a failure, or in the next start after a crash. „in-lucru” is held open by the start that uses the folder:
/// a second start of the application must not finish what the first one is still doing.</para>
/// </summary>
internal sealed class DataRootTakeOver(string root, IDataRootSystem system, DataRootRecords records)
{
    /// <summary>What is taken over in one go: the copies are made while the application starts. Anything larger is moved by hand.</summary>
    public const int MaxFiles = 5_000;
    public const long MaxBytes = 1L << 30;

    private const string Work = ".preluare-", New = "nou-", Old = "vechi-", PlanFile = "preluare.json", Marker = "in-lucru";
    private const string ChangedText = "conținutul s-a schimbat după ce lista a fost afișată";

    /// <summary>Something may be neither in its place nor lost: its only copy is in a work folder. The application must not start as if it had never been there.</summary>
    public bool Stuck { get; private set; }

    /// <summary>A foreign item that is not inside another one, with everything in it (a folder before what it contains).</summary>
    private sealed record Item(DataRootEntry Top, List<DataRootEntry> All);

    private sealed record PlanItem(string Path, bool Directory, Dictionary<string, string> Files);
    private sealed record PlanModel(DateTimeOffset Utc, List<PlanItem> Items);

    /// <summary>Null = nothing has that name. Any other failure is thrown.</summary>
    internal static FileAttributes? Attributes(string path)
    {
        try { return File.GetAttributes(path); }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return null; }
    }

    internal static bool Exists(string path) => Attributes(path) is not null;

    private string Full(string path) => path.Length == 0 ? root : Path.Combine(root, path.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>What a take-over replaces. The auth folder and the application's own list of records are never copied: they are moved out of a foreign data folder
    /// (<see cref="MoveOwn"/>).</summary>
    private static List<Item> Items(DataRootScan scan, DataRootDecision d, out HashSet<string> folders)
    {
        var foreign = d.Foreign.Select(e => e.Path).ToHashSet(StringComparer.Ordinal);
        var inside = new Dictionary<string, Item>(StringComparer.Ordinal);
        var items = new List<Item>();
        foreach (var e in scan.Entries)
        {
            if (DataRootGuard.InAuth(e) || DataRootRecords.IsOwn(e.Path) || d.BadJournal.Any(b => b.Path == e.Path)) continue;
            if (e.Path.Length == 0 || !inside.TryGetValue(DataRootGuard.Parent(e.Path), out var item))
            {
                if (!foreign.Contains(e.Path)) continue;
                items.Add(item = new Item(e, []));
            }
            item.All.Add(e);
            if (e.IsDirectory && !e.IsLink) inside[e.Path] = item;
        }
        folders = [.. inside.Keys];
        return items;
    }

    /// <summary>
    /// The hash of every file a take-over would copy, as it is now, and what cannot be taken over, with what to do about it. Nothing is changed.
    /// </summary>
    public (IReadOnlyDictionary<string, string> Hashes, IReadOnlyList<DataRootProblem> Refused) Look(DataRootScan scan, DataRootDecision d)
    {
        var hashes = new Dictionary<string, string>(StringComparer.Ordinal);
        const string byHand = "; ștergeți-l, apoi porniți din nou aplicația";
        var refused = d.Foreign.Where(e => DataRootRecords.IsOwn(e.Path)).Select(e => new DataRootProblem(e.Path, "este un fișier de lucru al aplicației în care a putut scrie alt cont" + byHand))
            .Concat(d.Foreign.Where(DataRootGuard.InPlaceOfFolder).Select(e => new DataRootProblem(e.Path, "este un fișier în locul unui folder al aplicației" + byHand))).ToList();
        var items = Items(scan, d, out var folders);
        refused.AddRange(scan.Failures.Where(f => folders.Contains(f.Path) || f.Path.Length > 0 && folders.Contains(DataRootGuard.Parent(f.Path)))
            .Select(f => new DataRootProblem(f.Path, "nu poate fi citit (" + f.Why + "); ștergeți-l sau mutați-l din folder, apoi porniți din nou aplicația")));
        var files = items.SelectMany(i => i.All).Where(e => !e.IsDirectory).ToList();
        if (files.Count > MaxFiles)
            refused.Add(new(items.MaxBy(i => i.All.Count)!.Top.Path, $"prea multe fișiere de preluat ({files.Count}, iar aplicația preia cel mult {MaxFiles}); " +
                "mutați din folder o parte din ele, porniți din nou aplicația, apoi copiați la loc, ca administrator, ce este al ei (copiat, nu mutat)"));
        var bytes = files.Sum(e => (decimal)e.Facts!.Length);
        var left = bytes;
        foreach (var e in files.OrderByDescending(e => e.Facts!.Length))
        {
            if (left <= MaxBytes) break;      // only what has to go: without these the rest can be taken over
            left -= e.Facts!.Length;
            refused.Add(new(e.Path, $"are {Megabytes(e.Facts!.Length)}, din {Megabytes(bytes)} de preluat, iar aplicația preia cel mult {Megabytes(MaxBytes)}; " +
                                    "mutați-l din folder, porniți din nou aplicația, apoi copiați-l la loc ca administrator (copiat, nu mutat)"));
        }
        if (refused.Count > 0) return (hashes, refused);
        foreach (var e in files)
            try
            {
                using var file = system.OpenRead(Full(e.Path));
                hashes[e.Path] = Hash(file, null, e.Facts!.Length) ?? throw new IOException("se scrie în el chiar acum");
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                refused.Add(new(e.Path, "nu poate fi citit (" + DataRootGuard.Why(ex) + "); închideți programul care îl folosește sau reporniți calculatorul, apoi porniți din nou aplicația"));
            }
        return (hashes, refused);
    }

    private static string Megabytes(decimal bytes) => (bytes / (1 << 20)).ToString(bytes < 10 << 20 ? "N1" : "N0", System.Globalization.CultureInfo.GetCultureInfo("ro-RO")) + " MB";

    /// <summary>Reads, and writes to <paramref name="copy"/>, the length the file had. Null = it has grown: a changed file, and one that keeps growing does not hold the start.</summary>
    private static string? Hash(FileStream from, FileStream? copy, long length)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[1 << 17];
        long total = 0;
        for (int n; (n = from.Read(buffer, 0, buffer.Length)) > 0;)
        {
            if ((total += n) > length) return null;
            sha.AppendData(buffer, 0, n);
            copy?.Write(buffer, 0, n);
        }
        return Convert.ToHexStringLower(sha.GetHashAndReset());
    }

    /// <summary>
    /// Takes over what was listed. "" = everything was taken; otherwise the item that stopped it and why: what was taken before it stays and is recorded, the rest is as it was.
    /// </summary>
    public string Take(DataRootScan asked, DataRootDecision d, IReadOnlyDictionary<string, string> hashes, List<string> notices)
    {
        string? at = null;      // the item at hand
        var failure = "";
        var work = root + Work + Guid.NewGuid().ToString("N")[..8];
        FileStream? marker = null;
        try
        {
            system.CreateFolder(work, DataRootRights.AdministratorsOnly);
            marker = Claim(work);
            if (WorkFolders().Any(w => w != work && InUse(w))) throw new IOException("altă pornire a aplicației preia folderul de date chiar acum; așteptați să se termine");
            var items = Items(asked, d, out _);
            var now = DataRootGuard.Scan(root, system);
            if (Difference(items, Items(now, DataRootGuard.Decide(now), out _)) is { } changed) { at = changed; throw new IOException(ChangedText); }
            for (int i = 0; i < items.Count; i++)
                foreach (var e in items[i].All)
                {
                    at = e.Path;
                    var (top, target) = (items[i].Top.Path, Path.Combine(work, New + i));
                    if (e != items[i].Top) target = Path.Combine(target, e.Path[(top.Length == 0 ? 0 : top.Length + 1)..].Replace('/', Path.DirectorySeparatorChar));
                    if (e.IsDirectory) { system.CreateFolder(target, DataRootGuard.RightsOf(e.Path)); continue; }
                    using var from = system.OpenRead(Full(e.Path));
                    using var copy = system.CreateFile(target, DataRootRights.Inherited);
                    if (Hash(from, copy, e.Facts!.Length) != hashes[e.Path]) throw new IOException(ChangedText);
                    copy.Flush(flushToDisk: true);      // the original is deleted below
                }
            at = null;
            WritePlan(work, new(DateTimeOffset.UtcNow, [.. items.Select(i => new PlanItem(i.Top.Path, i.Top.IsDirectory,
                i.All.Where(e => !e.IsDirectory).ToDictionary(e => e.Path, e => hashes[e.Path])))]));
            for (int i = 0; i < items.Count; i++)
            {
                at = items[i].Top.Path;
                system.Rename(Full(at), Path.Combine(work, Old + i));      // refused while anybody holds something in it open
                if (at.Length == 0) MoveOwn(Path.Combine(work, Old + i), Path.Combine(work, New + i));
                system.Rename(Path.Combine(work, New + i), Full(at));
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { failure = at is null ? DataRootGuard.Why(ex) : new DataRootProblem(at, DataRootGuard.Why(ex)).ToString(); }
        if (marker is not null) Settle(work, marker, notices);
        return failure;
    }

    /// <summary>The first item that appeared, disappeared or became something else since the list was made; null = none.</summary>
    private static string? Difference(List<Item> asked, List<Item> now)
    {
        static HashSet<(string Path, bool Directory, bool Link)> Set(List<Item> items) => [.. items.SelectMany(i => i.All).Select(e => (e.Path, e.IsDirectory, e.IsLink))];
        var (a, b) = (Set(asked), Set(now));
        a.SymmetricExceptWith(b);
        return a.Count == 0 ? null : a.Min(x => x.Path);
    }

    /// <summary>What belongs to the application itself changes from the old data folder to the new one, or back.</summary>
    private void MoveOwn(string from, string to)
    {
        foreach (var name in new[] { DataRootGuard.Auth, DataRootRecords.FileName })
            if (Exists(Path.Combine(from, name))) system.Rename(Path.Combine(from, name), Path.Combine(to, name));
    }

    private void WritePlan(string work, PlanModel plan)
    {
        var path = Path.Combine(work, PlanFile);
        using (var file = system.CreateFile(path + ".nou", DataRootRights.Inherited))
        {
            JsonSerializer.Serialize(file, plan, Json.Line);
            file.Flush(flushToDisk: true);
        }
        system.Rename(path + ".nou", path);
    }

    /// <summary>
    /// Finishes the take-over of a work folder from whatever is on the disk. An item whose copy is no longer there was replaced: it is recorded, then the old one is deleted. One that was
    /// stopped between the two renames gets its old content back. Nothing is deleted while something could not be put back (<see cref="Stuck"/>).
    /// </summary>
    /// <param name="marker">What <see cref="Claim"/> returned; closed here.</param>
    /// <param name="notices">Receives what could not be done, as sentences for the user.</param>
    /// <returns>Whether something accepted was not taken over in the end.</returns>
    private bool Settle(string work, FileStream marker, List<string> notices)
    {
        bool undone = false, known = false, stuck = false;      // known: where every item is, in its place or not
        var planPath = Path.Combine(work, PlanFile);
        try
        {
            if (!Exists(planPath))
            {
                undone = Directory.GetFileSystemEntries(work, New + "*").Length > 0;      // stopped while the copies were made: nothing was replaced
                known = true;
            }
            else
            {
                var plan = JsonSerializer.Deserialize<PlanModel>(File.ReadAllText(planPath), Json.Line) ?? throw new JsonException(PlanFile + " este gol");
                var taken = new List<PlanItem>();
                for (int i = 0; i < plan.Items.Count; i++)
                {
                    var item = plan.Items[i];
                    string place = Full(item.Path), copy = Path.Combine(work, New + i), old = Path.Combine(work, Old + i);
                    if (Exists(copy) && !(Exists(place) && !Exists(old)))
                        try
                        {
                            bool back = Exists(old);
                            if (back && item.Path.Length == 0) MoveOwn(copy, old);      // the old data folder is whole again before anything else
                            if (Exists(place)) throw new IOException("alt program a creat altul în timpul preluării; mutați-l sau ștergeți-l");
                            system.Rename(back ? old : copy, place);      // the old item is gone: the copy that was checked takes its place
                        }
                        catch (Exception ex) when (ex is not OutOfMemoryException)
                        {
                            Stuck = stuck = true;
                            notices.Add($"{place} nu a putut fi pus la loc: {DataRootGuard.Why(ex)}. Conținutul lui este în folderul {work}. " +
                                        "Reporniți calculatorul, apoi porniți din nou aplicația: ea îl pune la loc.");
                            continue;
                        }
                    if (Exists(copy)) { undone = true; continue; }
                    taken.Add(item);
                    if (item.Path.Length == 0 || !Exists(place)) continue;
                    try { system.Apply(root, new(item.Path, item.Directory, Inherit: true)); }
                    catch (Exception ex) when (ex is not OutOfMemoryException)
                    {
                        notices.Add($"{place} a fost preluat, dar drepturile folderului de deasupra nu i-au putut fi puse (numai administratorii îl pot folosi): {DataRootGuard.Why(ex)}.");
                    }
                }
                known = true;
                if (taken.Count > 0) records.Keep(root, DataRootGuard.AcceptedEvent, Detail(taken, plan.Utc));
                if (stuck) return undone;
                system.Delete(planPath);
            }
            foreach (var entry in Directory.GetFileSystemEntries(work))
                if (Path.GetFileName(entry) is var name && (name.StartsWith(New, StringComparison.Ordinal) || name.StartsWith(Old, StringComparison.Ordinal) || name == PlanFile + ".nou"))
                    DeleteTree(entry);
            marker.Dispose();
            system.Delete(Path.Combine(work, Marker));
            system.Delete(work);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (!known)
            {
                Stuck = true;
                notices.Add($"O preluare neterminată nu poate fi încheiată: {DataRootGuard.Why(ex)} (folderul de lucru {work}). Reporniți calculatorul; dacă mesajul se repetă, " +
                            $"comparați acest folder cu {root}, puneți la loc de mână ce lipsește, apoi ștergeți-l.");
            }
            else if (!stuck)
                notices.Add($"Folderul de lucru al preluării ({work}) nu a putut fi închis: {DataRootGuard.Why(ex)}. Nu conține nimic folosit de aplicație; la pornirea următoare se încearcă din nou.");
        }
        finally { marker.Dispose(); }
        return undone;
    }

    /// <summary>Marks a work folder as used by this start, for as long as the result is open: nobody else can delete the marker until then, and a crash lets go of it.
    /// Throws when another start uses the folder.</summary>
    private FileStream Claim(string work)
    {
        var marker = Path.Combine(work, Marker);
        if (Exists(marker)) system.Delete(marker);
        return system.CreateFile(marker, DataRootRights.Inherited);
    }

    private bool InUse(string work)
    {
        try
        {
            if (!Ours(work) || !Exists(Path.Combine(work, Marker))) return false;
            system.Delete(Path.Combine(work, Marker));
            return false;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return true; }
    }

    private string[] WorkFolders() => Path.GetDirectoryName(root) is { } parent ? Directory.GetDirectories(parent, Path.GetFileName(root) + Work + "*") : [];

    /// <summary>
    /// Another account can make a folder with such a name, but not one that belongs to Administrators: a foreign one is not looked into. Neither is one that refuses the administrator:
    /// an own folder does that only while it is being deleted, and then nothing is left in it.
    /// </summary>
    private bool Ours(string work)
    {
        if (Attributes(work) is not { } attributes || attributes.HasFlag(FileAttributes.ReparsePoint)) return false;
        try
        {
            var facts = system.Read(work);
            return AuthStoreProtection.IsTrusted(facts.OwnerSid) && AuthStoreProtection.OnlyAdministrators(facts.AllowAces);
        }
        catch (UnauthorizedAccessException) { return false; }
    }

    /// <summary>
    /// Settles the work folders an earlier start left behind (a crash, an old file somebody held open). Returns what to tell the administrator when the check asks again ("" = nothing
    /// was interrupted).
    /// </summary>
    public string Recover(List<string> notices)
    {
        var interrupted = "";
        foreach (var work in WorkFolders())
        {
            FileStream marker;
            try
            {
                if (!Ours(work)) continue;
                marker = Claim(work);
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { continue; }      // another start has just finished with it
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Stuck = true;       // it may hold the only copy of something
                notices.Add($"Folderul de date este preluat chiar acum de altă pornire a aplicației, sau folderul de lucru al preluării ({work}) nu poate fi folosit: {DataRootGuard.Why(ex)}. " +
                            "Închideți celelalte ferestre LogAnalyzer, apoi porniți din nou aplicația; dacă mesajul se repetă, reporniți calculatorul.");
                continue;
            }
            if (Settle(work, marker, notices)) interrupted = "a fost întreruptă la o pornire anterioară; ce nu fusese preluat este ca înainte";
        }
        return interrupted;
    }

    /// <summary>Deletes what is under a name of the work folder. The previous owner may still change the old items: every deletion is made on the item itself, never through a
    /// link.</summary>
    private void DeleteTree(string top)
    {
        var pending = new Stack<string>([top]);
        var folders = new List<string>();
        while (pending.TryPop(out var path))
        {
            if (Attributes(path) is not { } attributes) continue;
            if (!attributes.HasFlag(FileAttributes.Directory) || attributes.HasFlag(FileAttributes.ReparsePoint)) { system.Delete(path); continue; }
            folders.Add(path);
            foreach (var child in Directory.EnumerateFileSystemEntries(path, "*", DataRootGuard.Everything)) pending.Push(child);
        }
        for (int i = folders.Count - 1; i >= 0; i--) system.Delete(folders[i]);
    }

    private static string Detail(List<PlanItem> taken, DateTimeOffset utc)
    {
        var files = taken.SelectMany(i => i.Files).OrderBy(f => f.Key, StringComparer.OrdinalIgnoreCase).ToList();
        var listed = files.Take(DataRootGuard.MaxListed).Select(f => DataRootGuard.Field(f.Key) + "=" + f.Value).ToList();
        return $"items={DataRootGuard.Names(taken.Select(i => i.Path))}; items_total={taken.Count}; files_total={files.Count}; files_listed={listed.Count}; " +
               $"files={string.Join(" | ", listed)}; utc={DataRootGuard.Time(utc)}";
    }
}
