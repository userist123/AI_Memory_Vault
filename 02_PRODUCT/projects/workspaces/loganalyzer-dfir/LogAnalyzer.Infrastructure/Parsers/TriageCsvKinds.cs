using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.Json;
using LogAnalyzer.Core.Models;

namespace LogAnalyzer.Infrastructure.Parsers
{
    /// <summary>One row, read only by the names of its columns.</summary>
    internal sealed record CsvRow(IReadOnlyList<string> Header, IReadOnlyDictionary<string, int> Columns, IReadOnlyList<string> Cells)
    {
        /// <summary>The first of the named columns that has a value; empty when none has.</summary>
        public string this[params string[] names]
        {
            get
            {
                foreach (var name in names)
                    if (Columns.TryGetValue(name, out int i) && i < Cells.Count && Cells[i].Length > 0) return Cells[i];
                return "";
            }
        }

        /// <summary>Every written cell with the name of its column, as the file has them.</summary>
        public string AsWritten() => string.Join(" | ", Header.Select((name, i) => i < Cells.Count && Cells[i].Length > 0 ? $"{name}: {Cells[i]}" : null).OfType<string>());
    }

    /// <summary>
    /// A kind of table: what the header must hold (each group: one of its names) and what a row says. A kind with a time column is a table of events:
    /// its rows are placed at their own time or left out.
    /// </summary>
    internal sealed record CsvKind(string Name, string Expected, string[][] Needs, Func<CsvRow, IEnumerable<ParsedEvent>> Rows)
    {
        public string[] TimeColumns { get; init; } = [];
        /// <summary>The tool writes its times in UTC without saying so in the value.</summary>
        public bool TimesAreUtc { get; init; }

        private static string[] Any(params string[] names) => names;

        /// <summary>A cell inside the small XML of a row: escaped, so a cell cannot close its element and hide the rest from the rules (EventFields.Xml decodes it).</summary>
        private static string X(string cell) => WebUtility.HtmlEncode(cell);

        private static ParsedEvent Row(int id, string provider, string message, string? xml, string said) =>
            new() { EventId = id, ProviderName = provider, Level = "Info", Message = message, XmlData = xml, OfficialDescription = said };

        private static IEnumerable<ParsedEvent> One(ParsedEvent row) => [row];
        private static string Or(string value, string instead = "nu este scris în fișier") => value.Length > 0 ? value : instead;

        private static Func<CsvRow, IEnumerable<ParsedEvent>> Plain(string provider, string label, string said) =>
            r => r.AsWritten() is { Length: > 0 } text ? One(Row(0, provider, $"[{label}] {text}", null, said)) : [];

        private static IEnumerable<ParsedEvent> Event(CsvRow r, string id, string provider, string level, string message, string? xml, string said)
        {
            if (!int.TryParse(id, out int number)) return [];
            var row = Row(number, provider, message, xml, said);
            if (level.Length > 0) row.Level = level;
            return One(row);
        }

        /// <summary>The named fields of an EvtxECmd „Payload” (the event data as JSON), back as the XML the rules read.</summary>
        private static string? PayloadXml(string payload)
        {
            if (payload.Length == 0) return null;
            try
            {
                using var json = JsonDocument.Parse(payload);
                // TryGetProperty throws on what is not an object: {"EventData":""}, null, [], a number or a text is a payload without fields
                if (json.RootElement.ValueKind != JsonValueKind.Object || !json.RootElement.TryGetProperty("EventData", out var data) || data.ValueKind != JsonValueKind.Object
                    || !data.TryGetProperty("Data", out var list) || list.ValueKind != JsonValueKind.Array) return null;
                var xml = new StringBuilder("<Event><EventData>");
                foreach (var item in list.EnumerateArray())
                    if (item.ValueKind == JsonValueKind.Object && item.TryGetProperty("@Name", out var name) && item.TryGetProperty("#text", out var text))
                        xml.Append($"<Data Name=\"{WebUtility.HtmlEncode(name.ToString())}\">{WebUtility.HtmlEncode(text.ToString())}</Data>");
                return xml.Append("</EventData></Event>").ToString();
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException) { return null; }
        }

