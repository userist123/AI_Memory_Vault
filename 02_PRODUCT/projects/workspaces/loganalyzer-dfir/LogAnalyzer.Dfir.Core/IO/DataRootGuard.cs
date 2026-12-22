using LogAnalyzer.Dfir.Auth;

namespace LogAnalyzer.Dfir.IO;

/// <summary>What Windows says about one file or folder: the owner, the allow-ACEs (SID, rights mask; inherit-only ones included), the number of hard links and the size of a file.</summary>
public sealed record EntryFacts(string OwnerSid, IReadOnlyList<(string Sid, int Rights)> AllowAces, int HardLinks = 1, long Length = 0);

/// <summary>One item under the data folder; <c>Path</c> is relative with "/" ("" = the data folder itself).</summary>
public sealed record DataRootEntry(string Path, bool IsDirectory, bool IsLink, EntryFacts? Facts);

/// <summary>An item and why it could not be read, restricted or taken over.</summary>
public sealed record DataRootProblem(string Path, string Why)
{
    public override string ToString() => (Path.Length == 0 ? "folderul de date" : DataRootGuard.Short(Path)) + ": " + Why;
}

public sealed record DataRootScan(IReadOnlyList<DataRootEntry> Entries, IReadOnlyList<DataRootProblem> Failures);

public enum DataRootAction { Ok, Tighten, Ask, NotVerified }

/// <summary><c>Foreign</c>: owned by an account that is not trusted. <c>Links</c>: junctions, symbolic links and files with more than one hard link.
/// <c>Writable</c>: trusted owner, but the rights let others change it (in the auth folder: read it).</summary>
public sealed record DataRootDecision(DataRootAction Action, IReadOnlyList<DataRootEntry> Foreign, IReadOnlyList<DataRootEntry> Links,
    IReadOnlyList<DataRootEntry> Writable, IReadOnlyList<DataRootProblem> Failures);

/// <summary>The rights of a folder or file: those of the folder it is in, or a protected list of its own.</summary>
public enum DataRootRights
{
    Inherited,
    /// <summary>The data folder: SYSTEM and Administrators full control, Users read and execute, inherited by everything below.</summary>
    Root,
    /// <summary>The auth folder: SYSTEM and Administrators only (<see cref="AuthStoreProtection.OnlyAdministrators(IEnumerable{ValueTuple{string, int}})"/>).</summary>
    AdministratorsOnly,
    /// <summary>The folder of the monitor's journal: SYSTEM and Administrators, and every account may list and traverse the folder itself.</summary>
    Monitor,
}

/// <summary>One change of rights. <c>Inherit</c>: the item's own rules are dropped and it takes those of the folder it is in (what a take-over has just put in place).</summary>
public sealed record DataRootChange(string Path, bool IsDirectory, bool Inherit);

/// <summary>The thin operating-system part of the check. No call follows a link; one that cannot do exactly what it says throws.</summary>
public interface IDataRootSystem
{
    /// <summary>Runs <paramref name="work"/> with the rights that let an administrator look at and take back what an ACL keeps from him; they end with the call.</summary>
    void Privileged(Action work);
    /// <summary>The same place as the system itself spells it (no short name, no junction above it), in the form that puts no limit on the length of the paths below it.</summary>
    string Resolve(string fullPath);
    EntryFacts Read(string fullPath);
    /// <summary>A new folder of Administrators with these rights; a name that is taken is an error.</summary>
    void CreateFolder(string fullPath, DataRootRights rights);
    /// <summary>Restricts one item; throws when it is a link, has several hard links or is not where the path says.</summary>
    void Apply(string root, DataRootChange change);
    /// <summary>The content of one file; throws when it is a link, has several hard links or is not where the path says.</summary>
    FileStream OpenRead(string fullPath);
    /// <summary>A new file of Administrators that nobody else can open while it is written; a name that is taken is an error.</summary>
    FileStream CreateFile(string fullPath, DataRootRights rights);
    /// <summary>Renames a file or a folder; a name that is taken, or something held open by another program, is an error.</summary>
    void Rename(string from, string to);
    /// <summary>Deletes one file, one empty folder or one link (never what the link leads to).</summary>
    void Delete(string fullPath);
}

/// <summary>What the administrator is asked about. <c>Failure</c> is why the previous take-over did not succeed ("" = first question).</summary>
public sealed record DataRootQuestion(string Root, DataRootDecision Decision, string Failure)
{
    /// <summary>What cannot be taken over, and what to do about it (held open, too large, a name the application uses itself).</summary>
    public IReadOnlyList<DataRootProblem> Refused { get; init; } = [];

    /// <summary>A link is never taken over: it can only be removed by hand. Neither is content that could not be read completely.</summary>
    public bool CanTakeOver => Decision.Links.Count == 0 && Refused.Count == 0;
}

