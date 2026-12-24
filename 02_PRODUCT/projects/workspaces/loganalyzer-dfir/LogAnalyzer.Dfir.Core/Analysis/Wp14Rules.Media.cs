using LogAnalyzer.Dfir.Devices;
using LogAnalyzer.Dfir.FileSystem;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Registers;
using static LogAnalyzer.Dfir.Analysis.Wp11Rules;

namespace LogAnalyzer.Dfir.Analysis;

public enum ObservedMediaStatus { Authorized, Registered, Unregistered, Unauthorized, Unknown }

public static partial class Wp14Rules
{
    /// <summary>One removable storage device as the sources saw it: every row that names it, merged by normalised serial.</summary>
    internal sealed class Observed(string key)
    {
        public string Key { get; } = key;
        public string Serial { get; set; } = "";
        public string VidPid { get; set; } = "";
        public string Label { get; set; } = "";
        public string Letter { get; set; } = "";
        public List<TimelineEvent> Events { get; } = [];
        /// <summary>The last installation of its driver, when the medium has a better trace (<see cref="SetReinstallsApart"/>): in no count and in no interval.</summary>
        public List<TimelineEvent> Reinstalls { get; } = [];
        public List<string> Channels { get; } = [];
        public HashSet<string> Users { get; } = new(StringComparer.OrdinalIgnoreCase);
        /// <summary>Volume serials of the file systems on this medium, read from the boot records logged in Partition/Diagnostic 1006 (the serial LNK files carry).</summary>
        public HashSet<string> VolumeSerials { get; } = new(StringComparer.OrdinalIgnoreCase);
        /// <summary>The mounts of its NTFS volumes (Ntfs/Operational), oldest first, at most <see cref="MaxStays"/>; <see cref="StayCount"/> says how many the log has.</summary>
        public List<VolumeStay> Stays { get; } = [];
        public int StayCount { get; set; }
        /// <summary>For a medium first known from that log: its bus, and how many others were left out.</summary>
        public int? VolumeLogBus { get; set; }
        public int VolumeMediaLeftOut { get; set; }
        /// <summary>Records of the storage drivers with the same serial, by event id: they prove presence, not a connection.</summary>
        public Dictionary<string, StorageWitness> Witnesses { get; } = [];
        /// <summary>The first and the last record of its mounts, when some of them are not in <see cref="Stays"/>.</summary>
        public List<TimelineEvent> StayEdges { get; } = [];
        /// <summary>Who had which letter on the computer that has this medium.</summary>
        public LetterLog Letters { get; set; } = new([], _ => null);
        /// <summary>Every record with an hour that shows the medium on the computer, not only those that count as observations of it: the mounts that are no connection and the storage drivers too.</summary>
        public IEnumerable<TimelineEvent> Present => Events.Concat(Stays.SelectMany(s => s.Rows)).Concat(StayEdges).Concat(Witnesses.Values.SelectMany(w => new[] { w.First, w.Last })).Where(e => T(e) is not null).Distinct();
        public List<DateTimeOffset> Times => Events.Select(T).Where(t => t is not null).Select(t => t!.Value).ToList();
    }

    private static string LetterOf(string s)
    {
        s = s.Trim();
        return s.Length >= 1 && char.IsAsciiLetter(s[0]) && (s.Length == 1 || s[1] == ':') ? char.ToUpperInvariant(s[0]).ToString() : "";
    }

    private static Observed AddObs(Dictionary<string, Observed> map, TimelineEvent e, string rawSerial, string vidPid, string label, string letter, string channel, string user = "")
    {
        var serial = MediaRegister.NormalizeSerial(rawSerial);
        var key = serial.Length > 0 ? serial : "nosn|" + label.Trim().ToLowerInvariant();
        if (!map.TryGetValue(key, out var o)) map[key] = o = new Observed(key) { Serial = serial };
        if (o.Label.Length == 0) o.Label = label.Trim();
        if (o.VidPid.Length == 0 && vidPid.Length > 0) o.VidPid = vidPid;
        if (letter.Length > 0) o.Letter = letter;
        o.Events.Add(e);
        if (!o.Channels.Contains(channel)) o.Channels.Add(channel);
        if (user.Length > 0) o.Users.Add(user);
        return o;
    }

    /// <summary>
    /// Removable storage seen by: the SYSTEM hive (USBSTOR), Partition/Diagnostic 1006 (bus type USB/SD/MMC only), Security 6416, Kernel-PnP 400/410,
    /// DriverFrameworks-UserMode 2003/2100/2102 and setupapi.dev.log (USBSTOR instance ids). Internal disks and other device classes are not media.
    /// </summary>
    internal static List<Observed> ObservedUsb(IReadOnlyList<TimelineEvent> events)
    {
        var map = new Dictionary<string, Observed>(StringComparer.OrdinalIgnoreCase);
        List<TimelineEvent>? volumes = null, witnesses = null;
        foreach (var e in events)
        {
            if (e.Source == "USB")
                AddObs(map, e, F(e, "Serial"), F(e, "VidPid"), F(e, "FriendlyName"), LetterOf(F(e, "DriveLetter")), DeviceMigration.IsLastPresent(e) ? DeviceMigration.Channel : "USBSTOR (SYSTEM)");
            else if (e.Source == SetupApiLogParser.SourceName)
            {
                // the file writes the clock of the station: without its zone the hour is not one to compare with those of the other sources
                if (UsbstorSerial(Instance(e)) is { Length: > 0 } installed && !e.Time.ConversionMethod.Contains("(UTC (fusul", StringComparison.Ordinal))
                    AddObs(map, e, installed, "", "", "", "setupapi.dev.log");
            }
            else if (Ev(e, "Microsoft-Windows-Partition/Diagnostic", 1006))
            {
                var bus = F(e, "BusType").Trim();
                if (bus is "7" or "12" or "13" && F(e, "Capacity") is not ("0" or ""))
                {
                    var o = AddObs(map, e, F(e, "SerialNumber"), "", $"{F(e, "Manufacturer")} {F(e, "Model")}".Trim(), "", "Partition/Diagnostic 1006");
                    foreach (var v in VolumeBootRecord.FromEvent(n => F(e, n))) o.VolumeSerials.Add(v.Serial);
                }
            }
            else if (NtfsVolumeLog.Is(e)) (volumes ??= []).Add(e);
            else if (IsStorageWitness(e)) (witnesses ??= []).Add(e);
            else if (Ev(e, "Security", 6416))
            {
                var id = F(e, "DeviceId");
                var serial = UsbstorSerial(id);
                if (serial.Length == 0) continue;
                var name = F(e, "SubjectUserName");
                var user = name.Length > 0 && !PlainPhrases.IsOwnMachineOrWindows(name, e.Host) ? Account(name, F(e, "SubjectDomainName")) : "";
                AddObs(map, e, serial, "", F(e, "DeviceDescription"), "", "Security 6416", user);
            }
            else if (InChannel(e, "Kernel-PnP", 400, 410) || InChannel(e, "DriverFrameworks-UserMode", 2003, 2100, 2102))
            {
                var inst = Instance(e);
                var serial = UsbstorSerial(inst.Length > 0 ? inst : AllText(e));
                if (serial.Length == 0) continue;
                AddObs(map, e, serial, "", "", "", (e.Source.Contains("Kernel-PnP", StringComparison.OrdinalIgnoreCase) ? "Kernel-PnP " : "DriverFrameworks-UserMode ") + e.EventId);
            }
        }
        var letters = volumes is not null ? AddVolumes(map, volumes) : new LetterLog([], _ => null);
        if (witnesses is not null) AddWitnesses(map, witnesses);
        foreach (var o in map.Values)
        {
            SetReinstallsApart(o);
            o.Letters = letters;
        }
        var media = map.Values.ToList();
        letters.Media = media;
        return media;
    }