        private static IEnumerable<ParsedEvent> Defender(CsvRow r)
        {
            string setting = r["setting"], value = r["value"];
            if (value.Length == 0) yield break;
            var paths = new List<string>();
            var processes = new List<string>();
            if (setting == "Preference")
            {
                try
                {
                    using var json = JsonDocument.Parse(value);
                    foreach (var (name, into) in new[] { ("ExclusionPath", paths), ("ExclusionProcess", processes) })
                        if (json.RootElement.TryGetProperty(name, out var list))
                            foreach (var item in list.ValueKind == JsonValueKind.Array ? list.EnumerateArray().ToList() : [list])
                                if (item.ValueKind == JsonValueKind.String && item.GetString() is { Length: > 0 } one) into.Add(one);
                }
                catch (Exception ex) when (ex is JsonException or InvalidOperationException) { }
            }
            foreach (var (path, process) in paths.Select(p => (p, "")).Concat(processes.Select(p => ("", p))))
                yield return Exclusion(path, process);
            yield return Row(20105, "Triage-DefenderExclusions", $"[Stare Windows Defender] {setting}: {value}", "<DefenderExclusion><Path></Path><Process></Process></DefenderExclusion>",
                "Rând din tabelele Windows Defender, la momentul colectării.");
        }

        private static ParsedEvent Exclusion(string path, string process) =>
            Row(20105, "Triage-DefenderExclusions", $"[Excludere Windows Defender] Căi excluse: {path} | Procese excluse: {process}",
                $"<DefenderExclusion><Path>{X(path)}</Path><Process>{X(process)}</Process></DefenderExclusion>", "Rând din tabelele Windows Defender, la momentul colectării.");

        private const string Collected = "la momentul colectării.";