/// <summary><c>Continue</c> false = the application closes. <c>Audit</c> is written to the sealed audit once it is open; <c>Notice</c> ("" = none) is shown to the user.</summary>
public sealed record DataRootOutcome(bool Continue, IReadOnlyList<(string Event, string Detail)> Audit, string Notice);

/// <summary>
/// The one start-up check of the application's machine-wide data folder (%ProgramData%\LogAnalyzer), before anything is used from it. A folder made by a standard
/// user, or a file added by one, is never used silently: <see cref="DataRootTakeOver"/> replaces it with copies when the administrator accepts it. The auth folder is
/// for Administrators and SYSTEM only; what another account owns in it is refused at sign-in (<see cref="AuthStoreProtection"/>). The device monitor's journal file
/// stays writable by every account; links are refused everywhere.
/// </summary>
public static class DataRootGuard
{
    public const string RestrictedEvent = "data_root.restricted", AcceptedEvent = "data_root.accepted", NotVerifiedEvent = "data_root.not_verified";
    public const int MaxListed = 100;
    internal const string Auth = "auth";
    private const string Monitor = "device_monitor", Journal = "device_monitor/device_monitor.json";

    /// <summary>The rights an item of the data folder has when nobody changed them.</summary>
    public static DataRootRights RightsOf(string path) =>
        path.Length == 0 ? DataRootRights.Root
        : path.Equals(Auth, StringComparison.OrdinalIgnoreCase) ? DataRootRights.AdministratorsOnly
        : path.Equals(Monitor, StringComparison.OrdinalIgnoreCase) ? DataRootRights.Monitor
        : DataRootRights.Inherited;

    public static DataRootScan Scan(string root, IDataRootSystem system)
    {
        var entries = new List<DataRootEntry>();
        var failures = new List<DataRootProblem>();
        var pending = new Stack<(string Full, string Path)>();
        void Visit(string full, string path)
        {
            try
            {
                var attributes = File.GetAttributes(full);
                bool directory = attributes.HasFlag(FileAttributes.Directory), link = attributes.HasFlag(FileAttributes.ReparsePoint);
                entries.Add(new(path, directory, link, link ? null : system.Read(full)));
                if (directory && !link) pending.Push((full, path));        // a link is never entered
            }
            catch (Exception ex) when (path.Length > 0 && ex is FileNotFoundException or DirectoryNotFoundException) { }   // gone since the folder was listed
            catch (Exception ex) when (ex is not OutOfMemoryException) { failures.Add(new(path, Why(ex))); }
        }
        Visit(root, "");
        while (pending.TryPop(out var folder))
        {
            try
            {
                foreach (var child in Directory.EnumerateFileSystemEntries(folder.Full, "*", Everything))
                    Visit(child, (folder.Path.Length == 0 ? "" : folder.Path + "/") + System.IO.Path.GetFileName(child));
            }
            catch (Exception ex) when (ex is not OutOfMemoryException) { failures.Add(new(folder.Path, Why(ex))); }
        }
        return new(entries, failures);
    }

    internal static readonly EnumerationOptions Everything = new() { AttributesToSkip = 0, IgnoreInaccessible = false };

