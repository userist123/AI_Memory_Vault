using System.Text.RegularExpressions;
using LogAnalyzer.Dfir.Model;

namespace LogAnalyzer.Dfir.Privacy;

/// <summary>What kind of personal data a pseudonym stands for (master plan 6.15: the redaction policy chooses which kinds are masked).</summary>
public enum PiiCategory { Users, Hosts, Addresses, Emails, Sids, Serials }

/// <summary>One replacement: the original value and its pseudonym.</summary>
public sealed record PiiEntry(PiiCategory Category, string Original, string Pseudonym);

/// <summary>
/// F10: masks personal data in text meant for sharing (reports, timelines). User names, host names, IP addresses, e-mail addresses, SIDs and the user
/// segment of paths are replaced by consistent pseudonyms: the same value always becomes the same pseudonym within one masker, so a shared timeline
/// and a shared report masked by the same instance still correlate. The mapping stays with the operator (<see cref="Mapping"/>) and is never written
/// into the masked output. Well-known built-in accounts (SYSTEM, LOCAL SERVICE ...) are not personal data and stay as they are.
/// </summary>
public sealed partial class PiiMasker
{
    private static TimeSpan Rx => TimeSpan.FromMilliseconds(500);   // no field: the patterns of the other files of this class can be made before the fields of this one
    private static readonly HashSet<string> BuiltIn = new(StringComparer.OrdinalIgnoreCase)
    {
        "SYSTEM", "LOCAL SERVICE", "NETWORK SERVICE", "ANONYMOUS LOGON", "-", "Public", "Default", "Default User", "All Users", "DefaultAppPool",
        "NT AUTHORITY", "BUILTIN", "Window Manager", "Font Driver Host", "localhost", "LocalSystem", "LocalService", "NetworkService",
    };

    /// <summary>What a field says when nobody is known: never a name.</summary>
    private static readonly HashSet<string> Nobody = new(StringComparer.OrdinalIgnoreCase)
    {
        "necunoscut", "necunoscută", "necunoscuta", "(necunoscut)", "necunoscut (de confirmat)", "unknown", "(unknown)", "nespecificat", "nedeterminat", "niciunul", "nimeni", "n/a", "na", "null", "(null)", "none", "?",
        "investigator", "analist", "expert", "profil necunoscut", "utilizator necunoscut", "cont necunoscut",
        "DEMONSTRAȚIE – date sintetice",   // stands in place of every person in the demonstration case: its masked report must still say that nothing in it is real
    };
    private static bool IsNobody(string name) => IsBuiltIn(name) || Nobody.Contains(name.Trim());

    // one value in any spelling (capitals, diacritics) is one value; everything is put in them by Put
    private readonly Dictionary<string, string> _users = new(NameSpelling.Same);
    private readonly Dictionary<string, string> _hosts = new(NameSpelling.Same);
    private readonly Dictionary<string, string> _ips = new(NameSpelling.Same);
    private readonly Dictionary<string, string> _mails = new(NameSpelling.Same);
    private readonly Dictionary<string, string> _sids = new(NameSpelling.Same);
    private readonly Dictionary<string, string> _serials = new(NameSpelling.Same);
    private readonly Dictionary<string, string> _domains = new(NameSpelling.Same);
    private readonly Dictionary<string, string> _macs = new(NameSpelling.Same);

    // The edge of an identifier is a letter or a digit beside it: then it is a part of a longer word. A full stop, a comma, a bracket, a quote, „_” and „-” end it
    // (review R10b: „de la adresa 10.0.0.5.” and „CASE-PC01-20261222” were printed in clear).
    private const string Left = @"(?<![\p{L}\p{N}])", Right = @"(?![\p{L}\p{N}])";
    private const string V4 = @"(?:(?:25[0-5]|2[0-4]\d|1?\d?\d)\.){3}(?:25[0-5]|2[0-4]\d|1?\d?\d)";
    private static Regex Make(string pattern, RegexOptions more = RegexOptions.None) => new(pattern, RegexOptions.CultureInvariant | more, Rx);

    // IPv6 candidates (full, compressed, link-local with zone) are validated with IPAddress.TryParse; clock times and MAC addresses never parse as IPv6.
    private static readonly Regex Ipv6 = Make(@"(?<![\p{L}\p{N}:.%])(?:[0-9A-Fa-f]{0,4}:){2,7}[0-9A-Fa-f]{0,4}(?:%[0-9A-Za-z_]+)?(?![\p{L}\p{N}]|:[0-9A-Fa-f:]|\.\d)");
    // IPv6 with a dotted tail (::ffff:a.b.c.d, 64:ff9b::a.b.c.d): one address, so one pseudonym; the mapped form shares it with the plain IPv4.
    private static readonly Regex DottedIpv6 = Make(@"(?<![\p{L}\p{N}:.%])(?:[0-9A-Fa-f]{0,4}:){2,6}" + V4 + @"(?!\d|\.\d)");
    private static readonly Regex Ipv4 = Make(@"(?<!\d)(?<!\d\.)" + V4 + @"(?!\d|\.\d)");
    // MAC addresses: aa:bb:cc:dd:ee:ff, aa-bb-cc-dd-ee-ff and aabb.ccdd.eeff (the same address in any notation is one value); a longer run of pairs is something else.
    private static readonly Regex Mac = Make(Left + @"(?<!" + Left + @"[0-9A-Fa-f]{2}[:-])[0-9A-Fa-f]{2}(?<sep>[:-])(?:[0-9A-Fa-f]{2}\k<sep>){4}[0-9A-Fa-f]{2}(?![\p{L}\p{N}]|[:-][0-9A-Fa-f]{2}" + Right + ")");
    private static readonly Regex MacDotted = Make(@"(?<![\p{L}\p{N}])(?<![\p{L}\p{N}]\.)[0-9A-Fa-f]{4}\.[0-9A-Fa-f]{4}\.[0-9A-Fa-f]{4}(?![\p{L}\p{N}]|\.[\p{L}\p{N}])");
    private static readonly Regex Email = Make(@"(?<![\p{L}\p{N}._%+-])[\p{L}\p{N}._%+-]+@[\p{L}\p{N}.-]+\.\p{L}{2,}" + Right);
    private static readonly Regex Sid = Make(Left + @"S-1-(?:5-21(?:-\d+){3,4}|12-1(?:-\d+){4})(?!\d)", RegexOptions.IgnoreCase);
    // Instance ids of a device: the last segment is its serial (or a Windows-generated id unique to the port). Device interface paths use '#':
    // USBSTOR#Disk&Ven_X&Prod_Y&Rev_1.00#serial&0#{guid}, also after „_??_”.
    private const string Bus = @"(?:USBSTOR|USB|HID|SCSI|USBPRINT|BTHENUM|BTHLE)";
    private static readonly Regex InstanceSerial = Make(@"(?<pre>" + Left + Bus + @"\\{1,2}[^\\\s""'<>|]+\\{1,2})(?<s>[^\\\s""'<>|]+)", RegexOptions.IgnoreCase);
    private static readonly Regex InstanceSerialHash = Make(@"(?<pre>" + Left + Bus + @"#[^#\s""'<>|]+#)(?<s>[^#\s""'<>|]+)", RegexOptions.IgnoreCase);
    // 12-30 hex characters with both digits and letters, not part of a longer word, GUID or hash (hashes are 32+, and a shortened one stands after „SHA-256”).
    private static readonly Regex HexSerial = Make(@"(?<![\p{L}\p{N}-])(?<!(?:SHA-?(?:256|1)|MD5)[ :=]{1,2})(?=[0-9A-Fa-f]*[0-9])(?=[0-9A-Fa-f]*[A-Fa-f])[0-9A-Fa-f]{12,30}(?![\p{L}\p{N}-])", RegexOptions.IgnoreCase);
    // The name of a Jump List („5f7b5f1e01b83767.automaticDestinations-ms”) is the id of a program, the same on every computer.
    private static readonly Regex ProgramId = Make(@"(?<![\p{L}\p{N}-])[0-9a-f]{16}(?=\.(?:automatic|custom)Destinations-ms)|(?<=\b(?:Jump List (?:personalizată |automată )?|AppId=))[0-9a-f]{16}" + Right, RegexOptions.IgnoreCase);
    private readonly HashSet<string> _programIds = new(StringComparer.OrdinalIgnoreCase);
    // A quote cut by „…” can end inside a name; what is left of it still tells whose it is.
    private static readonly Regex CutWord = Make(@"[\p{L}\p{N}][\p{L}\p{N}._@:&%-]{2,}(?=…)");
    // A volume is told by its GUID (Volume{…}, MountPoints2\{…}) and by its serial, which Prefetch writes after the creation time: \VOLUME{time-serial}.
    private static readonly Regex VolumeGuid = Make(@"(?:Volume|MountPoints2\\{1,2}(?:CPC\\{1,2}Volume\\{1,2})?)\{(?<s>[0-9A-F]{8}-(?:[0-9A-F]{4}-){3}[0-9A-F]{12})\}", RegexOptions.IgnoreCase);
    private static readonly Regex PrefetchVolume = Make(@"(?<pre>VOLUME\{)[0-9A-F]{16}-(?<s>[0-9A-F]{8})(?=\})", RegexOptions.IgnoreCase);
    // The reports write the same identity without the braces: „volumul 01dc0000de400000-de409999”. The time in front of the serial belongs to that volume alone, so it is masked with it.
    private static readonly Regex VolumeIdentity = Make(@"(?<![\p{L}\p{N}-])[0-9A-F]{16}-(?<s>[0-9A-F]{8})(?![\p{L}\p{N}-])", RegexOptions.IgnoreCase);
    private static readonly Regex Fqdn = Make(@"(?<![\p{L}\p{N}])(?<![\p{L}\p{N}]\.)(?:[A-Za-z0-9](?:[A-Za-z0-9-]{0,61}[A-Za-z0-9])?\.)+[A-Za-z]{2,24}" + Right);
    private static readonly HashSet<string> PrivateSuffix = new(StringComparer.OrdinalIgnoreCase) { "local", "lan", "corp", "internal", "intranet", "home", "domain", "localdomain" };
    // C:\Users\nume, also with „/”, with doubled backslashes and inside a file:/// address. The name ends at the next separator; without one, see ProfileName.
    private static readonly Regex ProfilePath = Make(@"(?<pre>(?:[A-Za-z]:[\\/]{1,2}|\\{1,2})(?:Users|Documents and Settings)[\\/]{1,2})(?<u>[^\\/:*?""<>|\r\n]+)(?<more>[\\/])?", RegexOptions.IgnoreCase);
    // the camera and the microphone keep the path of a program as the name of a key: C:#Users#nume#AppData#…
    private static readonly Regex ProfileKey = Make(@"(?<pre>" + Left + @"[A-Za-z]:#(?:Users|Documents and Settings)#)(?<u>[^\\/:*?""<>|\r\n#]+)(?<more>#)?", RegexOptions.IgnoreCase);
    // \\server\share (never the doubled backslashes of an escaped path, „C:\\Windows\\x”), \\?\UNC\server\share, \Device\Mup\server\share, file://server/share
    private static readonly Regex Unc = Make(@"(?<pre>(?<![\p{L}\p{N}\\])(?<!" + Left + @"[A-Za-z]:)\\{2,4}(?:\?\\{1,2}UNC\\{1,2})?|\\Device\\(?:Mup|LanmanRedirector)\\(?:;[^\\\s]*\\)*|" + Left + @"file:/{2})(?<h>[A-Za-z0-9](?:[A-Za-z0-9._-]{0,126}[A-Za-z0-9])?)" + Right, RegexOptions.IgnoreCase);
    // http://portal/: a name without a dot in an address is a name of the internal network
    private static readonly Regex UrlHost = Make(@"(?<pre>" + Left + @"(?:https?|wss?|ftps?|sftp|ssh|smb|nfs|ldaps?|rdp)://(?:[^\s/@]{1,64}@)?)(?<h>[A-Za-z0-9](?:[A-Za-z0-9-]{0,61}[A-Za-z0-9])?)(?![\p{L}\p{N}-]|\.[\p{L}\p{N}]|@)", RegexOptions.IgnoreCase);
    // DOMAIN\account. Inside a longer path („Documents\popescu\cv.docx”) the folder before an account is not a domain. The account is read whole, never „ion” of „Proiect\ion.popescu\cv.docx”.
    private static readonly Regex DomainUser = Make(@"(?<![\p{L}\p{N}._\\/:-])(?<d>[\p{L}\p{N}](?:[\p{L}\p{N}.-]{0,62}[\p{L}\p{N}])?)\\{1,2}(?<u>(?>[\p{L}\p{N}_](?:[\p{L}\p{N}._-]{0,62}[\p{L}\p{N}_])?))(?![\p{L}\p{N}$\\])");

