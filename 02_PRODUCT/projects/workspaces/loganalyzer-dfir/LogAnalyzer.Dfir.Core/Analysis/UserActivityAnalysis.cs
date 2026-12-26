using LogAnalyzer.Dfir.Language;
using System.Globalization;
using LogAnalyzer.Dfir.Model;

namespace LogAnalyzer.Dfir.Analysis;

/// <summary>How a path relates to the removable media known in the case.</summary>
public enum DriveMatch
{
    /// <summary>Not on a drive letter, or on C: (assumed to be the system volume), or the letter is unknown.</summary>
    None,
    /// <summary>The letter was seen with a removable medium in the case's device facts. A letter can be reused by another volume later; the facts do not date the assignment of every event.</summary>
    Removable,
    /// <summary>Another drive letter that no device fact explains: it may be a removable medium, a second internal disk, an optical drive or a mapped network drive. Never stronger than "possible".</summary>
    Possible,
}

/// <summary>One row of the user-activity view: an event of ShellBags, RecentDocs, Office MRU, the Open/Save dialog lists (OpenSaveMRU, LastVisitedMRU) or the Recycle Bin ($I) with what it means and how it relates to the classified folders and removable volumes.</summary>
public sealed class UserActivityItem
{
    public required TimelineEvent Origin { get; init; }
    public required string Source { get; init; }
    public required string SourceLabel { get; init; }
    public required string Path { get; init; }
    public DateTimeOffset? TimeUtc { get; init; }
    public required string TimeText { get; init; }
    /// <summary>What the time means for THIS source (printed next to the time everywhere): never "access time".</summary>
    public required string TimeMeaning { get; init; }
    public required string Who { get; init; }
    public required string Detail { get; init; }
    /// <summary>The classified folder the path is in or equal to ("" = none).</summary>
    public string ClassifiedRoot { get; init; } = "";
    public DriveMatch Drive { get; init; }
    /// <summary>ShellBags and the Open/Save lists: the absolute path the known-folder root (Documente, Desktop, Descărcări, Rețea...) was resolved to, used for matching; "" = not resolved (the displayed <see cref="Path"/> is then matched as it is).</summary>
    public string ResolvedPath { get; init; } = "";
    /// <summary>"E:" when the path is on a drive letter, else "".</summary>
    public string DriveLetter { get; init; } = "";
    /// <summary>Plain words for the "Relevanță" column.</summary>
    public required string Relevance { get; init; }
    /// <summary>Recycle Bin only: the $R state (present, present_folder, absent, not_checked); "" for the other sources.</summary>
    public string RContent { get; init; } = "";

    public bool IsDeletion => Source == UserActivityAnalysis.RecycleBin;
    public bool IsRelevant => ClassifiedRoot.Length > 0 || Drive != DriveMatch.None;
}

/// <summary>The result of <see cref="UserActivityAnalysis.Analyze"/>: every user-activity row of the timeline, the relevant ones first.</summary>
public sealed class UserActivityReport
{
    public IReadOnlyList<UserActivityItem> Items { get; init; } = [];
    public IReadOnlyList<UserActivityItem> Classified => [.. Items.Where(i => !i.IsDeletion && i.ClassifiedRoot.Length > 0)];
    public IReadOnlyList<UserActivityItem> Removable => [.. Items.Where(i => !i.IsDeletion && i.Drive == DriveMatch.Removable)];
    public IReadOnlyList<UserActivityItem> PossibleRemovable => [.. Items.Where(i => !i.IsDeletion && i.Drive == DriveMatch.Possible)];
    /// <summary>Recycle Bin records whose original path was in a classified folder or on a (possibly) removable volume.</summary>
    public IReadOnlyList<UserActivityItem> Deleted => [.. Items.Where(i => i.IsDeletion && i.IsRelevant)];
    public int Total => Items.Count;
    public int Count(string source) => Items.Count(i => i.Source == source);
    public bool HasFolders { get; init; }
    /// <summary>Set when the case was reopened without the saved profile and device letters: the rows are listed, but not read against the classified folders or removable volumes.</summary>
    public string Unevaluable { get; init; } = "";

    /// <summary>A source that only some cases have is counted only there.</summary>
    private string Also(string source, string label) => Count(source) is > 0 and var n ? $", {label} {RoText.Number(n)}" : "";

