using LogAnalyzer.Dfir.Auth;
using LogAnalyzer.Dfir.Devices;
using LogAnalyzer.Dfir.Language;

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
/// <c>Writable</c>: trusted owner, but the rights let others read or change it.</summary>
public sealed record DataRootDecision(DataRootAction Action, IReadOnlyList<DataRootEntry> Foreign, IReadOnlyList<DataRootEntry> Links,
    IReadOnlyList<DataRootEntry> Writable, IReadOnlyList<DataRootProblem> Failures)
{
    /// <summary>What stands in the place of the monitor's journal and cannot be used as it is: a link, a folder, a file too large or of another account. It never keeps the
    /// application closed: the start replaces it (<see cref="DataRootGuard"/>) and records that.</summary>
    public IReadOnlyList<DataRootEntry> BadJournal { get; init; } = [];
}

/// <summary>The rights of a folder or file: those of the folder it is in, or a protected list of its own.</summary>
public enum DataRootRights
{
    Inherited,
    /// <summary>The data folder: <see cref="DataRootGuard.RootSddl"/>, SYSTEM and Administrators only, inherited by everything below.</summary>
    Root,
    /// <summary>The auth folder: SYSTEM and Administrators only (<see cref="AuthStoreProtection.OnlyAdministrators(IEnumerable{ValueTuple{string, int}})"/>).</summary>
    AdministratorsOnly,
}

/// <summary>One change of rights. <c>Inherit</c>: the item's own rules are dropped and it takes those of the folder it is in (what a take-over has just put in place).</summary>
/// <summary><c>TakeOwnership</c>: Administrators become the owner as well (what the application set aside keeps the owner it had, who could give itself every right back).</summary>
public sealed record DataRootChange(string Path, bool IsDirectory, bool Inherit, bool TakeOwnership = false);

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
/// user, or a file added by one, is never used silently: <see cref="DataRootTakeOver"/> replaces it with copies when the administrator accepts it. The whole folder is
/// for Administrators and SYSTEM only: the application always runs elevated, and whoever may read a file may also hold it open and keep the application from it.
/// What another account owns in the auth folder is refused at sign-in (<see cref="AuthStoreProtection"/>). Links are refused everywhere except in the place of the monitor's
/// journal, where they are removed: the journal's content is never trusted by itself, so it is no reason to keep the application closed.
/// </summary>
public static class DataRootGuard
{
    public const string RestrictedEvent = "data_root.restricted", AcceptedEvent = "data_root.accepted", NotVerifiedEvent = "data_root.not_verified",
        JournalReplacedEvent = "data_root.journal_replaced";
    public const int MaxListed = 100;
    /// <summary>The one description of the rights of the data folder: owner Administrators, nothing inherited, full control for SYSTEM and Administrators only. The installer
    /// creates the folder from the same text (eng/install/LogAnalyzer.Installer.psm1; a test compares the two).</summary>
    public const string RootSddl = "O:BAD:P(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)";
    internal const string Auth = "auth";
    private const string Monitor = "device_monitor", Journal = "device_monitor/device_monitor.json";