    /// <summary>Names of a domain that Windows itself uses, the same on every computer.</summary>
    private static readonly HashSet<string> WellKnownDomains = new(StringComparer.OrdinalIgnoreCase)
        { "NT AUTHORITY", "AUTHORITY", "BUILTIN", "NT SERVICE", "SERVICE", "NT VIRTUAL MACHINE", "IIS APPPOOL", "APPPOOL", "Window Manager", "Font Driver Host", "WORKGROUP", "MicrosoftAccount", "AzureAD", "APPLICATION PACKAGE AUTHORITY" };

    /// <summary>Folders and registry keys that stand where a server or a domain could: never learned as a name.</summary>
    private static readonly HashSet<string> FolderWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "Users", "Windows", "Temp", "ProgramData", "Program Files", "AppData", "Local", "Roaming", "LocalLow", "System32", "SysWOW64", "Device", "Registry", "Documents", "Desktop", "Downloads",
        "Pictures", "Videos", "Music", "OneDrive", "Backup", "Microsoft", "Software", "System", "Machine", "User", "DosDevices", "GLOBALROOT", "UNC", "Volume", "pipe", "tsclient", "HKLM", "HKCU", "HKU",
        "HKCR", "SAM", "Security", "NTUSER", "UsrClass", "www", "wsl", "Settings",
    };

    /// <summary>
    /// Words that name a function, not somebody: an account „admin” or a station „SERVER” is masked where it stands alone and is written the same way, not in „Windows
    /// Server”, „server de fișiere” or „AUDIT-LOG-CLEARED”. The words of the application's own rule names are here for the same reason.
    /// </summary>
    private static readonly HashSet<string> CommonWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "user", "users", "utilizator", "utilizatori", "admin", "admins", "administrator", "administratori", "test", "teste", "guest", "invitat", "operator", "root", "backup", "service", "serviciu", "server",
        "servere", "statie", "stație", "statia", "stația", "laptop", "desktop", "pc", "host", "windows", "office", "audit", "control", "system", "sistem", "local", "remote", "network", "retea", "rețea", "public", "demo", "lab",
        "client", "domain", "domeniu", "support", "suport", "security", "securitate", "secret", "secretariat", "registru", "birou", "laborator", "usb", "cont", "conturi", "sql", "web", "print", "printer",
        "imprimanta", "scan", "scanner", "cred", "media", "airgap", "persist", "task", "live", "exec", "file", "folder", "share", "log", "history", "detection", "tool", "policy", "firewall", "export", "import",
        "snapshot", "session", "install", "enabled", "defender", "app", "relay", "machine", "discovery", "portal", "program", "update", "updates", "process", "proces", "config", "account", "rdp", "ssh", "smb",
        "dns", "dhcp", "vpn", "wifi", "disk", "email", "serial", "serie", "mac", "sid", "the", "for", "and", "din", "pentru", "prin", "este", "sau", "sunt", "care", "document", "documente", "date", "nume",
    };

    /// <summary>The pseudonym given to each original value; kept by the operator, never part of the masked output.</summary>
    public IReadOnlyDictionary<string, string> Mapping =>
        // one value can sit in two maps (a UPN learned as an account and met as an e-mail): the first pseudonym wins, the mapping never throws
        _users.Concat(_hosts).Concat(_ips).Concat(_mails).Concat(_sids).Concat(_serials).Concat(_domains).Concat(_macs)
            .GroupBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().Value, StringComparer.OrdinalIgnoreCase);

    private static readonly string[] OrgWords = ["laborator", "laboratorul", "echipa", "serviciul", "biroul", "departamentul", "directia", "direcția", "unitatea", "compartimentul", "institutul", "centrul", "autoritatea", "sectia", "secția",
        "lab", "team", "group", "department", "office", "unit", "security", "securitate", "forensics", "digital", "cyber", "investigations", "investigatii", "investigații"];
    // „Popescu”, „Maria-Elena” and „POPESCU”, the way a surname is written in official papers
    private static readonly Regex NameToken = Make(@"^\p{Lu}(?:\p{Ll}+|\p{Lu}+)(?:-\p{Lu}(?:\p{Ll}+|\p{Lu}+))*$");
    // what a person is called by, not named by
    private static readonly HashSet<string> RoleWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "șef", "șeful", "sef", "seful", "director", "directorul", "directoarea", "comandant", "comandantul", "ofițer", "ofițerul", "ofiter", "ofiterul", "responsabil", "responsabilul", "domnul", "doamna", "dl", "dna",
        "inspector", "inspectorul", "expert", "consilier", "ministrul", "secretar", "secretarul", "structurii", "contul",
    };

    /// <summary>
    /// A signer label for a masked export. A label that reads as a person's display name (two to four words, none of them an organisation word) is replaced by one user pseudonym and each
    /// of its words is learned, so the name is masked everywhere else too; any other label (a laboratory, a team) is only passed through <see cref="Mask(string)"/>. Heuristic by design: the
    /// safe failure is masking an organisation label, never publishing a person's name.
    /// </summary>
    public string MaskSignerLabel(string label)
    {
        label = NameSpelling.Composed(label ?? "").Trim();
        if (label.Length == 0) return label;
        var tokens = label.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        bool person = tokens.Length is >= 2 and <= 4 && (tokens.All(t => NameToken.IsMatch(t) && !OrgWords.Contains(t, StringComparer.OrdinalIgnoreCase)) || tokens.All(IsNameWord));
        if (!person) return Mask(label);
        KnownPerson(label);
        return User(label);
    }

    /// <summary>
    /// A person from a register (the sentences name the person beside the account): the whole name and each of its name-like words are learned, so
    /// „Popescu Ion (contul ion)” is masked in every sentence. The register is not in the timeline, so the masker would not know these names otherwise.
    /// </summary>
    public PiiMasker KnownPerson(string person)
    {
        person = NameSpelling.Composed(person ?? "").Trim();
        if (person.Length < 2 || IsNobody(person)) return this;
        ReserveName(person);
        var words = NameWords(person).ToList();
        LearnParts(words, 3, User(person));
        LearnJoined(words, User(person));
        return this;
    }

    /// <summary>
    /// The words that name a person: the capitalised ones wherever they stand („cpt. Stanciu Horia”) and, before the first comma or bracket, the ones typed without a capital
    /// („popescu ion”, „popescu Ion”), unless a word there says that this is no name („personal tehnic”, „agent de pază”).
    /// </summary>
    private static IEnumerable<string> NameWords(string person)
    {
        var capitalised = person.Split([' ', '(', ')', ',', ';', '.'], StringSplitOptions.RemoveEmptyEntries).Where(w => NameToken.IsMatch(w));
        int end = person.IndexOfAny([',', ';', '(']);
        var typed = (end < 0 ? person : person[..end]).Split([' ', '.'], StringSplitOptions.RemoveEmptyEntries).Where(w => !Ranks.Contains(NameSpelling.Fold(w))).ToList();
        return (typed.Count <= 4 && typed.All(IsNameWord) ? capitalised.Concat(typed) : capitalised).SelectMany(w => w.Contains('-') ? w.Split('-').Where(x => x.Length >= 4).Prepend(w) : [w]);
    }

    /// <summary>A word that can be somebody's name: only letters, and not a word for a function, an organisation or an ordinary thing.</summary>
    private static bool IsNameWord(string w) =>
        w.Length >= 2 && char.IsLetter(w[0]) && w.All(c => char.IsLetter(c) || c is '-' or '\'' or '’') && NameSpelling.Fold(w) is var f
        && !CommonWords.Contains(f) && !RoleWords.Contains(f) && !OrgWords.Contains(f, StringComparer.OrdinalIgnoreCase) && !SentenceWords.Contains(f) && !AfterAccount.Contains(f) && !Ranks.Contains(f);

    /// <summary>The words of names that stand for one person only; a word shared by two persons („Popescu”) has a pseudonym of its own, so it never points to the wrong one.</summary>
    private readonly HashSet<string> _parts = new(NameSpelling.Same);

    private void LearnParts(IEnumerable<string> words, int shortest, string pseudonym)
    {
        foreach (var w in words.Where(w => w.Length >= shortest && IsNameWord(w)))
            if (!_users.TryGetValue(w, out var has)) { Put(_users, w, pseudonym); _parts.Add(w); }
            else if (has != pseudonym && _parts.Remove(w)) Put(_users, w, NewUser());
    }

    /// <summary>„ionpopescu”, „PopescuIon”: two parts of a name written as one word, in either order; an initial only stands first („ipopescu”, never „romani” from „i.roman”).</summary>
    private void LearnJoined(IEnumerable<string> words, string pseudonym)
    {
        var parts = words.Where(w => w.Length == 1 || IsNameWord(w) && !w.Contains('-')).Distinct(NameSpelling.Same).Take(4).ToList();   // „admin.local” does not make „LocalAdmin” his
        LearnParts(parts.SelectMany(a => parts.Where(b => b.Length > 1 && !NameSpelling.Same.Equals(a, b)).Select(b => a + b)), ShortestJoined, pseudonym);
    }

    private static readonly Regex PortSuffix = new(@"&[0-9]$", RegexOptions.CultureInvariant, Rx);
    private static readonly Regex VolumeSerialHex = new(@"^[0-9A-Fa-f]{8}$", RegexOptions.CultureInvariant, Rx);
    private const string Punctuation = ".,;:!?)]”“„»«’'…";

    /// <summary>A device or volume serial known to the case: masked wherever it is written, also inside a longer identifier ("…&amp;0", a Prefetch volume name).</summary>
    public PiiMasker KnownSerial(string serial)
    {
        ReserveName((serial ?? "").Trim());
        KnownByPlace(PortSuffix.Replace((serial ?? "").Trim(), ""));
        return LearnSerial(serial ?? "");
    }

    /// <summary>The serials learned with all their notations.</summary>
    private readonly HashSet<string> _learnedSerials = new(StringComparer.OrdinalIgnoreCase);

    private PiiMasker LearnSerial(string serial)
    {
        serial = PortSuffix.Replace(serial.Trim().TrimEnd(Punctuation.ToCharArray()), "");
        // too short, or all zeros, identifies nothing and would eat ordinary text
        if (serial.Length < 4 || !serial.Any(char.IsDigit) || serial.All(c => c is '0' or '-') || IsIssued(serial) || !_learnedSerials.Add(serial)) return this;
        // one value written with and without its dashes (1A2B-3C4D, 1A2B3C4D, VOLUME{…-1a2b3c4d}): one pseudonym
        var bare = new string(serial.Where(char.IsLetterOrDigit).ToArray());
        if (!_serials.TryGetValue(serial, out var p)) { if (_serials.TryGetValue(bare, out p)) Put(_serials, serial, p); else p = Pseudo(_serials, serial, "Serial"); }
        if (bare.Length >= 6 && bare.Any(char.IsDigit)) Alias(_serials, bare, p);
        if (VolumeSerialHex.IsMatch(bare)) Alias(_serials, bare[..4] + "-" + bare[4..], p);
        if (serial.Length >= 8 && serial.Any(char.IsLetter)) Alias(_serials, Rot13(serial), p);
        if (bare.Length is >= 8 and <= 10 && bare.All(char.IsAsciiDigit)) Alias(_serials, ByThrees.Replace(bare, " "), p);   // AnyDesk and TeamViewer show the number of a station as „512 884 301”
        return this;
    }

    /// <summary>Another way to write a value already known.</summary>
    private void Alias(Dictionary<string, string> map, string value, string pseudonym) { if (!map.ContainsKey(value)) Put(map, value, pseudonym); }

    internal static string Rot13(string s) => new(s.Select(c => c is >= 'a' and <= 'z' ? (char)('a' + (c - 'a' + 13) % 26) : c is >= 'A' and <= 'Z' ? (char)('A' + (c - 'A' + 13) % 26) : c).ToArray());

    /// <summary>
    /// Also the number by which AnyDesk and TeamViewer know the other end of a session („Remote Id”): with it the person at the other end is found, as with an address (tester P3-24).
    /// </summary>
    private static bool IsSerialField(string key) =>
        key.Contains("serial", StringComparison.OrdinalIgnoreCase) || key.Equals("Remote Id", StringComparison.OrdinalIgnoreCase);

    private void LearnSerialsIn(string text)
    {
        if (string.IsNullOrEmpty(text)) return;
        void From(Regex rx) { foreach (Match m in rx.Matches(text)) LearnSerial(m.Groups["s"].Value); }
        if (text.Contains('&') || text.Contains("USB", StringComparison.OrdinalIgnoreCase)) { if (text.Contains('\\')) From(InstanceSerial); if (text.Contains('#')) From(InstanceSerialHash); }
        if (text.Contains('{')) { From(PrefetchVolume); From(VolumeGuid); }
        if (text.Contains("volum", StringComparison.OrdinalIgnoreCase)) From(VolumeIdentity);
        if (text.Contains("seri", StringComparison.OrdinalIgnoreCase) || text.Contains("medi", StringComparison.OrdinalIgnoreCase) || text.Contains("suport", StringComparison.OrdinalIgnoreCase)) From(SpokenSerial);
        if (text.Contains("artener", StringComparison.Ordinal) || text.Contains("ID ", StringComparison.Ordinal) || text.Contains("distan", StringComparison.Ordinal)) From(SpokenPartner);
        if (NamesRemoteTool(text)) From(RemoteToolNumber);
    }

    // how the analysis names the other end of a remote session: „partener 512884301”, „, ID 512884301”, „la distanță 512884301”; the tools show the same number on the screen as „512 884 301”
    private const string PartnerNumber = @"(?<s>\d{1,3}(?:[ \u00A0]\d{3}){2,3}|\d{6,12})(?![\p{L}\p{N}]|[ \u00A0]\d{3}(?!\d))";
    private static readonly Regex SpokenPartner = Make(Left + @"(?:[Pp]artener(?:ul(?:ui)?)?|ID(?:-ul)?|la distan[țt][ăa])[ :]{1,2}" + PartnerNumber);

    /// <summary>The tools that know a station by a number.</summary>
    private static readonly System.Buffers.SearchValues<string> NumberedTools =
        System.Buffers.SearchValues.Create(["AnyDesk", "TeamViewer", "RustDesk", "UltraViewer", "Supremo", "Ammyy", "AeroAdmin"], StringComparison.OrdinalIgnoreCase);
    private static bool NamesRemoteTool(string text) => text.AsSpan().ContainsAny(NumberedTools);

    /// <summary>
    /// In a text that names such a tool any number that can be the one of a station is taken for one: typed in a command („AnyDesk.exe 512884301”), in an address or as the name of a file („peers\512884301.toml”).
    /// Not a day (20261111), a size, the number of a record or a line, a part of a SID or of a GUID, the end of a Prefetch name.
    /// </summary>
    private static readonly Regex RemoteToolNumber = Make(@"(?<![\p{L}\p{N}]|\d[-.]|" + Left + @"(?:(?:(?:Event)?RecordID|USN|line|row|offset|frame)\s?[=:#]\s?|USN\s))(?!(?:19|20)\d\d(?:0[1-9]|1[0-2])(?:0[1-9]|[12]\d|3[01])(?!\d))"
        + @"(?<s>\d{1,3}(?:[ \u00A0]\d{3}){2,3}|\d{8,10})(?![\p{L}\p{N}]|[ \u00A0]\d{3}(?!\d)|-\d|-[0-9A-Fa-f]{4}-|\.pf|\s?(?:de\s)?(?:octe|byte|[KMG]?B" + Right + "))", RegexOptions.IgnoreCase);

    private static readonly Regex ByThrees = Make(@"\B(?=(?:\d{3})+$)");

    // the number or the name of a partner that the log writes in a way the analysis does not know („format necunoscut: contabil@ad”), and the name AnyDesk lets a station take instead of its number
    private static readonly Regex UnknownPartner = Make(@"(?<pre>format necunoscut: )(?<s>[^,;()„”""\r\n]{2,200}?)(?=[,;()„”""\r\n]|\. |\.?\s*$)");
    private static readonly Regex PartnerAlias = Make(@"(?<![\p{L}\p{N}._%+-])[\p{L}\p{N}._%+-]+@[\p{L}\p{N}-]+(?![\p{L}\p{N}.@-])");

    // how the analysis itself names a device by its serial in a sentence
    private static readonly Regex SpokenSerial = new(@"\b(?:seria|serie de volum|mediului|mediul|suportului|suportul)\s+[„""(]?(?<s>[A-Za-z0-9_-]{6,}(?:&[0-9])?)", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, Rx);

    // how the analysis names a person of the media register or of the transfer register in a sentence
    private static readonly Regex SpokenPerson = Make(@"\batribuit (?<p>[^,;()]{2,80}), zona |utilizatorul atribuit \((?<p>[^()]{2,80})\)|registrul îl atribuie lui (?<p>[^()]{2,80})\)"
        + @"|\(\d{4}-\d{2}-\d{2}[^,()]{0,20}, (?<p>[^,()]{2,80}), [^()]{0,120}, aprobat de (?<p2>[^()]{2,80})\)");

    // a person in what the operator typed about the case: „resp. Stoica Dan”, „întocmit de cpt. Ionescu Ana”
    private static readonly Regex TypedPerson = Make(@"(?<!\p{L})(?i:resp|responsabil(?:ul|a|ă)?|[îi]ntocmit|semnat|aprobat|verificat|redactat|executant(?:ul)?|de[țt]in[ăa]tor(?:ul)?|titular(?:ul)?|domnul(?:ui)?|doamn(?:a|ei)|dl|dna|lui)(?!\p{L})[\s.:]*(?:de\s+)?"
        + @"(?:(?:\p{L}{1,4}\.|domnul|doamna)\s*){0,3}(?<p>\p{Lu}[\p{L}-]+(?:\s+\p{Lu}[\p{L}-]+){1,2})");

    private void LearnPeopleIn(string text)
    {
        if (string.IsNullOrEmpty(text) || !text.Contains("atribui", StringComparison.Ordinal) && !text.Contains("aprobat de", StringComparison.Ordinal)) return;
        foreach (Match m in SpokenPerson.Matches(text))
            foreach (var g in new[] { m.Groups["p"], m.Groups["p2"] }.Where(g => g.Success && g.Value != "nespecificat"))
                if (g.Value.Contains('\\') || !g.Value.Contains(' ') && !NameToken.IsMatch(g.Value)) KnownUser(g.Value); else KnownPerson(g.Value);
    }

    // the application makes the id of a case from the name of the station
    private static readonly Regex CaseIdOfStation = Make(@"^(?<pre>CASE-)(?<h>.+?)(?<post>-\d{8}-\d{6}.*)$|^(?<pre>LIVE-)(?<h>.+)(?<post>)$");
    private readonly List<(string Id, string Before, string Station, string After)> _caseIds = [];

    /// <summary>The id of a case made from the name of its station is masked as a whole, however short the name; the station is known from it.</summary>
    public PiiMasker KnownCase(string caseId)
    {
        caseId = (caseId ?? "").Trim();
        if (CaseIdOfStation.Match(caseId) is not { Success: true } m || _caseIds.Any(c => c.Id.Equals(caseId, StringComparison.OrdinalIgnoreCase))) return this;
        var h = m.Groups["h"].Value;
        KnownHost(h);
        StationOf(h);   // also a name of one letter
        _caseIds.Add((caseId, m.Groups["pre"].Value, h, m.Groups["post"].Value));
        return this;
    }

    // a system of the scope that is written as a station name, not as words („PC01”, „SRV-FILES”, never „toate stațiile din birou”)
    private static readonly Regex StationName = Make(@"^[A-Za-z0-9][A-Za-z0-9._-]{1,62}$");

    /// <summary>
    /// What a report prints and the timeline does not carry: the accounts, stations, persons and serials named by the findings, the evidence index and the case itself.
    /// </summary>
    public PiiMasker Learn(CaseInfo? info, IEnumerable<Finding> findings, IEnumerable<EvidenceItem> evidence)
    {
        findings = findings as IReadOnlyCollection<Finding> ?? [.. findings];
        evidence = evidence as IReadOnlyCollection<EvidenceItem> ?? [.. evidence];
        ReserveIn(info, findings, evidence);
        if (info is not null)
        {
            if (!string.IsNullOrWhiteSpace(info.Host)) { OwnStation(info.Host); KnownHost(info.Host); }
            if (!string.IsNullOrWhiteSpace(info.User)) KnownUser(info.User);
            KnownCase(info.CaseId);
            KnownAccountOrPerson(info.Investigator);
            foreach (var system in (info.Scope?.SystemsInScope ?? []).Select(x => x.Trim()))
                if (StationName.IsMatch(system) && !CommonWords.Contains(system) && (system.Any(char.IsDigit) || system.Contains('-') || system == system.ToUpperInvariant())) KnownHost(system);
            foreach (var typed in new[] { info.Name, info.Notes, info.Scope?.Purpose, info.Scope?.AuthorizingAct, info.Scope?.Marking, info.Scope?.Notes }.Where(t => !string.IsNullOrEmpty(t)))
                foreach (Match m in TypedPerson.Matches(typed!)) KnownPerson(m.Groups["p"].Value);
            // a provisional scope holds the words „necunoscut (de confirmat)”, not a person
            if (info.Scope is { Provisional: false } scope) KnownPerson(scope.Approver);
        }
        var texts = new List<string>();
        foreach (var f in findings)
        {
            foreach (var h in Names(f.Host)) KnownHost(h);
            foreach (var u in Names(f.User)) KnownUser(u);
            foreach (var t in TextsOf(f)) { LearnFrom(t); LearnPeopleIn(t); texts.Add(t); }
        }
        foreach (var e in evidence)
        {
            KnownHost(e.Host); KnownUser(e.User);
            foreach (var t in new[] { e.OriginalPath, e.OriginalName, e.StoredPath, e.Notes }) { LearnSerialsIn(t); texts.Add(t); }
        }
        // what these texts name by its form (an address, a profile folder, a server) has its pseudonym before the first line is printed
        foreach (var t in texts) Mask(t);
        return this;
    }

    /// <summary>No pseudonym of this case may be a word of the case: see <see cref="Reserve"/>.</summary>
    private void ReserveIn(CaseInfo? info, IEnumerable<Finding> findings, IEnumerable<EvidenceItem> evidence)
    {
        if (info is not null)
            foreach (var t in new[] { info.CaseId, info.Host, info.User, info.Investigator, info.Name, info.Notes, info.Scope?.Purpose, info.Scope?.AuthorizingAct, info.Scope?.Marking, info.Scope?.Notes, info.Scope?.Approver }
                .Concat(info.Scope?.SystemsInScope ?? [])) Reserve(t);
        foreach (var f in findings) { Reserve(f.Host); Reserve(f.User); foreach (var t in TextsOf(f)) Reserve(t); }
        foreach (var e in evidence) foreach (var t in new[] { e.Host, e.User, e.OriginalPath, e.OriginalName, e.StoredPath, e.Notes }) Reserve(t);
    }

    private void ReserveIn(TimelineEvent e)
    {
        foreach (var t in new[] { e.Host, e.User, e.Summary, e.Process, e.Path, e.RemoteIp, e.Dns, e.Task, e.Service, e.Locator, e.Notes }) Reserve(t);
        foreach (var t in e.Fields.Values) Reserve(t);
    }

    private static IEnumerable<string> Names(string list) => (list ?? "").Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static IEnumerable<string> TextsOf(Finding f) =>
        new[] { f.Title, f.Description, f.Plain, f.File, f.Process, f.Ip, f.Domain, f.ClassificationReason }
            .Concat(f.SupportingEvidence.SelectMany(e => new[] { e.Locator, e.Quote, e.Description }))
            .Concat(f.ContradictingEvidence).Concat(f.AlternativeExplanations).Concat(f.MissingEvidence).Concat(f.Limitations).Concat(f.RecommendedNextSteps)
            .Where(t => !string.IsNullOrEmpty(t));

    private void KnownAccountOrPerson(string name)
    {
        name = (name ?? "").Trim();
        if (name.Contains(' ') && !name.Contains('\\')) KnownPerson(name); else if (name.Length > 0) KnownUser(name);
    }

    /// <summary>
    /// The masker of a case: every masked output of the case (the report, the timeline, the preview) is made with one taught by this method, the same things in the same
    /// order, so a value has the same pseudonym in all of them, also when they are exported on different days. New findings or new evidence can move the numbers.
    /// </summary>
    /// <param name="people">Persons of the users register that the sentences name beside the accounts.</param>
    public static PiiMasker ForCase(CaseInfo info, IReadOnlyCollection<TimelineEvent> timeline, IEnumerable<Finding> findings, IEnumerable<EvidenceItem> evidence, IEnumerable<string>? people = null)
    {
        findings = findings as IReadOnlyCollection<Finding> ?? [.. findings];
        evidence = evidence as IReadOnlyCollection<EvidenceItem> ?? [.. evidence];
        people = people?.ToList() ?? [];
        var m = new PiiMasker();
        m.ReserveIn(info, findings, evidence);
        foreach (var p in people) m.Reserve(p);
        m.LearnTimeline(timeline, info.Host, info.User, info.CaseId);
        foreach (var p in people) m.KnownPerson(p);
        m.Learn(info, findings, evidence);
        foreach (var e in timeline) m.MaskRow(e);   // what a row alone names by its form (an address, a SID, a server) has its number now, whatever is printed first
        return m;
    }

    public static bool IsBuiltIn(string name) => BuiltIn.Contains(name.Trim());

    public string User(string name) => Pseudo(_users, name, "Utilizator");
    public string Host(string name) => Pseudo(_hosts, name, "Statie");

    /// <summary>Declares a user name that must be masked wherever it appears as a word (not only in known fields).</summary>
    public PiiMasker KnownUser(string name)
    {
        name = NameSpelling.Composed(name ?? "").Trim();
        if (name.IndexOf('\\') is > 0 and var at)
        {
            var domain = name[..at];
            if (WellKnownDomains.Contains(domain) && !domain.Equals("WORKGROUP", StringComparison.OrdinalIgnoreCase) && !domain.EndsWith("AD", StringComparison.Ordinal) && !domain.StartsWith("Microsoft", StringComparison.Ordinal))
                return this;   // NT SERVICE\…, Window Manager\DWM-1: an account Windows makes for itself
            KnownAccountDomain(domain);
            name = name[(name.LastIndexOf('\\') + 1)..];
        }
        if (name.Contains('@')) return this;   // a UPN is masked as an e-mail address (its own category), not learned as a bare account word
        if (name.StartsWith("S-1-", StringComparison.OrdinalIgnoreCase)) return this;   // a SID is masked as one
        if (name.EndsWith('$')) return KnownHost(name);   // the account of a computer is the computer
        if (name.Length < 2 || IsNobody(name)) return this;
        if (_users.ContainsKey(name) && !_parts.Contains(name)) { _known.Add(name, Kind.User); return this; }
        ReserveName(name);
        if (_parts.Remove(name)) Put(_users, name, NewUser());   // the surname of somebody else is an account of its own
        var p = User(name);
        // UserAssist writes paths in ROT13: the account is the same account there
        if (name.Length >= 5) Alias(_users, Rot13(name), p);
        // „ion.popescu”, „popescu_ion2” and „Ion Popescu” name a person: a file „CV_popescu.docx” is hers too
        var words = name.TrimEnd('0', '1', '2', '3', '4', '5', '6', '7', '8', '9').Split([' ', '.', '_', '-'], StringSplitOptions.RemoveEmptyEntries);
        if (words.Length is >= 2 and <= 4 && words.All(w => w.All(char.IsLetter)) && !ServiceWords.Contains(NameSpelling.Fold(words[0]))) { LearnParts(words, 4, p); LearnJoined(words, p); }
        return this;
    }

    private static bool IsAddress(string name) => (name.Contains('.') || name.Contains(':')) && System.Net.IPAddress.TryParse(name, out _);

    public PiiMasker KnownHost(string name)
    {
        name = NameSpelling.Composed(name ?? "").Trim().TrimStart('\\').TrimEnd('$', '.');
        if (name.Length == 0 || IsAddress(name)) return this;   // an address is masked as an address; its first number is not a name
        var label = name.Contains('.') ? name[..name.IndexOf('.')] : name;
        if (_hosts.ContainsKey(label)) { if (label.Length >= 2 && label.Any(char.IsLetter)) _known.Add(label, Kind.Station); } else ReserveName(label);
        if (label.Length < name.Length) KnownDomain(name[(label.Length + 1)..]);   // the DNS suffix of a known host is learned, so every name under it is masked
        if (label.Length >= 2 && label.Any(char.IsLetter) && !IsNobody(label)) StationOf(name);
        return this;
    }

    /// <summary>The DNS suffix of the station that the name without a suffix means; empty when it can mean more than one.</summary>
    private readonly Dictionary<string, string> _suffixOf = new(NameSpelling.Same);
    private string _ownStation = "";

    /// <summary>The station the case is about: its short name always means it.</summary>
    private void OwnStation(string host) => _ownStation = host.Trim().Split('.')[0];

    /// <summary>
    /// „srv01” and „srv01.a.unitate.ro” are one station; „srv01.b.alta.ro” beside them is another one, with a pseudonym of its own. The short name can then mean either of the two, so it gets one too,
    /// except the name of the station of the case.
    /// </summary>
    private string StationOf(string name)
    {
        int dot = name.IndexOf('.');
        if (dot <= 0 || dot == name.Length - 1) return Host(name);
        string label = name[..dot], suffix = name[(dot + 1)..];
        if (_suffixOf.TryAdd(label, suffix) || NameSpelling.Same.Equals(_suffixOf[label], suffix)) return Host(label);
        if (_suffixOf[label].Length > 0 && !NameSpelling.Same.Equals(label, _ownStation))
        {
            Put(_hosts, label + "." + _suffixOf[label], Host(label));
            Put(_hosts, label, Issue("Statie"));
            _suffixOf[label] = "";
        }
        return Host(name);
    }

    /// <summary>Declares an internal DNS domain (e.g. corp.example.com): the domain itself and every host name under it are masked.</summary>
    public PiiMasker KnownDomain(string domain)
    {
        domain = domain.Trim().Trim('.');
        if (_domains.ContainsKey(domain)) return this;
        Reserve(domain);
        if (domain.Contains('.') && Fqdn.IsMatch(domain) && !_domains.ContainsKey(domain)) Pseudo(_domains, domain, "Domeniu");
        // the parent organisation domain is masked too: a host learned as pc1.corp.example.com also covers mail.example.com
        if (Registrable(domain) is { } reg && !_domains.ContainsKey(reg) && Fqdn.IsMatch(reg)) Pseudo(_domains, reg, "Domeniu");
        return this;
    }

    /// <summary>The domain of an account, as the logs write it: „CONTOSO” or „contoso.local”. The short name of a DNS domain already known is the same domain.</summary>
    private void KnownAccountDomain(string name)
    {
        name = name.Trim().Trim('.');
        if (name.Contains('.')) { if (!IsAddress(name)) KnownDomain(name); return; }
        if (name.Length < 2 || !name.Any(char.IsLetter) || IsNobody(name) || WellKnownDomains.Contains(name) || _hosts.ContainsKey(name)) return;   // a local account: the domain is the station
        if (_shortDomains.Contains(name)) return;
        ReserveName(name);
        DomainOf(name);
        _shortDomains.Add(name);
        _known.Add(name, Kind.Domain);
    }

    private string DomainOf(string name)
    {
        if (IsIssued(name)) return name;
        if (_hosts.TryGetValue(name, out var station)) return station;
        if (_domains.TryGetValue(name, out var has)) return has;
        if (name.Contains('.')) { KnownDomain(name); return _domains.TryGetValue(name, out has) ? has : Pseudo(_domains, name, "Domeniu"); }
        if (_domains.Keys.FirstOrDefault(k => k.StartsWith(name + ".", StringComparison.OrdinalIgnoreCase)) is { } dns) Put(_domains, name, _domains[dns]);
        return Pseudo(_domains, name, "Domeniu");
    }

    /// <summary>Short domain names that a log field confirms: masked as words. Any other name before „\” is masked only there.</summary>
    private readonly HashSet<string> _shortDomains = new(NameSpelling.Same);

    private static readonly HashSet<string> SecondLevel = new(StringComparer.OrdinalIgnoreCase) { "co", "com", "org", "net", "gov", "edu", "ac", "or", "ne", "go" };

    /// <summary>The organisation's registrable domain: the last two labels, or three under a country second level (firma.co.uk). Null when there is none (a bare suffix such as co.uk).</summary>
    private static string? Registrable(string domain)
    {
        var l = domain.Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (l.Length < 2) return null;
        bool cc = l[^1].Length == 2 && SecondLevel.Contains(l[^2]);
        if (cc && l.Length < 3) return null;
        return string.Join('.', l.Skip(l.Length - (cc ? 3 : 2)));
    }

    /// <summary>A host from a field that names the other end of a connection (TargetServerName, ClientName): learned only when it is one of the case's own hosts, or has no domain at all. A public host is not the case's.</summary>
    private void KnownRemoteHost(string name)
    {
        name = name.Trim().TrimEnd('$');
        if (!name.Contains('.')) { KnownHost(name); return; }
        if (!IsAddress(name) && IsOwnHost(name)) KnownHost(name);
    }

    private bool IsOwnHost(string name)
    {
        var first = name.Contains('.') ? name[..name.IndexOf('.')] : name;
        return _hosts.ContainsKey(first) || OwnDomain(name, whole: false) is not null;
    }

    private static readonly string[] RemoteHostFields = ["TargetServerName", "ClientName"];
    private static readonly string[] DomainFields = ["TargetDomainName", "SubjectDomainName"];

    /// <summary>Collects user and host names from the known fields of a timeline so they are masked everywhere, also inside free text.</summary>
    public static PiiMasker FromTimeline(IEnumerable<TimelineEvent> events, string? caseHost = null, string? caseUser = null, string? caseId = null) =>
        new PiiMasker().LearnTimeline(events as IReadOnlyCollection<TimelineEvent> ?? [.. events], caseHost, caseUser, caseId);

    private PiiMasker LearnTimeline(IReadOnlyCollection<TimelineEvent> events, string? caseHost, string? caseUser, string? caseId)
    {
        var m = this;
        foreach (var t in new[] { caseHost, caseUser, caseId }) Reserve(t);
        foreach (var e in events) ReserveIn(e);   // before the first pseudonym is given
        if (!string.IsNullOrWhiteSpace(caseHost)) { m.OwnStation(caseHost); m.KnownHost(caseHost); }
        if (!string.IsNullOrWhiteSpace(caseUser)) m.KnownUser(caseUser);
        m.KnownCase(caseId ?? "");   // before the names of the rows: the station of the case is always the first one numbered
        foreach (var e in events)
        {
            if (e.User.Length > 0) m.KnownUser(e.User);
            if (e.Host.Length > 0) m.KnownHost(e.Host);
            m.LearnFields(FieldsOf(e));
            if (e.Fields.Count == 0) m.LearnNamesIn(e.Summary);
            m.LearnReached(e);
            m.LearnSerialsIn(e.Summary);
            m.LearnSerialsIn(e.Locator);
        }
        foreach (var e in events) m.LearnOtherEnds(FieldsOf(e));
        return m;
    }

    private void LearnFields(IReadOnlyDictionary<string, string> fields)
    {
        foreach (var k in UserFields) if (fields.TryGetValue(k, out var v) && v.Length > 0) KnownUser(v);
        foreach (var k in PartnerNameFields) if (fields.TryGetValue(k, out var v)) KnownAccountOrPerson(v);
        foreach (var k in HostFields.Except(RemoteHostFields)) if (fields.TryGetValue(k, out var v) && v.Length > 0) KnownHost(v);
        foreach (var (k, v) in fields)
        {
            if (IsSerialField(k)) KnownSerial(v);
            else if (k.Equals("Other Remote Ids", StringComparison.OrdinalIgnoreCase)) foreach (var id in Names(v)) KnownSerial(id);
            else LearnSerialsIn(v);
        }
    }

    /// <summary>After the stations of all rows are known: what a field says about the other end is told apart from them.</summary>
    private void LearnOtherEnds(IReadOnlyDictionary<string, string> fields)
    {
        foreach (var k in RemoteHostFields) if (fields.TryGetValue(k, out var v) && v.Length > 0) KnownRemoteHost(v);
        foreach (var k in DomainFields) if (fields.TryGetValue(k, out var v) && v.Length > 0) KnownAccountDomain(v);
    }

    /// <summary>
    /// The fields of a row. They are not kept with the case, so a row of a reopened case has none: then those that its summary still writes („… 4624: TargetUserName=popescu; WorkstationName=PC7”) are read from it.
    /// </summary>
    private static IReadOnlyDictionary<string, string> FieldsOf(TimelineEvent e) => e.Fields.Count > 0 ? e.Fields : FieldsIn(e.Summary);

    private static Dictionary<string, string> FieldsIn(string text)
    {
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (text.Contains('='))
            foreach (var part in text.Split([';', '\n']))
            {
                int at = part.IndexOf('=');
                if (at <= 0) continue;
                var key = part[..at];
                if (key.LastIndexOf(": ", StringComparison.Ordinal) is >= 0 and var colon) key = key[(colon + 2)..];
                var value = part[(at + 1)..].Trim().TrimEnd('…');
                if (value.Length > 0) fields.TryAdd(key.Trim(), value);
            }
        return fields;
    }

    /// <summary>What a text of the case names beside the name of a field („SubjectUserName=popescu; ClientName=TABLETA”), and the numbers and serials in it.</summary>
    public PiiMasker LearnFrom(string text)
    {
        if (string.IsNullOrEmpty(text)) return this;
        Reserve(text);
        LearnSerialsIn(text);
        var fields = FieldsIn(text);
        LearnFields(fields);
        LearnOtherEnds(fields);
        LearnNamesIn(text);
        return this;
    }

    // the name that TeamViewer shows for the other end, and the account of the station that a session used
    private static readonly string[] PartnerNameFields = ["Partner Name", "Remote Name", "Local Account"];

    /// <summary>
    /// The names and the serials that the sentences of the analysis give without the name of the field: „Shortcut către X; creat pe PC7”, „în profilul „popescu””, „Volumul {…} pe disc SN77 (MountedDevices)”,
    /// „USB Marca Stick (SN77): …”, „intrare (sesiune), la distanță 512884301, cont local popescu, metodă parolă”.
    /// </summary>
    private void LearnNamesIn(string text)
    {
        foreach (var m in SerialPlacesIn(text)) KnownSerial(m.Groups["s"].Value);
        if (!SpokenSigns.Any(sign => text.Contains(sign, StringComparison.Ordinal))) return;
        foreach (Match m in SpokenName.Matches(text))
            if (m.Groups["host"].Success) KnownHost(m.Groups["host"].Value);
            else if (m.Groups["serial"].Success) KnownSerial(m.Groups["serial"].Value);
            else KnownUser(m.Groups["account"].Value);
    }

    private static readonly string[] SpokenSigns = ["; creat pe ", "rofilul", " pe disc ", "USB ", "cod de produs ", ", cont local "];
    private static readonly Regex SpokenName = Make(@"; creat pe (?<host>[^\s;,]{1,64})|[Pp]rofilul(?:ui)? „(?<account>[^”]{1,128})”|Volumul \S{1,80} pe disc (?<serial>[^()]{4,200}?) \(MountedDevices\)|^USB [^()]{0,200}\((?<serial>[^()]{4,200})\): |cod de produs [0-9A-F]{4}, seria „(?<serial>[^”]{4,64})”"
        + @"|(?:intrare|ieșire) \(.{1,200}?\)(?:, la distanță [^,;]{1,160})?, cont local (?<account>[^,;]{1,128}?)(?=, |; |\. |[.;]?$)");
    public static readonly string[] UserFields = ["TargetUserName", "SubjectUserName", "User", "UserName", "Account", "AccountName", "SamAccountName", "MemberName"];
    public static readonly string[] HostFields = ["Computer", "WorkstationName", "Workstation", "Hostname", "HostName", "ComputerName", "TargetServerName", "ClientName", "MachineId"];

    /// <summary>Printed instead of a text the masker could not check in time: a masked output never carries a text that was not checked.</summary>
    public const string NotChecked = "[text omis: nu a putut fi verificat pentru mascare]";

    /// <summary>Masks every personal identifier in <paramref name="text"/>, except the categories in <see cref="Keep"/>. Idempotent: masking masked text changes nothing.</summary>
    public string Mask(string text)
    {
        try { return Restore(MaskAll(text)); }
        catch (RegexMatchTimeoutException) { return NotChecked; }
    }

    /// <param name="depth">How many times the text was decoded before it came here: 0 = as it stands in the case.</param>
    private string MaskAll(string text, int depth = 0)
    {
        if (string.IsNullOrWhiteSpace(text)) return text;
        if (WholeNames(text) is { } names) return names;
        var s = NameSpelling.Composed(SecretMask.Apply(text));   // the password in a command leaves in no output, masked or not
        s = HideTyped(s);
        Reserve(s, takeBack: false);
        // letters written by their number: read first, and printed so only when somebody is named there
        if (depth < DeepestCode && NameSpelling.Composed(WithLetters(s)) is var read && read != s && MaskAll(read, depth + 1) is var named && named != read) return named;
        if (s.Length >= 16) s = MaskCodes(s, depth);
        foreach (var c in _caseIds) s = s.Replace(c.Id, c.Before + StationOf(c.Station) + c.After, StringComparison.OrdinalIgnoreCase);
        if (s.Contains('…')) s = CutWord.Replace(s, m => MaskCut(m.Value));
        // most texts hold few of the signs an identifier needs: a pattern whose sign is missing is not run
        if (s.Contains('@')) s = Email.Replace(s, m => Pseudo(_mails, m.Value, "email", "@mascat.invalid"));
        if (s.Contains('@') && NamesRemoteTool(s)) s = PartnerAlias.Replace(s, m => Pseudo(_mails, m.Value, "email", "@mascat.invalid"));
        if (s.Contains("format necunoscut: ", StringComparison.Ordinal)) s = UnknownPartner.Replace(s, m => m.Groups["pre"].Value + Pseudo(_serials, m.Groups["s"].Value, "Serial"));
        if (s.Contains("S-1-", StringComparison.OrdinalIgnoreCase)) s = Sid.Replace(s, m => Pseudo(_sids, m.Value, "SID"));
        LearnSerialsIn(s);
        // the whole identity of a volume is one pseudonym; where the policy leaves the serials readable, only the serial is taken and put back, so the time in front of it is not lost
        if (!Keep.Contains(PiiCategory.Serials))
        {
            if (s.Contains('{')) s = PrefetchVolume.Replace(s, m => _serials.TryGetValue(m.Groups["s"].Value, out var v) ? m.Groups["pre"].Value + v : m.Value);
            if (s.Contains("volum", StringComparison.OrdinalIgnoreCase)) s = VolumeIdentity.Replace(s, m => _serials.TryGetValue(m.Groups["s"].Value, out var v) ? v : m.Value);
        }
        s = MaskKnownSerials(MaskSerialPlaces(s));
        if (s.Contains(':') || s.Contains('-')) s = Mac.Replace(s, m => Pseudo(_macs, MacKey(m.Value), "MAC"));
        if (s.Contains('.')) s = MacDotted.Replace(s, m => Pseudo(_macs, MacKey(m.Value), "MAC"));
        if (s.Contains(':'))
        {
            if (s.Contains('.')) s = DottedIpv6.Replace(s, m => MaskIpv6(m.Value));
            s = Ipv6.Replace(s, m => MaskIpv6(m.Value));
        }
        if (s.Contains('.'))
        {
            s = Ipv4.Replace(s, m => IsNobodysAddress(m.Value) ? m.Value : Pseudo(_ips, m.Value, "IP"));
            s = Fqdn.Replace(s, m => MaskFqdn(m.Value));
        }
        if (depth < DeepestCode && s.Contains('%')) s = MaskEncoded(s, depth);   // after the addresses: in „fe80::1%12” the number is the zone
        if (s.Contains("sers", StringComparison.OrdinalIgnoreCase) || s.Contains("Documents and", StringComparison.OrdinalIgnoreCase)) s = MaskProfiles(s);
        if (s.Contains('\\') || s.Contains("file:", StringComparison.OrdinalIgnoreCase)) s = Unc.Replace(s, m => MaskServer(m));
        if (s.Contains("://", StringComparison.Ordinal)) s = UrlHost.Replace(s, m => MaskServer(m));
        if (s.Contains('#')) s = InstanceSerialHash.Replace(s, MaskInstanceSerial);
        if (s.Contains('\\')) s = InstanceSerial.Replace(s, MaskInstanceSerial);
        if (s.Contains("Destinations-ms", StringComparison.OrdinalIgnoreCase) || s.Contains("Jump List", StringComparison.OrdinalIgnoreCase) || s.Contains("AppId=", StringComparison.OrdinalIgnoreCase))
            foreach (Match m in ProgramId.Matches(s)) _programIds.Add(m.Value);
        if (s.Length >= 12 && s.AsSpan().ContainsAnyInRange('0', '9')) s = HexSerial.Replace(s, m => _macs.TryGetValue(m.Value, out var mac) ? mac : _programIds.Contains(m.Value) ? m.Value : Pseudo(_serials, m.Value, "Serial"));
        if (s.Contains('\\')) s = MaskDomainUsers(s);
        return MaskNames(s);
    }

    /// <summary>A text that is nothing but names („ab”, „ion, SYSTEM”), as in a cell of a table: masked whatever their length. Null = the text is something else.</summary>
    private string? WholeNames(string text)
    {
        if (text.Length > 200) return null;
        var t = text.Trim();
        if (WholeName(t) is { } name) return name;
        if (!t.Contains(',') && !t.Contains(';')) return null;
        var parts = Names(t).Select(x => (Text: x, Name: WholeName(x))).ToList();
        if (parts.Count < 2 || !parts.Any(x => x.Name is not null && _users.ContainsKey(x.Text)) || !parts.All(x => x.Name is not null || IsBuiltIn(x.Text) || IsIssued(x.Text))) return null;
        return string.Join(", ", parts.Select(x => x.Name ?? x.Text));
    }

    private string? WholeName(string t)
    {
        bool user = _users.TryGetValue(t, out var account), station = _hosts.TryGetValue(t, out var host);
        if (!user && !station || !_known.IsNameAsWritten(t)) return null;
        return station && (!user || _known.IsStationAsWritten(t)) ? host : account;
    }

    /// <summary>The beginning of a name, an address or a serial of the case, left where a quote was cut („contul popes…”, „CV_popes…”): it gets the pseudonym of the whole one.</summary>
    private string MaskCut(string word)
    {
        for (int i = 0; i + 3 <= word.Length; i++)
        {
            if (!char.IsLetterOrDigit(word[i]) || i > 0 && char.IsLetterOrDigit(word[i - 1])) continue;
            var left = word[i..];
            if (CommonWords.Contains(left) || SentenceWords.Contains(NameSpelling.Fold(left)) || IsIssued(left)) return word;
            if (left.Length < 6 && left.All(char.IsDigit)) continue;   // „primele 100…” is a count
            var mac = left.All(c => Uri.IsHexDigit(c) || c is ':' or '-' or '.') ? MacKey(left) : "";
            string? whole = null;
            foreach (var (_, map) in Maps())
            {
                if (map.ContainsKey(left)) return word;   // not cut: the name is whole
                whole ??= Beginning(map, left) ?? (mac.Length >= 5 && ReferenceEquals(map, _macs) ? Beginning(map, mac) : null);
            }
            if (whole is not null) return word[..i] + whole;
        }
        return word;
    }

    /// <summary>Loopback, „no address”, a subnet mask and a multicast group are the same on every network: they identify nobody.</summary>
    private static bool IsNobodysAddress(string v4)
    {
        int first = int.Parse(v4[..v4.IndexOf('.')], System.Globalization.CultureInfo.InvariantCulture);
        return first is 127 or 255 or >= 224 and <= 239 || v4 == "0.0.0.0";
    }

    private string MaskServer(Match m)
    {
        var h = m.Groups["h"].Value;
        if (IsIssued(h) || IsBuiltIn(h) || FolderWords.Contains(h) || IsAddress(h)) return m.Value;
        return m.Groups["pre"].Value + StationOf(h);
    }

    private string MaskProfiles(string s)
    {
        var text = ProfilePath.Replace(s, m => MaskProfile(m, wholeText: m.Index == 0 && m.Length == s.Length));
        return text.Contains(":#") ? ProfileKey.Replace(text, m => MaskProfile(m, wholeText: false)) : text;
    }

    private string MaskProfile(Match m, bool wholeText)
    {
        var u = m.Groups["u"].Value;
        var name = m.Groups["more"].Success && u[^1] != ' ' ? u : ProfileName(u, wholeText);   // no folder ends with a blank: „C:\Users\ion și \\SRV\x” are two paths
        if (name.Length == 0 || IsBuiltIn(name) || IsIssued(name) || name[0] is '<' or '$' or '{' || name[0] == '%' && Variable.IsMatch(name)) return m.Value;
        // an address of the browser writes the blank of „Ion Popescu” as %20
        return m.Groups["pre"].Value + User(name.Contains('%') ? Uri.UnescapeDataString(name) : name) + u[name.Length..] + m.Groups["more"].Value;
    }

    /// <summary>
    /// The account at the end of a path that has nothing after the profile folder („Folderul C:\Users\ion.popescu a fost șters.”): the known account the text begins with,
    /// else the first word with the capitalised words that follow it („Ion Popescu”). The rest of the sentence stays.
    /// </summary>
    private string ProfileName(string rest, bool wholeText)
    {
        if (AccountAtStart(rest) is { } known) return known;
        int end = rest.IndexOfAny([' ', '\t', ',', ';', ')', '(', ']', '}', '”', '“', '„', '»', '\'', '…']);
        if (end < 0) end = rest.Length;
        else if (wholeText && rest.Split(' ').Length <= 3 && rest.All(c => char.IsLetterOrDigit(c) || c is ' ' or '.' or '_' or '-')) end = rest.Length;   // the whole text is a path: „C:\Users\ion popescu”
        else
            while (end > 0 && end < rest.Length && rest[end] == ' ' && char.IsLetterOrDigit(rest[end - 1]))   // „C:\Users\ion.popescu. Apoi …”: the name ends with the sentence
            {
                int next = rest.IndexOfAny([' ', ',', ';', ')', '.', '”'], end + 1);
                if (next < 0) next = rest.Length;
                if (!NameToken.IsMatch(rest[(end + 1)..next])) break;
                end = next;
            }
        return rest[..end].TrimEnd('.', '!', '-');
    }

    private string MaskDomainUsers(string s) => DomainUser.Replace(s, m => MaskDomainUser(m, s));

    private string MaskDomainUser(Match m, string s)
    {
        var d = m.Groups["d"].Value; var u = m.Groups["u"].Value;
        if (d.Length == 1 || IsBuiltIn(d) || WellKnownDomains.Contains(d) || IsBuiltIn(u)) return m.Value;   // "C:\..." is a drive, not a domain
        bool account = _users.ContainsKey(u) || IsIssued(u);
        if (FolderWords.Contains(d) || EndsAFolder(s, m.Index, d)) return account ? m.Value[..^u.Length] + User(u) : m.Value;   // a folder, not a domain
        if (!account && !_hosts.ContainsKey(d) && !_shortDomains.Contains(d) && !_domains.ContainsKey(d)) return m.Value;   // only names that a known field confirms as an account
        return DomainOf(d) + m.Value[d.Length..^u.Length] + User(u);
    }

    /// <summary>
    /// „Proiect” of „D:\Date Proiect\popescu”: the last word of a folder that has a blank in its name. In a sentence after a path („C:\x.exe a fost pornit de CONTOSO\popescu”) the word is a
    /// domain; when in doubt it is taken for one, because a folder with a wrong name tells the reader less than the name of the institution.
    /// </summary>
    private bool EndsAFolder(string s, int at, string word)
    {
        if (at < 2 || s[at - 1] != ' ' || _shortDomains.Contains(word) || _domains.ContainsKey(word) || _hosts.ContainsKey(word)) return false;
        int from = at;
        while (from > 0 && at - from < 300 && s[from - 1] is not (':' or '*' or '?' or '"' or '<' or '>' or '|' or ',' or ';' or '„' or '”' or '“' or '«' or '»' or '\t' or '\r' or '\n')) from--;
        var path = s.AsSpan(from, at - from);
        int root = path.IndexOfAny('\\', '/');
        if (root < 0) return false;
        // „MINISTER\ionescu și CONTOSO\popescu” has no path; „C:\…”, „\\server\…”, „%USERPROFILE%\…” and „HKLM\…” begin one
        var before = path[..root].ToString();
        if (before.Length > 0 && before[^1] is not (' ' or '%' or '(') && !FolderWords.Contains(before[(before.LastIndexOf(' ') + 1)..])) return false;
        var rest = path[root..].ToString();
        bool server = rest.StartsWith(@"\\", StringComparison.Ordinal) && !(from > 0 && s[from - 1] == ':' && before.Length == 0);
        if (server && rest.IndexOf('\\', 2) is var end && (end < 0 || rest.IndexOf(' ') < end)) return false;   // no server has a blank in its name: the path ended there
        var words = rest.Split([' ', '\\', '/'], StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0 || char.IsLower(words[^1][0]) && word.Length > 1 && word == word.ToUpperInvariant() && word.Any(char.IsLetter)) return false;   // „… cu CONTOSO\popescu”
        return !words.Any(w => SignsOfSentence.Contains(NameSpelling.Fold(w)) || w.LastIndexOf('.') is > 0 and var dot && FileEndings.Contains(w[(dot + 1)..]));
    }

    private static readonly HashSet<string> SignsOfSentence = Words("a au s-a s-au nu este era erau fost contul contului cont utilizatorul utilizatorului catre user by was account");

    private string MaskInstanceSerial(Match m)
    {
        var id = m.Groups["s"].Value;
        if (IsIssued(id)) return m.Value;
        var core = id.TrimEnd(Punctuation.ToCharArray());
        if (core.Length == 0) return m.Value;
        var port = PortSuffix.Match(core).Value;
        var serial = core[..^port.Length];
        return m.Groups["pre"].Value + (serial.Length == 0 ? "" : _serials.TryGetValue(serial, out var p) ? p : Pseudo(_serials, serial, "Serial")) + port + id[core.Length..];
    }

    /// <summary>The serials by their first four characters, the longest first: the time a text takes does not grow with the number of devices.</summary>
    private readonly Dictionary<ulong, List<string>> _serialsByStart = [];

    private static ulong FourAt(string s, int at) =>
        (ulong)char.ToLowerInvariant(s[at]) << 48 | (ulong)char.ToLowerInvariant(s[at + 1]) << 32 | (ulong)char.ToLowerInvariant(s[at + 2]) << 16 | char.ToLowerInvariant(s[at + 3]);

    private void IndexSerial(string serial)
    {
        if (serial.Length < 4 || !serial.Any(char.IsDigit) || serial.All(c => c is '0' or '-')) return;   // identifies nothing and would eat ordinary text
        if (!_serialsByStart.TryGetValue(FourAt(serial, 0), out var like)) _serialsByStart[FourAt(serial, 0)] = like = [];
        int place = like.FindIndex(x => x.Length < serial.Length);
        like.Insert(place < 0 ? like.Count : place, serial);
    }

    private string MaskKnownSerials(string s)
    {
        if (_serialsByStart.Count == 0) return s;
        System.Text.StringBuilder? made = null;
        int copied = 0;
        for (int i = 0; i + 4 <= s.Length; i++)
        {
            if (!_serialsByStart.TryGetValue(FourAt(s, i), out var like)) continue;
            foreach (var serial in like)
            {
                int end = i + serial.Length;
                if (end > s.Length || !s.AsSpan(i, serial.Length).Equals(serial, StringComparison.OrdinalIgnoreCase)) continue;
                // a long one is masked wherever it is written, a short one only as a word
                if (serial.Length < 8 && !(serial.Length >= 6 && serial.Any(char.IsLetter)) && (i > 0 && IsWordChar(s[i - 1]) || end < s.Length && IsWordChar(s[end]))) continue;
                if (!InHash(s, i, serial.Length)) { (made ??= new()).Append(s, copied, i - copied).Append(_serials[serial]); copied = end; }
                i = end - 1;
                break;
            }
        }
        return made is null ? s : made.Append(s, copied, s.Length - copied).ToString();
    }

    /// <summary>
    /// True when the match is a part of a run of 32 or more hex digits: a hash is printed whole, a chance match inside it is not a serial. A number of a few digits (the partner of a remote
    /// session) is a chance match already in a run of 16: in the identity of a volume it would leave the rest of it readable, and nothing could put it back whole.
    /// </summary>
    private static bool InHash(string s, int at, int length)
    {
        int a = at, b = at + length;
        while (a > 0 && Uri.IsHexDigit(s[a - 1])) a--;
        while (b < s.Length && Uri.IsHexDigit(s[b])) b++;
        return b - a > length && b - a >= (length < 12 && !s.AsSpan(at, length).ContainsAnyExceptInRange('0', '9') ? 16 : 32);
    }

    private static string MacKey(string mac) => new string(mac.Where(Uri.IsHexDigit).ToArray()).ToUpperInvariant();

    private string MaskIpv6(string candidate)
    {
        // „de la fe80::1: refuzat”: the colon after the address belongs to the sentence
        if (candidate.EndsWith(':') && !candidate.EndsWith("::", StringComparison.Ordinal)) return MaskIpv6(candidate[..^1]) + ":";
        var zoneAt = candidate.IndexOf('%');
        var addr = zoneAt >= 0 ? candidate[..zoneAt] : candidate;
        if (!System.Net.IPAddress.TryParse(addr, out var ip) || ip.AddressFamily != System.Net.Sockets.AddressFamily.InterNetworkV6) return candidate;
        if (System.Net.IPAddress.IsLoopback(ip) || ip.Equals(System.Net.IPAddress.IPv6Any)) return candidate;
        if (addr.Split(':', StringSplitOptions.RemoveEmptyEntries).Length < 2) return candidate;   // "::Add" is a scope operator, not an address
        if (ip.IsIPv4MappedToIPv6)
        {
            var v4 = ip.MapToIPv4().ToString();
            return IsNobodysAddress(v4) ? candidate : Pseudo(_ips, v4, "IP");   // one address, one pseudonym, shared with the plain IPv4
        }
        // the same address in full or compressed notation (and with any zone) is one value
        return Pseudo(_ips, ip.ToString(), "IP");
    }

    private string MaskFqdn(string name)
    {
        var labels = name.Split('.');
        var first = labels[0];
        if (IsIssued(first) || IsBuiltIn(first)) return name;
        if (OwnDomain(name, whole: true) is { } own) return own.Length == name.Length ? _domains[own] : StationOf(name);
        // „jurnal_srv7.dep.unitate.ro-20261222.log”: the name of the station ends at the sign
        for (int dash = name.IndexOf('-', first.Length); dash > 0; dash = name.IndexOf('-', dash + 1))
            if (OwnDomain(name[..dash], whole: true) is not null) return MaskFqdn(name[..dash]) + name[dash..];
        if (_hosts.ContainsKey(first) && (labels.Length >= 3 || labels.Length == 2 && PrivateSuffix.Contains(labels[1])))
            // „PC01.evtx.zip” is a file; a known host name with any DNS suffix is that host (host.corp.tld, host.local), or another one with the same first label
            return FileEndings.Contains(labels[^1]) ? Host(first) + string.Concat(labels.Skip(1).Where(l => FileEndings.Contains(l) || l.All(char.IsAsciiDigit)).Select(l => "." + l)) : StationOf(name);
        // srv01.unitate.local, not known from any field: a name that ends so exists only inside a network. System.AppDomain.Domain is code: its last word is capitalised.
        if (labels.Length >= 3 && PrivateSuffix.Contains(labels[^1]) && (labels[^1] == labels[^1].ToLowerInvariant() || name == name.ToUpperInvariant())) { KnownHost(name); return StationOf(name); }
        return name;
    }

    private static readonly HashSet<string> FileEndings = new(StringComparer.OrdinalIgnoreCase)
    {
        "evtx", "evt", "log", "txt", "csv", "json", "xml", "zip", "rar", "gz", "tar", "cab", "doc", "docx", "xls", "xlsx", "ppt", "pptx", "pdf", "rtf", "jpg", "jpeg", "png", "bmp", "gif", "tif", "dat", "db", "sqlite", "bak",
        "tmp", "old", "exe", "dll", "bat", "cmd", "vbs", "lnk", "pf", "reg", "hve", "mem", "raw", "dmp", "vhd", "vhdx", "vmdk", "iso", "img", "eml", "msg", "pst", "ost", "htm", "html", "ini", "cfg", "conf", "sig", "pem", "cer", "crt", "pfx", "msi",
    };

    /// <summary>The longest domain of the case that this DNS name is under (or is, with <paramref name="whole"/>); null = none.</summary>
    private string? OwnDomain(string name, bool whole)
    {
        for (int from = whole ? 0 : name.IndexOf('.') + 1; ; )
        {
            var domain = name[from..];
            int dot = domain.IndexOf('.');
            if (dot < 0 || from == 0 && !whole) return null;
            if (_domains.ContainsKey(domain)) return domain;
            from += dot + 1;
        }
    }

    /// <summary>Masks every text field of a timeline row (summary, user, host, process path, IP, DNS, fields) into a new row; the categories in <see cref="Keep"/> stay readable.</summary>
    public TimelineEvent Mask(TimelineEvent e)
    {
        var m = MaskRow(e);
        if (Keep.Count == 0) return m;
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (k, v) in m.Fields) fields[k] = Restore(v);
        return new TimelineEvent
        {
            Time = m.Time, Source = m.Source, EvidenceId = m.EvidenceId, EventId = m.EventId, Provider = m.Provider, Host = Restore(m.Host), User = Restore(m.User),
            Process = Restore(m.Process), Pid = m.Pid, Ppid = m.Ppid, Path = Restore(m.Path), RemoteIp = Restore(m.RemoteIp), RemotePort = m.RemotePort,
            Dns = Restore(m.Dns), Task = Restore(m.Task), Service = Restore(m.Service), Hash = m.Hash, Summary = Restore(m.Summary), TimeSemantics = m.TimeSemantics,
            TemporalType = m.TemporalType, Classification = m.Classification, Confidence = m.Confidence, Locator = Restore(m.Locator), Fields = fields,
            Notes = Restore(m.Notes), SourceSha256 = m.SourceSha256, ParserId = m.ParserId, ParserVersion = m.ParserVersion, SemanticType = m.SemanticType,
            TimeZoneBasis = m.TimeZoneBasis, TimeUncertainty = m.TimeUncertainty,
        };
    }

    private string MaskField(string text)
    {
        try { return MaskAll(text); }
        catch (RegexMatchTimeoutException) { return NotChecked; }
    }

    private TimelineEvent MaskRow(TimelineEvent e)
    {
        foreach (var h in HostFields.Except(RemoteHostFields).Select(k => e.Fields.TryGetValue(k, out var hv) ? hv : "").Append(e.Host))
            if (h.Contains('.') && !IsAddress(h) && !IsBuiltIn(h)) KnownDomain(h[(h.IndexOf('.') + 1)..]);
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (k, v) in e.Fields)
            fields[k] = UserFields.Contains(k, StringComparer.OrdinalIgnoreCase) ? MaskAccount(v)
                      : RemoteHostFields.Contains(k, StringComparer.OrdinalIgnoreCase) && v.Contains('.') && !IsAddress(v) && !IsOwnHost(v) ? MaskField(v)   // a public host stays readable
                      : HostFields.Contains(k, StringComparer.OrdinalIgnoreCase) ? MaskStation(v)
                      : IsSerialField(k) && v.Trim().Length > 0 && !IsIssued(v.Trim()) ? MaskSerial(v)
                      : IsProgramId(k, v) ? v
                      : TypedFields.Contains(k) && v.Length > 0 ? TypedHidden
                      : MaskField(v);
        return new TimelineEvent
        {
            Time = e.Time, Source = e.Source, EvidenceId = e.EvidenceId, EventId = e.EventId, Provider = e.Provider,
            Host = MaskStation(e.Host), User = MaskAccount(e.User),
            Process = MaskField(e.Process), Pid = e.Pid, Ppid = e.Ppid, Path = MaskField(e.Path), RemoteIp = MaskField(e.RemoteIp), RemotePort = e.RemotePort,
            Dns = MaskField(e.Dns), Task = MaskField(e.Task), Service = MaskField(e.Service), Hash = e.Hash, Summary = MaskField(e.Summary), TimeSemantics = e.TimeSemantics,
            TemporalType = e.TemporalType, Classification = e.Classification, Confidence = e.Confidence, Locator = MaskField(e.Locator), Fields = fields,
            Notes = MaskField(e.Notes), SourceSha256 = e.SourceSha256, ParserId = e.ParserId, ParserVersion = e.ParserVersion, SemanticType = e.SemanticType,
            TimeZoneBasis = e.TimeZoneBasis, TimeUncertainty = e.TimeUncertainty,
        };
    }

    /// <summary>The field „AppId” of a Jump List row; the one of another source is a path and is masked like any other text.</summary>
    private bool IsProgramId(string key, string value) =>
        key.Equals("AppId", StringComparison.OrdinalIgnoreCase) && value.Length == 16 && value.All(char.IsAsciiHexDigit) && (_programIds.Add(value) || true);

    /// <summary>The value of an account field: a UPN is masked as an e-mail (so the e-mail policy governs it), the account of a computer as the computer.</summary>
    private string MaskAccount(string v)
    {
        if (v.Length == 0 || IsNobody(v)) return v;
        if (v.EndsWith('$')) KnownUser(v);
        return v.Contains('@') || v.Contains('\\') || v.EndsWith('$') || v.StartsWith("S-1-", StringComparison.OrdinalIgnoreCase) || v.Contains(',') || v.Contains(';') ? MaskField(v) : User(v);
    }

    private string MaskStation(string v)
    {
        if (v.Length == 0 || IsNobody(v) || IsIssued(v.Trim())) return v;
        if (IsAddress(v)) return MaskField(v);
        KnownHost(v);
        var name = v.Trim().TrimStart('\\').TrimEnd('$', '.');
        return name.Length == 0 ? v : StationOf(name);
    }

    private string MaskSerial(string v)
    {
        var core = PortSuffix.Replace(v.Trim(), "");
        KnownSerial(core);
        return (_serials.TryGetValue(core, out var p) ? p : Pseudo(_serials, core, "Serial")) + v.Trim()[core.Length..];
    }

    // ---- master plan 6.15: redaction policy (which categories are masked) and the record of what was replaced ----

    /// <summary>Categories left readable in the output (policy „ce se mască”); empty = everything is masked.</summary>
    public HashSet<PiiCategory> Keep { get; } = [];

    private IEnumerable<(PiiCategory Category, Dictionary<string, string> Map)> Maps() =>
    [
        (PiiCategory.Users, _users), (PiiCategory.Hosts, _hosts), (PiiCategory.Hosts, _domains), (PiiCategory.Addresses, _ips), (PiiCategory.Addresses, _macs),
        (PiiCategory.Emails, _mails), (PiiCategory.Sids, _sids), (PiiCategory.Serials, _serials),
    ];

    /// <summary>Every replacement so far: category, original value, pseudonym. The originals stay with the operator; they are never part of masked output.</summary>
    public IReadOnlyList<PiiEntry> Entries => Maps().SelectMany(m => m.Map.Select(kv => new PiiEntry(m.Category, kv.Key, kv.Value))).ToList();

    /// <summary>How many distinct pseudonyms of each category the output carries (a kept category carries none).</summary>
    public IReadOnlyDictionary<PiiCategory, int> Counts =>
        Enum.GetValues<PiiCategory>().ToDictionary(c => c, c => Keep.Contains(c) ? 0 : Maps().Where(m => m.Category == c).Sum(m => m.Map.Values.Distinct().Count()));

    private Regex? _restoreRx;
    private Dictionary<string, string>? _restoreMap;
    private int _restoreVersion = -1;

    /// <summary>Puts back the original of every pseudonym of a kept category. The masker works on everything first, so text that mixes categories stays consistent.</summary>
    private string Restore(string s)
    {
        if (Keep.Count == 0 || string.IsNullOrEmpty(s)) return s;
        int version = _changes * 64 + Keep.Aggregate(0, (a, c) => a | 1 << (int)c);
        if (version != _restoreVersion)
        {
            _restoreMap = new(StringComparer.Ordinal);
            foreach (var (_, map) in Maps().Where(m => Keep.Contains(m.Category)))
                foreach (var kv in map) _restoreMap.TryAdd(kv.Value, kv.Key);   // the first original given a pseudonym is the one restored
            _restoreRx = _restoreMap.Count == 0 ? null
                : new Regex(Left + "(?:" + string.Join("|", _restoreMap.Keys.OrderByDescending(k => k.Length).Select(Regex.Escape)) + @")(?![\p{N}])", RegexOptions.CultureInvariant, Rx);
            _restoreVersion = version;
        }
        if (_restoreRx is null) return s;
        // a restored original can carry a value of a category that stays masked (the domain in C:\Users\ion.CONTOSO): such names are masked again
        var hostsStayMasked = !Keep.Contains(PiiCategory.Hosts);
        return _restoreRx.Replace(s, m => !_restoreMap!.TryGetValue(m.Value, out var o) ? m.Value : hostsStayMasked ? RemaskHosts(o) : o);
    }

    private Regex? _hostRx;
    private int _hostRxChanges = -1;

    private string RemaskHosts(string original)
    {
        if (_hostRxChanges != _changes)
        {
            var names = _hosts.Keys.Where(n => n.Length >= 3).OrderByDescending(n => n.Length).Select(Regex.Escape).ToList();
            _hostRx = names.Count == 0 ? null : new Regex(@"(?<![\p{L}\p{N}_-])(?:" + string.Join("|", names) + @")(?![\p{L}\p{N}_-])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, Rx);
            _hostRxChanges = _changes;
        }
        if (_hostRx is null) return original;
        return _hostRx.Replace(original, m => _hosts.TryGetValue(m.Value, out var h) ? h : m.Value);
    }
}