        /// <summary>In this order: the first kind whose names are all in the header wins.</summary>
        public static readonly CsvKind[] All =
        [
            new("EvtxECmd", "TimeCreated, EventId, Provider, Computer, PayloadData1", [Any("timecreated"), Any("eventid"), Any("provider"), Any("computer", "channel"), Any("payload", "payloaddata1", "mapdescription")],
                r => Event(r, r["eventid"], r["provider"], r["level"],
                    string.Join(" | ", new[] { r["mapdescription"], r["username"], r["remotehost"], r["payloaddata1"], r["payloaddata2"], r["payloaddata3"], r["payloaddata4"], r["payloaddata5"], r["payloaddata6"], r["executableinfo"] }.Where(v => v.Length > 0)),
                    PayloadXml(r["payload"]), "Rând dintr-un tabel EvtxECmd."))
                { TimeColumns = ["timecreated"], TimesAreUtc = true },
            new("Hayabusa", "Timestamp, RuleTitle, Level, Computer, EventID", [Any("timestamp", "datetime"), Any("ruletitle"), Any("level"), Any("eventid")],
                r =>
                {
                    var row = Row(0, "Triage-Hayabusa", $"[Hayabusa] {r["ruletitle"]} | ID eveniment: {r["eventid"]} | Canal: {r["channel"]} | {r["details"]}", null,
                        "Potrivire găsită de Hayabusa, nu de acest program.");
                    row.Level = r["level"].ToLowerInvariant() switch { "crit" or "critical" => "Critical", "high" => "High", "med" or "medium" => "Warning", _ => "Info" };
                    return One(row);
                }) { TimeColumns = ["timestamp", "datetime"] },
            new("evenimentele exportate de acest program", "Oră (UTC), ID eveniment, Nivel, Sursă, Calculator, Mesaj", [Any("orautc"), Any("ideveniment"), Any("nivel"), Any("sursa"), Any("mesaj")],
                r => Event(r, r["ideveniment"], r["sursa"], r["nivel"], r["mesaj"].Replace(" ⏎ ", "\n"), null, "Rând dintr-un export al acestui program."))
                { TimeColumns = ["orautc"], TimesAreUtc = true },
            new("cronologia exportată de acest program", "Data și ora (UTC), Sursă, Categorie, Descriere", [Any("datasiorautc"), Any("sursa"), Any("categorie"), Any("descriere")],
                Plain("Triage-Cronologie", "Cronologie exportată", "Rând dintr-un export al acestui program.")) { TimeColumns = ["datasiorautc"], TimesAreUtc = true },
            new("registrul exportat de acest program", "Tip hive, Cale cheie, Nume valoare", [Any("tiphive"), Any("calecheie"), Any("numevaloare")],
                Plain("Triage-Registru", "Registru exportat", "Rând dintr-un export al acestui program.")),
            new("alertele exportate de acest program", "Severitate, Tehnică, Titlu", [Any("severitate"), Any("tehnica"), Any("titlu")],
                Plain("Triage-Alerte", "Alertă exportată", "Alertă dintr-un export al acestui program, nu un eveniment al stației.")),
            new("Vizualizatorul de evenimente", "Data și ora, Sursă, ID eveniment",
                [Any("dateandtime", "datasiora", "datasiulora"), Any("source", "sursa"), Any("eventid", "ideveniment", "iddeeveniment", "idulevenimentului")],
                r =>
                {
                    int extra = r.Header.Count;   // the description stands after the last named column
                    var description = string.Join("\n", r.Cells.Skip(extra).Where(c => c.Length > 0));
                    return Event(r, r["eventid", "ideveniment", "iddeeveniment", "idulevenimentului"], r["source", "sursa"], r["level", "nivel"],
                        description.Length > 0 ? description : r["mesaj", "message"] is { Length: > 0 } message ? message : r.AsWritten(), null, "Rând dintr-un export al Vizualizatorului de evenimente.");
                }) { TimeColumns = ["dateandtime", "datasiora", "datasiulora"] },
            new("Prefetch (PECmd)", "ExecutableName, RunCount, LastRun", [Any("executablename"), Any("runcount"), Any("lastrun")],
                r => One(Row(0, "Triage-Prefetch", $"[Prefetch] Program: {r["executablename"]} | Rulări: {Or(r["runcount"])} | Ultima rulare (din fișier): {Or(r["lastrun"])} | Fișier: {r["sourcefilename"]}", null,
                    "Rând dintr-o listă Prefetch."))),
            new("ShimCache (AppCompatCacheParser)", "CacheEntryPosition, Path, LastModifiedTimeUTC", [Any("cacheentryposition"), Any("path"), Any("lastmodifiedtimeutc")],
                r => One(Row(0, "Triage-ShimCache", $"[ShimCache] Fișier: {r["path"]} | Modificarea fișierului (UTC, din fișier): {Or(r["lastmodifiedtimeutc"])}", null,
                    "Fișierul apare în ShimCache. Aceasta nu dovedește că a rulat; ora este a modificării fișierului."))),
            new("Amcache (AmcacheParser)", "FullPath, SHA1, FileKeyLastWriteTimestamp", [Any("fullpath", "path"), Any("sha1"), Any("filekeylastwritetimestamp")],
                r => One(Row(0, "Triage-Amcache", $"[Amcache] Fișier: {r["fullpath", "path"]} | SHA1: {r["sha1"]} | Scriere în Amcache (din fișier): {Or(r["filekeylastwritetimestamp"])}", null,
                    "Fișierul apare în Amcache. Aceasta nu dovedește că a rulat."))),
            new("conexiuni de rețea", "LocalAddress, RemoteAddress", [Any("localaddress"), Any("remoteaddress", "foreignaddress")],
                r =>
                {
                    string local = $"{r["localaddress"]}:{r["localport"]}", remote = $"{r["remoteaddress", "foreignaddress"]}:{r["remoteport"]}", state = r["state"], pid = r["owningprocess", "processid", "pid"];
                    return One(Row(20108, "Triage-Netstat", $"[Conexiune Rețea] {local} -> {remote} | Stare: {state} | PID: {pid}",
                        $"<NetConnection><Local>{X(local)}</Local><Remote>{X(remote)}</Remote><State>{X(state)}</State><PID>{X(pid)}</PID></NetConnection>", "Rând din lista conexiunilor, " + Collected));
                }),
            new("reguli de firewall", "DisplayName, Direction, LocalPort, Program", [Any("displayname"), Any("direction"), Any("localport"), Any("program")],
                r => One(Row(20106, "Triage-FirewallRule", $"[Regulă de firewall] {r["displayname"]} | Direcție: {r["direction"]} | Port local: {r["localport"]} | Program: {r["program"]}",
                    $"<FirewallRule><Name>{X(r["name"])}</Name><Port>{X(r["localport"])}</Port><Program>{X(r["program"])}</Program></FirewallRule>", "Rând din lista regulilor de firewall, " + Collected))),
            new("drivere", "Name, Path, IsSigned", [Any("name"), Any("path", "pathname"), Any("issigned", "signer")], Driver),
            new("activități planificate", "TaskName, Actions (sau Task To Run)", [Any("taskname"), Any("actions", "action", "tasktorun", "taskpath")],
                r =>
                {
                    var action = r["actions", "action", "tasktorun"];
                    if (action.Contains("CimInstance", StringComparison.Ordinal)) action = "";   // what Export-Csv writes for the list itself
                    string name = r["taskname"], runAs = r["runas", "runasuser"];
                    return name.Length == 0 ? [] : One(Row(20103, "Triage-ScheduledTask", $"[Activitate planificată] Nume: {name} | Cale: {r["taskpath"]} | Acțiune: {Or(action)} | Rulează cu contul: {Or(runAs)}",
                        $"<Task><Name>{X(name)}</Name><Action>{X(action)}</Action><RunAs>{X(runAs)}</RunAs></Task>", "Rând din lista activităților planificate, " + Collected));
                }),
            new("procese", "Name (sau ProcessName), PID (sau Id), Path",
                [Any("name", "processname", "imagename"), Any("pid", "id", "processid"), Any("path", "executablepath", "handles", "sessionname", "sessionid", "cpu", "ws", "memusage", "company", "sha256", "commandline")],
                r =>
                {
                    string pid = r["pid", "id", "processid"], name = r["name", "processname", "imagename"], path = r["path", "executablepath"], sha = r["sha256"];
                    return name.Length == 0 ? [] : One(Row(20107, "Triage-ProcessList", $"[Proces activ] PID: {pid} | Nume: {name} | Cale: {Or(path)} | SHA256: {Or(sha)} | Producător: {Or(r["company"])}",
                        $"<Process><PID>{X(pid)}</PID><Name>{X(name)}</Name><Path>{X(path)}</Path><SHA256>{X(sha)}</SHA256></Process>", "Rând din lista proceselor, " + Collected));
                }),
            new("servicii", "Name, DisplayName, Status", [Any("name", "servicename"), Any("displayname"), Any("status", "state", "starttype", "startmode")],
                Plain("Triage-Services", "Serviciu", "Rând din lista serviciilor, " + Collected)),
            new("memoria DNS", "Entry, RecordName, Data", [Any("entry", "recordname"), Any("data", "recordtype")],
                r =>
                {
                    string name = r["recordname", "entry"], data = r["data"];
                    return name.Length == 0 ? [] : One(Row(20101, "Triage-DNSCache", $"[Memoria DNS] Nume: {name} | Răspuns: {data}", $"<DnsEntry><Record>{X(name)}</Record><Data>{X(data)}</Data></DnsEntry>",
                        "Rând din memoria cache a clientului DNS, " + Collected));
                }),
            new("starea Windows Defender", "Setting, Value", [Any("setting"), Any("value")], Defender),
            new("excluderi Windows Defender", "ExclusionPath, ExclusionProcess", [Any("exclusionpath", "exclusionprocess")],
                r => r["exclusionpath"].Length + r["exclusionprocess"].Length == 0 ? [] : One(Exclusion(r["exclusionpath"], r["exclusionprocess"]))),
            new("conturi locale", "Name, Enabled, LastLogon", [Any("name"), Any("enabled"), Any("lastlogon", "passwordlastset", "principalsource")],
                r => One(Row(20104, "Triage-LocalUsers", $"[Cont local] Cont: {r["name"]} | Activ: {Or(r["enabled"])} | Rol de administrator: nu este scris în fișier",
                    $"<Admin><Name>{X(r["name"])}</Name><SID></SID></Admin>", "Rând dintr-un tabel de conturi locale, " + Collected))),
            new("membri ai unui grup local", "Name, PrincipalSource", [Any("name"), Any("principalsource")],
                r => One(Row(20104, "Triage-LocalGroupMembers", $"[Membru al unui grup local; fișierul nu spune care] Cont: {r["name"]} | SID: {Or(r["sid"])} | Sursă: {Or(r["principalsource"])}",
                    $"<Member><Name>{X(r["name"])}</Name><SID>{X(r["sid"])}</SID></Member>", "Rând dintr-un tabel cu membrii unui grup local, " + Collected))),
            new("istoricul PowerShell", "User, Command", [Any("user"), Any("command")],
                r => r["command"].Length == 0 ? [] : One(Row(20109, "Triage-PowerShellHistory", $"[Istoric PowerShell - {r["user"]}] {r["command"]}",
                    $"<PSHistory><User>{X(r["user"])}</User><Command>{X(r["command"])}</Command></PSHistory>", "Rând din istoricul consolei PowerShell (PSReadLine)."))),
            new("istoricul USB", "Device, SerialNumber, FriendlyName", [Any("device"), Any("serialnumber", "friendlyname")],
                r =>
                {
                    string device = r["device"], serial = r["serialnumber"], friendly = r["friendlyname", "device"];
                    return One(Row(20110, "Triage-UsbHistory", $"[USB Stor] Dispozitiv: {friendly} | ID: {device} | Serial: {serial}",
                        $"<UsbDevice><Device>{X(device)}</Device><Serial>{X(serial)}</Serial><FriendlyName>{X(friendly)}</FriendlyName></UsbDevice>", "Dispozitiv de stocare USB montat pe sistem (istoric USBSTOR)."));
                }),
            new("tabela de rutare", "DestinationPrefix, NextHop", [Any("destinationprefix"), Any("nexthop")],
                r => One(Row(20112, "Triage-NetRoutes", $"[Rută Rețea] Destinație: {r["destinationprefix"]} -> Next Hop: {r["nexthop"]} (Interfață: {r["interfacealias"]})",
                    $"<Route><Dest>{X(r["destinationprefix"])}</Dest><NextHop>{X(r["nexthop"])}</NextHop><Interface>{X(r["interfacealias"])}</Interface></Route>", "Tabelă de rutare IP a sistemului, " + Collected))),
            new("chei de pornire automată", "Key, Name, Value", [Any("key"), Any("name"), Any("value")],
                Plain("Triage-RunKeys", "Cheie de pornire automată", "Rând din cheile Run, " + Collected)),
            new("sesiuni active", "SessionName, UserName, State", [Any("sessionname"), Any("username"), Any("state")],
                r => One(Row(20111, "Triage-ActiveSessions", $"[Sesiune Activă] Sesiune: {r["sessionname"]} | Utilizator: {r["username"]} | Stare: {r["state"]}",
                    $"<Session><Name>{X(r["sessionname"])}</Name><User>{X(r["username"])}</User><State>{X(r["state"])}</State></Session>", "Sesiune de utilizator, " + Collected))),
        ];

