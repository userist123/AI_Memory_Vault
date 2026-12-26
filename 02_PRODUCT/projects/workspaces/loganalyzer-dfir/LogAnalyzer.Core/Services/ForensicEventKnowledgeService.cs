using System;
using System.Linq;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Core.Services.Details;
using LogAnalyzer.Dfir.Language;

namespace LogAnalyzer.Core.Services
{
    public class ForensicEventAssessment
    {
        public string TitleRo { get; set; } = string.Empty;
        public string ThreatScenarioRo { get; set; } = string.Empty;
#nullable disable annotations
        /// <summary>The technique of the rule the event matched; null when it matched none (the page then shows „—”): an ordinary event is not tied to an attack.</summary>
        public string MitreTtpRo { get; set; }
#nullable restore annotations
        public string ForensicDetailsRo { get; set; } = string.Empty;
        public string ContainmentPlaybookRo { get; set; } = string.Empty;
        public string SeverityRo { get; set; } = "Informativ";
        public string RiskColor { get; set; } = "#38bdf8";
    }

    /// <summary>
    /// One event in words, for the import and for the row the user clicked. An event that matches one of <see cref="EventRules"/> is told exactly as its alert is; any other
    /// known event is told from its named fields (<see cref="EventFacts"/>), without a verdict: neither an attack nor „clean”. What a field does not hold is said to be missing.
    /// </summary>
    public static class ForensicEventKnowledgeService
    {
        private const string NoRule = "Regulile verificate aici nu s-au potrivit; aceasta nu dovedește că";

        public static ForensicEventAssessment GetAssessment(ParsedEvent ev)
        {
            if (ev == null) return new ForensicEventAssessment();
            if ((EventRules.Judge(ev) ?? Observed(ev) ?? EventRules.NewService(ev)) is { } hit) return OfRule(ev, hit);
            return OfFacts(ev) ?? Unexplained(ev);
        }

        /// <summary>What the anomaly page shows about the same event (an encoded text, a system name in another folder); the hour of a logon is context, not a match.</summary>
        private static EventJudgement? Observed(ParsedEvent ev) =>
            new AnomalyDetectionEngine().DetectAnomalies([ev]).FirstOrDefault(a => a.Severity != "Info") is { } seen
                ? new EventJudgement(seen.Title, seen.Severity, seen.MitreTechniqueId, seen.Explanation, "", "") : null;

        // ---------------------------------------------------------------- an event a rule matches

        private static ForensicEventAssessment OfRule(ParsedEvent ev, EventJudgement hit)
        {
            var (severity, color) = hit.Severity switch
            {
                "Critical" => ("Critică", "#ef4444"), "High" => ("Ridicată", "#f97316"), "Medium" => ("Medie", "#f59e0b"), "Low" => ("Scăzută", "#38bdf8"), _ => ("Informativ", "#22c55e"),
            };
            return new ForensicEventAssessment
            {
                TitleRo = hit.Title,
                // one event is explained without the procedure profile of the station: a sentence that says there is no profile could be false
                ThreatScenarioRo = hit.Technique == "T1070.001"
                    ? $"{hit.Seen} Golirea poate fi mentenanță planificată sau ascundere de urme după compromitere; necesită verificare. Explicația unui singur eveniment nu ține seama de profilul de procedură (conturile și ferestrele de mentenanță aprobate)."
                    : hit.Explanation,
                MitreTtpRo = hit.Technique.Length == 0 ? null : EventRules.TacticOf(hit.Technique) is { Length: > 0 } tactic ? $"{hit.Technique} ({tactic})" : hit.Technique,
                ForensicDetailsRo = hit.Item.Length > 0 ? $"{hit.Item} | {Header(ev)}" : Header(ev),
                ContainmentPlaybookRo = Steps(hit.Technique),
                SeverityRo = severity,
                RiskColor = color,
            };
        }