    /// <summary>The outcome of comparing one observed medium with the register.</summary>
    /// <param name="Differs">For a registered medium: something was compared and differs. False: the reasons only say what could not be checked.</param>
    internal sealed record Verdict(ObservedMediaStatus Status, List<string> Reasons, MediaRow? Row, bool Differs = false);

    private static Verdict Compare(Ctx c, Observed o)
    {
        var reg = c.Input.Media;
        if (!MediaWording.RegisterInUse(reg)) return new(ObservedMediaStatus.Unknown, [o.Serial.Length == 0
            ? "stick-ul nu are serie, deci nu poate fi identificat în evidența suporturilor ținută de unitate"
            : $"{MediaWording.UnknownRecord}: comparați seria {o.Serial} cu această evidență"], null);
        if (reg is null || !reg.IsDefined) return new(ObservedMediaStatus.Unknown, ["registrul de evidență a suporturilor nu este definit: nu există un registru cu rânduri, deci observația nu poate fi comparată (un registru gol nu dovedește autorizarea)"], null);
        if (o.Serial.Length == 0) return new(ObservedMediaStatus.Unknown, ["fără serie: suportul nu poate fi regăsit în registru"], null);
        var rows = reg.Rows.Where(r => MediaRegister.NormalizeSerial(r.Serial) == o.Serial).ToList();
        if (rows.Count == 0) return new(ObservedMediaStatus.Unregistered, [$"seria {o.Serial} nu este în registrul de evidență a suporturilor ({LogAnalyzer.Dfir.Language.RoText.Count(reg.Rows.Count, "rând", "rânduri")})"], null);
        var row = rows.FirstOrDefault(r => r.StatusValue == MediaStatus.Active) ?? rows[0];
        // everything that shows the medium on the computer, not only its connections. A failed request (507) says that the disk was there or had just been taken out: around midnight either day is possible
        var present = o.Present.ToList();
        static DateTimeOffset Earliest(TimelineEvent e) => e.EventId == "507" ? T(e)!.Value - OneArrival : T(e)!.Value;
        var times = present.Where(e => Day(Earliest(e)) == Day(T(e)!.Value)).Select(e => T(e)!.Value).ToList();

        // UNAUTHORIZED: withdrawn / destroyed, or an observation outside the validity period.
        var bad = new List<string>();
        if (row.StatusValue == MediaStatus.Withdrawn) bad.Add($"suportul {row.RegistrationNumber} este retras în registru (registrul nu are data retragerii: observația poate fi anterioară retragerii)");
        if (row.StatusValue == MediaStatus.Destroyed) bad.Add($"suportul {row.RegistrationNumber} este distrus în registru (registrul nu are data distrugerii: observația poate fi anterioară)");
        // the days of the register are days of the case's clock, not of UTC
        var early = present.Where(e => row.From is { } f && Day(T(e)!.Value) < f).Select(e => T(e)!.Value).ToList();
        var late = present.Where(e => row.To is { } to && Day(Earliest(e)) > to).Select(e => T(e)!.Value).ToList();
        var period = $"{(row.ValidFrom.Length > 0 ? row.ValidFrom : "…")} – {(row.ValidTo.Length > 0 ? row.ValidTo : "…")}";
        if (early.Count > 0) bad.Add($"observație în afara perioadei de valabilitate {period}, înainte de începutul ei ({Time(early.Min())})");
        if (late.Count > 0) bad.Add($"observație în afara perioadei de valabilitate {period}, după încheierea ei ({Time(late.Min())})");
        if (bad.Count > 0) return new(ObservedMediaStatus.Unauthorized, bad, row);

        // REGISTERED: registered and active, but the time / user / zone / VID-PID / clearance cannot be matched.
        var why = new List<string>();
        bool differs = false;
        if (times.Count == 0 && (row.From is not null || row.To is not null)) why.Add("ora observării este necunoscută, deci valabilitatea nu poate fi confirmată");
        if (row.VidPid.Length > 0 && o.VidPid.Length > 0 && RegisterRules.NormalizeVidPid(row.VidPid) is { } rv && RegisterRules.NormalizeVidPid(o.VidPid) is { } ov && rv != ov)
        {
            why.Add($"VID/PID observat ({o.VidPid}) diferă de cel din registru ({row.VidPid})");
            differs = true;
        }
        if (row.AssignedUser.Length > 0)
        {
            if (o.Users.Count == 0) why.Add($"utilizatorul care a folosit suportul nu a putut fi stabilit din sursele colectate (registrul îl atribuie lui {row.AssignedUser})");
            else if (!o.Users.Any(u => RegisterRules.SameAccount(row.AssignedUser, u)))
            {
                why.Add($"utilizatorul observat ({string.Join(", ", o.Users)}) diferă de utilizatorul atribuit ({row.AssignedUser})");
                differs = true;
            }
        }
        if (row.Zone.Length > 0)
        {
            if (c.Input.SystemZone.Length == 0) why.Add($"zona sistemului nu este declarată, deci zona suportului ({row.Zone}) nu poate fi confirmată");
            else if (!c.Input.SystemZone.Equals(row.Zone, StringComparison.OrdinalIgnoreCase))
            {
                why.Add($"zona sistemului ({c.Input.SystemZone}) diferă de zona suportului ({row.Zone})");
                differs = true;
            }
        }
        if (row.Level is { } need)
        {
            // Decision 24: a clearance that cannot be checked is never treated as confirmed.
            if (c.Input.Users is not { IsDefined: true } users)
                why.Add($"abilitarea pentru nivelul suportului ({need.Name}) nu poate fi verificată: registrul de utilizatori nu este definit");
            else if (o.Users.Count == 0)
                why.Add($"abilitarea pentru nivelul suportului ({need.Name}) nu poate fi verificată: utilizatorul care a folosit suportul nu a putut fi stabilit");
            else
            {
                bool Holds(string u) => users.ForAccount(u).Any(r => r.Level is { } held && SecrecyLevels.AtLeast(held, need) && ClearanceValidAt(r, times));
                // without the time of the observation the dates of a clearance cannot be compared: that is not a clearance that does not cover it
                bool undated = times.Count == 0 && !o.Users.Any(Holds) && o.Users.Any(u => users.ForAccount(u).Any(r => r.Level is { } held && SecrecyLevels.AtLeast(held, need)));
                if (undated)
                    why.Add($"valabilitatea abilitării utilizatorului ({string.Join(", ", o.Users)}) nu se poate compara: ora observării este necunoscută");
                else if (!o.Users.Any(Holds))
                {
                    why.Add($"abilitarea utilizatorului ({string.Join(", ", o.Users)}) nu acoperă nivelul suportului ({need.Name}) în registrul de utilizatori, la momentul observat");
                    differs = true;
                }
            }
        }
        return new(why.Count > 0 ? ObservedMediaStatus.Registered : ObservedMediaStatus.Authorized, why, row, differs);
    }