    internal static bool Under(string path, string folder) =>
        path.Equals(folder, StringComparison.OrdinalIgnoreCase) || path.StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase);

    internal static string Parent(string path) => path.LastIndexOf('/') is >= 0 and var i ? path[..i] : "";

    /// <summary>A plain file where the application needs a folder (the data folder itself, the auth folder): it can only be deleted by hand.</summary>
    internal static bool InPlaceOfFolder(DataRootEntry e) => !e.IsDirectory && !e.IsLink && (e.Path.Length == 0 || e.Path.Equals(Auth, StringComparison.OrdinalIgnoreCase));

    /// <summary>The accounts and the audit.</summary>
    internal static bool InAuth(DataRootEntry e) => Under(e.Path, Auth) && !InPlaceOfFolder(e);

    public static DataRootDecision Decide(DataRootScan scan)
    {
        var foreign = new List<DataRootEntry>();
        var links = new List<DataRootEntry>();
        var writable = new List<DataRootEntry>();
        var foreignInAuth = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in scan.Entries)      // a folder always comes before what is in it
        {
            if (e.IsLink || !e.IsDirectory && e.Facts is { HardLinks: > 1 }) { links.Add(e); continue; }
            if (e.Facts is not { } facts || e.Path.StartsWith(Journal, StringComparison.OrdinalIgnoreCase)) continue;
            bool trusted = AuthStoreProtection.IsTrusted(facts.OwnerSid);
            if (InAuth(e))
            {
                // what another account owns there (and what is in such a folder) is left as it is found: the sign-in is refused and says so
                if (!trusted || foreignInAuth.Contains(Parent(e.Path))) { if (e.IsDirectory) foreignInAuth.Add(e.Path); }
                else if (!AuthStoreProtection.OnlyAdministrators(facts.AllowAces)) writable.Add(e);
            }
            else if (!trusted || InPlaceOfFolder(e)) foreign.Add(e);
            // the same rule as the sealed store: the owner is trusted here, so what is left are the write rights of other accounts
            else if (!Under(e.Path, Monitor) && AuthStoreProtection.Evaluate(e.Path, facts.OwnerSid, facts.AllowAces).Count > 0)
                (DataRootRecords.IsOwn(e.Path) ? foreign : writable).Add(e);      // what others could write is not a record of this application any more
        }
        // an item that cannot be read does not keep the others open to everyone: they are restricted first, then the start says what was not verified
        var action = foreign.Count > 0 || links.Count > 0 ? DataRootAction.Ask
            : writable.Count > 0 ? DataRootAction.Tighten
            : scan.Failures.Count > 0 ? DataRootAction.NotVerified
            : DataRootAction.Ok;
        return new(action, foreign, links, writable, scan.Failures);
    }

    /// <summary>The changes, parents before children (once a parent is restricted nothing below it can be replaced).</summary>
    public static IReadOnlyList<DataRootChange> Plan(DataRootDecision d) =>
        [.. d.Writable.Select(e => new DataRootChange(e.Path, e.IsDirectory, false)).OrderBy(c => c.Path.Length == 0 ? 0 : c.Path.Count(x => x == '/') + 1)];

    /// <summary>One value in a record: no separators, no line breaks.</summary>
    internal static string Field(string s) => Short(Flat(s));

    private static string Flat(string s) => s.Replace(';', ',').Replace('|', '/').ReplaceLineEndings(" ");

    /// <summary>A name can be as long as 32 000 characters: neither a record nor a message carries that. What was cut is said.</summary>
    public static string Short(string s) => s.Length <= 300 ? s : $"{s[..300]}… ({s.Length} caractere)";

    internal static string Names(IEnumerable<string> paths) => string.Join(" | ", paths.Take(MaxListed).Select(p => p.Length == 0 ? "." : Field(p)));

    internal static string Time(DateTimeOffset t) => t.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture);

    private const string NotVerifiedHead = "Protecția folderului de date al aplicației NU a fost verificată: ";

    /// <param name="ask">The window: true = „preia folderul”, false = close the application.</param>
    public static DataRootOutcome Run(string root, IDataRootSystem system, bool elevated, Func<DataRootQuestion, bool> ask)
    {
        var records = new DataRootRecords(system);
        var notices = new List<string>();
        DataRootOutcome End(bool go) => new(go, records.All, Shown(string.Join("\n\n", notices.Distinct())));
        DataRootOutcome NotVerified(params string[] reasons)
        {
            records.Note(NotVerifiedEvent, $"reason={string.Join(" | ", reasons.Select(Flat))}; utc={Time(DateTimeOffset.UtcNow)}");
            notices.Insert(0, NotVerifiedHead + string.Join("; ", reasons));
            return End(true);
        }
        bool foreign = false;
        try
        {
            root = System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(root));
            var at = root;
            var failure = "";
            system.Privileged(() => at = system.Resolve(root));
            var takeOver = new DataRootTakeOver(at, system, records);
            var refused = new Dictionary<string, string>(StringComparer.Ordinal);
            bool tightened = false;
            void Create(string path, DataRootRights rights) => system.Privileged(() =>
            {
                try { system.CreateFolder(path, rights); }
                catch (IOException) when (DataRootTakeOver.Exists(path)) { }      // made meanwhile by another start, or by somebody else: the data folder is judged below like any other
            });
            void Tighten(DataRootDecision d)
            {
                refused.Clear();
                var done = new List<DataRootChange>();
                system.Privileged(() =>
                {
                    foreach (var change in Plan(d))
                        try { system.Apply(at, change); done.Add(change); }
                        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { }      // gone since the check
                        catch (Exception ex) when (ex is not OutOfMemoryException) { refused[change.Path] = Why(ex); }
                });
                if (done.Count == 0) return;
                var folders = done.Where(c => c.IsDirectory).Select(c => c.Path).ToList();
                try { records.Keep(at, RestrictedEvent, $"folders={Names(folders)}; folders_total={folders.Count}; items={done.Count}; utc={Time(DateTimeOffset.UtcNow)}"); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    notices.Add($"Restrângerea drepturilor a fost făcută, dar înregistrarea ei nu a putut fi păstrată pe disc ({Why(ex)}): dacă aplicația se închide înainte de autentificare, " +
                                "ea lipsește din jurnalul de audit.");
                }
            }
            for (int round = 0; round < 8; round++)
            {
                DataRootScan scan = null!;
                if (elevated)
                {
                    // before every look: another start of the application may have been stopped in the middle of a take-over
                    system.Privileged(() => { if (takeOver.Recover(notices) is { Length: > 0 } interrupted && failure.Length == 0) failure = interrupted; });
                    if (takeOver.Stuck) return End(false);
                    try { records.Load(at); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        notices.Add($"Înregistrările păstrate de la o pornire anterioară pentru jurnalul de audit nu au putut fi citite: {Why(ex)}. " +
                                    $"Fișierul {System.IO.Path.Combine(root, DataRootRecords.FileName)} a rămas neschimbat: copiați-l în altă parte, apoi ștergeți-l.");
                    }
                }
                if (!DataRootTakeOver.Exists(at))
                {
                    if (!elevated) return End(true);
                    Create(at, DataRootRights.Root);
                }
                system.Privileged(() => scan = Scan(at, system));
                var d = Decide(scan);
                foreign = d.Action == DataRootAction.Ask;
                if (foreign)
                {
                    IReadOnlyDictionary<string, string> hashes = null!;
                    var question = new DataRootQuestion(root, d, Shown(failure));
                    if (d.Links.Count == 0) system.Privileged(() => { (hashes, var no) = takeOver.Look(scan, d); question = question with { Refused = no }; });
                    if (!ask(question) || !question.CanTakeOver || !elevated) return End(false);
                    Tighten(d);
                    // the folder above an accepted item must be closed to everybody else before anything in it is replaced
                    if (d.Foreign.SelectMany(f => Above(f.Path)).FirstOrDefault(refused.ContainsKey) is { } open)
                    {
                        failure = $"drepturile nu au putut fi restrânse pentru {new DataRootProblem(open, refused[open])}";
                        continue;
                    }
                    system.Privileged(() => failure = takeOver.Take(scan, d, hashes, notices));
                    if (takeOver.Stuck) return End(false);
                    tightened = false;
                    continue;
                }
                if (d.Action == DataRootAction.Tighten && !tightened)
                {
                    if (!elevated) return NotVerified("alte conturi pot modifica folderul, iar aplicația nu rulează ca administrator.");
                    tightened = true;
                    Tighten(d);
                    continue;
                }
                bool IsAuth(string path) => path.Equals(Auth, StringComparison.OrdinalIgnoreCase);
                if (elevated && !scan.Entries.Any(e => IsAuth(e.Path)) && !scan.Failures.Any(f => f.Path.Length == 0 || IsAuth(f.Path)))
                    Create(System.IO.Path.Combine(at, Auth), DataRootRights.AdministratorsOnly);
                if (d.Action == DataRootAction.Ok) return End(true);
                // what could not be restricted, with its reason, before what could not be read
                var all = d.Writable.Select(w => new DataRootProblem(w.Path, "drepturile nu au putut fi restrânse" + (refused.GetValueOrDefault(w.Path) is { } why ? $" ({why})" : "")))
                    .Concat(d.Failures).ToList();
                return NotVerified([.. all.Take(3).Select(p => p.ToString()), .. all.Count > 3 ? new[] { $"și încă {all.Count - 3}" } : []]);
            }
            // still foreign content after repeated take-overs: it is not used
            notices.Add($"Conținutul pus de alt cont în folderul de date ({root}) nu a putut fi preluat nici după mai multe încercări{(failure.Length == 0 ? "" : " (" + failure + ")")}. " +
                        "Aplicația se închide fără să îl folosească. Reporniți calculatorul, apoi porniți din nou aplicația.");
            return End(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (!foreign) return NotVerified(ex.GetType().Name + ": " + Why(ex));
            // content of another account is there and nobody could be asked about it: it is not used
            notices.Add($"În folderul de date ({root}) există conținut pus de alt cont, iar verificarea lui nu a putut fi încheiată ({ex.GetType().Name}: {Why(ex)}). " +
                        "Aplicația se închide fără să îl folosească. Verificați folderul, ștergeți ce nu recunoașteți, apoi porniți din nou aplicația.");
            return End(false);
        }
    }

    /// <summary>The folders above an item, the data folder included.</summary>
    private static IEnumerable<string> Above(string path)
    {
        while (path.Length > 0) yield return path = Parent(path);
    }

    /// <summary>A path as the administrator knows it (without the prefix that lifts the length limit).</summary>
    internal static string Shown(string text) => text.Replace(@"\\?\", "", StringComparison.Ordinal);

    /// <summary>The reason of a failure as part of a sentence: what Windows says ends in a full stop, and may repeat a very long path.</summary>
    internal static string Why(Exception ex) => Short(Shown(ex.Message).TrimEnd('.', ' '));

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
