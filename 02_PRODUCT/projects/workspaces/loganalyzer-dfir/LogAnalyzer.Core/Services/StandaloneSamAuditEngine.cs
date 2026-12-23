using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.Devices;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Registers;

namespace LogAnalyzer.Core.Services
{
    /// <summary>
    /// „Conturi locale și USB”: what the events say about the local accounts, the group of administrators, the audit policy, the storage media and the rights given at
    /// logon. Every fact comes from the named fields of an event (<see cref="EventFacts"/>); an event without the field is not counted. A row says what was seen, who did
    /// it and what it does not prove. What Windows writes by itself (rights at every administrator logon, the audit policy set by SYSTEM) is information, not a warning.
    /// </summary>
    public class StandaloneSamAuditEngine
    {
        /// <summary>The category of the rows about disks, sticks and phones; every other row is about the accounts and the logs of the station.</summary>
        public const string StorageCategory = "Medii de stocare";
        private const string AccountCategory = "Conturi și grupuri locale", LogCategory = "Audit și jurnale", RightsCategory = "Drepturi la autentificare";

        /// <summary>Approved accounts and maintenance windows from the procedure profile; null = none defined. Planned work is information and is not counted.</summary>
        public LogMaintenancePolicy? MaintenancePolicy { get; set; }

        /// <summary>The kinds of events the rules and the counters below read.</summary>
        public static readonly int[] EventIds = [400, 410, 1102, 2003, 2100, 2102, 4672, 4719, 4720, 4726, 4732, 4733, 6416, 20001, 20003, 20110];

        /// <summary>The kinds that hold both the name and the SID of an account (<see cref="EventFacts.NamesOfAccounts"/>).</summary>
        public static readonly int[] NamingEventIds = [4624, 4672, 4688, 4720, 4722, 4738];

        /// <summary>
        /// Of a log of any length, oldest first, the events that change something in <see cref="Analyze"/> or <see cref="GetSummary"/>: both give from them what they give from the whole log.
        /// </summary>
        /// <param name="naming">The events of the same log that name accounts (<see cref="NamingEventIds"/>), read only when a change of the group of administrators gives a SID without a name; null = <paramref name="events"/>.</param>
        public static RelevantEvents Relevant(IEnumerable<ParsedEvent> events, IEnumerable<ParsedEvent>? naming = null, int limit = RelevantEvents.Limit)
        {
            var kept = RelevantEvents.Of(Chosen(events), limit);
            var unnamed = AdministratorChanges(kept).Where(x => x.Change.Member is null && x.Change.MemberSid.Length > 0).Select(x => x.Change.MemberSid).ToHashSet(StringComparer.OrdinalIgnoreCase);
            return unnamed.Count == 0 ? kept : kept.WithNames(EventFacts.NamesOfAccounts((naming ?? events).Where(e => EventFields.Xml(e.XmlData, SidField(e)) is { } sid && unnamed.Contains(sid))));
        }

        /// <summary>The field in which an event of <see cref="NamingEventIds"/> holds the SID.</summary>
        private static string SidField(ParsedEvent e) => e.EventId switch { 4720 or 4722 or 4738 => "TargetSid", 4624 => "TargetUserSid", _ => "SubjectUserSid" };

        private static IEnumerable<(ParsedEvent Event, int Kind)> Chosen(IEnumerable<ParsedEvent> events)
        {
            bool device = false;
            foreach (var e in events)
            {
                var node = EventFacts.Device(e);
                // the first device of any kind says that the log has a source of them: only then „no USB stick” was looked for
                if (e.EventId is 1102 || e.EventId == 4719 && EventFacts.From(e, "Security") || e.EventId is 4720 or 4726 && IsLocalAccount(e) || node is not null && (!device || node.IsUsbStorage || node.IsOtherStorage)
                    || e.EventId is 4732 or 4733 && AdministratorChanges([e]).Any() || e.EventId == 4672 && SpecialRights([e]).Any()) yield return (e, e.EventId);
                device |= node is not null;
            }
        }