        /// <summary>The members of the administrators group: the same columns as the members of any group, so only the name our collector gives the file says it (AuditCollector.ps1).</summary>
        public static readonly CsvKind LocalAdmins = new("administratori locali", "Name, SID, PrincipalSource", [Any("name"), Any("principalsource")],
            r => One(Row(20104, "Triage-LocalAdmins", $"[Membru al grupului administratorilor] Cont: {r["name"]} | SID: {Or(r["sid"])} | Sursă: {Or(r["principalsource"])}",
                $"<Admin><Name>{X(r["name"])}</Name><SID>{X(r["sid"])}</SID></Admin>", "Rând dintr-un tabel de conturi locale, " + Collected)));

        private static IEnumerable<ParsedEvent> Driver(CsvRow r)
        {
            string name = r["name"], path = r["path", "pathname"], signer = Or(r["signer"], "-");
            // only what the cell says: without True or False the row says nothing about the signature
            bool? signed = bool.TryParse(r["issigned"], out var value) ? value : null;
            var signature = signed switch { true => "DA", false => "NU", _ => "nu este scris în fișier" };
            return One(Row(20102, "Triage-KernelDriver", $"[Driver] {name} ({r["displayname"]}) | Cale: {path} | Semnătură validă: {signature} | Semnatar: {signer}",
                $"<Driver><Name>{X(name)}</Name><Path>{X(path)}</Path>{(signed is { } s ? $"<IsSigned>{s}</IsSigned>" : "")}<Signer>{X(signer)}</Signer></Driver>", "Rând din lista driverelor, " + Collected));
        }

        /// <summary>A driver list without the signature columns: recognised only with the word in the file name, for the same columns can be other things.</summary>
        public static readonly CsvKind UnsignedDriverList = new("drivere", "Name, DisplayName, Path", [Any("name"), Any("displayname"), Any("path", "pathname")], Driver);
    }
}