        /// <summary>What to do about a match: first the question that settles most of them, then the evidence; nothing is deleted or stopped before a copy of it is kept.</summary>
        private static string Steps(string technique) => technique switch
        {
            "T1070.001" => "1. Aflați cine a golit jurnalul și dacă a existat un ordin de mentenanță.\n2. Căutați copia jurnalului: backup sau serverul central de jurnale.\n3. Fără o explicație, păstrați stația așa cum este și tratați evenimentul ca posibil incident.",
            "T1136" or "T1136.001" => "1. Verificați cererea pentru contul nou.\n2. Dacă nu l-a cerut nimeni, dezactivați contul; nu îl ștergeți, rămâne dovadă.\n3. Căutați ce a făcut contul de la creare și dacă a fost pus într-un grup de administratori (4732, 4728).",
            "T1098" => "1. Verificați cererea pentru schimbarea grupului.\n2. Dacă nu a cerut-o nimeni, notați starea actuală, apoi scoateți contul din grup.\n3. Verificați și contul care a făcut schimbarea.",
            "T1543.003" or "T1569.002" or "T1068" => "1. Aflați de la ce produs este și cine l-a instalat.\n2. Verificați semnătura și amprenta fișierului.\n3. Dacă nu îl recunoaște nimeni, păstrați o copie a fișierului înainte de a opri sau de a șterge ceva.",
            "T1562.001" => "1. Aflați cine a cerut schimbarea și de când există.\n2. Dacă nu are o justificare, anulați-o și porniți o scanare completă.\n3. Verificați ce s-a rulat între timp din locul scos de sub verificare.",
            "" => "1. Aflați de la ce produs sau program vine.\n2. Dacă nu îl recunoașteți, verificați pe stație fișierul: semnătură, amprentă, dată.",
            _ => "1. Citiți comanda sau fișierul numit și contul care l-a pornit.\n2. Întrebați titularul contului dacă a făcut-o și de ce.\n3. Dacă nu o recunoaște nimeni, nu reporniți stația: păstrați întâi dovezile (memoria, fișierele numite în eveniment).",
        };

        // ---------------------------------------------------------------- a known event that no rule matches

        private const string AskAboutLogon = "Dacă nu recunoașteți contul, adresa sau ora, întrebați titularul contului și citiți evenimentele de după conectare (programe pornite, schimbări de grup).";
        private const string AskAboutProgram = "Dacă nu recunoașteți programul, contul sau ora, verificați semnătura și amprenta fișierului și evenimentele din jurul aceleiași ore.";
        private const string CompareRow = "Comparați rândul cu ce știți despre stație: tabelul arată starea ei de la data colectării.";

        private static ForensicEventAssessment Told(ParsedEvent ev, string title, string text, string steps, string details = "") => new()
        {
            TitleRo = title, ThreatScenarioRo = text, MitreTtpRo = null, ContainmentPlaybookRo = steps, SeverityRo = "Informativ", RiskColor = "#22c55e", ForensicDetailsRo = details.Length > 0 ? $"{details} | {Header(ev)}" : Header(ev),
        };