    /// <summary>One line for the page header and the reports.</summary>
    public string Summary =>
        Unevaluable.Length > 0 ? $"Activitatea utilizatorului: {RoText.Count(Total, "urmă", "urme")} în cronologie; {Unevaluable}" :
        Total == 0
            ? "Activitatea utilizatorului: nicio urmă ShellBags, RecentDocs, Office MRU, Deschide/Salvează sau Coș de reciclare ($I) în sursele citite; asta nu dovedește că nu s-a întâmplat nimic (hive-urile utilizatorilor sau Coșul pot să nu fi fost colectate: profilul „Complet”)."
            : $"Activitatea utilizatorului: {RoText.Count(Total, "urmă", "urme")} (ShellBags {RoText.Number(Count(UserActivityAnalysis.ShellBags))}, RecentDocs {RoText.Number(Count(UserActivityAnalysis.RecentDocs))}, Office MRU {RoText.Number(Count(UserActivityAnalysis.OfficeMru))}, " +
              $"fișiere alese în Deschide/Salvează {RoText.Number(Count(UserActivityAnalysis.OpenSaveMru))}, foldere de program din Deschide/Salvează {RoText.Number(Count(UserActivityAnalysis.LastVisitedMru))}, Coș de reciclare {RoText.Number(Count(UserActivityAnalysis.RecycleBin))}{Also(UserActivityAnalysis.OfficeMessages, "documente numite într-o întrebare a lui Office")}{Also(UserActivityAnalysis.Connections, "conexiuni spre alte calculatoare")}{Also(UserActivityAnalysis.Searches, "căutări în Explorer")}) · " +
              (HasFolders ? $"în foldere clasificate: {RoText.Number(Classified.Count)} · " : "foldere clasificate: nedefinite în profil · ") +
              $"pe volume amovibile (confirmate de istoricul dispozitivelor): {RoText.Number(Removable.Count)} · posibil amovibile: {RoText.Number(PossibleRemovable.Count)} · șterse din foldere clasificate sau de pe volume amovibile: {RoText.Number(Deleted.Count)}.";
}

/// <summary>
/// E7 slice 3: what the user-activity artifacts say about classified folders and removable volumes. Pure function of the timeline (no I/O); the rules, the
/// investigation page and the reports all read the same result.
/// Evidence semantics (binding): a ShellBags time is the last update of the folder's entry by Explorer, not the first opening and not proof that a file was
/// read; RecentDocs gives a time only to the newest entry of a key; an Office MRU time is the last open by that Office application; an Open/Save list
/// (OpenSaveMRU: a file chosen in a common Open/Save dialog; LastVisitedMRU: the last folder a program used there) gives the key time only to the entry
/// MRUListEx names first, and no entry proves the file was read or written; a Recycle Bin time is the
/// deletion time and a missing $R means emptied or removed content, not "never existed". None of these is, alone, a finding of a breach: the severity of the
/// rules is DE VERIFICAT (candidate) and the owner decides later whether any of them is stronger.
/// </summary>
public static class UserActivityAnalysis
{
    public const string ShellBags = "ShellBags", RecentDocs = "RecentDocs", OfficeMru = "OfficeMRU", RecycleBin = "RecycleBin";
    /// <summary>The common Open/Save dialog lists of NTUSER (ComDlg32). CIDSizeMRU is not one of them: it names a program, not a path.</summary>
    public const string OpenSaveMru = "OpenSaveMRU", LastVisitedMru = "LastVisitedMRU";

    /// <summary>The log of the Office messages: only a message that names a document is a row here, and it is never read against the classified folders or the removable volumes.</summary>
    public const string OfficeMessages = OfficeAlerts.EventSource;

    /// <summary>What an account reached from this station: a row is about a computer, not about a path, so it is never read against folders or letters.</summary>
    public const string Connections = RemoteTools.ConnectionsFromHere.EventSource;
    /// <summary>What was typed in the search box of File Explorer: a text, not a path, whatever it looks like.</summary>
    public const string Searches = "Căutări în Explorer";

    private static readonly HashSet<string> Sources = new(StringComparer.Ordinal) { ShellBags, RecentDocs, OfficeMru, OpenSaveMru, LastVisitedMru, RecycleBin, OfficeMessages, Connections, Searches };