        public StandaloneSamSummary GetSummary(IEnumerable<ParsedEvent> events)
        {
            var list = events?.ToList() ?? [];
            return new StandaloneSamSummary
            {
                LocalAccountsCreated = list.Count(e => e.EventId == 4720 && IsLocalAccount(e)),
                LocalAccountsDeleted = list.Count(e => e.EventId == 4726 && IsLocalAccount(e)),
                LocalAdminGroupModifications = AdministratorChanges(list).Count(),
                AuditPolicyTamperingCount = PolicyChanges(list).Count(c => c.Assessed.Severity >= Severity.Medium) + LogClears(list).Count(c => c.Rank >= 2),
                UsbStorageEventsCount = StorageDevices(list).Count(d => d.OnUsb),
                HighPrivilegeAssignmentsCount = SpecialRights(list).Count(),
            };
        }

        public List<StandaloneSamFinding> Analyze(IEnumerable<ParsedEvent> events)
        {
            var list = events?.ToList() ?? [];
            var findings = new List<StandaloneSamFinding>();
            findings.AddRange(OfAdministrators(list, (events as RelevantEvents)?.NameOf));
            findings.AddRange(OfAccounts(list));
            findings.AddRange(OfAuditPolicy(list));
            findings.AddRange(OfClearedLog(list));
            findings.AddRange(OfDevices(StorageDevices(list)));
            findings.AddRange(OfRights(list));
            return ReportRows.GravestFirst(findings, f => f.Severity);
        }

        // ---------------------------------------------------------------- the group of administrators

        /// <summary>4732 / 4733 on S-1-5-32-544; the name of the group is translated on a Romanian or German Windows, and „Hyper-V Administrators” is another group.</summary>
        private static IEnumerable<(ParsedEvent Event, EventFacts.GroupChange Change)> AdministratorChanges(IEnumerable<ParsedEvent> events) =>
            events.Where(e => e.EventId is 4732 or 4733).Select(e => (Event: e, Change: EventFacts.Membership(e))).Where(x => x.Change is { IsAdministrators: true }).Select(x => (x.Event, x.Change!));

        private static IEnumerable<StandaloneSamFinding> OfAdministrators(List<ParsedEvent> events, Func<string, string?>? names)
        {
            foreach (var g in AdministratorChanges(events).GroupBy(x => (x.Event.MachineName, x.Change.Added, Member: x.Change.MemberSid.Length > 0 ? x.Change.MemberSid : x.Change.Member, x.Change.By)))
            {
                var (first, change) = g.First();
                var seen = g.Select(x => x.Event).ToList();
                var name = change.Member ?? (names ??= EventFacts.NamesOfAccounts(events))(change.MemberSid);
                var member = EventRules.MemberOf(change, name) + (change.MemberSid.Length > 0 ? $" (SID {change.MemberSid})" : "");
                var group = change.Group is null ? "grupul administratorilor" : $"grupul „{EventFacts.Shown(change.Group, 120)}”";
                yield return new StandaloneSamFinding
                {
                    Category = AccountCategory,
                    FindingType = change.Added ? "Cont adăugat în grupul local Administrators" : "Cont scos din grupul local Administrators",
                    Severity = change.Added ? "Medium" : "Low",
                    MitreTechniqueId = change.Added ? "T1098" : "",
                    TargetAccountOrResource = EventFacts.Shown(name ?? (change.MemberSid.Length > 0 ? $"cont cu SID {change.MemberSid}" : "cont nenumit în eveniment"), 120),
                    SourceProcessOrDevice = change.By is null ? "contul care a făcut schimbarea nu apare" : $"schimbare făcută de {EventFacts.Shown(change.By, 120)}",
                    Description = $"{EventRules.On(first)} {member} a fost {(change.Added ? "adăugat în" : "scos din")} {group} (SID {EventFacts.AdministratorsSid}){EventRules.By(first)}: Security {first.EventId}, {When(seen)}. "
                                  + (change.Added ? "Membrii acestui grup au drepturi depline pe calculator. " : "") + "Schimbările de grup sunt și muncă obișnuită de administrare.",
                    RemediationActionRo = change.Added ? "Verificați dacă există o cerere aprobată pentru acest cont; dacă nu există, scoateți contul din grup." : "Verificați dacă există o cerere aprobată pentru această schimbare.",
                    Timestamp = Last(seen),
                };
            }
        }