    private static DateOnly Day(DateTimeOffset t) => DateOnly.FromDateTime(LogAnalyzer.Dfir.Language.CaseClock.Local(t).DateTime);

    private static bool ClearanceValidAt(UserRow r, List<DateTimeOffset> times)
    {
        DateOnly? from = RegisterRules.TryDate(r.ClearanceValidFrom, out var f0) ? f0 : null, to = RegisterRules.TryDate(r.ClearanceValidTo, out var t0) ? t0 : null;
        if (from is null && to is null) return true;
        if (times.Count == 0) return false;
        return times.All(t => { var d = Day(t); return (from is null || d >= from) && (to is null || d <= to); });
    }

    // ---- file activity on the volume of a medium ----

    internal sealed record Activity(TimelineEvent Event, bool Write, string What);

    internal static bool Write4663(TimelineEvent e)
    {
        var mask = F(e, "AccessMask").Trim();
        if (mask.StartsWith("0x", StringComparison.OrdinalIgnoreCase) && int.TryParse(mask[2..], System.Globalization.NumberStyles.HexNumber, null, out var m) && (m & 0x6) != 0) return true;
        var list = F(e, "AccessList", "Accesses");
        return list.Contains("%%4417") || list.Contains("%%4418") || list.Contains("WriteData", StringComparison.OrdinalIgnoreCase) || list.Contains("AppendData", StringComparison.OrdinalIgnoreCase) || list.Contains("AddFile", StringComparison.OrdinalIgnoreCase);
    }

    internal static readonly string[] UsnWrite = ["FILE_CREATE", "DATA_EXTEND", "DATA_OVERWRITE", "DATA_TRUNCATION", "RENAME_NEW_NAME"];

    private static List<Activity> ActivityOn(Ctx c, string letter) => ActivityOn(c.Events, letter);