    private static bool HasNoPath(string source) => source is Connections or Searches;

    /// <summary>Whether a timeline source is one of the user-activity sources (the view, the rules and the saved context use the same list).</summary>
    public static bool IsSource(string source) => Sources.Contains(source);

    /// <summary>The meaning of each source's time, printed beside the time. <paramref name="timeKnown"/> false = the row has no time of its own.</summary>
    public static string TimeMeaningFor(string source, bool timeKnown) => source switch
    {
        ShellBags when timeKnown => "ultima actualizare a intrării folderului de către Explorer (ora cheii BagMRU); nu este prima deschidere și nu dovedește că un fișier a fost citit",
        ShellBags => "fără oră proprie: doar cea mai nouă intrare din cheia BagMRU primește ora cheii",
        RecentDocs when timeKnown => "ora ultimei scrieri a cheii RecentDocs: se aplică doar celei mai noi intrări; nu este ora deschiderii fiecărui document",
        RecentDocs => "fără oră proprie: doar cea mai nouă intrare din cheia RecentDocs primește ora cheii",
        OfficeMru when timeKnown => "ultima deschidere de către aplicația Office (câmpul [T]); nu dovedește ce s-a făcut cu documentul",
        OfficeMru => "ora [T] lipsește sau nu este validă",
        OpenSaveMru when timeKnown => "ora ultimei scrieri a cheii listei Deschide/Salvează: se aplică doar celei mai recente alegeri din listă; nu este ora deschiderii sau a salvării fișierului",
        OpenSaveMru => "fără oră proprie: doar cea mai recentă intrare a listei Deschide/Salvează primește ora cheii",
        LastVisitedMru when timeKnown => "ora ultimei scrieri a cheii LastVisitedMRU: se aplică doar programului folosit cel mai recent; nu este ora la care folderul a fost deschis",
        LastVisitedMru => "fără oră proprie: doar cea mai recentă intrare a listei LastVisitedMRU primește ora cheii",
        OfficeMessages => "ora la care Office a scris mesajul în jurnal; nu este ora deschiderii, a salvării sau a ștergerii documentului",
        RecycleBin when timeKnown => "ora ștergerii, scrisă când elementul a fost mutat în Coșul de reciclare ($I)",
        RecycleBin => "ora ștergerii este necunoscută în metadate",
        Searches when timeKnown => "ora ultimei scrieri a cheii WordWheelQuery: se aplică doar celei mai noi căutări",
        Searches => "fără oră proprie: doar cea mai nouă căutare primește ora cheii",
        Connections when timeKnown => "ultima scriere a cheii din registru; nu este neapărat ora unei conexiuni",
        Connections => "fără oră proprie: registrul nu spune când a fost",
        _ => "",
    };

    public static string SourceLabel(string source) => source switch
    {
        ShellBags => "ShellBags (folder văzut în Explorer)",
        RecentDocs => "RecentDocs (document recent)",
        OfficeMru => "Office MRU (fișier deschis în Office)",
        OpenSaveMru => "OpenSaveMRU (fișier ales în fereastra Deschide/Salvează)",
        LastVisitedMru => "LastVisitedMRU (ultimul folder al unui program în Deschide/Salvează)",
        OfficeMessages => "Mesaje Office (numit într-o întrebare a lui Office)",
        RecycleBin => "Coș de reciclare ($I)",
        Connections => "Conexiuni spre alte calculatoare (registrul contului)",
        Searches => "Căutări în Explorer (WordWheelQuery)",
        _ => source,
    };

    /// <summary>The source's short name, for counts.</summary>
    public static string ShortLabel(string source) => source switch
    {
        OfficeMru => "Office MRU", OpenSaveMru => "Deschide/Salvează", LastVisitedMru => "Ultimul folder Deschide/Salvează", OfficeMessages => "Mesaje Office", RecycleBin => "Coș de reciclare", _ => source,
    };

    /// <summary>OpenSaveMRU or LastVisitedMRU: a choice in a common Open/Save dialog, not a folder shown by Explorer or a document opened.</summary>
    public static bool IsDialogList(string source) => source is OpenSaveMru or LastVisitedMru;

