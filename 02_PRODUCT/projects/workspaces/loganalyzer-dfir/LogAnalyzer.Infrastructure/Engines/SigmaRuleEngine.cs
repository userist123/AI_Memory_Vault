using System;
using System.Collections.Generic;
using System.Linq;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Core.Services;
using LogAnalyzer.Dfir.Language;

namespace LogAnalyzer.Infrastructure.Engines
{
    public class SigmaRuleDefinition
    {
        public string Id { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public string Severity { get; set; } = "High";
        /// <summary>"" for a rule on the state of the station, which is not the use of a technique.</summary>
        public string MitreTechnique { get; set; } = string.Empty;
        public string ComplianceTag { get; set; } = string.Empty;
        /// <summary>"" = the rule is part of the program, not a file.</summary>
        public string FilePath { get; set; } = string.Empty;
        public string YamlContent { get; set; } = string.Empty;
        public int MatchCount { get; set; } = 0;
        public Func<ParsedEvent, bool> MatchPredicate { get; set; } = _ => false;
    }

    /// <summary>
    /// The Sigma rules of the session analysis. Each one reads the named fields its YAML names (through <see cref="EventFacts"/>), never the message of the event; the rules on
    /// rows of the triage tables name the columns of the table.
    /// </summary>
    public class SigmaRuleEngine
    {
        private readonly List<SigmaRuleDefinition> _rules = new();

        public SigmaRuleEngine()
        {
            InitializeDefaultRules();
        }

        public IReadOnlyList<SigmaRuleDefinition> Rules => _rules;

        /// <summary>The events each rule matches; rules without a match are left out, with their count set to 0.</summary>
        public IReadOnlyList<(SigmaRuleDefinition Rule, IReadOnlyList<ParsedEvent> Events)> Match(IEnumerable<ParsedEvent> events)
        {
            var list = events as IReadOnlyCollection<ParsedEvent> ?? events.ToList();
            var hits = new List<(SigmaRuleDefinition, IReadOnlyList<ParsedEvent>)>();
            foreach (var rule in _rules)
            {
                var matched = list.Where(rule.MatchPredicate).ToList();
                rule.MatchCount = matched.Count;
                if (matched.Count > 0) hits.Add((rule, matched));
            }
            return hits;
        }

        public IEnumerable<DetectedIssue> EvaluateEvents(IEnumerable<ParsedEvent> events) => Match(events).Select(m => Alert(m.Rule, m.Events)).ToList();

        /// <summary>The alert of one rule for the events given.</summary>
        public static DetectedIssue Alert(SigmaRuleDefinition rule, IEnumerable<ParsedEvent> events)
        {
            var matches = new EventMatches();   // bounded: never one reference per matching event
            foreach (var e in events) matches.Add(e);
            return Alert(rule, matches);
        }

        /// <summary>The same for events that were collected while a session was read in parts.</summary>
        public static DetectedIssue Alert(SigmaRuleDefinition rule, EventMatches matches)
        {
            var station = matches.Earliest?.MachineName;
            var issue = new DetectedIssue
            {
                Title = $"[Sigma] {rule.Title}",
                Severity = rule.Severity,
                Explanation = $"{rule.Description} Regula s-a potrivit cu {RoText.Count(matches.Count, "eveniment", "evenimente")}" +
                              $"{(string.IsNullOrWhiteSpace(station) ? "" : matches.Count == 1 ? $", pe [{station}]" : $", primul pe [{station}]")}.",
                ComplianceTag = rule.ComplianceTag,
                MitreTechniqueId = rule.MitreTechnique,
                MitreTacticName = EventRules.TacticOf(rule.MitreTechnique),
                Status = AlertStatus.Nouă
            };
            matches.AttachTo(issue);
            return issue;
        }

