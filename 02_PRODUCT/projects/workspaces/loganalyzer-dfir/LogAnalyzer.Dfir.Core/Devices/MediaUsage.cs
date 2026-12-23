namespace LogAnalyzer.Dfir.Devices;

/// <summary>
/// How sure the record is about who used a medium at one connection. Ordered from the strongest attribution to none; ambiguity is never collapsed into one name.
/// </summary>
public enum UsageStatus
{
    /// <summary>Exactly one user profile with a known owner mounted this medium's volume (NTUSER MountPoints2). Says who mounted it, not the exact minute of this connection.
    /// A mount by a profile whose owner is not known is said in the reason.</summary>
    Direct,
    /// <summary>No profile mounted the volume, but exactly one interactive logon session was open when the medium arrived. An inference, not a proof.</summary>
    Inferred,
    /// <summary>Several profiles mounted the volume, or several interactive sessions were open. Every candidate is listed.</summary>
    Ambiguous,
    /// <summary>No data links any account to this connection.</summary>
    NotAttributable,
    /// <summary>A profile mounted the volume, but the case does not say whose profile it is, and no session was open. A direct trace of use; the person stays unknown.</summary>
    UnknownOwner,
}

/// <summary>MountPoints2 of one user profile: the profile mounted this volume GUID; <paramref name="LastWriteUtc"/> is the key's last write (its last use).
/// <paramref name="Account"/> is empty or <see cref="MediaUsageRules.UnknownProfile"/> when it is not known whose profile it is; <paramref name="EvidenceId"/> is the evidence that holds the profile's registry.</summary>
public sealed record VolumeMount(string Account, string VolumeGuid, DateTimeOffset? LastWriteUtc, string EvidenceId = "");

/// <summary>An interactive logon session (Security 4624 until 4634/4647). <paramref name="LogoffUtc"/> is null when no end was seen.</summary>
public sealed record LogonSession(string Account, string LogonType, DateTimeOffset LogonUtc, DateTimeOffset? LogoffUtc);

/// <summary>One logon or logoff record before pairing.</summary>
public sealed record LogonRecord(string LogonId, string Account, string LogonType, DateTimeOffset TimeUtc, bool IsLogon);

/// <summary>One arrival of a medium and the time it left, when known. Null <paramref name="DisconnectUtc"/> = no removal was recorded after this arrival.</summary>
public sealed record MediumConnection(DateTimeOffset ConnectUtc, DateTimeOffset? DisconnectUtc);

/// <summary>The attribution of one connection, with the Romanian reason shown to the controller.</summary>
public sealed record ConnectionUsage(MediumConnection Connection, UsageStatus Status, IReadOnlyList<string> Accounts, string Reason);

/// <summary>A file reference (LNK or Jump List entry) with the volume it points to, when the file has its own timestamp.</summary>
public sealed record LinkedFile<T>(T Item, string Path, string VolumeSerial, string DriveType, DateTimeOffset? WhenUtc);

public enum FileLinkKind
{
    /// <summary>The link names the medium's volume serial and was written while the medium was connected: the file was opened from this medium.</summary>
    OpenedFromMedium,
    /// <summary>Same drive letter while connected, but the serial does not match or is missing. A hint only.</summary>
    SameLetterHint,
}

public sealed record FileLink<T>(T Item, string Path, FileLinkKind Kind, DateTimeOffset WhenUtc, MediumConnection Connection, string Reason);

/// <summary>
/// Who used a medium (WP14 usage). Pure rules over already-parsed facts; no registry or event log access here. Ambiguity is always reported;
/// a missing record is "not attributable", never a guess.
/// </summary>
public static class MediaUsageRules
{
    /// <summary>Interactive logon types: 2 = console, 10 = remote interactive (RDP), 11 = cached interactive. Service, batch and network logons are not people at the keyboard.</summary>
    public static readonly string[] InteractiveLogonTypes = ["2", "10", "11"];

    /// <summary>What the registry parser writes as the account of a hive that did not come from a folder „Users\name”: not a name of a person.</summary>
    public const string UnknownProfile = "profil necunoscut";

    private static bool OwnerKnown(VolumeMount m) => m.Account.Trim() is { Length: > 0 } a && !a.Equals(UnknownProfile, StringComparison.OrdinalIgnoreCase);