        private static ForensicEventAssessment? OfFacts(ParsedEvent ev)
        {
            string on = EventRules.On(ev), by = EventRules.By(ev);

            if (EventFacts.Logon(ev) is { } logon) return OfLogon(ev, logon);

            if (EventFacts.Process(ev) is { } process)
            {
                var parent = EventFacts.FileName(process.ParentImage) is { Length: > 0 } f ? $", pornit de {f}" : "";
                var program = process.Command.Program.Length > 0 ? process.Command.Program : "un program";
                return Told(ev, "Program pornit", $"{on} a pornit {program}{by}{parent} ({process.Where}). " + (process.Command.Text.Length > 0
                        ? $"Comanda: „{EventFacts.Shown(process.Command.Text)}”. {NoRule} programul este bun."
                        : $"Evenimentul nu conține linia de comandă: s-a putut verifica numai numele programului. {NoRule} programul este bun."),
                    AskAboutProgram, $"Executabil: {EventFacts.Shown(process.Image)}");
            }

            if (EventFacts.Membership(ev) is { } change)   // an account put in a group always matches a rule: here it was taken out
            {
                var group = change.Group is null ? "dintr-un grup al cărui nume nu apare în eveniment" : $"din grupul „{EventFacts.Shown(change.Group, 120)}”";
                return Told(ev, "Cont scos dintr-un grup de securitate", $"{on} {EventRules.MemberOf(change, change.Member)}{(change.Member is null && change.MemberSid.Length > 0 ? $" (SID {change.MemberSid})" : "")} a fost scos {group}{by} (Security {ev.EventId}). " +
                        (change.IsAdministrators || change.IsDomainAdministrators ? "Era un grup de administratori: după următoarea conectare contul nu mai are drepturile lui." : "Contul pierde drepturile grupului după următoarea conectare."),
                    "Verificați cererea pentru această schimbare, dacă nu o cunoașteți.");
            }

            switch (ev.EventId)
            {
                case 4648 when EventFacts.From(ev, "Security") && EventFacts.Target(ev, "Account Whose Credentials Were Used") is { } account:
                {
                    var server = EventFacts.Field(ev, "TargetServerName", "Target Server Name", "Target Server");
                    var program = EventFacts.Field(ev, "ProcessName", "Process Name", "Process Information");
                    return Told(ev, "Date de conectare folosite de un program", $"{on} {(program is null ? "un program" : $"programul „{EventFacts.Shown(program, 200)}”")}{by}{(by.Length > 0 ? "," : "")} a folosit datele de conectare ale contului „{EventFacts.Shown(account, 120)}”" +
                            $"{(server is null || server.Equals("localhost", StringComparison.OrdinalIgnoreCase) ? "" : $", pentru „{EventFacts.Shown(server, 120)}”")}. " +
                            "Așa lucrează conectarea la tastatură, comanda runas, activitățile planificate, Remote Desktop și accesul la un alt server. Evenimentul nu arată dacă titularul contului a cerut-o.",
                        AskAboutLogon, $"Cont folosit: {EventFacts.Shown(account, 120)}");
                }

                case 151 when LogAnalyzer.Dfir.Analysis.WindowsDeletionCounts.Row(ev.ProviderName ?? "", ev.EventId, name => EventFacts.Field(ev, name)) is { } counted:
                    return Told(ev, "Fișiere șterse, numărate de Windows", $"{counted} Windows scrie numele programelor scurtat la 14 litere.",
                        "Căutați fișierele în Coșul de reciclare și în jurnalul de modificări al discului (USN), pentru același interval. Dacă nu cunoașteți programul, verificați ce este și cine l-a pornit.");

                case 300 when LogAnalyzer.Dfir.Analysis.OfficeAlerts.Read(ev.ProviderName ?? "", ev.EventId, ev.XmlData) is { } alert:
                    return Told(ev, "Mesaj al programelor Office", LogAnalyzer.Dfir.Analysis.OfficeAlerts.Sentence(alert),
                        alert.Document.Length > 0 ? "Căutați documentul numit în mesaj, după nume, în documentele recente și în Coșul de reciclare: poate să nu mai existe." : "Mesajul nu numește un document; de obicei nu cere nimic.",
                        alert.Document.Length > 0 ? $"Document numit: {EventFacts.Shown(alert.Document, 260)}" : "");

                case 4672 when EventFacts.From(ev, "Security") && EventFacts.Actor(ev) is { } owner:
                {
                    var rights = (EventFacts.Field(ev, "PrivilegeList", "Privileges") ?? "").Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
                    return Told(ev, "Drepturi sensibile primite la conectare", $"{on} contul „{EventFacts.Shown(owner, 120)}” a primit la conectare drepturi sensibile{(rights.Length > 0 ? $": {EventFacts.Shown(string.Join(", ", rights), 400)}" : "")}. " +
                            "Windows scrie acest eveniment la fiecare conectare a unui cont cu drepturi de administrator, inclusiv pentru conturile proprii ale sistemului. Nu arată ce a făcut contul cu ele.",
                        "Verificați numai dacă acest cont nu ar trebui să fie administrator.", $"Utilizator: {EventFacts.Shown(owner, 120)}");
                }

                case 4103 or 4104 when EventFacts.From(ev, "PowerShell"):
                {
                    var text = ev.EventId == 4104 ? EventFacts.Script(ev)?.Text : EventFacts.Field(ev, "Payload");
                    var start = text is { Length: > 0 } ? $"Începutul textului: „{EventFacts.Shown(text)}”. " : "Evenimentul nu conține textul. ";
                    return ev.EventId == 4104
                        ? Told(ev, "Script PowerShell înregistrat", $"{on} PowerShell a înregistrat un script (evenimentul 4104). {start}{(text is null ? "Fără el, regulile nu au ce verifica." : $"{NoRule} scriptul este bun.")}", AskAboutProgram)
                        : Told(ev, "Comandă PowerShell înregistrată", $"{on} PowerShell a înregistrat executarea unei comenzi (evenimentul 4103). {start}Regulile aplicației citesc scripturile din evenimentul 4104, nu acest eveniment.", AskAboutProgram);
                }
            }
            if ((ev.ProviderName ?? "").Contains(LogAnalyzer.Dfir.Devices.NtfsVolumeLog.Provider, StringComparison.OrdinalIgnoreCase) &&
                LogAnalyzer.Dfir.Devices.NtfsVolumeLog.Meaning(ev.EventId, name => EventFields.Xml(ev.XmlData, name)) is { } volume)
                return Told(ev, LogAnalyzer.Dfir.Devices.NtfsVolumeLog.Title(ev.EventId), $"{on} Windows a scris acest eveniment. {volume}", LogAnalyzer.Dfir.Devices.NtfsVolumeLog.WhatToDo);
            return EventFacts.From(ev, "Triage") ? OfCollectedRow(ev, on) : null;
        }