    /// <summary>The $R state in words; the absent case says what it does and does not mean.</summary>
    public static string RContentText(string state) => state switch
    {
        "present" => "conținutul ($R) există în Coș",
        "present_folder" => "folderul șters ($R) există în Coș",
        "absent" => "conținut golit sau eliminat (fișierul $R lipsește; nu înseamnă că elementul nu a existat)",
        _ => "starea fișierului $R nu a fost verificată",
    };

    /// <summary>"E:" (upper case) for a path on a drive letter, else "".</summary>
    public static string DriveOf(string normalizedPath) => ClassifiedAccess.Drive(normalizedPath);

    /// <summary>
    /// Builds the view over the timeline. <paramref name="folders"/> are the classified folders of the procedure profile; <paramref name="removableLetters"/> the
    /// drive letters ("E" or "E:") that the case's device facts tie to removable media; any other letter than C: is "possible" with the uncertainty stated.
    /// </summary>
    public static UserActivityReport Analyze(IReadOnlyList<TimelineEvent> events, IEnumerable<ClassifiedRoot>? folders = null, IEnumerable<string>? removableLetters = null,
        IReadOnlyDictionary<string, string>? volumeMap = null, bool evaluate = true)
    {
        var roots = new List<(string Root, string Canonical)>();
        foreach (var f in folders ?? [])
        {
            var canonical = ClassifiedAccess.Normalize(f.Path, volumeMap);
            if (canonical.Length == 0) continue;
            roots.Add((canonical, canonical));
            foreach (var a in f.Aliases ?? [])
                if (ClassifiedAccess.Normalize(a, volumeMap) is { Length: > 0 } alias) roots.Add((alias, canonical));
        }
        var removable = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var l in removableLetters ?? [])
        {
            var t = (l ?? "").Trim().TrimEnd(':');
            if (t.Length == 1 && char.IsAsciiLetter(t[0])) removable.Add(char.ToUpperInvariant(t[0]) + ":");
        }