        // ---------------------------------------------------------------- local accounts

        /// <summary>A local account carries the name of its computer; an account of the domain (on a domain controller) is not one of the station.</summary>
        private static bool IsLocalAccount(ParsedEvent e) =>
            EventFacts.From(e, "Security") && (EventFacts.Field(e, "TargetDomainName", "Account Domain", e.EventId == 4720 ? "New Account" : "Target Account") is not { } domain || EventRules.IsThisComputer(domain, e.MachineName));

        private static IEnumerable<StandaloneSamFinding> OfAccounts(List<ParsedEvent> events)
        {
            foreach (var e in events.Where(e => e.EventId is 4720 or 4726 && IsLocalAccount(e)))
            {
                bool created = e.EventId == 4720;
                var name = EventFacts.Field(e, "TargetUserName", "Account Name", created ? "New Account" : "Target Account");
                yield return new StandaloneSamFinding
                {
                    Category = AccountCategory,
                    FindingType = created ? "Cont local creat" : "Cont local șters",
                    Severity = created ? "Medium" : "Low",
                    MitreTechniqueId = created ? "T1136.001" : "",
                    TargetAccountOrResource = name is null ? "cont nenumit în eveniment" : EventFacts.Shown(name, 120),
                    SourceProcessOrDevice = EventFacts.Actor(e) is { } by ? $"schimbare făcută de {EventFacts.Shown(by, 120)}" : "contul care a făcut schimbarea nu apare",
                    Description = $"{EventRules.On(e)} {(name is null ? "un cont local" : $"contul local „{EventFacts.Shown(name, 120)}”")} a fost {(created ? "creat" : "șters")}{EventRules.By(e)}: Security {e.EventId}, {When([e])}. " +
                                  $"{(created ? "Crearea" : "Ștergerea")} conturilor este și muncă obișnuită de administrare.",
                    RemediationActionRo = created ? "Verificați dacă există o cerere aprobată pentru acest cont; dacă nu există, dezactivați-l și păstrați-l pentru verificări." : "Verificați dacă există o cerere aprobată pentru ștergere.",
                    Timestamp = e.TimeCreated,
                };
            }
        }

        // ---------------------------------------------------------------- the audit policy and the security log

        private IEnumerable<EventRules.PolicyChange> PolicyChanges(IEnumerable<ParsedEvent> events) =>
            events.Where(e => e.EventId == 4719 && EventFacts.From(e, "Security")).Select(e => EventRules.PolicyChangeOf(e, MaintenancePolicy));

        private IEnumerable<StandaloneSamFinding> OfAuditPolicy(List<ParsedEvent> events)
        {
            // one row for what one account changed: a policy is applied subcategory by subcategory, with an event for each
            foreach (var g in PolicyChanges(events).GroupBy(c => (c.Event.MachineName, c.Actor, c.Assessed.Severity)))
            {
                var c = g.First();
                var seen = g.Select(x => x.Event).ToList();
                var stopped = g.Where(x => x.Removes).ToList();
                var names = stopped.Select(x => x.Subcategory).Where(n => n.Length > 0).Distinct().ToList();
                var what = stopped.Count == 0 ? "Schimbările nu opresc înregistrarea vreunei categorii de evenimente."
                    : $"{RoText.Capitalize(RoText.CountFem(stopped.Count, "schimbare oprește", "schimbări opresc"))} înregistrarea unor evenimente"
                      + (names.Count == 0 ? "." : $" (categorii, cu numele din Windows: {string.Join(", ", names.Take(5))}{(names.Count > 5 ? $" și încă {names.Count - 5}" : "")}).");
                bool planned = c.Assessed.Lifecycle == LogClearLifecycle.Routine;
                yield return new StandaloneSamFinding
                {
                    Category = LogCategory,
                    FindingType = EventRules.PolicyChangeTitle,
                    Severity = c.Assessed.Severity.ToString(),
                    MitreTechniqueId = c.Technique,
                    TargetAccountOrResource = "Politica de audit a stației",
                    SourceProcessOrDevice = c.Actor.Length > 0 ? $"schimbare făcută de {EventFacts.Shown(c.Actor, 120)}" : "contul care a făcut schimbarea nu apare",
                    Description = $"{EventRules.On(c.Event)} politica de audit a fost schimbată{EventRules.By(c.Event)}: Security 4719, {When(seen)}. {what} "
                                  + (c.ByWindows ? "Schimbarea este făcută de Windows însuși, cum se întâmplă la aplicarea politicii de grup; un program pornit cu drepturile sistemului lasă aceeași urmă." : c.Profile),
                    RemediationActionRo = planned ? "Nu cere o măsură; în caz de îndoială, comparați politica de audit cu cea aprobată pentru stație."
                        : EventRules.PolicyChangeSteps,
                    Timestamp = Last(seen),
                };
            }
        }