    /// <summary>The rights an item of the data folder has when nobody changed them.</summary>
    public static DataRootRights RightsOf(string path) =>
        path.Length == 0 ? DataRootRights.Root
        : path.Equals(Auth, StringComparison.OrdinalIgnoreCase) ? DataRootRights.AdministratorsOnly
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
        var badJournal = new List<DataRootEntry>();
        bool journalParentsTrusted = true;
        foreach (var e in scan.Entries)      // a folder always comes before what is in it
        {
            if ((e.Path.Length == 0 || e.Path.Equals(Monitor, StringComparison.OrdinalIgnoreCase)) && e.Facts is { } above && !AuthStoreProtection.IsTrusted(above.OwnerSid))
                journalParentsTrusted = false;
            if (e.Path.StartsWith(Journal, StringComparison.OrdinalIgnoreCase))
            {
                if (badJournal.Any(b => Under(e.Path, b.Path))) continue;      // inside a folder that is going to be moved aside: judged after that
                if (JournalProblem(e, journalParentsTrusted) is not null) { badJournal.Add(e); continue; }
            }
            if (e.IsLink || !e.IsDirectory && e.Facts is { HardLinks: > 1 }) { links.Add(e); continue; }
            if (e.Facts is not { } facts) continue;
            // the journal itself and what the application set aside from its place (their exact names, never „whatever starts like the journal”)
            bool setAside = IsSetAside(e.Path);
            if (setAside && !AuthStoreProtection.IsTrusted(facts.OwnerSid)) { writable.Add(e); continue; }
            bool trusted = AuthStoreProtection.IsTrusted(facts.OwnerSid) || e.Path.Equals(Journal, StringComparison.OrdinalIgnoreCase);
            if (InAuth(e))
            {
                // what another account owns there (and what is in such a folder) is left as it is found: the sign-in is refused and says so
                if (!trusted || foreignInAuth.Contains(Parent(e.Path))) { if (e.IsDirectory) foreignInAuth.Add(e.Path); }
                else if (!AuthStoreProtection.OnlyAdministrators(facts.AllowAces)) writable.Add(e);
            }
            else if (!trusted || InPlaceOfFolder(e)) foreign.Add(e);
            // the owner is trusted here: what is left are the rights of other accounts, to read (and so to hold open) as much as to write
            else if (!AuthStoreProtection.OnlyAdministrators(facts.AllowAces))
                // what others could write is not a record of this application any more
                (DataRootRecords.IsOwn(e.Path) && AuthStoreProtection.Evaluate(e.Path, facts.OwnerSid, facts.AllowAces).Count > 0 ? foreign : writable).Add(e);
        }
        // an item that cannot be read does not keep the others open to everyone: they are restricted first, then the start says what was not verified
        var action = foreign.Count > 0 || links.Count > 0 ? DataRootAction.Ask
            : writable.Count > 0 ? DataRootAction.Tighten
            : scan.Failures.Count > 0 ? DataRootAction.NotVerified
            : DataRootAction.Ok;
        return new(action, foreign, links, writable, scan.Failures) { BadJournal = badJournal };
    }

    /// <summary>One of the names the start and the monitor give to what they move out of the journal's place (with the time), or what is inside such a folder.</summary>
    internal static bool IsSetAside(string path) => System.Text.RegularExpressions.Regex.IsMatch(path,
        "^" + System.Text.RegularExpressions.Regex.Escape(Journal) + @"\.(deteriorat|inlocuit)-(\d{14}|\d{17})(/|$)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>Why this item of the journal's place cannot stay (null = it can). Under a folder of another account only a link counts: the rest is part of what the
    /// administrator is asked about, and is copied with it.</summary>
    private static string? JournalProblem(DataRootEntry e, bool parentsTrusted)
    {
        if (e.IsLink) return "este o legătură";
        if (!e.IsDirectory && e.Facts is { HardLinks: > 1 }) return "are mai multe legături fizice (hard link)";
        if (!parentsTrusted || !e.Path.Equals(Journal, StringComparison.OrdinalIgnoreCase)) return null;
        if (e.IsDirectory) return "este un folder, nu un fișier";
        if (e.Facts is not { } facts) return null;
        if (facts.Length > DeviceJournalStore.MaxJournalBytes) return $"are {facts.Length} octeți, peste cât citește aplicația";
        return AuthStoreProtection.IsTrusted(facts.OwnerSid) ? null : "aparține altui cont";
    }

    /// <summary>
    /// Puts a new file, owned by Administrators, in the place of a journal that cannot stay. A file (also a hard link) keeps its content in the new one: it is compared with
    /// the sealed audit like before. What cannot be copied gets a text that is not a journal, so the monitor seals a reset and rebuilds the rows from the sealed audit. A
    /// folder or a file too large is kept beside it; a link is removed (never what it leads to).
    /// </summary>
    private static void ReplaceJournal(string root, DataRootEntry e, IDataRootSystem system, DataRootRecords records, List<string> notices)
    {
        var full = System.IO.Path.Combine(root, e.Path.Replace('/', System.IO.Path.DirectorySeparatorChar));
        var why = JournalProblem(e, parentsTrusted: true)!;
        bool link = e.IsLink || !e.IsDirectory && e.Facts is { HardLinks: > 1 };
        void Record(bool copied, string kept)
        {
            var detail = $"file={Field(e.Path)}; reason={why}; copied={(copied ? "da" : "nu")}; kept={(kept.Length > 0 ? Field(kept) : "-")}; utc={Time(DateTimeOffset.UtcNow)}";
            try { records.Keep(root, JournalReplacedEvent, detail); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { notices.Add($"Înlocuirea jurnalului monitorului a fost făcută, dar înregistrarea ei nu a putut fi păstrată pe disc ({Why(ex)})."); }
        }
        try
        {
            if (!e.Path.Equals(Journal, StringComparison.OrdinalIgnoreCase))      // a link among the files the monitor left beside the journal
            {
                system.Delete(full);
                Record(false, "");
                return;
            }
            byte[]? content = null;
            if (!e.IsLink && !e.IsDirectory && e.Facts is { } f && f.Length <= DeviceJournalStore.MaxJournalBytes)
                try
                {
                    using var from = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    if (from.Length <= DeviceJournalStore.MaxJournalBytes) { content = new byte[from.Length]; from.ReadExactly(content); }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { content = null; }
            var aside = full + (link ? ".inlocuit-" : ".deteriorat-") + DateTime.UtcNow.ToString("yyyyMMddHHmmssfff", System.Globalization.CultureInfo.InvariantCulture);
            var fresh = full + ".inlocuit.nou";
            if (DataRootTakeOver.Exists(fresh)) system.Delete(fresh);
            using (var file = system.CreateFile(fresh, DataRootRights.Inherited))
            {
                file.Write(content ?? System.Text.Encoding.UTF8.GetBytes($"Jurnalul anterior a fost înlocuit la pornire ({why}) și nu a putut fi copiat.\n"));
                file.Flush(flushToDisk: true);
            }
            system.Rename(full, aside);      // renaming also works on a file somebody holds open and lets others delete
            system.Rename(fresh, full);
            Record(content is not null, link ? "" : System.IO.Path.GetFileName(aside));
            if (!link) return;
            try { system.Delete(aside); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { }      // still a link: the next start deletes it
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            var said = $"Jurnalul monitorului de dispozitive ({Short(e.Path)}) {why} și nu a putut fi înlocuit: {Why(ex)}";
            records.Note(NotVerifiedEvent, $"reason={Flat(said)}; utc={Time(DateTimeOffset.UtcNow)}");
            notices.Add(said + ". Aplicația pornește; reporniți calculatorul, iar dacă mesajul se repetă, un administrator șterge fișierul.");
        }
    }

    /// <summary>The changes, parents before children (once a parent is restricted nothing below it can be replaced).</summary>
    public static IReadOnlyList<DataRootChange> Plan(DataRootDecision d) =>
        [.. d.Writable.Select(e => new DataRootChange(e.Path, e.IsDirectory, false, IsSetAside(e.Path) && e.Facts is { } f && !AuthStoreProtection.IsTrusted(f.OwnerSid))).OrderBy(c => c.Path.Length == 0 ? 0 : c.Path.Count(x => x == '/') + 1)];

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
            bool tightened = false, journalReplaced = false;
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
                    // a link in the journal's place inside a folder that was taken over is not copied: that is said in the audit too
                    if (failure.Length == 0)
                        foreach (var gone in d.BadJournal)
                            records.Note(JournalReplacedEvent, $"file={Field(gone.Path)}; reason=legătură în conținutul preluat; copied=nu; kept=-; utc={Time(DateTimeOffset.UtcNow)}");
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
                if (d.BadJournal.Count > 0 && !journalReplaced)
                {
                    if (!elevated) return NotVerified("jurnalul monitorului nu poate fi folosit, iar aplicația nu rulează ca administrator.");
                    journalReplaced = true;
                    system.Privileged(() => { foreach (var bad in d.BadJournal) ReplaceJournal(at, bad, system, records, notices); });
                    tightened = false;      // what was moved aside is restricted like the rest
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
    internal static string Why(Exception ex) => Short(Shown(ErrorText.Of(ex)).TrimEnd('.', ' '));
}