        private void InitializeDefaultRules()
        {
            _rules.Add(new SigmaRuleDefinition
            {
                Id = "f3a8d9a2-94a2-4a0b-bf3e-ff2b32c59562",
                Title = "PowerShell pornit cu o comandă codificată",
                Severity = "Low",
                MitreTechnique = "T1059.001",
                ComplianceTag = "NIST SP 800-53 - CM-7",
                Description = "PowerShell a fost pornit cu parametrul -EncodedCommand. Și programele de administrare trimit comenzi codificate; codificarea singură nu este o dovadă de atac: citiți textul decodat.",
                YamlContent = @"title: PowerShell pornit cu o comandă codificată
id: f3a8d9a2-94a2-4a0b-bf3e-ff2b32c59562
status: stable
description: 'Ce s-a văzut: PowerShell a fost pornit cu parametrul -EncodedCommand. Nu dovedește un atac: și programele de administrare trimit comenzi codificate.'
logsource:
    product: windows
    service: security
detection:
    selection:
        EventID: 4688
        NewProcessName|endswith:
            - '\powershell.exe'
            - '\pwsh.exe'
        CommandLine|re: '(?i)^(?:(?!\s[-/](?:f|fi|fil|file|c|co[a-z]*)\s).)*\s[-/]e(?:c|n[a-z]*)?\s+[""'']?[a-z0-9+/]{8}'
    condition: selection
level: low",
                MatchPredicate = ev => ev.EventId == 4688 && EventFacts.Process(ev) is { } p && EventRules.HasEncodedCommand(p.Command)
            });

            _rules.Add(new SigmaRuleDefinition
            {
                Id = "a2b8d9c2-9014-41e9-9fa6-c00bb24e392a",
                Title = "Comandă de ștergere a copiilor de umbră, cu vssadmin",
                Severity = "High",
                MitreTechnique = "T1490",
                ComplianceTag = "ISO/IEC 27001:2022 - A.8.13",
                Description = "Vssadmin a fost pornit cu cererea de a șterge copiile de umbră (copiile de siguranță făcute de Windows), fără să aleagă una anume. Pasul îl fac și programele care criptează fișierele, și uneori un administrator; evenimentul arată comanda, nu rezultatul ei. Verificați cine a dat comanda și dacă mai există copiile.",
                YamlContent = @"title: Comandă de ștergere a copiilor de umbră, cu vssadmin
id: a2b8d9c2-9014-41e9-9fa6-c00bb24e392a
status: stable
description: 'Ce s-a văzut: comanda care cere ștergerea copiilor de umbră. Nu dovedește că au fost șterse și nici cine a cerut-o.'
logsource:
    product: windows
    service: security
detection:
    selection:
        EventID: 4688
        NewProcessName|endswith: '\vssadmin.exe'
        CommandLine|contains|all:
            - 'delete'
            - 'shadows'
    one_copy:
        CommandLine|contains:
            - '/shadow='
            - '/oldest'
    condition: selection and not one_copy
level: high",
                MatchPredicate = ev => ev.EventId is 4688 or 1 && EventFacts.Process(ev) is { } p && p.Command.Is("vssadmin.exe") && p.Command.Has("delete") && p.Command.Has("shadows") && !p.Command.HasOption("shadow", "oldest")
            });

            _rules.Add(new SigmaRuleDefinition
            {
                Id = "c102a8e1-512a-4318-912f-874b2190ee01",
                Title = "Jurnal de evenimente Windows golit",
                Severity = "Medium",
                MitreTechnique = "T1070.001",
                ComplianceTag = "HG 585/2002 - Securitate Jurnale",
                Description = "Un jurnal de evenimente Windows a fost golit. Poate fi mentenanță planificată sau ștergere de urme; necesită verificare: regula nu cunoaște profilul de procedură care să arate dacă golirea a fost planificată.",
                YamlContent = @"title: Jurnal de evenimente Windows golit (Security)
id: c102a8e1-512a-4318-912f-874b2190ee01
status: stable
description: 'Ce s-a văzut: jurnalul Security a fost golit. Nu dovedește ascunderea de urme: poate fi mentenanță planificată.'
logsource:
    product: windows
    service: security
detection:
    selection:
        EventID: 1102
    condition: selection
level: medium
---
title: Jurnal de evenimente Windows golit (alt jurnal)
id: c102a8e1-512a-4318-912f-874b2190ee02
status: stable
description: 'Ce s-a văzut: un alt jurnal decât Security a fost golit. Nu dovedește ascunderea de urme: poate fi mentenanță planificată.'
logsource:
    product: windows
    service: system
detection:
    selection:
        EventID: 104
        Provider_Name: 'Microsoft-Windows-Eventlog'
    condition: selection
level: medium",
                MatchPredicate = EventRules.IsLogClear
            });

            _rules.Add(new SigmaRuleDefinition
            {
                Id = "d77b219a-412e-48f1-8842-10f82190cc11",
                Title = "Driver fără semnătură validă în tabelul adus de colectare",
                Severity = "Medium",
                ComplianceTag = "NIST SP 800-53 - SI-7",
                Description = "Tabelul driverelor are IsSigned = False. Tabelul arată la fel și un fișier care nu a putut fi citit, deci nu dovedește că driverul este nesemnat: verificați semnătura fișierului pe stație.",
                YamlContent = @"title: Driver fără semnătură validă în tabelul adus de colectare
id: d77b219a-412e-48f1-8842-10f82190cc11
status: experimental
description: 'Ce s-a văzut: tabelul driverelor are IsSigned = False. Nu dovedește că driverul este nesemnat: la fel arată și un fișier care nu a putut fi citit.'
logsource:
    product: loganalyzer
    service: triage_drivers
detection:
    selection:
        IsSigned: 'False'
    condition: selection
level: medium",
                MatchPredicate = ev => ev.EventId == 20102 && EventFacts.From(ev, "Triage") && "False".Equals(EventFields.Xml(ev.XmlData, "IsSigned"), StringComparison.OrdinalIgnoreCase)
            });

            _rules.Add(new SigmaRuleDefinition
            {
                Id = "e8812a77-3310-4bc2-8172-bb91204011fa",
                Title = "Excludere din verificarea Windows Defender",
                Severity = "Medium",
                MitreTechnique = "T1562.001",
                ComplianceTag = "NIST SP 800-53 - SI-3",
                Description = "Tabelul adus de colectare arată un folder, un fișier sau un program pe care Windows Defender nu îl verifică. Unele programe cinstite cer excluderi, programele rele și le adaugă singure: aflați cine a cerut-o.",
                YamlContent = @"title: Excludere din verificarea Windows Defender
id: e8812a77-3310-4bc2-8172-bb91204011fa
status: stable
description: 'Ce s-a văzut: un folder, un fișier sau un program pe care Windows Defender nu îl verifică. Nu dovedește un atac: și unele programe cinstite cer excluderi.'
logsource:
    product: loganalyzer
    service: triage_defender
detection:
    path:
        Path|contains: '\'
    program:
        Process|endswith: '.exe'
    condition: path or program
level: medium",
                MatchPredicate = ev => ev.EventId == 20105 && EventRules.Judge(ev) is not null
            });

            _rules.Add(new SigmaRuleDefinition
            {
                Id = "df3a8081-a7b2-4f32-bc81-c77673a38212",
                Title = "Memoria procesului LSASS, cerută de un program dintr-un folder în care pot scrie utilizatorii",
                Severity = "Medium",
                MitreTechnique = "T1003.001",
                ComplianceTag = "NIST SP 800-53 - IA-5",
                Description = "Un program dintr-un folder în care se poate scrie, de obicei, fără drepturi de administrator, a cerut dreptul de a citi memoria procesului LSASS, care ține parolele. Evenimentul arată dreptul cerut, nu dacă parolele au fost citite; îl cer și unele programe de diagnosticare.",
                YamlContent = @"title: Memoria procesului LSASS, cerută de un program dintr-un folder în care pot scrie utilizatorii
id: df3a8081-a7b2-4f32-bc81-c77673a38212
status: stable
description: 'Ce s-a văzut: un program dintr-un folder în care pot scrie utilizatorii a cerut dreptul de a citi memoria procesului LSASS. Nu dovedește că parolele au fost citite.'
logsource:
    product: windows
    service: security
detection:
    selection:
        EventID:
            - 4656
            - 4663
        ObjectType: 'Process'
        ObjectName|endswith: '\lsass.exe'
        AccessMask|re: '(?i)^0x[0-9a-f]*[13579bdf][0-9a-f]$'
        ProcessName|contains:
            - '\ProgramData\'
            - '\AppData\'
            - '\Temp\'
            - '\Downloads\'
            - '\Users\Public\'
    protected_folder:
        ProcessName|contains: '\ProgramData\Microsoft\'
    condition: selection and not protected_folder
level: medium",
                MatchPredicate = ev => EventFacts.Access(ev) is { ReadsMemory: true } a && EventFacts.FileName(a.Target).Equals("lsass.exe", StringComparison.OrdinalIgnoreCase) && EventFacts.IsUserFolder(a.Source)
            });
        }
    }
}