        /// <summary>Reasons Windows writes for a refused logon that a mistyped name or password explains.</summary>
        private static readonly string[] Mistyped = ["0xc000006d", "0xc000006a", "0xc0000064"];

        private static ForensicEventAssessment OfLogon(ParsedEvent ev, EventFacts.LogonFact logon)
        {
            string on = EventRules.On(ev), account = EventFacts.Shown(EventFacts.Account(logon.User, logon.Domain), 120);
            var how = (logon.Type is null ? "evenimentul nu arată felul conectării" : $"felul conectării: {logon.How}") + (logon.Address is null ? "" : $"; adresa: {EventFacts.Shown(logon.Address, 60)}");
            var details = $"Utilizator: {account} | Tip Logon: {logon.Type?.ToString() ?? "lipsește"} | IP Sursă: {EventFacts.Shown(logon.Address ?? "lipsește", 60)}";
            if (ev.EventId == 4625)
            {
                // Status is the general reason, SubStatus the exact one
                var code = new[] { EventFacts.Field(ev, "SubStatus", "Sub Status"), EventFacts.Field(ev, "Status", "Status") }.FirstOrDefault(c => c is not null && EventFacts.Hex(c) is not (null or 0));
                var reason = code is null ? "" : $" Motivul scris de Windows: {(EventMeaning.NtStatus.TryGetValue(code, out var said) ? said : $"codul {EventFacts.Shown(code, 20)}")}.";
                return Told(ev, "Conectare respinsă", $"{on} a fost respinsă o conectare cu contul „{account}” ({how}).{reason} " +
                        (code is null || Mistyped.Contains(code, StringComparer.OrdinalIgnoreCase) ? "Una singură este de obicei o greșeală de tastare. " : "") +
                        "Multe într-un timp scurt, pentru același cont sau de la aceeași adresă, pot însemna că cineva ghicește parole.",
                    "Dacă sunt multe într-un timp scurt, aflați ce calculator este sursa și dacă vreun cont a reușit apoi să intre (4624). Întrebați titularul contului.", details);
            }
            bool remote = logon.Type is 10 or 12, borrowed = logon.Type is 9;
            var told = Told(ev, "Conectare reușită", $"{on} s-a conectat contul „{account}” ({how}). " +
                    (remote ? "Conectarea de la distanță este o cale obișnuită de administrare, folosită și de atacatori după ce au aflat o parolă: verificați adresa și ora, dacă nu le recunoașteți."
                     : borrowed ? "Programul pornit astfel folosește în rețea datele altui cont (comanda runas /netonly). O fac administratorii, dar la fel arată și refolosirea unei parole furate: verificați cine a cerut-o."
                     : "O conectare reușită arată că s-au folosit datele corecte ale contului, nu cine le-a folosit."),
                logon.IsPerson ? AskAboutLogon : "Contul este al sistemului sau al unui calculator, nu al unei persoane. Dacă apare o adresă pe care nu o recunoașteți, aflați ce calculator este.", details);
            if (remote || borrowed) (told.SeverityRo, told.RiskColor) = ("Atenție", "#f59e0b");
            return told;
        }

