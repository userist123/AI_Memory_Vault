using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Dfir.Language;

namespace LogAnalyzer.Core.Services
{
    /// <summary>
    /// What the Security log of a domain controller shows about tickets (4768, 4769), directory replication (4662) and new controllers (4742, 5137). Every row is read from the
    /// named fields of these events. What controllers, computers and services do all the time is an observation (Info, without an attack technique) or no row at all.
    /// </summary>
    public class KerberosAdAttackEngine
    {
        // the limits of the same rule in the case analysis (KERBEROAST-RC4)
        private static readonly TimeSpan ShortTime = TimeSpan.FromMinutes(10);
        private const int ManyServices = 3, VeryManyServices = 5;

        // the extended rights of directory replication; only the second one gives the passwords
        private const string GetChanges = "1131f6aa-9c07-11d1-f79f-00c04fc2dcd2", GetChangesAll = "1131f6ad-9c07-11d1-f79f-00c04fc2dcd2", GetChangesFiltered = "89e95b76-444d-4c62-991a-0facbeda640c";

        // the account Microsoft Entra Connect creates in the domain for its synchronisation
        private static readonly Regex SynchronisationAccount = new(@"(?:^|\\)MSOL_[0-9a-f]{12}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        // the service names only a domain controller has: the global catalogue and directory replication
        private static readonly string[] ControllerServices = ["GC/", "E3514235-4B06-11D1-AB04-00C04FC2DCD2/"];
        private static readonly Regex ControllerSettings = new(@"^CN=NTDS Settings[^,]*,CN=([^,]+),", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private const string Observation = "Observație";

        // what the CSV reader writes when the table does not name the station (TriageCsvParser.UnknownStation): two events of an unnamed station need not be of the same one
        private const string UnnamedStation = "necunoscută";

        public AdAuditSummary GetSummary(IEnumerable<ParsedEvent> events)
        {
            var summary = new AdAuditSummary();
            if (events == null) return summary;

            var list = events.ToList();
            int Count(int id) => list.Count(e => e.EventId == id && EventFacts.From(e, "Security"));
            summary.TotalAdEventsAnalyzed = list.Count;
            var controllers = Controllers(list);
            // „Administrators” of a domain controller rules the domain; the group with the same SID on a station rules only that station (page „Conturi locale și USB”)
            bool OnController(ParsedEvent e) => ShortName(e.MachineName) is { Length: > 0 } name && name != UnnamedStation && controllers.Contains(name);
            summary.PrivilegedGroupChanges = list.Count(e => e.EventId is 4728 or 4732 or 4756 && EventFacts.Membership(e) is { } change && (RulesTheDomain(change) || change.IsAdministrators && OnController(e)));
            summary.GpoPolicyChanges = Count(4739) + list.Count(e => e.EventId is 5136 or 5137 or 5141 && "groupPolicyContainer".Equals(EventFacts.ObjectClass(e), StringComparison.OrdinalIgnoreCase));
            summary.UserAccountsCreated = Count(4720);
            summary.UserAccountsModified = Count(4738);
            summary.UserAccountsDeleted = Count(4726);
            summary.PasswordResets = Count(4724);
            summary.AccountLockouts = Count(4740);
            summary.KerberosAttacksDetected = Analyze(list).Count(f => f.Severity != "Info");

            return summary;
        }

        public AdAuditSummary GetAuditSummary(IEnumerable<ParsedEvent> events) => GetSummary(events);

        public List<KerberosAdFinding> Analyze(IEnumerable<ParsedEvent> events)
        {
            var findings = new List<KerberosAdFinding>();
            if (events == null) return findings;

            var list = events.ToList();
            var controllers = Controllers(list);

            ServiceTickets(list, findings);
            TicketsWithoutPreAuthentication(list, findings);
            Replication(list, controllers, findings);
            NewControllers(list, controllers, findings);
            return findings;
        }

        public List<KerberosAdFinding> AnalyzeEvents(IEnumerable<ParsedEvent> events) => Analyze(events);

        // ---- 1. RC4 tickets for the accounts of services (T1558.003 only when one account asks for many different ones in a short time)

        private static void ServiceTickets(List<ParsedEvent> list, List<KerberosAdFinding> findings)
        {
            var hits = list.Where(e => e.EventId == 4769).Select(e => (e.TimeCreated, Ticket: EventFacts.Ticket(e)!))
                .Where(x => x.Ticket is { Issued: true, IsRc4: true } t && !t.Service.EndsWith('$') && !t.Service.Equals("krbtgt", StringComparison.OrdinalIgnoreCase) && !t.Service.StartsWith("krbtgt/", StringComparison.OrdinalIgnoreCase))
                .ToList();
            var single = new List<(DateTime TimeCreated, EventFacts.TicketRequest Ticket)>();
            foreach (var g in hits.GroupBy(x => x.Ticket.Account, StringComparer.OrdinalIgnoreCase))
            {
                var busiest = EventSeries.Busiest(g.Select(x => (x.TimeCreated, x.Ticket.Service)), ShortTime);
                if (busiest.Names < ManyServices) { single.AddRange(g); continue; }
                var burst = g.Where(x => EventTimeText.ToUtc(x.TimeCreated) >= busiest.From && EventTimeText.ToUtc(x.TimeCreated) <= busiest.To).ToList();
                var services = burst.Select(x => x.Ticket.Service).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                findings.Add(new KerberosAdFinding
                {
                    Category = RoLabels.Category("Credential Access"),
                    AttackType = "Indiciu de Kerberoasting: tichete RC4 pentru multe conturi de serviciu, cerute de același cont",
                    Severity = busiest.Names >= VeryManyServices ? "High" : "Medium",
                    TargetAccount = Several(services),
                    ClientIp = Several(burst.Select(x => x.Ticket.Address)),
                    MitreTechniqueId = "T1558.003",
                    Description = $"Contul {g.Key} a primit, în cel mult {RoText.Minutes(ShortTime.TotalMinutes)} ({EventSeries.Period([busiest.From, busiest.To])}), tichete cu criptare RC4 pentru "
                        + $"{RoText.Count(busiest.Names, "cont de serviciu", "conturi de serviciu diferite")} (EID 4769, câmpurile ServiceName și TicketEncryptionType). Cu un astfel de tichet parola contului de serviciu se poate încerca în afara rețelei. "
                        + "Evenimentele nu arată că s-a încercat; multe tichete cer și scanerele de securitate sau programele de inventar.",
                    ContainmentActionRo = "Aflați ce program de pe stația de la adresa sursă a cerut tichetele. Dacă nu este unul cunoscut, schimbați parolele conturilor de serviciu vizate și treceți-le pe criptare AES sau pe conturi gestionate (gMSA).",
                    Timestamp = g.Max(x => x.TimeCreated)
                });
            }

            foreach (var g in single.GroupBy(x => x.Ticket.Service, StringComparer.OrdinalIgnoreCase))
                findings.Add(new KerberosAdFinding
                {
                    Category = Observation,
                    AttackType = "Tichet RC4 cerut pentru un cont de serviciu",
                    Severity = "Info",
                    TargetAccount = g.Key,
                    ClientIp = Several(g.Select(x => x.Ticket.Address)),
                    Description = $"{RoText.Capitalize(RoText.CountFem(g.Count(), "cerere", "cereri"))} de tichet cu criptare RC4 (EID 4769) pentru contul de serviciu „{g.Key}”, de la {Several(g.Select(x => x.Ticket.Account))}, {EventSeries.Period(g.Select(x => x.TimeCreated))}. "
                        + "Așa arată și folosirea obișnuită a serviciului, când contul lui nu este trecut pe criptare AES.",
                    ContainmentActionRo = "RC4 este o criptare veche: treceți contul de serviciu pe AES și dați-i o parolă lungă sau folosiți un cont gestionat (gMSA).",
                    Timestamp = g.Max(x => x.TimeCreated)
                });
        }

        // ---- 2. a ticket given without a proof of the password (T1558.004)

        private static void TicketsWithoutPreAuthentication(List<ParsedEvent> list, List<KerberosAdFinding> findings)
        {
            var hits = list.Where(e => e.EventId == 4768).Select(e => (e.TimeCreated, Ticket: EventFacts.Ticket(e)!)).Where(x => x.Ticket is { Issued: true, PreAuthentication: "0" } t && !t.AccountName.EndsWith('$'));
            foreach (var g in hits.GroupBy(x => x.Ticket.Account, StringComparer.OrdinalIgnoreCase))
            {
                bool rc4 = g.Any(x => x.Ticket.IsRc4);
                findings.Add(new KerberosAdFinding
                {
                    Category = RoLabels.Category("Credential Access"),
                    AttackType = "Tichet de conectare fără pre-autentificare Kerberos",
                    Severity = rc4 ? "High" : "Medium",
                    TargetAccount = g.Key,
                    ClientIp = Several(g.Select(x => x.Ticket.Address)),
                    MitreTechniqueId = "T1558.004",
                    Description = $"Contul „{g.Key}” a primit {RoText.CountMasc(g.Count(), "tichet", "tichete")} de conectare fără pre-autentificare Kerberos (EID 4768, PreAuthType = 0{(rc4 ? ", criptare RC4" : "")}), {EventSeries.Period(g.Select(x => x.TimeCreated))}. "
                        + "Contul are opțiunea „Nu cere pre-autentificare Kerberos”: oricine poate cere un tichet pentru el și îi poate încerca parola în afara rețelei. Evenimentul nu arată că s-a încercat; opțiunea este păstrată uneori pentru programe vechi.",
                    ContainmentActionRo = "Dezactivați opțiunea dacă nu este necesară, schimbați parola contului și verificați stația de la adresa sursă.",
                    Timestamp = g.Max(x => x.TimeCreated)
                });
            }
        }

        // ---- 3. directory replication asked by an account (T1003.006); controllers do it all the time, with their computer accounts

        private static void Replication(List<ParsedEvent> list, HashSet<string> controllers, List<KerberosAdFinding> findings)
        {
            var hits = list.Where(e => e.EventId == 4662 && EventFacts.From(e, "Security")).Select(e => (e.TimeCreated, Rights: ReplicationRights(e), By: EventFacts.Actor(e))).Where(x => x.Rights.Count > 0 && x.By is not null);
            foreach (var g in hits.GroupBy(x => x.By!, StringComparer.OrdinalIgnoreCase))
            {
                bool computer = g.Key.EndsWith('$'), passwords = g.Any(x => x.Rights.Contains(GetChangesAll)), synchronisation = SynchronisationAccount.IsMatch(g.Key);
                if (computer && controllers.Contains(g.Key.Split('\\')[^1].TrimEnd('$'))) continue;
                var seen = $"{RoText.CountMasc(g.Count(), "eveniment", "evenimente")} (EID 4662), {EventSeries.Period(g.Select(x => x.TimeCreated))}";
                findings.Add(computer
                    ? new KerberosAdFinding
                    {
                        Category = Observation,
                        AttackType = "Replicarea directorului, cerută de un cont de calculator",
                        Severity = "Info",
                        TargetAccount = g.Key,
                        Description = $"Contul de calculator {g.Key} a cerut replicarea directorului: {seen}. Controlerele de domeniu fac asta în mod normal; în evenimentele analizate nu se vede dacă acest calculator este unul.",
                        ContainmentActionRo = "Verificați că acest calculator este controler de domeniu.",
                        Timestamp = g.Max(x => x.TimeCreated)
                    }
                    : new KerberosAdFinding
                    {
                        Category = RoLabels.Category("Credential Access"),
                        AttackType = "Indiciu de DCSync (replicarea directorului, cerută de un cont care nu este de calculator)",
                        Severity = passwords && !synchronisation ? "High" : "Medium",
                        TargetAccount = g.Key,
                        MitreTechniqueId = "T1003.006",
                        Description = $"Contul {g.Key} a cerut replicarea directorului: {seen}. "
                            + (passwords ? "Printre drepturile cerute este „Replicating Directory Changes All”, care dă și parolele conturilor (în formă de hash). " : "Dreptul cerut nu dă parolele: pentru ele trebuie și „Replicating Directory Changes All”, care nu apare în aceste evenimente. ")
                            + (synchronisation ? "Numele are forma contului pe care îl creează Microsoft Entra Connect pentru sincronizare; numele singur nu dovedește că este acel cont. " : "În mod obișnuit cer asta controlerele de domeniu și programele de sincronizare a conturilor. ")
                            + "Evenimentul nu arată de la ce adresă s-a cerut și nici ce date au plecat.",
                        ContainmentActionRo = "Verificați dacă acest cont aparține unui program de sincronizare aprobat. Dacă nu, dezactivați-l și căutați în jurnalul controlerului, la aceeași oră, de unde s-a conectat (4624).",
                        Timestamp = g.Max(x => x.TimeCreated)
                    });
            }
        }

        private static List<string> ReplicationRights(ParsedEvent e)
        {
            var asked = EventFacts.Words(e, "Properties", "Properties").Select(w => w.Trim('{', '}')).ToList();
            return new[] { GetChanges, GetChangesAll, GetChangesFiltered }.Where(r => asked.Contains(r, StringComparer.OrdinalIgnoreCase)).ToList();
        }

        // ---- 4. a computer that registers as a domain controller: a promotion does the same and keeps the object; a false controller (DCShadow, T1207) takes it out at once

        private static void NewControllers(List<ParsedEvent> list, HashSet<string> controllers, List<KerberosAdFinding> findings)
        {
            var hits = new List<(DateTime Time, string Computer, string By, bool Settings)>();
            foreach (var e in list)
            {
                string? computer = null;
                if (e.EventId == 4742 && EventFacts.From(e, "Security") && EventFacts.Words(e, "ServicePrincipalNames", "Service Principal Names").Any(n => ControllerServices.Any(s => n.StartsWith(s, StringComparison.OrdinalIgnoreCase))))
                    computer = EventFacts.Field(e, "TargetUserName", "Account Name", "Computer Account That Was Changed");
                else if (e.EventId == 5137) computer = ComputerOfSettings(e);
                // a controller writes its own names again and again
                if (computer is null || controllers.Contains(computer.TrimEnd('$')) || computer.Equals(EventFacts.ActorName(e), StringComparison.OrdinalIgnoreCase)) continue;
                hits.Add((e.TimeCreated, computer, EventFacts.Actor(e) ?? EventFields.Unknown, e.EventId == 5137));
            }
            if (hits.Count == 0) return;
            var removed = list.Where(e => e.EventId == 5141).Select(e => (At: EventTimeText.ToUtc(e.TimeCreated), Computer: ComputerOfSettings(e))).Where(r => r.Computer is not null).ToList();
            foreach (var g in hits.GroupBy(h => h.Computer, StringComparer.OrdinalIgnoreCase))
            {
                bool names = g.Any(h => !h.Settings), settings = g.Any(h => h.Settings);
                bool brief = g.Any(h => h.Settings && removed.Any(r => r.Computer!.Equals(h.Computer, StringComparison.OrdinalIgnoreCase) && r.At >= EventTimeText.ToUtc(h.Time) && r.At - EventTimeText.ToUtc(h.Time) <= ShortTime));
                findings.Add(new KerberosAdFinding
                {
                    Category = RoLabels.Category("Defense Evasion"),
                    AttackType = brief ? "Indiciu de DCShadow: calculator înscris drept controler de domeniu, apoi scos imediat" : "Calculator înscris drept controler de domeniu",
                    Severity = brief ? "High" : "Medium",
                    TargetAccount = g.Key,
                    MitreTechniqueId = "T1207",
                    Description = $"Modificări făcute de {Several(g.Select(h => h.By))} pentru calculatorul {g.Key}: "
                        + string.Join(" și ", new[] { names ? "lista numelor lui de serviciu conține acum nume pe care le au numai controlerele de domeniu (EID 4742)" : null, settings ? "un obiect nou de clasă nTDSDSA în configurația directorului (EID 5137)" : null }.Where(s => s is not null))
                        + $", {EventSeries.Period(g.Select(h => h.Time))}. "
                        + (brief ? $"Obiectul a fost șters în cel mult {RoText.Minutes(ShortTime.TotalMinutes)} (EID 5141): un server promovat îl păstrează. Așa procedează un controler fals (DCShadow), care scrie în director modificări ce nu apar în jurnalele celorlalte; la fel poate arăta o promovare întreruptă."
                            : $"Așa arată un server promovat controler de domeniu. Un controler fals (DCShadow) face aceleași modificări și le anulează imediat; în evenimentele analizate nu apare o astfel de anulare (EID 5141, în cel mult {RoText.Minutes(ShortTime.TotalMinutes)})."),
                    ContainmentActionRo = "Verificați dacă acest calculator este sau a fost promovat controler de domeniu la această oră. Dacă nu, izolați-l și dezactivați contul care a făcut modificarea.",
                    Timestamp = g.Max(h => h.Time)
                });
            }
        }

        /// <summary>The computer whose controller settings a 5137 or 5141 is about („WS07$”), null for any other object.</summary>
        private static string? ComputerOfSettings(ParsedEvent e) =>
            "nTDSDSA".Equals(EventFacts.ObjectClass(e), StringComparison.OrdinalIgnoreCase) && ControllerSettings.Match(EventFacts.Field(e, "ObjectDN", "DN", "Object") ?? "") is { Success: true } m ? m.Groups[1].Value + "$" : null;

        // ---- small parts

        /// <summary>Domain Admins, Enterprise Admins or Schema Admins, by the group's SID; an event without its XML shows only the name.</summary>
        private static bool RulesTheDomain(EventFacts.GroupChange change) =>
            change.IsDomainAdministrators || change.GroupSid.Length == 0 && change.Group is { } name && new[] { "Domain Admins", "Enterprise Admins", "Schema Admins" }.Contains(name, StringComparer.OrdinalIgnoreCase);

        /// <summary>These events are written only by domain controllers: whoever wrote one is a controller (4662 also exists for objects that are not in the directory).</summary>
        private static HashSet<string> Controllers(List<ParsedEvent> list) =>
            list.Where(e => EventFacts.From(e, "Security") && (e.EventId is 4768 or 4769 or 5136 or 5137 or 5141 || e.EventId == 4662 && EventFacts.Field(e, "ObjectServer", "Object Server") == "DS"))
                .Select(e => ShortName(e.MachineName)).ToHashSet(StringComparer.OrdinalIgnoreCase);

        private static string ShortName(string? machine) => (machine ?? "").Trim().Split('.')[0];

        /// <summary>„a, b, c (și încă 4)”; "" when the events do not carry the value.</summary>
        private static string Several(IEnumerable<string?> values, int max = 5)
        {
            var all = values.Where(v => !string.IsNullOrWhiteSpace(v)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            return string.Join(", ", all.Take(max)) + (all.Count > max ? $" (și încă {RoText.Number(all.Count - max)})" : "");
        }
    }
}