    /// <summary>The traces on the volume of a drive letter (LNK / JumpList, Security 4663, USN), each marked as a write or not. Shared with the WP14b sequence rules.</summary>
    internal static List<Activity> ActivityOn(IReadOnlyList<TimelineEvent> events, string letter)
    {
        var prefix = letter + ":\\";
        var res = new List<Activity>();
        foreach (var e in events)
        {
            if (e.Source is "LNK" or "JumpList")
            {
                var path = e.Path.Length > 0 ? e.Path : F(e, "LnkTarget");
                var dt = F(e, "DriveType");
                if (path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && (dt.Length == 0 || dt.Equals("REMOVABLE", StringComparison.OrdinalIgnoreCase)))
                    res.Add(new(e, false, $"{e.Source} către {path}"));
            }
            else if (Ev(e, "Security", 4663) && F(e, "ObjectName").StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                res.Add(new(e, Write4663(e), $"4663 {F(e, "ObjectName")} ({(Write4663(e) ? "acces de scriere" : "acces fără scriere")})"));
            else if (e.Source == "USN" && (e.Path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
            {
                var reason = F(e, "Reason");
                bool w = UsnWrite.Any(x => reason.Contains(x, StringComparison.OrdinalIgnoreCase));
                res.Add(new(e, w, $"USN {e.Path} ({reason})"));
            }
        }
        return res;
    }

    // ---- the plain sentence (owner 2026-11-06: „X a băgat un stick și a copiat de acolo acolo documentul …”, no codes) ----

    /// <summary>„SanDisk Cruzer Blade USB Device” → „SanDisk Cruzer Blade”.</summary>
    internal static string PlainName(string label) => System.Text.RegularExpressions.Regex.Replace(label, @"\s+(?:USB\s+)?Device$", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase).Trim();

    /// <param name="openAccounts">Real accounts open when the stick was connected, when the traces do not say who connected it: the sentence then is a clause of its own, never „cineva”.</param>
    private static string MediaStory(Observed m, ObservedMediaStatus status, List<Activity> activity, IReadOnlyList<TimelineEvent> events, IReadOnlyList<string>? openAccounts = null,
        bool unattributed = false, string elsewhere = "", bool registerInUse = true, bool differs = true)
    {
        var name = PlainName(Kind(m));
        var (count, detail) = Moments(m);
        // one connection is „a fost conectat”; more are counted, so the sentence's interval is never read as one long connection
        var n = Connections(m).Count(x => !InstallsApart(m).Contains(x.ConnectUtc));
        var times = n > 1 ? $" de {LogAnalyzer.Dfir.Language.RoText.Times(n)}" : "";
        var head = openAccounts is { Count: > 0 }
            // neutral: the accounts come from a profile that mounted it or from the sessions open then; neither proves who connected it (round-2 review)
            ? $"Stick-ul {PlainPhrases.Q(name)} a fost conectat{times}; probele îl leagă de {(openAccounts.Count == 1 ? "contul " : "conturile ")}{PlainPhrases.List(openAccounts.Select(PlainPhrases.Q).ToList(), 5, ("cont", "conturi"))}, fără să arate sigur cine l-a conectat"
            : $"a conectat stick-ul {PlainPhrases.Q(name)}";
        var s = head + (m.Letter.Length > 0 ? $" (apărut în calculator ca unitatea {m.Letter}:)" : "") + (n > 1 ? $"; {detail}" : OneClosedConnection(m, count) ?? $"; {count}: {detail}");
        s += status switch
        {
            ObservedMediaStatus.Unregistered => "; acest stick NU este trecut în registrul de medii",
            ObservedMediaStatus.Unauthorized => "; acest stick NU are voie să fie folosit (în registru este retras sau distrus, ori a fost folosit în afara perioadei de valabilitate)",
            ObservedMediaStatus.Registered when differs => "; stick-ul este în registru, dar persoana, zona, abilitarea sau tipul de dispozitiv nu se potrivesc cu el",
            ObservedMediaStatus.Registered => "; stick-ul este în registru, dar nu s-a putut verifica dacă această folosire era permisă",
            ObservedMediaStatus.Authorized => "; stick-ul este în registru și are voie să fie folosit",
            _ when registerInUse => $"; nu se poate verifica în registrul de medii ({(m.Serial.Length == 0 ? "stick-ul nu are serie" : "registrul de medii nu este completat")})",
            _ => m.Serial.Length == 0 ? "; stick-ul nu are serie, deci nu poate fi identificat în evidența suporturilor a unității"
                : $"; {MediaWording.UnknownRecord}: comparați seria {m.Serial} cu această evidență",
        };
        if (m.Letter.Length == 0) return s + "; " + LetterUnknownPlain(m);
        var (files, traces) = FileStories(m.Letter, activity, events, impersonal: openAccounts is { Count: > 0 }, place: "de pe el");
        // „apoi” only when every trace is after the first connection; with unattributed traces on the letter, their absence cannot be claimed
        var after = ConnectionTimes(m) is [var first, ..] && activity.All(a => UsedAt(a.Event) is { } t && t >= first);
        s += files.Length > 0 ? (after ? "; apoi " : "; de asemenea ") + files
            : traces.Length > 0 ? ""
            : unattributed ? "; nu se poate lega de el niciun fișier copiat sau deschis" : "; nu se vede să fi copiat sau deschis fișiere de pe el";
        if (traces.Length > 0) s += "; " + traces;
        return s + elsewhere;
    }

    /// <summary>
    /// The files used on the letter that no medium can be named for: named with their times and told apart from the traces of this stick when all of them are older than its first trace or
    /// newer than its last removal (tester P3-14: a file of the day before was read as one of the unknown stick); otherwise only that no stick can be named for them.
    /// </summary>
    private static string Elsewhere(Observed m, IReadOnlyList<Activity> lost)
    {
        var files = lost.Select(a => (Name: WinPath.GetFileName(PathOf(a.Event).TrimEnd('\\')), At: UsedAt(a.Event))).Where(x => x.Name.Length > 0 && !IsFolderShellFile(x.Name))
            .GroupBy(x => x.Name, StringComparer.OrdinalIgnoreCase).Select(g => (Name: g.Key, First: g.Min(x => x.At), Last: g.Max(x => x.At), Timed: g.All(x => x.At is not null))).OrderBy(x => x.First).ToList();
        if (files.Count == 0) return "";
        var mine = m.Present.Select(e => T(e)!.Value).ToList();
        var gone = RemovalTimes(m) is [.., var last] && !ConnectionTimes(m).Any(t => t > last) && !mine.Any(t => t > last + OneArrival) ? last : (DateTimeOffset?)null;
        var place = files.Count > 3 || mine.Count == 0 || files.Any(x => !x.Timed) ? "" : files.All(x => x.Last < mine.Min()) ? "înainte de prima urmă a acestui stick" : files.All(x => x.First > gone) ? "după ultima scoatere a acestui stick" : "";
        return place.Length == 0 ? $"; pe unitatea {m.Letter}: s-au folosit și fișiere care nu pot fi legate de un anumit stick"
            : $"; pe unitatea {m.Letter}: {(files.Count == 1 ? "a mai fost folosit" : "au mai fost folosite")} {string.Join("; ", files.Select(x => $"{PlainPhrases.Q(x.Name)}, {PlainMoment(x.First!.Value)}"))}, {place}";
    }

    /// <summary>The file named by a trace on the medium (LNK target, 4663 object, USN path).</summary>
    private static string PathOf(TimelineEvent e) => e.Source is "LNK" or "JumpList" ? (e.Path.Length > 0 ? e.Path : F(e, "LnkTarget")) : Ev(e, "Security", 4663) ? F(e, "ObjectName") : e.Path;

    /// <summary>
    /// What was written on the stick, what was read from it and what Windows kept a trace of, and where a file of the same name is on the computer. A matching name does NOT prove a copy:
    /// the sentence says „un fișier cu același nume se află și în …”; only when both sides are writes with known times, and the order fits (the stick write
    /// after the disk write: onto the stick; the disk write after the stick open: from the stick), it says „probabil copiat din/în … (același nume, scris după)”.
    /// Folder-shell files (desktop.ini, thumbs.db) are not content.
    /// </summary>
    /// <summary>The two writes of a „probabil copiat” must be this close: a file of the same name written days apart is not a copy (round-2 review).</summary>
    internal static readonly TimeSpan CopyWindow = TimeSpan.FromMinutes(30);

    internal static string FilesStory(string stick, string letter, List<Activity> activity, IReadOnlyList<TimelineEvent> events, bool impersonal = false)
    {
        var (acts, traces) = FileStories(letter, activity, events, impersonal);
        return string.Join("; ", new[] { acts, traces }.Where(x => x.Length > 0));
    }

    /// <summary>
    /// The two halves of the story: what an audited access (4663) or the journal of the volume shows as done, and what a shortcut or a recent files list only names. A shortcut does not prove
    /// that the file was opened (<see cref="ParserCapabilities"/>), so the second half never says „a deschis” (tester P3-7).
    /// </summary>
    /// <param name="place">Where the named files are, after their names.</param>
    /// <param name="moment">When the traces are from, with its own comma.</param>
    private static (string Acts, string Traces) FileStories(string letter, List<Activity> activity, IReadOnlyList<TimelineEvent> events, bool impersonal, string place = "de pe stick", string moment = "")
    {
        // impersonal: after a sentence whose subject is the stick, the files must not read as the stick's (or an unproved person's) own act
        var prefix = letter + ":\\";
        string Name(string p) => WinPath.GetFileName(p.TrimEnd('\\'));
        bool IsWrite(TimelineEvent e) => (e.Source == "USN" && UsnWrite.Any(x => F(e, "Reason").Contains(x, StringComparison.OrdinalIgnoreCase))) || (Ev(e, "Security", 4663) && Write4663(e));
        // traces of the same file names on the computer (not on the stick): where, when, and whether the trace is a write
        var disk = events.Where(e => e.Source is "LNK" or "JumpList" or "USN" || Ev(e, "Security", 4663))
            .Select(e => (Path: PathOf(e), Time: UsedAt(e), Write: IsWrite(e)))
            .Where(t => t.Path.Length > 3 && t.Path[1] == ':' && !t.Path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && !IsFolderShellFile(Name(t.Path)))
            .Select(t => (Name: Name(t.Path), Dir: WinPath.GetDirectoryName(t.Path) ?? "", t.Time, t.Write))
            .Where(t => t.Name.Length > 0 && t.Dir.Length > 0).ToList();
        string Same(string file, DateTimeOffset? stickTime, bool stickWrite)
        {
            var hits = disk.Where(d => d.Name.Equals(file, StringComparison.OrdinalIgnoreCase)).ToList();
            if (hits.Count == 0) return $"„{file}”";
            if (stickTime is { } st)
            {
                if (stickWrite)
                {
                    // onto the stick: a write on the computer BEFORE the write on the stick
                    var before = hits.Where(h => h.Write && h.Time is { } t && t < st && st - t <= CopyWindow).OrderByDescending(h => h.Time).FirstOrDefault();
                    if (before.Dir is { Length: > 0 }) return $"„{file}”, probabil copiat din {before.Dir} (același nume, scris după)";
                }
                else
                {
                    // from the stick: a write on the computer AFTER the open on the stick
                    var after = hits.Where(h => h.Write && h.Time is { } t && t > st && t - st <= CopyWindow).OrderBy(h => h.Time).FirstOrDefault();
                    if (after.Dir is { Length: > 0 }) return $"„{file}”, probabil copiat în {after.Dir} (același nume, scris după)";
                }
            }
            return $"„{file}” (un fișier cu același nume se află și în {hits[0].Dir})";
        }
        var written = activity.Where(a => a.Write).Select(a => (Name: Name(PathOf(a.Event)), Time: UsedAt(a.Event))).Where(n => n.Name.Length > 0 && !IsFolderShellFile(n.Name))
            .GroupBy(n => n.Name, StringComparer.OrdinalIgnoreCase).Select(g => (Name: g.Key, Time: g.Select(x => x.Time).Where(t => t is not null).OrderBy(t => t).FirstOrDefault())).ToList();
        List<(string Name, DateTimeOffset? Time)> Named(IEnumerable<Activity> of, IEnumerable<string> told) => of.Select(a => (Name: Name(PathOf(a.Event)), Time: UsedAt(a.Event)))
            .Where(n => n.Name.Length > 0 && !IsFolderShellFile(n.Name) && !told.Contains(n.Name, StringComparer.OrdinalIgnoreCase))
            .GroupBy(n => n.Name, StringComparer.OrdinalIgnoreCase).Select(g => (Name: g.Key, Time: g.Select(x => x.Time).Where(t => t is not null).OrderBy(t => t).FirstOrDefault())).ToList();
        string Told(List<(string Name, DateTimeOffset? Time)> of) => Files(of.Select(w => Same(w.Name, w.Time, false)).ToList());
        var read = Named(activity.Where(a => !a.Write && Ev(a.Event, "Security", 4663)), written.Select(w => w.Name));
        var traces = activity.Where(a => IsFileTrace(a.Event)).ToList();
        var traced = Named(traces, written.Select(w => w.Name).Concat(read.Select(r => r.Name)));
        var journal = Named(activity.Where(a => !a.Write && a.Event.Source == "USN"), written.Concat(read).Concat(traced).Select(x => x.Name));
        var parts = new List<string>();
        if (written.Count > 0) parts.Add($"{(!impersonal ? "a scris" : written.Count == 1 ? "s-a scris" : "s-au scris")} pe stick {Files(written.Select(w => Same(w.Name, w.Time, true)).ToList())}");
        if (read.Count > 0) parts.Add($"{(!impersonal ? "a accesat" : read.Count == 1 ? "s-a accesat" : "s-au accesat")} de pe stick {Told(read)}");
        var rest = new List<string>();
        if (traced.Count > 0)
            rest.Add(TracesStory(traces.Where(a => traced.Any(t => t.Name.Equals(Name(PathOf(a.Event)), StringComparison.OrdinalIgnoreCase))).Select(a => a.Event).ToList(), Told(traced), traced.Count, place, moment));
        if (journal.Count > 0) rest.Add($"jurnalul modificărilor de pe disc pomenește {Told(journal)} {place}, fără să arate o scriere");
        return (string.Join(" și ", parts), string.Join("; ", rest));
    }

    /// <summary>A shortcut or an entry of a recent files list: it names a file and does not prove that somebody opened it.</summary>
    internal static bool IsFileTrace(TimelineEvent e) => e.Source is "LNK" or "JumpList";

    /// <summary>„urme din Windows (o scurtătură și lista de fișiere recente) trimit la fișierul „X” de pe stick; ele nu dovedesc singure că a fost deschis”. The account is told only when every trace carries it.</summary>
    internal static string TracesStory(IReadOnlyList<TimelineEvent> traces, string files, int count, string place = "", string moment = "")
    {
        int shortcuts = traces.Count(e => e.Source == "LNK");
        var kinds = string.Join(" și ", new[] { shortcuts > 0 ? LogAnalyzer.Dfir.Language.RoText.CountFem(shortcuts, "scurtătură", "scurtături") : "", traces.Count > shortcuts ? "lista de fișiere recente" : "" }.Where(x => x.Length > 0));
        var accounts = traces.Select(e => PlainPhrases.ShortAccount(e.User)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        bool one = traces.Count == 1, named = accounts is [{ Length: > 0 } a] && !LogAnalyzer.Dfir.Language.AccountResolver.IsSid(a);
        return $"{(one ? "o urmă" : "urme")} {(named ? $"{(one ? "a" : "ale")} contului {PlainPhrases.Q(accounts[0])}" : "din Windows")} ({kinds}) {(one ? "trimite" : "trimit")} la {files}{(place.Length > 0 ? " " + place : "")}{moment}; " +
               $"{(one ? "ea nu dovedește singură" : "ele nu dovedesc singure")} că {(count == 1 ? "a fost deschis" : "au fost deschise")}";
    }

    private static string Files(List<string> names) =>
        names.Count == 1 ? $"fișierul {names[0]}" : $"fișierele {string.Join(", ", names.Take(8))}{(names.Count > 8 ? $" și încă {LogAnalyzer.Dfir.Language.RoText.Count(names.Count - 8, "fișier", "fișiere")}" : "")}";

    /// <summary>A single proven connection with its removal: how long and when, never the days between the installation of the driver and the removal.</summary>
    private static string? OneClosedConnection(Observed m, string count)
    {
        var apart = InstallsApart(m);
        if (count != "o conectare dovedită" || Connections(m).Where(x => !apart.Contains(x.ConnectUtc)).ToList() is not [{ DisconnectUtc: { } end } one]) return null;
        return $"; {count}, de {PlainPhrases.Duration(end - one.ConnectUtc)}, {PlainMoment(one.ConnectUtc)}" +
               (apart.Count > 0 ? $" (instalarea driverului fusese consemnată {PlainMoment(apart[0])})" : "");
    }

    // ---- findings ----

    private static string Kind(Observed o) => o.Label.Length > 0 ? o.Label : "dispozitiv de stocare amovibil";

    private static void Media(Ctx c, List<Finding> o)
    {
        var observed = ObservedUsb(c.Events);
        var traces = observed.Select(x => x.Letter).Where(l => l.Length > 0).Distinct().ToDictionary(l => l, l => new LetterTraces(observed, c.Events, l));
        var said = new HashSet<string>();   // the unattributed files of a letter are mentioned once
        foreach (var m in observed.OrderBy(x => x.Times.DefaultIfEmpty(DateTimeOffset.MaxValue).Min()))
        {
            var v = Compare(c, m);
            // from the first to the last record that shows it there, connection or not
            var shown = m.Present.OrderBy(T).ToList();
            var times = shown.Select(e => T(e)!.Value).ToList();
            var activity = m.Letter.Length > 0 ? traces[m.Letter].Of(m) : [];
            bool unattributed = m.Letter.Length > 0 && traces[m.Letter].HasUnattributed;
            bool write = activity.Any(a => a.Write);
            var status = v.Status;
            var inUse = MediaWording.RegisterInUse(c.Input.Media);
            var sev = status switch
            {
                ObservedMediaStatus.Unauthorized => Sev(c, Severity.High),
                ObservedMediaStatus.Unregistered => Sev(c, Severity.Medium),
                ObservedMediaStatus.Registered or ObservedMediaStatus.Unknown => Sev(c, Severity.Low),
                _ => Severity.Info,
            };
            var word = status switch
            {
                ObservedMediaStatus.Authorized => "AUTORIZAT (înregistrat, activ, valabil la momentul observat; utilizatorul și zona se potrivesc sau registrul nu le cere)",
                ObservedMediaStatus.Registered => v.Differs ? "ÎNREGISTRAT (înregistrat, dar utilizatorul, zona, abilitarea sau VID/PID nu se potrivesc)" : "ÎNREGISTRAT (înregistrat, dar utilizarea nu a putut fi verificată complet)",
                ObservedMediaStatus.Unregistered => "NEÎNREGISTRAT (seria nu este în registru)",
                ObservedMediaStatus.Unauthorized => "NEAUTORIZAT (retras / distrus sau în afara valabilității)",
                _ => inUse ? "NEDETERMINAT (fără serie sau registru nedefinit)" : "NEDETERMINAT",   // with no register in use, why is said once, by the reason that follows
            };
            var regLine = v.Row is { } r ? $"Registru: {r.RegistrationNumber} (tip {r.Type}, nivel {SecrecyLevels.Describe(r.Classification)}, atribuit {(r.AssignedUser.Length > 0 ? r.AssignedUser : "nespecificat")}, zona {(r.Zone.Length > 0 ? r.Zone : "nespecificată")})."
                : c.Input.Media is { IsDefined: true } ? "Registru: niciun rând pentru această serie." : inUse ? "Registru: nedefinit." : "";
            var copyLine = m.Letter.Length == 0
                ? $"Prezență, nu copiere: {LetterUnknown(m)}, deci activitatea pe volum nu poate fi atribuită acestui suport."
                : activity.Count == 0
                    ? unattributed ? $"Prezență, nu copiere: urmele de fișiere de pe unitatea {m.Letter}: nu pot fi legate de acest suport (altă serie de volum, oră dinaintea conectării sau de după deconectare, alt suport cu aceeași literă, un suport fără literă cunoscută prezent între timp{(m.Letters.Rows.Count > 0 ? ", altă literă sau alt volum cu această literă la ora aceea, după jurnalul volumelor NTFS" : "")} sau urmă fără oră)."
                    : $"Prezență, nu copiere: nu există dovezi de scriere sau de acces la fișiere (LNK/JumpList, 4663, USN) pe unitatea {m.Letter}: în sursele colectate."
                    : $"Există urme de activitate pe unitatea {m.Letter}: (vezi constatarea „Urme de activitate pe unitatea {m.Letter}:”); ele nu stabilesc singure o copiere.";
            var clearanceNote = v.Row?.Level is not null && c.Input.Users is not { IsDefined: true } ? " Registrul de utilizatori este nedefinit: abilitarea utilizatorului nu a putut fi verificată." : "";
            var desc = $"{Kind(m)} (seria {(m.Serial.Length > 0 ? m.Serial : "necunoscută")}{(m.VidPid.Length > 0 ? ", " + m.VidPid : "")}): {LogAnalyzer.Dfir.Language.RoText.Count(m.Events.Count, "observație", "observații")} în {string.Join(", ", m.Channels)}; " +
                       $"{Moments(m).Count}: {Moments(m).Detail}. Stare: {word}" +
                       (v.Reasons.Count > 0 ? " — " + string.Join("; ", v.Reasons) : "") + ". " + regLine + clearanceNote + " " + copyLine;
            // who: the accounts the traces of the medium itself carry; when none is a real account, the accounts MEDIA-USAGE lists for the same stick
            var hostName = PlainPhrases.HostOf(c.Events);
            var realOwn = m.Users.Where(u => !PlainPhrases.IsStationAccount(u, hostName)).ToList();
            var (usageAccounts, usageDirect) = realOwn.Count == 0 ? UsageAccounts(c, m) : ([], false);
            var realUsage = usageAccounts.Where(u => !PlainPhrases.IsStationAccount(u, hostName)).ToList();
            // no account is said to have connected it: a 6416 names the account under which Windows recorded the device, a profile or a session only one that
            // could have; MEDIA-USAGE says the same of them, and the two must agree (tester T5-7)
            var linked = realOwn.Count > 0 ? realOwn : realUsage;
            var openAccounts = linked.Count > 0 ? linked.Select(PlainPhrases.ShortAccount).Distinct(StringComparer.OrdinalIgnoreCase).ToList() : null;
            var users = realOwn.Count == 0 && usageDirect && realUsage.Count == 1 ? realUsage[0]
                : string.Join(", ", m.Users.Concat(openAccounts is null ? [] : usageAccounts).Distinct(StringComparer.OrdinalIgnoreCase));
            var auth = status == ObservedMediaStatus.Authorized ? AirGapAuthorization.Authorized : status == ObservedMediaStatus.Unknown ? AirGapAuthorization.Undefined : AirGapAuthorization.NotAuthorized;
            o.Add(new Finding
            {
                FindingId = c.NextId(), RuleId = status switch { ObservedMediaStatus.Authorized => "MEDIA-AUTHORIZED", ObservedMediaStatus.Registered => "MEDIA-REGISTERED", ObservedMediaStatus.Unregistered => "MEDIA-UNREGISTERED", ObservedMediaStatus.Unauthorized => "MEDIA-UNAUTHORIZED", _ => "MEDIA-UNKNOWN" },
                Title = $"Suport de stocare amovibil {(m.Serial.Length > 0 ? m.Serial : Kind(m))}: {status switch { ObservedMediaStatus.Authorized => "AUTORIZAT", ObservedMediaStatus.Registered => "ÎNREGISTRAT", ObservedMediaStatus.Unregistered => "NEÎNREGISTRAT", ObservedMediaStatus.Unauthorized => "NEAUTORIZAT", _ => "NEDETERMINAT" }}",
                Severity = sev, Category = c.FindingCategory, Classification = Classification.Direct, Confidence = Confidence.High,
                PlainWhat = AsDevice(m, MediaStory(m, status, activity, c.Events, openAccounts, unattributed, unattributed && said.Add(m.Letter) ? Elsewhere(m, traces[m.Letter].Unattributed) : "", inUse, v.Differs)),
                // T1052.001 (exfiltration over a physical medium) only for statuses that indicate it; presence of an UNKNOWN / AUTHORIZED medium is not exfiltration.
                MitreTechniqueId = status is ObservedMediaStatus.Registered or ObservedMediaStatus.Unregistered or ObservedMediaStatus.Unauthorized ? "T1052.001" : "",
                FirstSeenUtc = times.Count > 0 ? times[0] : null, LastSeenUtc = times.Count > 0 ? times[^1] : null, User = users,
                Description = desc,
                ClassificationReason = "Dispozitivul de stocare amovibil apare în sursele colectate (USBSTOR, setupapi.dev.log, Partition/Diagnostic, Security 6416, Kernel-PnP, DriverFrameworks, Ntfs/Operational), " + (inUse ? "și a fost comparat cu registrul de medii; starea vine din comparație, nu dintr-o dovadă de utilizare." : "dar aplicația nu cunoaște evidența unității, deci nu spune dacă este autorizat; prezența nu este o dovadă de utilizare."),
                SemanticType = SemanticType.Presence,
                SupportingEvidence = m.Events.Take(20).Concat(shown.Take(1)).Concat(shown.TakeLast(1)).Distinct().Select(e => Ref(e, $"{(e.EventId.Length > 0 ? e.EventId + " " : "")}{e.Summary}".Trim())).ToList(),
                AlternativeExplanations = ["Dispozitivul poate fi un suport legitim al unității a cărui înregistrare lipsește sau nu a fost actualizată.", "Prezența în registrul Windows nu arată dacă s-au citit sau scris fișiere."],
                // what is missing depends on this medium: with its serial read, only the record to compare it with (tester P3-12: „Lipsește: seria suportului” beside the serial)
                Limitations = status == ObservedMediaStatus.Unknown && m.Serial.Length == 0 ? ["Fără serie, suportul nu poate fi identificat."] : [],
                MissingEvidence = status != ObservedMediaStatus.Unknown || m.Serial.Length == 0 ? []
                    : [inUse ? $"Registrul de medii definit, în care să căutați seria {m.Serial}." : $"Evidența suporturilor ținută de unitate, în care să căutați seria {m.Serial}."],
                RecommendedNextSteps = status != ObservedMediaStatus.Unknown || m.Serial.Length == 0 ? []
                    : [inUse ? $"Definiți registrul de medii și căutați în el seria {m.Serial}." : $"Căutați seria {m.Serial} în evidența suporturilor ținută de unitate (pe hârtie sau în sistemul unității)."],
                AirGap = new AirGapDetail("USB", string.Join("; ", m.Channels), auth,
                    status switch
                    {
                        ObservedMediaStatus.Authorized => v.Row is { } rr ? $"registrul de medii: {rr.RegistrationNumber} activ și valabil" : "registrul de medii",
                        ObservedMediaStatus.Unknown => c.Input.Media is { IsDefined: true } ? "suportul nu are serie: nu poate fi comparat cu registrul"
                            : inUse ? "registru nedefinit: autorizarea nu poate fi stabilită" : $"{MediaWording.UnknownRecord}: autorizarea nu poate fi stabilită",
                        _ => string.Join("; ", v.Reasons),
                    },
                    $"{Kind(m)} prezent pe stație ({LogAnalyzer.Dfir.Language.RoText.Count(m.Events.Count, "observație", "observații")})", times.Count > 0 ? times[0] : null,
                    users.Length > 0 ? users : "necunoscut: sursele colectate pentru acest suport nu conțin contul care l-a folosit",
                    $"mediu {(m.Serial.Length > 0 ? m.Serial : "fără serie")}" + (v.Row is { } r2 ? $" ({r2.RegistrationNumber})" : ""),
                    c.CaseClassText, v.Row is { } r3 ? SecrecyLevels.Describe(r3.Classification) : (inUse ? "nu se aplică (suportul nu este în registru)" : "necunoscut: " + MediaWording.UnknownRecord),
                    write ? "scriere pe suport (vezi urmele de activitate pe unitate)" : "necunoscută: prezența suportului nu arată direcția transferului",
                    $"suport de stocare amovibil {(m.Letter.Length > 0 ? m.Letter + ":" : "(literă necunoscută)")}",
                    m.Events.Take(5).Select(e => $"{e.Source} {e.EventId} {e.Locator}".Trim()).ToList()),
            });

            if (activity.Count > 0)
            {
                bool strong = write && status is ObservedMediaStatus.Unregistered or ObservedMediaStatus.Unauthorized && c.Classified;
                // when the files were used: a shortcut's event time is the target's write time, which is no hour of this finding (review R19B, 4)
                var actTimes = activity.Select(a => UsedAt(a.Event)).Where(t => t is not null).Select(t => t!.Value).OrderBy(t => t).ToList();
                var cited = activity.Take(20).ToList();
                var outside = actTimes.Count == 0 ? [] : cited.Where(a => !Between(a.Event, actTimes[0], actTimes[^1])).Select(a => a.Event).ToList();
                var arrival = new List<TimelineEvent>();
                if (outside.Count > 0 && outside.Count == cited.Count)
                {
                    // nothing but such shortcuts: the connection before the first use is cited, and the finding begins with it; without a connection they are cited with the hour they have
                    arrival.AddRange(Connections(m).Where(k => k.ConnectUtc <= actTimes[0]).TakeLast(1).SelectMany(k => ArrivalRecord(m, k.ConnectUtc)));
                    if (arrival.Count == 0) outside = [];
                }
                var hours = actTimes.Count == 0 ? [] : actTimes.Concat(arrival.Concat(cited.Select(a => a.Event).Except(outside)).Select(T).OfType<DateTimeOffset>()).Order().ToList();
                string whenUsed = "", moment = "";
                if (actTimes.Count == 0) whenUsed = moment = "; ora folosirii nu este cunoscută";
                else
                {
                    var span = LogAnalyzer.Dfir.Language.PlainStory.When(actTimes[0], actTimes[^1], LogAnalyzer.Dfir.Language.CaseClock.Zone);
                    moment = $", {char.ToLowerInvariant(span[0])}{span[1..]}" + (activity.Any(a => UsedAt(a.Event) is null) ? " (pentru o parte dintre urme ora nu este cunoscută)" : "");
                    whenUsed = "; urmele arată folosirea " + moment[2..];
                }
                var (acts, traceStory) = FileStories(m.Letter, activity, c.Events, impersonal: false, place: $"de pe unitatea {m.Letter}: (stick-ul {PlainPhrases.Q(PlainName(Kind(m)))})", moment: activity.All(a => IsFileTrace(a.Event)) ? moment : "");
                o.Add(new Finding
                {
                    FindingId = c.NextId(), RuleId = "MEDIA-FILE-ACTIVITY",
                    // who: the account of the 4663 accesses (the file trace that names the account that acted), and only when no trace carries one the medium's session users
                    User = string.Join(", ", activity.Select(a => F(a.Event, "SubjectUserName")).Where(u => u.Length > 0 && u != "-" && !PlainPhrases.IsStationAccount(u, hostName)).Distinct(StringComparer.OrdinalIgnoreCase)) is { Length: > 0 } fileUsers ? fileUsers : users,
                    // traces alone are a clause of their own: nobody is said to have opened the file they name
                    PlainWhat = acts.Length > 0 ? acts + whenUsed + (traceStory.Length > 0 ? "; " + traceStory : "")
                        : traceStory.Length > 0 ? LogAnalyzer.Dfir.Language.RoText.Capitalize(traceStory) + (activity.All(a => IsFileTrace(a.Event)) ? "" : whenUsed)
                        : $"a lucrat cu fișiere pe stick-ul „{PlainName(Kind(m))}”" + whenUsed,
                    Title = $"Urme de activitate pe unitatea {m.Letter}: a suportului {(m.Serial.Length > 0 ? m.Serial : Kind(m))}",
                    Severity = strong ? Severity.High : write && (c.AirGapScope || c.Classified || c.Input.Media is { IsDefined: true }) ? Severity.Medium : Severity.Low, // Planner #15 F1: on an Internet station with no media register, a write to a stick is ordinary use
                    Category = c.FindingCategory, Classification = Classification.Correlated, Confidence = Confidence.Medium, MitreTechniqueId = "T1052.001",
                    FirstSeenUtc = hours.Count > 0 ? hours[0] : null, LastSeenUtc = hours.Count > 0 ? hours[^1] : null,
                    Description = $"{LogAnalyzer.Dfir.Language.RoText.Count(activity.Count, "urmă", "urme")} pe unitatea {m.Letter}: legate de suportul {m.Serial} prin seria volumului sau, fără ea, prin litera de unitate din MountedDevices și ora folosirii: " +
                                  string.Join("; ", activity.Take(8).Select(a => a.What)) + ". " +
                                  (write ? "Cel puțin o urmă arată scriere (acces de scriere 4663 sau înregistrare USN de creare/extindere): scriere pe volum, nu dovada conținutului sau a unei copieri anume."
                                         : "Urmele (LNK/JumpList/4663 fără scriere) arată că fișiere de pe volum au fost referite sau accesate; nu arată scriere și nu stabilesc o copiere.") + OtherHour(outside),
                    ClassificationReason = "Corelație între seria volumului ori litera de unitate și ora conectării, pe de o parte, și artefacte de acces la fișiere, pe de altă parte; urmele care pot fi ale altui suport nu sunt trecute aici.",
                    SemanticType = SemanticType.Observation,
                    SupportingEvidence = [.. arrival.Select(e => Ref(e, $"conectarea suportului {m.Serial}")), .. cited.Where(a => !outside.Contains(a.Event)).Select(a => Ref(a.Event, a.What))],
                    AlternativeExplanations = ["Litera de unitate poate fi folosită de alt volum în alt moment (MountedDevices păstrează ultima asociere).", "Un LNK sau o intrare JumpList apare și la deschiderea fișierelor, nu doar la copiere."],
                    AirGap = new AirGapDetail("USB", "LNK / JumpList / Security 4663 / USN", auth, "vezi constatarea despre acest suport", $"activitate pe unitatea {m.Letter}: ({(write ? "cu scriere" : "fără scriere dovedită")})",
                        actTimes.Count > 0 ? actTimes[0] : null, users.Length > 0 ? users : "necunoscut: urmele de fișier nu conțin contul decât în 4663",
                        $"mediu {m.Serial}", c.CaseClassText, v.Row is { } r4 ? SecrecyLevels.Describe(r4.Classification) : (inUse ? "nu se aplică (suportul nu este în registru)" : "necunoscut: " + MediaWording.UnknownRecord),
                        write ? "scriere pe suport" : "necunoscută: acces fără dovadă de scriere", $"suport de stocare amovibil {m.Letter}:", activity.Take(5).Select(a => a.What).ToList()),
                });
            }
        }
    }
}