        /// <summary>The rows this application makes from the tables of a triage collection. They show a state, not an action, and have the time of the table.</summary>
        private static ForensicEventAssessment? OfCollectedRow(ParsedEvent ev, string on)
        {
            string? Cell(string name) => EventFields.Xml(ev.XmlData, name) is { } value ? EventFacts.Shown(value, 200) : null;
            ForensicEventAssessment Row(string title, string text) => Told(ev, title, $"{on} {text}", CompareRow);
            return ev.EventId switch
            {
                20101 when Cell("Record") is { } name => Row("Nume din memoria DNS", $"memoria DNS avea la colectare numele „{name}”{(Cell("Data") is { } answer ? $", cu răspunsul „{answer}”" : "")}. " +
                    "Numele a fost căutat de un program sau este scris în fișierul hosts; tabelul nu arată care program și nici dacă s-a făcut o conexiune."),
                20102 when (Cell("Path") ?? Cell("Name")) is { } driver => Row("Driver din lista adusă de colectare", "True".Equals(Cell("IsSigned"), StringComparison.OrdinalIgnoreCase)
                    ? $"driverul „{driver}” are o semnătură validă{(Cell("Signer") is { } signer && signer != "-" ? $" (semnatar: {signer})" : "")}, după lista adusă de colectare."
                    : $"driverul „{driver}” este în lista adusă de colectare. Rândul nu arată dacă are o semnătură validă."),
                20103 when Cell("Action") is { } action => Row("Activitate planificată", $"activitatea planificată „{Cell("Name") ?? "fără nume"}” pornește „{action}”{(Cell("RunAs") is { } runAs ? $", cu contul „{runAs}”" : "")}. {NoRule} activitatea este bună."),
                20104 when Cell("Name") is { } member && ev.XmlData!.StartsWith("<Member>", StringComparison.Ordinal)
                    => Row("Membru al unui grup local", $"contul sau grupul „{member}” era la colectare membru al unui grup local; fișierul nu spune care."),
                20104 when Cell("Name") is { } account => AccountResolver.IsSid(Cell("SID") ?? "")
                    ? Row("Membru al grupului administratorilor", $"contul sau grupul „{account}” era la colectare în grupul administratorilor locali. Membrii lui au drepturi depline pe calculator: verificați dacă trebuie să fie acolo.")
                    : Row("Cont local", $"contul „{account}” era la colectare în lista conturilor locale. Rândul nu arată dacă este administrator."),
                20105 => Row("Rând din tabelul Windows Defender", "colectarea a adus o valoare de stare a antivirusului; rândul nu numește o excludere."),
                20106 when Cell("Name") is { } rule => Row("Regulă de firewall pentru conexiuni primite", $"regula de firewall „{rule}” era activă la colectare{(Cell("Port") is { } port ? $", pentru portul {port}" : "")}{(Cell("Program") is { } to ? $", programul „{to}”" : "")}. Rândul nu arată dacă regula permite sau blochează."),
                20107 when (Cell("Path") ?? Cell("Name")) is { } running => Row("Program pornit la colectare", $"programul „{running}” era pornit la colectare. {NoRule} programul este bun."),
                20108 when Cell("Remote") is { } remote => Row("Conexiune de rețea la colectare", $"exista la colectare o conexiune de la {Cell("Local") ?? "o adresă nenotată"} la {remote}{(Cell("PID") is { } pid ? $", făcută de procesul cu numărul {pid}" : "")}. Rândul nu arată ce s-a transmis."),
                20109 when Cell("Command") is { } typed => Row("Comandă din istoricul PowerShell", $"istoricul PowerShell al contului „{Cell("User") ?? "nenumit"}” conține comanda „{typed}”. Istoricul nu arată când a fost dată. {NoRule} comanda este bună."),
                20110 when EventFacts.Device(ev) is { } device => Row("Dispozitiv USB cunoscut de stație", $"{EventFacts.UsbHistory} arată că a fost conectat „{EventFacts.Shown(device.Name.Length > 0 ? device.Name : device.Id, 200)}”. Rândul nu arată când a fost conectat ultima dată și nici ce s-a copiat."),
                20111 when Cell("User") is { } user => Row("Sesiune deschisă la colectare", $"contul „{user}” avea la colectare o sesiune{(Cell("Name") is { } session ? $" „{session}”" : "")}{(Cell("State") is { } state ? $", în starea „{state}”" : "")}."),
                20112 when Cell("Dest") is { } to => Row("Rută de rețea", $"traficul către {to} pleacă prin {Cell("NextHop") ?? "o adresă nenotată"}{(Cell("Interface") is { } card ? $" ({card})" : "")}. O rută arată pe unde trece traficul; nu este o redirecționare de porturi."),
                _ => null,
            };
        }