        private IEnumerable<(ParsedEvent Event, EventJudgement Judged, int Rank)> LogClears(IEnumerable<ParsedEvent> events) =>
            events.Where(e => e.EventId == 1102).Select(e => (Event: e, Judged: EventRules.Judge(e, MaintenancePolicy))).Where(x => x.Judged is not null).Select(x => (x.Event, x.Judged!, x.Judged!.Rank));

        private IEnumerable<StandaloneSamFinding> OfClearedLog(List<ParsedEvent> events) => LogClears(events).Select(x => new StandaloneSamFinding
        {
            Category = LogCategory,
            FindingType = "Jurnalul de securitate a fost golit",
            Severity = x.Judged.Severity,
            MitreTechniqueId = x.Judged.Technique,
            TargetAccountOrResource = "Jurnalul Security",
            SourceProcessOrDevice = EventFacts.Actor(x.Event) is { } by ? $"golire făcută de {EventFacts.Shown(by, 120)}" : "contul care a făcut golirea nu apare",
            Description = $"{x.Judged.Explanation} Ora: {EventTimeText.Utc(x.Event.TimeCreated)}.",
            RemediationActionRo = x.Rank >= 2 ? "Aflați cine a golit jurnalul și de ce; dacă golirea nu este justificată, păstrați stația neschimbată și căutați o copie a jurnalului (backup, copii de umbră)."
                : "Nu cere o măsură: golirea este planificată după profilul de procedură.",
            Timestamp = x.Event.TimeCreated,
        });

        // ---------------------------------------------------------------- storage media

