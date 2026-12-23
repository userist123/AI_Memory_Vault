using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using LogAnalyzer.Dfir.IO;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Parsing;

namespace LogAnalyzer.Dfir.RemoteTools;

/// <summary>
/// The computers that an account connected to from this station, or only kept the address of, as its registry (NTUSER.DAT) keeps them: Remote Desktop, network drives, PuTTY and WinSCP.
/// A row says „conexiune pornită” only where a connection writes the trace: the list and the servers of Remote Desktop, a mapped drive, the key of a server accepted in PuTTY. A saved session
/// and the list of the window that maps drives are only addresses kept. No trace says what was done there, and none has the time of a connection: a time is the last write of the key.
/// Every text can be written by whoever can write the hive: it is cut and cleaned, never opened and never taken for a program. A saved password is never read, only that there is one.
/// </summary>
public static class ConnectionsFromHere
{
    public const string EventSource = "Conexiuni spre alte calculatoare";
    /// <summary>The kind of a row, kept with the case (<see cref="TimelineEvent.EventId"/>).</summary>
    public const string Started = "pornită", Saved = "salvată";
    public const string RemoteDesktop = "Remote Desktop", NetworkDrive = "unitate de rețea", Putty = "PuTTY", WinScp = "WinSCP";
    public const string RemoteDesktopKey = @"Software\Microsoft\Terminal Server Client", DrivesKey = "Network", MapListKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Map Network Drive MRU",
        PuttyKey = @"Software\SimonTatham\PuTTY", WinScpKey = @"Software\Martin Prikryl\WinSCP 2";
    /// <summary>Most entries read from one key; the rest are reported as a gap.</summary>
    public const int MaxEntries = 2_000;
    private const int MaxAddress = 260, MaxName = 128;
    private const string KeyTime = "key last written", NoTime = "no time of its own (the key does not say which entry is the newest)";

    /// <param name="Host">The computer, "" when the text has not the form of an address.</param>
    /// <param name="Said">The sentence up to where the trace is kept.</param>
    private sealed record Reached(string Tool, bool Started, string Address, string Host, int Port, string User, RawKey Key, string ValueName, DateTime? Written, string TimeSemantics, string Said, string DoesNotSay)
    {
        public int Place { get; init; } = -1;
        public string Session { get; init; } = "";
        public string Protocol { get; init; } = "";
        public bool Password { get; init; }
    }

    private sealed class Unread { public int Damaged, Keys; public bool Capped; }

    /// <summary>One row for each computer in each place. <paramref name="account"/> is "" when it is not known whose hive it is: then nothing is said about a person.</summary>
    public static void Read(RawRegistry reg, string account, EvidenceItem item, IEventSink sink, ParseResult result, CancellationToken ct)
    {
        foreach (var (tool, rows) in new (string, Func<RawRegistry, Unread, IEnumerable<Reached>>)[] { (RemoteDesktop, DesktopRows), (NetworkDrive, DriveRows), (Putty, PuttyRows), (WinScp, WinScpRows) })
        {
            var unread = new Unread();
            foreach (var r in rows(reg, unread))
            {
                ct.ThrowIfCancellationRequested();
                sink.Add(Event(r, account, item));
                result.Records++;
            }
            if (unread.Damaged > 0)
            {
                result.MalformedRecords += unread.Damaged;
                result.Gaps.Add(new EvidenceGap(EventSource, EvidenceStatus.Partial, $"{RoText.Count(unread.Damaged, "intrare", "intrări")} din registrul contului ({tool}) nu {(unread.Damaged == 1 ? "a putut fi citită" : "au putut fi citite")} (date corupte sau de altă formă)",
                    "Pot lipsi adrese ale unor calculatoare la care s-a pornit o conexiune", "Alt exemplar al registrului (copie de umbră, copie de rezervă)", "Posibil, din alt exemplar"));
            }
            if (unread.Keys > 0)
            {
                result.MalformedRecords += unread.Keys;
                result.Gaps.Add(new EvidenceGap(EventSource, EvidenceStatus.Partial, $"{RoText.Count(unread.Keys, "cheie", "chei")} din registrul contului ({tool}) nu {(unread.Keys == 1 ? "a putut fi citită, cu tot ce este în ea" : "au putut fi citite, cu tot ce este în ele")} (date corupte)",
                    "Lipsesc adrese ale unor calculatoare la care s-a pornit o conexiune", "Alt exemplar al registrului (copie de umbră, copie de rezervă)", "Posibil, din alt exemplar"));
            }
            if (unread.Capped)
                result.Gaps.Add(new EvidenceGap(EventSource, EvidenceStatus.Partial, $"peste {RoText.Number(MaxEntries)} de intrări într-o cheie ({tool}); restul nu au fost citite",
                    "Adresele de după limită lipsesc din cronologie", "Citirea cheii din registrul copiat, cu altă unealtă", "Posibil"));
        }
    }