        // ---------------------------------------------------------------- every other event

        private static string Header(ParsedEvent ev) => $"ID Eveniment: {ev.EventId} | Sursă: {ev.ProviderName} | Stație: {ev.MachineName} | Nivel: {EventLevelText.Romanian(ev.Level)} | Data: {EventTimeText.Utc(ev.TimeCreated)}";

        private static ForensicEventAssessment Unexplained(ParsedEvent ev)
        {
            // a reference address comes only with a text of the external knowledge base, which is in English; every other stored description was written by this application
            bool copied = Details.CopiedText.From(ev);
            bool external = !copied && !string.IsNullOrWhiteSpace(ev.ReferenceUrl) && !string.IsNullOrWhiteSpace(ev.OfficialDescription), collected = (ev.ProviderName ?? "").StartsWith("Triage-", StringComparison.Ordinal);
            var level = ev.Level is { Length: > 0 } ? EventLevelText.Romanian(ev.Level) : "nedeterminat";
            return new ForensicEventAssessment
            {
                TitleRo = $"Eveniment {ev.EventId}{(string.IsNullOrWhiteSpace(ev.ProviderName) ? "" : $" al sursei „{ev.ProviderName}”")}",
                ThreatScenarioRo = external ? $"Descrierea sursei externe (în engleză): {ev.OfficialDescription}"
                    : collected && !string.IsNullOrWhiteSpace(ev.OfficialDescription) ? ev.OfficialDescription!
                    : $"{EventRules.On(ev)} sursa „{ev.ProviderName}” a scris acest eveniment. Regulile verificate aici nu îl judecă: citiți câmpurile lui și evenimentele din jurul aceleiași ore.",
                MitreTtpRo = null,
                ForensicDetailsRo = Header(ev),
                ContainmentPlaybookRo = "Citiți câmpurile evenimentului și comparați cât de des apare cu starea obișnuită a stației. Apoi vedeți în cronologie ce s-a întâmplat în jurul aceleiași ore.",
                SeverityRo = level,
                RiskColor = ev.Level?.ToLowerInvariant() switch { "critical" => "#ef4444", "error" => "#f97316", "warning" => "#f59e0b", _ => "#38bdf8" },
            };
        }
    }
}