        private sealed class StorageDevice(string key, string serial)
        {
            public string Key { get; } = key;
            /// <summary>The serial of the first event's id; "" = none of its own.</summary>
            public string Serial { get; } = serial;
            public List<(ParsedEvent Event, EventFacts.ConnectedDevice Node)> Nodes { get; } = [];
            public bool OnUsb => Nodes.Any(n => n.Node.IsUsbStorage);
            /// <summary>The id with the maker and the model, when one of the events has it.</summary>
            public string Id => (Nodes.FirstOrDefault(n => n.Node.Id.StartsWith(@"USBSTOR\", StringComparison.OrdinalIgnoreCase)) is { Node: not null } disk ? disk : Nodes[0]).Node.Id;
        }

        /// <summary>
        /// The storage devices of the events. One stick writes several of them (the USB device, the disk, its volume, the driver): they belong together by the serial, and a
        /// stick without a serial of its own by the time.
        /// </summary>
        private static List<StorageDevice> StorageDevices(IEnumerable<ParsedEvent> events)
        {
            var devices = new List<StorageDevice>();
            var byKey = new Dictionary<string, StorageDevice>(StringComparer.OrdinalIgnoreCase);
            foreach (var e in events)
            {
                if (EventFacts.Device(e) is not { } node || !node.IsUsbStorage && !node.IsOtherStorage) continue;
                var serial = SerialOf(node.Id);
                var key = $"{e.MachineName}|{KeyOf(node.Id, serial)}";
                if (!byKey.TryGetValue(key, out var device)) devices.Add(byKey[key] = device = new StorageDevice(key, serial));
                device.Nodes.Add((e, node));
            }
            JoinUnnamedStation(devices);
            // without a serial Windows makes up unrelated ids for the USB device and for its disk
            var usbs = devices.Where(d => d.Key.Contains(@"|ID|USB\", StringComparison.OrdinalIgnoreCase)).ToList();
            if (usbs.Count == 0) return devices;
            // the disks of one station without a serial, by the time of their events: the first of the list that has one within two minutes takes the USB device
            var order = new Dictionary<StorageDevice, int>(devices.Count);
            foreach (var d in devices) order[d] = order.Count;
            var disks = new Dictionary<string, SortedSet<(long Ticks, int Order)>>(StringComparer.OrdinalIgnoreCase);
            void Index(StorageDevice disk, string machine, IEnumerable<(ParsedEvent Event, EventFacts.ConnectedDevice Node)> nodes)
            {
                if (!disks.TryGetValue(machine, out var times)) disks[machine] = times = [];
                foreach (var n in nodes) times.Add((n.Event.TimeCreated.Ticks, order[disk]));
            }
            foreach (var d in devices)
                if (d.Key.Contains("|ID|USBSTOR", StringComparison.OrdinalIgnoreCase)) Index(d, d.Key[..d.Key.IndexOf('|')], d.Nodes);
            var joined = new HashSet<StorageDevice>();
            long apart = TimeSpan.FromMinutes(2).Ticks;
            foreach (var usb in usbs)
            {
                var machine = usb.Nodes[0].Event.MachineName ?? "";
                if (!disks.TryGetValue(machine, out var times) || times.Count == 0) continue;
                int first = int.MaxValue, lowest = times.Min.Order;
                foreach (var u in usb.Nodes)
                {
                    long at = u.Event.TimeCreated.Ticks;
                    foreach (var (_, o) in times.GetViewBetween((at - apart, 0), (at + apart, int.MaxValue)))
                    {
                        if (o < first) first = o;
                        if (first <= lowest) break;
                    }
                }
                if (first == int.MaxValue) continue;
                var target = devices[first];
                target.Nodes.AddRange(usb.Nodes);
                Index(target, machine, usb.Nodes);
                joined.Add(usb);
            }
            devices.RemoveAll(joined.Contains);
            return devices;
        }

        /// <summary>
        /// A table that does not name the station (the USB history of the registry, loaded as a CSV) and the events of a named one showed the same stick twice (tester T11, 23.12.2026).
        /// The serial is the stick's own: the device of the unnamed station joins the first device of a named station that has it. Two named stations stay two rows.
        /// </summary>
        private static void JoinUnnamedStation(List<StorageDevice> devices)
        {
            if (!devices.Exists(d => NoStation(d.Nodes[0].Event))) return;
            var named = new Dictionary<string, StorageDevice>(StringComparer.OrdinalIgnoreCase);
            foreach (var d in devices)
                if (d.Serial.Length > 0 && !NoStation(d.Nodes[0].Event)) named.TryAdd(d.Serial, d);
            devices.RemoveAll(d =>
            {
                if (!NoStation(d.Nodes[0].Event) || !named.TryGetValue(d.Serial, out var same)) return false;
                same.Nodes.AddRange(d.Nodes);
                return true;
            });
        }

        /// <summary>The source does not say on which station: the same test as <see cref="EventRules.On"/>.</summary>
        private static bool NoStation(ParsedEvent e) => string.IsNullOrWhiteSpace(e.MachineName) || e.MachineName == "necunoscută";

        /// <summary>The serial when the device has one of its own, otherwise its id without the parts that differ between the disk and its volume.</summary>
        private static string KeyOf(string id, string serial)
        {
            if (serial.Length > 0) return "SN|" + serial;
            int at = id.IndexOf("USBSTOR", StringComparison.OrdinalIgnoreCase);
            if (at < 0) return "ID|" + id;
            var node = id[at..].Replace('#', '\\');
            return "ID|" + (node.IndexOf(@"\{", StringComparison.Ordinal) is > 0 and var guid ? node[..guid] : node);
        }

        private static string SerialOf(string id) => MediaRegister.NormalizeSerial(WrittenSerial(id)) is var serial && !DeviceMonitorRules.IsGenericSerial(serial) ? serial : "";

        /// <summary>The parser stops a search after 200 ms of the clock, not of work: on a busy station that happens to an id of 50 characters too. It is asked again; the page is not lost for one stick.</summary>
        private static string WrittenSerial(string id)
        {
            for (int asked = 1; ; asked++)
                try { return SetupApiLogParser.SerialOf(id); }
                catch (RegexMatchTimeoutException) when (asked < 10) { }
        }

        private static readonly System.Buffers.SearchValues<char> PlainSigns = System.Buffers.SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789_&\\.#{}-");

        /// <summary>An id made only of letters, digits and the signs of an id holds nothing to hide or to make visible: it is shown as it is, exactly as <see cref="EventFacts.Shown"/> gives it.</summary>
        private static string ShownId(string id, int max) => id.Length <= max && !id.AsSpan().ContainsAnyExcept(PlainSigns) ? id : EventFacts.Shown(id, max);

        /// <summary>One row for each device. The name of a model is made safe to show once, not once for each stick of that model.</summary>
        private static IEnumerable<StandaloneSamFinding> OfDevices(List<StorageDevice> devices)
        {
            var names = new Dictionary<string, string>(StringComparer.Ordinal);
            return devices.Select(d => OfDevice(d, name => names.TryGetValue(name, out var shown) ? shown : names[name] = EventFacts.Shown(name, 120)));
        }

        private static StandaloneSamFinding OfDevice(StorageDevice d, Func<string, string> shownName)
        {
            var seen = d.Nodes.Select(n => n.Event).ToList();
            var live = d.Nodes.Where(n => n.Node.Where != EventFacts.UsbHistory).Select(n => n.Event).ToList();
            bool joined = !NoStation(seen[0]) && seen.Any(NoStation);
            var (maker, product) = DeviceRules.VendorProduct(d.Id);
            var name = $"{maker} {product}".Trim() is { Length: > 0 } model ? model : d.Nodes.Select(n => n.Node.Name).FirstOrDefault(n => n.Length > 0) ?? d.Id;
            var serial = d.Id == d.Nodes[0].Node.Id ? d.Serial : SerialOf(d.Id);
            bool phone = d.OnUsb && d.Nodes.All(n => n.Node.IsPortable);
            bool driver = d.Nodes.Any(n => n.Event.EventId is 20001 or 20003);
            return new StandaloneSamFinding
            {
                Category = StorageCategory,
                FindingType = !d.OnUsb ? "Disc recunoscut de Windows (evenimentul nu arată că este pe USB)" : phone ? "Dispozitiv portabil USB (telefon, cameră) recunoscut de Windows" : "Mediu de stocare USB recunoscut de Windows",
                Severity = d.OnUsb ? "Medium" : "Info",
                MitreTechniqueId = "",
                TargetAccountOrResource = shownName(name) + (serial.Length > 0 ? $", seria {ShownId(serial, 80)}" : d.OnUsb ? ", fără serie proprie" : ""),
                SourceProcessOrDevice = string.Join(", ", d.Nodes.Select(n => n.Node.Where).Distinct()),
                Description = (live.Count > 0 ? $"{EventRules.On(live[0])} Windows a înregistrat dispozitivul{(live.Count > 1 ? $" în {RoText.Count(live.Count, "eveniment", "evenimente")}," : "")} {Between(live)}. "
                                  : $"{EventRules.On(seen[0])} dispozitivul apare în istoricul USB din registrul Windows; ora conectării nu este cunoscută (ora din tabel este cea a colectării). ")
                              + $"Identificatorul: „{ShownId(d.Id, 200)}”. "
                              + (joined ? "Aceeași serie apare și într-un tabel care nu numește stația; este numărat o singură dată. " : "")
                              + (driver ? "Windows a instalat driverul pentru el, ceea ce face de obicei la prima conectare a unui dispozitiv. " : "")
                              + (d.OnUsb ? $"{(live.Count > 0 ? "Evenimentele arată conectarea" : "Istoricul arată că a fost conectat")}, nu ce fișiere s-au citit sau s-au copiat." : "Poate fi și discul intern al stației."),
                RemediationActionRo = !d.OnUsb ? "Dacă discul nu este al stației, aflați cine l-a conectat."
                    : serial.Length > 0 ? "Comparați seria cu registrul mediilor de stocare aprobate; dacă dispozitivul nu este în registru, aflați cine l-a conectat."
                    : "Dispozitivul nu are serie proprie: identificați-l fizic și comparați-l cu registrul mediilor de stocare aprobate.",
                Timestamp = Last(live.Count > 0 ? live : seen),
            };
        }

        // ---------------------------------------------------------------- rights given at logon

        private static readonly string[] Special = ["SeDebugPrivilege", "SeTcbPrivilege"];
        private static readonly Regex Privilege = new(@"\bSe[A-Z][A-Za-z]+Privilege\b", RegexOptions.CultureInvariant);

        /// <summary>
        /// 4672: Windows writes it at every logon of an account with administrator rights and lists the rights the account holds. Windows' own accounts are left out. Without
        /// the XML the list is read from the message: the names of the rights are the same in every language.
        /// </summary>
        private static IEnumerable<(ParsedEvent Event, string Account, string Rights)> SpecialRights(IEnumerable<ParsedEvent> events)
        {
            foreach (var e in events.Where(e => e.EventId == 4672 && EventFacts.From(e, "Security")))
            {
                var held = Privilege.Matches(EventFacts.Field(e, "PrivilegeList") ?? (EventFields.HasXml(e) ? "" : e.Message ?? "")).Select(m => m.Value).ToHashSet(StringComparer.Ordinal);
                var rights = Special.Where(held.Contains).ToList();
                var account = EventFacts.Actor(e) ?? "";
                if (rights.Count == 0 || EventFacts.IsSystemAccount(EventFacts.Field(e, "SubjectUserSid"), account) || PlainStory.IsOwnMachineAccount(account, e.MachineName ?? "")) continue;
                yield return (e, account, string.Join(", ", rights));
            }
        }

        private static IEnumerable<StandaloneSamFinding> OfRights(List<ParsedEvent> events)
        {
            foreach (var g in SpecialRights(events).GroupBy(x => (x.Event.MachineName, Account: x.Account.ToUpperInvariant(), x.Rights)))
            {
                var (first, account, rights) = g.First();
                var seen = g.Select(x => x.Event).ToList();
                yield return new StandaloneSamFinding
                {
                    Category = RightsCategory,
                    FindingType = $"Drepturi speciale atribuite la autentificare ({rights})",
                    Severity = "Info",
                    MitreTechniqueId = "",
                    TargetAccountOrResource = account.Length > 0 ? EventFacts.Shown(account, 120) : "cont nenumit în eveniment",
                    SourceProcessOrDevice = "Security 4672, la autentificare",
                    Description = $"{EventRules.On(first)} {(account.Length > 0 ? $"contul „{EventFacts.Shown(account, 120)}”" : "un cont")} a primit la autentificare {rights}: {When(seen)}. " +
                                  "Windows scrie acest eveniment la fiecare autentificare a unui cont cu drepturi de administrator. El arată ce drepturi are contul, nu că au fost folosite.",
                    RemediationActionRo = "Verificați dacă acest cont trebuie să aibă drepturi de administrator pe stație.",
                    Timestamp = Last(seen),
                };
            }
        }

        // ----------------------------------------------------------------

        private static DateTime Last(IEnumerable<ParsedEvent> events) => events.Max(e => e.TimeCreated);

        /// <summary>„la …” or „între … și …”.</summary>
        private static string Between(IReadOnlyCollection<ParsedEvent> events)
        {
            string first = EventTimeText.Utc(events.Min(e => e.TimeCreated)), last = EventTimeText.Utc(Last(events));
            return first == last ? $"la {last}" : $"între {first} și {last}";
        }

        /// <summary>„la …” for one event, „de 3 ori, între … și …” for more.</summary>
        private static string When(IReadOnlyCollection<ParsedEvent> events) => events.Count == 1 ? Between(events) : $"de {RoText.Times(events.Count)}, {Between(events)}";
    }
}