    /// <summary>The computers that a connection was started to, a row for each trace; a saved address is not one. It reads only what a reopened case keeps.</summary>
    public static IEnumerable<(string Computer, TimelineEvent Row)> StartedTo(IEnumerable<TimelineEvent> timeline) =>
        timeline.Where(e => e.Source == EventSource && e.EventId == Started).Select(e => (Computer: e.RemoteIp.Length > 0 ? e.RemoteIp : e.Dns, Row: e)).Where(x => x.Computer.Length > 0);

    // ---- Remote Desktop: Default (MRU0 = the newest) and Servers\<address>; the same address in both is one computer ----

    private static IEnumerable<Reached> DesktopRows(RawRegistry reg, Unread unread)
    {
        var servers = new Dictionary<string, RawKey>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, name) in Children(reg, RemoteDesktopKey + @"\Servers", unread)) servers.TryAdd(name.Trim(), key);
        var said = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (Open(reg, RemoteDesktopKey + @"\Default", unread) is { } list)
            foreach (var (value, place) in Limited(list.Values.Select(v => (Value: v, Place: PlaceOf(v.Name))).Where(x => x.Place >= 0).OrderBy(x => x.Place), unread))
            {
                var address = TextOf(value, MaxAddress);
                if (address.Length == 0) { if (value.Data.Length > 2) unread.Damaged++; continue; }
                if (!said.Add(address)) continue;
                yield return servers.TryGetValue(address, out var server) ? Desktop(address, server, "UsernameHint", server.LastWriteUtc, KeyTime, place)
                    : place == 0 ? Desktop(address, list, value.Name, list.LastWriteUtc, RemoteDesktop + ": key last written (time of the newest entry)", place)
                    : Desktop(address, list, value.Name, null, RemoteDesktop + ": no time of its own (only the newest entry has the key time)", place);
            }
        foreach (var (address, key) in servers)
            if (said.Add(address)) yield return Desktop(address, key, "UsernameHint", key.LastWriteUtc, KeyTime, -1);
    }

    private static Reached Desktop(string address, RawKey key, string valueName, DateTime? written, string time, int place)
    {
        var (host, port) = HostOf(address);
        return new(RemoteDesktop, true, address, host, port, valueName == "UsernameHint" ? TextOf(key.Value(valueName), MaxName) : "", key, valueName, written, time,
            "Conexiune pornită de la această stație prin Remote Desktop spre ", "Nu arată dacă a reușit") { Place = place };
    }

    /// <summary>„MRU3” → 3; any other name → -1.</summary>
    private static int PlaceOf(string name) =>
        name.StartsWith("MRU", StringComparison.OrdinalIgnoreCase) && int.TryParse(name.AsSpan(3), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : -1;

    // ---- network drives: Network\<letter>, and the addresses typed in the window that maps them ----

    private static IEnumerable<Reached> DriveRows(RawRegistry reg, Unread unread)
    {
        var mapped = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, name) in Children(reg, DrivesKey, unread))
        {
            var share = TextOf(key.Value("RemotePath"), MaxAddress);
            if (share.Length == 0) continue;
            mapped.Add(share);
            var letter = name.Length == 1 && char.IsAsciiLetter(name[0]) ? char.ToUpperInvariant(name[0]) + ":" : "„" + Shown(name, 16) + "”";
            // UserName is the number 0 when the drive uses the account that is signed in: only a text is a name
            yield return new(NetworkDrive, true, share, ServerOf(share), 0, TextOf(key.Value("UserName"), MaxName), key, "RemotePath", key.LastWriteUtc, KeyTime,
                $"Conexiune pornită de la această stație: unitatea de rețea {letter} spre ", "Nu arată ce fișiere au fost deschise");
        }
        if (Open(reg, MapListKey, unread) is not { } list) yield break;
        var values = new Dictionary<char, RawValue>();
        foreach (var v in list.Values) if (v.Name.Length == 1 && char.IsAsciiLetter(v.Name[0])) values.TryAdd(char.ToLowerInvariant(v.Name[0]), v);
        var order = TextOf(list.Value("MRUList"), 64).ToLowerInvariant().Where(values.ContainsKey).Distinct().ToList();
        foreach (var letter in order.Concat(values.Keys.Order().Except(order)))
        {
            var share = TextOf(values[letter], MaxAddress);
            if (share.Length == 0) { if (values[letter].Data.Length > 2) unread.Damaged++; continue; }
            if (!mapped.Add(share)) continue;
            int place = order.IndexOf(letter);
            yield return new(NetworkDrive, false, share, ServerOf(share), 0, "", list, values[letter].Name, place == 0 ? list.LastWriteUtc : null,
                "Map Network Drive MRU: " + (place == 0 ? "key last written (time of the newest entry)" : "no time of its own (only the newest entry has the key time)"),
                "Adresă din lista ferestrei de conectare a unităților de rețea: ", "Nu arată că s-a pornit o conexiune") { Place = place };
        }
    }

    // ---- PuTTY and WinSCP ----

    private static IEnumerable<Reached> PuttyRows(RawRegistry reg, Unread unread)
    {
        // a value named <type>@<port>:<host> is written when the key of the server is accepted: the server answered
        if (Open(reg, PuttyKey + @"\SshHostKeys", unread) is { } keys)
        {
            var said = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var v in Limited(keys.Values.Where(v => v.Name.Length > 0), unread))
            {
                int at = v.Name.IndexOf('@'), colon = at < 0 ? -1 : v.Name.IndexOf(':', at);
                if (at <= 0 || colon < 0 || colon == v.Name.Length - 1 || !int.TryParse(v.Name.AsSpan(at + 1, colon - at - 1), NumberStyles.None, CultureInfo.InvariantCulture, out var port) || port > ushort.MaxValue) { unread.Damaged++; continue; }
                var address = Unescaped(v.Name[(colon + 1)..]);
                if (!said.Add(port + ":" + address)) continue;   // one server has a key of each type
                yield return new(Putty, true, address, NameOf(address), port, "", keys, v.Name, null, NoTime,
                    "Conexiune pornită de la această stație prin PuTTY spre ", "Cheia unui server se păstrează după ce el a răspuns și cheia a fost acceptată; nu arată cu ce cont s-a intrat");
            }
        }
        foreach (var r in Sessions(reg, Putty, PuttyKey, unread)) yield return r;
    }

    private static IEnumerable<Reached> WinScpRows(RawRegistry reg, Unread unread) => Sessions(reg, WinScp, WinScpKey, unread);

    private static IEnumerable<Reached> Sessions(RawRegistry reg, string tool, string root, Unread unread)
    {
        foreach (var (key, name) in Children(reg, root + @"\Sessions", unread))
        {
            var address = TextOf(key.Value("HostName"), MaxAddress);
            if (address.Length == 0) continue;   // the default settings: no computer
            var user = TextOf(key.Value("UserName"), MaxName);
            // PuTTY keeps „ion@srv01” whole when it was typed so
            if (address.LastIndexOf('@') is > 0 and var at && at < address.Length - 1) (user, address) = (address[..at], address[(at + 1)..]);
            var (host, port) = HostOf(address);
            if (key.Value("PortNumber") is { Type: RawValue.RegDword } p && int.TryParse(p.AsText, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n is > 0 and <= ushort.MaxValue) port = n;
            var session = Shown(Unescaped(name), MaxName);
            // the length alone: what is in it is not read
            var password = key.Value("Password") is { Data.Length: > 2 } ? ", are o parolă salvată" : key.Value("ProxyPassword") is { Data.Length: > 2 } ? ", are o parolă de proxy salvată" : "";
            yield return new(tool, false, address, host, port, user, key, "HostName", key.LastWriteUtc, KeyTime, $"Adresă salvată în {tool}, sesiunea „{session}”{password}: ", "Nu arată că s-a pornit o conexiune")
                { Session = session, Protocol = Shown(TextOf(key.Value("Protocol"), 32), 32), Password = password.Length > 0 };
        }
    }

    // ---- the row ----

    private static TimelineEvent Event(Reached r, string account, EvidenceItem item)
    {
        string address = Shown(r.Address, MaxAddress), user = Shown(r.User, MaxName), owner = Shown(account, MaxName);
        var ip = RemoteToolLogText.ValidIp(r.Host);
        var said = new StringBuilder(r.Said).Append('„').Append(address).Append('”').Append(r.Host.Length == 0 ? NotAnAddress : "");
        if (r.Port > 0 && HostOf(r.Address).Port != r.Port) said.Append(CultureInfo.InvariantCulture, $", portul {r.Port}");
        if (user.Length > 0) said.Append(", cu numele de utilizator „").Append(user).Append('”');
        if (r.Place >= 0) said.Append(CultureInfo.InvariantCulture, $" (poziția {r.Place + 1} în listă)");
        said.Append(owner.Length > 0 ? $"; urma este păstrată în profilul „{owner}”. " : "; urma este păstrată într-un registru de utilizator despre care nu se știe al cui este. ").Append(r.DoesNotSay).Append('.');
        return new TimelineEvent
        {
            Time = r.Written is { } t ? Timestamp.FromUtc(t, t.ToString("o", CultureInfo.InvariantCulture), "registry key LastWriteTime") : Timestamp.Unknown(), TimeSemantics = r.TimeSemantics,
            Source = EventSource, EventId = r.Started ? Started : Saved, Provider = r.Tool, EvidenceId = item.EvidenceId, User = account,
            Dns = ip.Length == 0 ? r.Host : "", RemoteIp = ip, RemotePort = r.Port > 0 ? r.Port : null, Summary = said.ToString(),
            TemporalType = TemporalType.Historical, Classification = Classification.Direct, Confidence = Confidence.Medium,
            Locator = $@"NTUSER\{Shown(r.Key.Path, 1024)}\{Shown(r.ValueName, MaxAddress)}",
            Fields =
            {
                ["Tool"] = r.Tool, ["ConnectionKind"] = r.Started ? "conexiune pornită" : "adresă salvată", ["RemoteAddress"] = address, ["RemoteUserName"] = user, ["SavedSession"] = r.Session, ["Protocol"] = r.Protocol,
                ["SavedPassword"] = r.Password ? "da, nu a fost citită" : "", ["MruPosition"] = r.Place < 0 ? "" : r.Place.ToString(CultureInfo.InvariantCulture), ["Account"] = account,
            },
        };
    }

    /// <summary>Said after a text that is not the name or the address of a computer; the masker hides such a text whole.</summary>
    internal const string NotAnAddress = " (nu are forma unei adrese)";

    // ---- texts written by others ----

    /// <summary>The text of a REG_SZ up to its zero, at most <paramref name="max"/> characters and one; "" when the value is missing or is of another type.</summary>
    private static string TextOf(RawValue? v, int max)
    {
        if (v is not { Type: RawValue.RegSz or RawValue.RegExpandSz }) return "";
        var s = Encoding.Unicode.GetString(v.Data, 0, Math.Min(v.Data.Length & ~1, (max + 1) * 2));
        return (s.IndexOf('\0') is >= 0 and var end ? s[..end] : s).Trim();
    }

    /// <summary>For display: cut, cleaned, and without the quotes that would close the ones of the sentence.</summary>
    public static string Shown(string s, int max) => RemoteToolLogText.Sane(s, max).Replace('„', '"').Replace('”', '"').Replace('“', '"');

    private static readonly Regex Escapes = new("(?:%[0-9A-Fa-f]{2})+", RegexOptions.CultureInvariant, LogAnalyzer.Dfir.RegexDefaults.RuleMatchTimeout);

    /// <summary>„srv%2001” → „srv 01”: PuTTY and WinSCP write the bytes that the registry does not take as %XX, in UTF-8 or in the code page of the station.</summary>
    private static string Unescaped(string name) => Escapes.Replace(name, m =>
    {
        var bytes = Convert.FromHexString(m.Value.Replace("%", "", StringComparison.Ordinal));
        return (System.Text.Unicode.Utf8.IsValid(bytes) ? Encoding.UTF8 : Encoding.Latin1).GetString(bytes);
    });

    /// <summary>„srv01:3390”, „[2001:db8::1]:3390”, „10.0.0.5” → the computer and the port (0 = not written).</summary>
    private static (string Host, int Port) HostOf(string address)
    {
        int colon = address.StartsWith('[') ? address.IndexOf("]:", StringComparison.Ordinal) + 1 : address.IndexOf(':') == address.LastIndexOf(':') ? address.IndexOf(':') : 0;
        return colon > 0 && int.TryParse(address.AsSpan(colon + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var port) && port is > 0 and <= ushort.MaxValue ? (NameOf(address[..colon]), port) : (NameOf(address), 0);
    }

    /// <summary>„\\srv01\date”, „\\srv01@SSL\DavWWWRoot\date” and „https://srv01/date” → „srv01”.</summary>
    private static string ServerOf(string share)
    {
        if (share.StartsWith(@"\\", StringComparison.Ordinal)) return NameOf(share[2..].Split('\\', 2)[0].Split('@', 2)[0]);
        return share.IndexOf("://", StringComparison.Ordinal) is > 0 and var at ? HostOf(share[(at + 3)..].Split('/', 2)[0]).Host : "";
    }

    /// <summary>The text when it is the name or the address of a computer, else "": „=cmd|…” is not one.</summary>
    private static string NameOf(string text) =>
        RemoteToolLogText.ValidIp(text) is { Length: > 0 } ip ? ip
        : text.Length is > 0 and <= 253 && char.IsLetterOrDigit(text[0]) && text.Any(char.IsLetter) && text.All(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '.') ? text : "";

    // ---- reading ----

    private static RawKey? Open(RawRegistry reg, string path, Unread unread)
    {
        try { return reg.OpenKey(path); }
        catch (InvalidDataException) { unread.Keys++; return null; }
    }

    /// <summary>The subkeys of a key; one that cannot be read is counted, the others are still read.</summary>
    private static IEnumerable<(RawKey Key, string Name)> Children(RawRegistry reg, string path, Unread unread)
    {
        if (Open(reg, path, unread) is not { } parent) yield break;
        IReadOnlyList<int> offsets = [];
        try { offsets = reg.ChildOffsets(parent); }
        catch (InvalidDataException) { unread.Keys++; }
        foreach (var offset in Limited(offsets, unread))
        {
            RawKey? child = null;
            try { child = reg.ReadChild(parent, offset); }
            catch (InvalidDataException) { unread.Damaged++; }
            if (child is not null) yield return (child, child.Path[(parent.Path.Length + 1)..]);
        }
    }

    private static IEnumerable<T> Limited<T>(IEnumerable<T> all, Unread unread)
    {
        int n = 0;
        foreach (var x in all)
        {
            if (++n > MaxEntries) { unread.Capped = true; yield break; }
            yield return x;
        }
    }
}
