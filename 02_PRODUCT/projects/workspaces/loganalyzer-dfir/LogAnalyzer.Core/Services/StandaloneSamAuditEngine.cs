using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.Devices;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Policy;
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
            findings.AddRange(OfAdministrators(list));
            findings.AddRange(OfAccounts(list));
            findings.AddRange(OfAuditPolicy(list));
            findings.AddRange(OfClearedLog(list));
            findings.AddRange(StorageDevices(list).Select(OfDevice));
            findings.AddRange(OfRights(list));
            return findings;
        }

        // ---------------------------------------------------------------- the group of administrators

        /// <summary>4732 / 4733 on S-1-5-32-544; the name of the group is translated on a Romanian or German Windows, and „Hyper-V Administrators” is another group.</summary>
        private static IEnumerable<(ParsedEvent Event, EventFacts.GroupChange Change)> AdministratorChanges(IEnumerable<ParsedEvent> events) =>
            events.Where(e => e.EventId is 4732 or 4733).Select(e => (Event: e, Change: EventFacts.Membership(e))).Where(x => x.Change is { IsAdministrators: true }).Select(x => (x.Event, x.Change!));

        private static IEnumerable<StandaloneSamFinding> OfAdministrators(List<ParsedEvent> events)
        {
            Func<string, string?>? names = null;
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

        private sealed record PolicyChange(ParsedEvent Event, string Actor, bool ByWindows, bool Removes, string Subcategory, LogClearAssessmentItem Assessed);

        private IEnumerable<PolicyChange> PolicyChanges(IEnumerable<ParsedEvent> events)
        {
            foreach (var e in events.Where(e => e.EventId == 4719 && EventFacts.From(e, "Security")))
            {
                var changes = EventFacts.Field(e, "AuditPolicyChanges", "Changes", "Audit Policy Change") ?? "";
                // %%8448 / %%8450: the recording of successes / failures was removed; the English message has the words instead
                bool removes = changes.Contains("%%8448", StringComparison.Ordinal) || changes.Contains("%%8450", StringComparison.Ordinal) || !EventFields.HasXml(e) && changes.Contains("removed", StringComparison.OrdinalIgnoreCase);
                var user = EventFacts.Field(e, "SubjectUserName", "Account Name", "Subject") ?? "";
                var assessed = LogClearAssessment.AssessAuditPolicyChange(new AuditPolicyChangeEvent(new DateTimeOffset(EventTimeText.ToUtc(e.TimeCreated)), user,
                    EventFacts.Field(e, "SubjectDomainName", "Account Domain", "Subject") ?? "", EventFacts.Field(e, "SubjectUserSid") ?? "", removes ? "%%8448" : ""), MaintenancePolicy);
                yield return new PolicyChange(e, EventFacts.Actor(e) ?? "", EventFacts.IsSystemAccount(EventFacts.Field(e, "SubjectUserSid"), user) || user.EndsWith('$'), removes, SubcategoryName(EventFacts.Field(e, "SubcategoryGuid", "Subcategory GUID", "Audit Policy Change")), assessed);
            }
        }

        private static string SubcategoryName(string? guid) => Guid.TryParse(guid?.Trim('{', '}'), out var id) ? AuditSubcategories.ByName.FirstOrDefault(p => p.Value == id).Key ?? "" : "";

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
                    FindingType = "Auditarea Windows schimbată (politica de audit)",
                    Severity = c.Assessed.Severity.ToString(),
                    MitreTechniqueId = c.Assessed.Severity >= Severity.Medium && stopped.Count > 0 ? "T1562.002" : "",
                    TargetAccountOrResource = "Politica de audit a stației",
                    SourceProcessOrDevice = c.Actor.Length > 0 ? $"schimbare făcută de {EventFacts.Shown(c.Actor, 120)}" : "contul care a făcut schimbarea nu apare",
                    Description = $"{EventRules.On(c.Event)} politica de audit a fost schimbată{EventRules.By(c.Event)}: Security 4719, {When(seen)}. {what} "
                                  + (c.ByWindows ? "Schimbarea este făcută de Windows însuși, cum se întâmplă la aplicarea politicii de grup; un program pornit cu drepturile sistemului lasă aceeași urmă."
                                     : planned ? "După profilul de procedură, schimbarea este planificată: cont aprobat, în fereastra de mentenanță."
                                     : c.Assessed.Lifecycle == LogClearLifecycle.Unexpected ? "Schimbarea nu se potrivește cu profilul de mentenanță."
                                     : "Nu există profil de procedură care să arate dacă schimbarea a fost planificată."),
                    RemediationActionRo = planned ? "Nu cere o măsură; în caz de îndoială, comparați politica de audit cu cea aprobată pentru stație."
                        : "Aflați cine a cerut schimbarea și comparați politica de audit cu cea aprobată pentru stație; dacă nu este justificată, readuceți politica aprobată.",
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

        private sealed class StorageDevice(string key)
        {
            public string Key { get; } = key;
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
                var key = $"{e.MachineName}|{KeyOf(node.Id)}";
                if (!byKey.TryGetValue(key, out var device)) devices.Add(byKey[key] = device = new StorageDevice(key));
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
            var named = new Dictionary<string, StorageDevice>(StringComparer.OrdinalIgnoreCase);
            foreach (var d in devices)
                if (!NoStation(d.Nodes[0].Event) && SerialOf(d.Nodes[0].Node.Id) is { Length: > 0 } serial) named.TryAdd(serial, d);
            devices.RemoveAll(d =>
            {
                if (!NoStation(d.Nodes[0].Event) || !named.TryGetValue(SerialOf(d.Nodes[0].Node.Id), out var same)) return false;
                same.Nodes.AddRange(d.Nodes);
                return true;
            });
        }

        /// <summary>The source does not say on which station: the same test as <see cref="EventRules.On"/>.</summary>
        private static bool NoStation(ParsedEvent e) => string.IsNullOrWhiteSpace(e.MachineName) || e.MachineName == "necunoscută";

        /// <summary>The serial when the device has one of its own, otherwise its id without the parts that differ between the disk and its volume.</summary>
        private static string KeyOf(string id)
        {
            var serial = SerialOf(id);
            if (serial.Length > 0) return "SN|" + serial;
            int at = id.IndexOf("USBSTOR", StringComparison.OrdinalIgnoreCase);
            if (at < 0) return "ID|" + id;
            var node = id[at..].Replace('#', '\\');
            return "ID|" + (node.IndexOf(@"\{", StringComparison.Ordinal) is > 0 and var guid ? node[..guid] : node);
        }

        private static string SerialOf(string id) => MediaRegister.NormalizeSerial(SetupApiLogParser.SerialOf(id)) is var serial && !DeviceMonitorRules.IsGenericSerial(serial) ? serial : "";

        private static StandaloneSamFinding OfDevice(StorageDevice d)
        {
            var seen = d.Nodes.Select(n => n.Event).ToList();
            var live = d.Nodes.Where(n => n.Node.Where != EventFacts.UsbHistory).Select(n => n.Event).ToList();
            bool joined = !NoStation(seen[0]) && seen.Any(NoStation);
            var (maker, product) = DeviceRules.VendorProduct(d.Id);
            var name = $"{maker} {product}".Trim() is { Length: > 0 } model ? model : d.Nodes.Select(n => n.Node.Name).FirstOrDefault(n => n.Length > 0) ?? d.Id;
            var serial = SerialOf(d.Id);
            bool phone = d.OnUsb && d.Nodes.All(n => n.Node.IsPortable);
            bool driver = d.Nodes.Any(n => n.Event.EventId is 20001 or 20003);
            return new StandaloneSamFinding
            {
                Category = StorageCategory,
                FindingType = !d.OnUsb ? "Disc recunoscut de Windows (evenimentul nu arată că este pe USB)" : phone ? "Dispozitiv portabil USB (telefon, cameră) recunoscut de Windows" : "Mediu de stocare USB recunoscut de Windows",
                Severity = d.OnUsb ? "Medium" : "Info",
                MitreTechniqueId = "",
                TargetAccountOrResource = EventFacts.Shown(name, 120) + (serial.Length > 0 ? $", seria {EventFacts.Shown(serial, 80)}" : d.OnUsb ? ", fără serie proprie" : ""),
                SourceProcessOrDevice = string.Join(", ", d.Nodes.Select(n => n.Node.Where).Distinct()),
                Description = (live.Count > 0 ? $"{EventRules.On(live[0])} Windows a înregistrat dispozitivul{(live.Count > 1 ? $" în {RoText.Count(live.Count, "eveniment", "evenimente")}," : "")} {Between(live)}. "
                                  : $"{EventRules.On(seen[0])} dispozitivul apare în istoricul USB din registrul Windows; ora conectării nu este cunoscută (ora din tabel este cea a colectării). ")
                              + $"Identificatorul: „{EventFacts.Shown(d.Id, 200)}”. "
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