    /// <summary>The volume GUID from its brace on: MountedDevices writes „\??\Volume{…}”, the profiles write „{…}”; it is one volume.</summary>
    private static string Braced(string volume) => volume.IndexOf('{') is var at and > 0 ? volume[at..] : volume;

    /// <summary>
    /// Pairs logon and logoff records by logon id. A logoff pairs with the latest logon of the same id that precedes it.
    /// </summary>
    public static IReadOnlyList<LogonSession> PairSessions(IEnumerable<LogonRecord> records)
    {
        var sessions = new List<LogonSession>();
        var open = new Dictionary<string, Stack<LogonRecord>>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in records.OrderBy(r => r.TimeUtc))
        {
            if (r.LogonId.Length == 0) continue;
            if (!open.TryGetValue(r.LogonId, out var stack)) open[r.LogonId] = stack = new Stack<LogonRecord>();
            if (r.IsLogon) { stack.Push(r); continue; }
            if (stack.Count == 0) continue;
            var on = stack.Pop();
            sessions.Add(new LogonSession(on.Account, on.LogonType, on.TimeUtc, r.TimeUtc));
        }
        foreach (var stack in open.Values)
            foreach (var on in stack)
                sessions.Add(new LogonSession(on.Account, on.LogonType, on.TimeUtc, null));
        return sessions.OrderBy(s => s.LogonUtc).ToList();
    }

    /// <summary>
    /// Attribution of every connection of one medium. <paramref name="volumeToSerial"/> maps a volume GUID (with braces) to the normalised serial of the disk it
    /// belongs to (MountedDevices). Connections are judged in time order.
    /// </summary>
    public static IReadOnlyList<ConnectionUsage> Attribute(string serial, IReadOnlyList<MediumConnection> connections,
        IReadOnlyDictionary<string, string> volumeToSerial, IReadOnlyList<VolumeMount> mounts, IReadOnlyList<LogonSession> sessions)
    {
        var volumes = volumeToSerial.Where(kv => kv.Value.Equals(serial, StringComparison.OrdinalIgnoreCase)).Select(kv => Braced(kv.Key)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var mountedBy = mounts.Where(m => volumes.Contains(Braced(m.VolumeGuid))).ToList();
        var owned = mountedBy.Where(OwnerKnown).ToList();
        var mountUsers = owned.Select(m => m.Account).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(a => a, StringComparer.OrdinalIgnoreCase).ToList();
        var lastUse = owned.Where(m => m.LastWriteUtc is not null).OrderByDescending(m => m.LastWriteUtc).FirstOrDefault();
        var strangers = mountedBy.Where(m => !OwnerKnown(m)).ToList();
        // never „no profile mounted it” when the case only cannot tell: the link between the volume and the stick is missing, or no profile with mounted volumes was read
        var noMount = volumes.Count == 0 ? "Windows nu a păstrat legătura dintre volumul stick-ului și seria lui (MountedDevices), deci nu se poate spune ce profil l-a montat."
            : mounts.Count == 0 ? "Nu s-a citit nicio urmă despre volumele montate de profiluri (MountPoints2), deci nu se știe ce profil a montat volumul."
            : "Niciunul dintre profilurile citite nu a montat volumul.";

        var result = new List<ConnectionUsage>();
        foreach (var c in connections.OrderBy(c => c.ConnectUtc))
        {
            if (mountUsers.Count == 1)
            {
                var who = mountUsers[0];
                var when = lastUse?.LastWriteUtc is { } w ? $" Ultima folosire a volumului în acest profil: {Fmt(w)}." : "";
                result.Add(new(c, UsageStatus.Direct, mountUsers,
                    (strangers.Count == 0 ? $"Dintre profilurile citite, numai „{who}” a montat acest volum (registrul profilului, MountPoints2)." : $"Profilul „{who}” a montat acest volum (registrul profilului, MountPoints2).") +
                    when + Also(strangers) + " Registrul nu arată ora conectării, deci nu dovedește că persoana era la stație în acel moment."));
                continue;
            }
            if (mountUsers.Count > 1)
            {
                result.Add(new(c, UsageStatus.Ambiguous, mountUsers,
                    $"Mai multe profile de utilizator au montat acest volum: {string.Join(", ", mountUsers.Select(u => $"„{u}”"))}.{Also(strangers)} " +
                    "Nu se poate stabili care a conectat stick-ul; toate conturile sunt trecute mai jos."));
                continue;
            }

            var mounted = strangers.Count > 0 ? Stranger(strangers) : noMount;
            var open = sessions.Where(s => InteractiveLogonTypes.Contains(s.LogonType) && s.LogonUtc <= c.ConnectUtc && (s.LogoffUtc is null || s.LogoffUtc >= c.ConnectUtc))
                               .Select(s => s.Account).Where(a => a.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(a => a, StringComparer.OrdinalIgnoreCase).ToList();
            if (open.Count == 1)
            {
                result.Add(new(c, UsageStatus.Inferred, open,
                    $"{mounted} Doar contul „{open[0]}” avea o sesiune interactivă deschisă la conectare: că el a folosit stick-ul este o presupunere probabilă, nu o dovadă."));
            }
            else if (open.Count > 1)
            {
                result.Add(new(c, UsageStatus.Ambiguous, open,
                    $"{mounted} Mai multe conturi aveau sesiune interactivă deschisă la conectare: {string.Join(", ", open.Select(u => $"„{u}”"))}. " +
                    "Nu se poate stabili cine a conectat stick-ul."));
            }
            else
            {
                result.Add(strangers.Count > 0
                    ? new(c, UsageStatus.UnknownOwner, [], $"{mounted} Nu s-a găsit nicio sesiune interactivă deschisă la conectare.")
                    : new(c, UsageStatus.NotAttributable, [], $"{mounted} Nu s-a găsit nicio sesiune interactivă deschisă la conectare. Nu există date pentru atribuire."));
            }
        }
        return result;
    }

    /// <summary>
    /// Files that name this medium. Strong: the link's volume serial equals the medium's volume serial and the file was written while the medium was connected.
    /// Hint: same drive letter while connected but no matching serial. Files written outside every connection window are not linked at all.
    /// Only removable (or unknown) drive types count. A window runs from an arrival to its recorded removal, or to the next arrival of the same medium.
    /// </summary>
    public static IReadOnlyList<FileLink<T>> Link<T>(string volumeSerial, string driveLetter, IReadOnlyList<MediumConnection> connections, IEnumerable<LinkedFile<T>> files) =>
        Link(volumeSerial.Trim().Length > 0 ? [volumeSerial.Trim()] : [], driveLetter, connections, files);

    /// <summary>
    /// Same, for a medium with several known volume serials (Partition/Diagnostic 1006 logs the boot record of every volume, and a reformat changes the serial).
    /// A link names the medium when its serial equals any of them.
    /// </summary>
    public static IReadOnlyList<FileLink<T>> Link<T>(IReadOnlyCollection<string> volumeSerials, string driveLetter, IReadOnlyList<MediumConnection> connections, IEnumerable<LinkedFile<T>> files)
    {
        var ordered = connections.OrderBy(c => c.ConnectUtc).ToList();
        var result = new List<FileLink<T>>();
        var letter = NormalizeLetter(driveLetter);
        var serials = volumeSerials.Select(v => v.Trim()).Where(v => v.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var f in files)
        {
            if (f.WhenUtc is not { } when) continue;
            if (f.DriveType.Length > 0 && !f.DriveType.Equals("REMOVABLE", StringComparison.OrdinalIgnoreCase)) continue;
            int idx = WindowOf(ordered, when);
            if (idx < 0) continue;   // written before the first arrival or after the removal: not this medium's time
            var conn = ordered[idx];
            var openEnded = ConnectionEnd(ordered, idx) is null;
            var timeNote = openEnded ? " Ora deconectării nu este cunoscută: fișierul ar putea fi scris și după ce stick-ul a fost scos." : "";
            var fileLetter = NormalizeLetter(f.Path.Length >= 2 && f.Path[1] == ':' ? f.Path[..1] : "");
            if (f.VolumeSerial.Length > 0 && serials.Contains(f.VolumeSerial.Trim()))
            {
                result.Add(new(f.Item, f.Path, FileLinkKind.OpenedFromMedium, when, conn,
                    $"Scurtătura indică volumul cu seria {f.VolumeSerial}, aceeași cu a suportului, și a fost scrisă cât timp suportul era conectat: fișierul a fost deschis de pe acest suport.{timeNote}"));
            }
            else if (letter.Length > 0 && fileLetter == letter)
            {
                var why = f.VolumeSerial.Length == 0 ? "scurtătura nu are serie de volum" : $"seria volumului din scurtătură ({f.VolumeSerial}) nu este a suportului";
                result.Add(new(f.Item, f.Path, FileLinkKind.SameLetterHint, when, conn,
                    $"Doar aceeași literă de unitate ({letter}:) în timpul conectării; {why}. Este un indiciu, nu o dovadă că fișierul este de pe acest suport.{timeNote}"));
            }
        }
        return result;
    }

    /// <summary>End of a window: the recorded removal, else the next arrival of the same medium, else null (open-ended).</summary>
    private static DateTimeOffset? ConnectionEnd(IReadOnlyList<MediumConnection> ordered, int i) =>
        ordered[i].DisconnectUtc ?? (i + 1 < ordered.Count ? ordered[i + 1].ConnectUtc : null);

    /// <summary>Index of the connection whose window contains <paramref name="when"/>, or -1.</summary>
    private static int WindowOf(IReadOnlyList<MediumConnection> ordered, DateTimeOffset when)
    {
        for (int i = 0; i < ordered.Count; i++)
        {
            if (ordered[i].ConnectUtc > when) break;
            var end = ConnectionEnd(ordered, i);
            if (end is null || when <= end) return i;
        }
        return -1;
    }

    /// <summary>„Un profil al cărui titular nu este cunoscut (EV-000018) a montat volumul la …; stabiliți al cui este.”: a direct trace of use, the person stays unknown.</summary>
    private static string Stranger(IReadOnlyList<VolumeMount> mounts) =>
        Several(mounts) ? $"Mai multe profiluri ale căror titulari nu sunt cunoscuți{Evidence(mounts)}, sau copii din momente diferite ale aceluiași profil, au montat volumul{LastMount(mounts)}; stabiliți ale cui sunt."
            : $"Un profil al cărui titular nu este cunoscut{Evidence(mounts)} a montat volumul{LastMount(mounts)}; stabiliți al cui este.";

    /// <summary>The same beside a profile whose owner is known: it may be a second copy of that profile, or another person's. "" without such a mount.</summary>
    private static string Also(IReadOnlyList<VolumeMount> mounts) =>
        mounts.Count == 0 ? ""
            : Several(mounts) ? $" Volumul a fost montat și de mai multe profiluri ale căror titulari nu sunt cunoscuți{Evidence(mounts)}, sau de copii din momente diferite ale aceluiași profil{LastMount(mounts)}; stabiliți ale cui sunt."
            : $" Volumul a fost montat și de un profil al cărui titular nu este cunoscut{Evidence(mounts)}{LastMount(mounts)} (poate fi o altă copie a aceluiași profil sau profilul altei persoane); stabiliți al cui este.";

    /// <summary>
    /// A profile names a volume once: the same volume with two times is two profiles, or two copies of one from different days. With the same time (100 ns) it is one hive that was collected
    /// twice (review R16B, 9).
    /// </summary>
    private static bool Several(IReadOnlyList<VolumeMount> mounts) => mounts.GroupBy(m => Braced(m.VolumeGuid), StringComparer.OrdinalIgnoreCase).Any(g => g.Select(m => m.LastWriteUtc).Distinct().Count() > 1);

    private static string LastMount(IReadOnlyList<VolumeMount> mounts) => mounts.Max(m => m.LastWriteUtc) is { } t ? $"{(mounts.Count > 1 ? ", ultima dată" : "")} la {Fmt(t)}" : "";

    private static string Evidence(IReadOnlyList<VolumeMount> mounts) =>
        mounts.Select(m => m.EvidenceId).Where(e => e.Length > 0).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList() is { Count: > 0 } ids ? $" ({string.Join(", ", ids)})" : "";

    private static string NormalizeLetter(string s)
    {
        s = s.Trim().TrimEnd(':');
        return s.Length == 1 && char.IsAsciiLetter(s[0]) ? char.ToUpperInvariant(s[0]).ToString() : "";
    }

    private static string Fmt(DateTimeOffset t) => LogAnalyzer.Dfir.Language.CaseClock.At(t);
}