        var items = new List<UserActivityItem>();
        // Windows writes one Open/Save choice to the "*" list AND to the list of its extension: the same path in several OpenSaveMRU lists of one
        // profile is ONE row (the newest dated one), whose detail names every list it is in (review 2026-11-18: no inflated counts)
        var openSave = new Dictionary<string, List<TimelineEvent>>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in events)
        {
            if (!IsSource(e.Source) || e.Source == OfficeMessages && e.Path.Length == 0) continue;
            if (e.Source == OpenSaveMru && e.Path.Length > 0)
            {
                var key = $"{e.EvidenceId}|{F(e, "Account")}|{e.Path}";
                if (!openSave.TryGetValue(key, out var same)) openSave[key] = same = [];
                same.Add(e);
                continue;
            }
            items.Add(Build(e, roots, removable, volumeMap, evaluate));
        }
        foreach (var same in openSave.Values)
        {
            var keep = same.OrderByDescending(x => x.Time.Utc ?? DateTimeOffset.MinValue).ThenBy(x => F(x, "Extension") == "*" ? 0 : 1).First();
            var lists = same.Select(x => F(x, "Extension")).Distinct(StringComparer.OrdinalIgnoreCase)
                            .Select(x => x.Length == 0 ? "lista de bază" : x == "*" ? "toate extensiile" : "extensia " + x).ToList();
            items.Add(Build(keep, roots, removable, volumeMap, evaluate, lists.Count > 1 ? lists : null));
        }
        // the relevant rows first (classified, then removable, then possible), newest first; undated rows last
        var ordered = items
            .OrderBy(i => i.ClassifiedRoot.Length > 0 ? 0 : i.Drive == DriveMatch.Removable ? 1 : i.Drive == DriveMatch.Possible ? 2 : 3)
            .ThenByDescending(i => i.TimeUtc ?? DateTimeOffset.MinValue)
            .ThenBy(i => i.Path, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return new UserActivityReport { Items = ordered, HasFolders = roots.Count > 0 };
    }

    private static string F(TimelineEvent e, string key) => e.Fields.TryGetValue(key, out var v) ? v : "";

    private static UserActivityItem Build(TimelineEvent e, List<(string Root, string Canonical)> roots, HashSet<string> removable, IReadOnlyDictionary<string, string>? volumeMap, bool evaluate,
        IReadOnlyList<string>? sameChoiceLists = null)
    {
        if (HasNoPath(e.Source)) evaluate = false;
        var path = e.Source == RecycleBin && F(e, "OriginalPath").Length > 0 ? F(e, "OriginalPath") : e.Source == Connections ? F(e, "RemoteAddress") is { Length: > 0 } address ? address : e.Dns + e.RemoteIp : e.Source == Searches ? F(e, "SearchedText") : e.Path;
        var resolvedPath = e.Source == ShellBags || IsDialogList(e.Source) ? F(e, "ResolvedPath") : "";
        var normalized = ClassifiedAccess.Normalize(resolvedPath.Length > 0 ? resolvedPath : path, volumeMap);
        var root = "";
        evaluate &= e.Source != OfficeMessages;   // named in a text: not opened, not on a volume
        if (evaluate)
            foreach (var (r, canonical) in roots)
                if (ClassifiedAccess.IsUnder(normalized, r)) { root = canonical; break; }
        // the drive letter comes only from the path as Explorer showed it: a resolved known-folder path is the profile's own default location, never a statement about the drive
        var letter = HasNoPath(e.Source) ? "" : DriveOf(ClassifiedAccess.Normalize(path, volumeMap));
        // a path in a classified folder of the profile is on the volume the profile declares for it: its letter is "possible" only if nothing says so, so it is not guessed
        var drive = !evaluate || letter.Length == 0 || letter == "C:" ? DriveMatch.None : removable.Contains(letter) ? DriveMatch.Removable : root.Length > 0 ? DriveMatch.None : DriveMatch.Possible;
        var known = e.Time.Utc is not null;
        var time = e.Time.Utc;
        var who = e.Source == RecycleBin
            ? (F(e, "OwnerSid").Length > 0 ? "SID " + F(e, "OwnerSid") : e.User)
            : F(e, "Account") is { Length: > 0 } acc ? acc : e.User;
        var rcontent = e.Source == RecycleBin ? F(e, "RContent") : "";
        var shownBy = IsDialogList(e.Source) ? "în fereastra Deschide/Salvează" : "de Explorer";
        var relevance = root.Length > 0 ? $"Folder clasificat: {root}" + (resolvedPath.Length > 0 ? $" (calea afișată {shownBy} a fost rezolvată la {resolvedPath})" : "") : "";
        if (drive == DriveMatch.Removable)
            relevance += (relevance.Length > 0 ? "; " : "") + $"Volum amovibil {letter} (litera apare în istoricul dispozitivelor din caz)";
        else if (drive == DriveMatch.Possible)
            relevance += (relevance.Length > 0 ? "; " : "") + $"Posibil volum amovibil {letter} (nicio dovadă că litera a fost un suport amovibil; poate fi disc intern, unitate optică sau de rețea)";
        if (relevance.Length == 0) relevance = "—";
        return new UserActivityItem
        {
            Origin = e, Source = e.Source, SourceLabel = SourceLabel(e.Source), Path = path, TimeUtc = time,
            TimeText = time is { } t ? CaseSeconds.At(t) : "fără oră",
            TimeMeaning = TimeMeaningFor(e.Source, known), Who = who.Length > 0 ? who : "necunoscut în sursă",
            Detail = DetailOf(e, rcontent) + (sameChoiceLists is { } sl ? $"; aceeași cale apare în {sl.Count} liste ({string.Join(", ", sl)}): numărată o singură dată" : ""),
            ClassifiedRoot = root, ResolvedPath = resolvedPath, Drive = drive, DriveLetter = letter, Relevance = relevance, RContent = rcontent,
        };
    }

    private static string DetailOf(TimelineEvent e, string rcontent)
    {
        var parts = new List<string>();
        switch (e.Source)
        {
            case Connections or Searches:
                parts.Add(e.Summary);
                break;
            case ShellBags:
                parts.Add($"tip element {F(e, "ShellItemType")} ({F(e, "ShellItemKind")})");
                if (F(e, "MruPosition") is { Length: > 0 } p && int.TryParse(p, out var pos)) parts.Add($"poziția {pos + 1} în lista cheii");
                if (F(e, "ResolutionNote") is { Length: > 0 } rn) parts.Add(rn);
                if (F(e, "ShellModifiedLocal") is { Length: > 0 } m) parts.Add($"ora proprie a folderului (modificat, ora locală fără fus, rezoluție 2 s): {m}; nu este ora accesului");
                break;
            case RecentDocs:
                parts.Add("RecentDocs păstrează numele, nu calea întreagă a fișierului");
                break;
            case OfficeMessages:
                if (e.Path.StartsWith('…')) parts.Add("în text numele nu este între ghilimele: începutul lui poate lipsi");
                parts.Add(e.Summary);
                break;
            case OfficeMru:
                parts.Add($"{F(e, "App")} {F(e, "OfficeVersion")}, {F(e, "MruKind")}");
                break;
            case OpenSaveMru:
            case LastVisitedMru:
                if (F(e, "ExeName") is { Length: > 0 } exe) parts.Add($"programul „{exe}”");
                if (e.Source == OpenSaveMru && F(e, "Extension") is { Length: > 0 } ext) parts.Add(ext == "*" ? "lista pentru toate extensiile" : $"lista extensiei {ext}");
                if (e.Source == LastVisitedMru) parts.Add("perechea program–folder din lista LastVisitedMRU (nu o alegere separată de fișier)");
                parts.Add(F(e, "MruListed") == "false" ? "neinclusă în ordinea listei (MRUListEx)"
                          : int.TryParse(F(e, "MruPosition"), out var mp) ? $"poziția {mp + 1} în listă" : "poziție necunoscută");
                if (F(e, "ResolutionNote") is { Length: > 0 } mrn) parts.Add(mrn);
                if (F(e, "DecodeNote") is { Length: > 0 } dn) parts.Add("avertismente la decodare: " + dn);
                parts.Add("alegerea în fereastră nu dovedește că fișierul a fost citit sau scris");
                break;
            case RecycleBin:
                var size = F(e, "OriginalSize");
                parts.Add(long.TryParse(size, out var n) && n >= 0 ? RoText.Count(n, "octet", "octeți") : "dimensiune necunoscută");
                parts.Add(RContentText(rcontent));
                break;
        }
        if (F(e, "ItemIssues") is { Length: > 0 } issues) parts.Add("avertismente la decodare: " + issues);
        return string.Join("; ", parts);
    }

    /// <summary>
    /// The lines of the user-activity part of a report (investigation PDF and control PDF, section 3b): counts, the strongest rows with their time and what it means,
    /// the limits. <paramref name="report"/> null = not evaluated by this report, said as such. Pure: the tests read it without parsing the PDF.
    /// </summary>
    public static List<(string Text, bool Head)> ReportLines(UserActivityReport? report, int maxItems = 15)
    {
        var l = new List<(string, bool)>();
        if (report is null)
        {
            l.Add(("Activitatea utilizatorului (ShellBags, RecentDocs, Office MRU, Deschide/Salvează, Coș de reciclare $I) nu a fost evaluată de acest raport: ea provine din investigația stației cu profilul „Complet” (pagina Investigație, fila „Activitatea utilizatorului”).", false));
            return l;
        }
        l.Add(("Activitatea utilizatorului — urme ale folosirii folderelor și fișierelor", true));
        l.Add((report.Summary, false));
        if (report.Total == 0) return l;
        var strong = report.Items.Where(i => i.IsRelevant).Take(maxItems).ToList();
        foreach (var i in strong)
            l.Add(($"  {i.SourceLabel} · {i.Path} · {i.TimeText} ({i.TimeMeaning}) · {i.Who} · {i.Relevance}" + (i.IsDeletion ? $" · {RContentText(i.RContent)}" : ""), false));
        var more = report.Items.Count(i => i.IsRelevant) - strong.Count;
        if (more > 0) l.Add(($"  … încă {more} urme relevante (în pagina Investigație, fila „Activitatea utilizatorului”).", false));
        l.Add(("Limită: aceste urme arată că Explorer a afișat un folder, că un document a fost deschis recent, că un fișier a fost ales într-o fereastră Deschide/Salvează sau că un element a fost șters; nu dovedesc citirea, copierea sau scoaterea unui fișier. Rezultatul este DE VERIFICAT, nu NECONFORM; severitatea o stabilește proprietarul procedurii.", false));
        return l;
    }
}
