using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace LogAnalyzer.Core.Services.Details
{
    /// <summary>One line of the detail sheet as the window, its copy and its PDF show it.</summary>
    public sealed record ShownField(string Group, string Label, string Value);

    /// <summary>
    /// The one table with the Romanian names of the fields that the detail sheet shows: those of the application's own rows and those of the Windows events. A field that is not here keeps the
    /// name the program or Windows gives it and stands in the last group, „Date tehnice”.
    /// </summary>
    public static class FieldNames
    {
        public const string TechnicalGroup = "Date tehnice";

        // the groups and the names that the sheet itself writes are in Romanian; „Proprietăți” holds the properties of a row, by the names of the program
        private static readonly HashSet<string> OwnGroups = new(StringComparer.Ordinal) { "Antet", "Date", "Mesaj", "Cheie", "Valoare", "Evaluare", "Element", "Descriere" };
        private const string Properties = "Proprietăți";
        private static readonly Dictionary<string, string> EventParts = new(StringComparer.Ordinal)
        {
            ["System"] = "Antetul scris de Windows", ["EventData"] = "Datele evenimentului", ["UserData"] = "Datele evenimentului", ["RenderingInfo"] = "Textul scris de Windows",
        };

        private static readonly Regex Unnamed = new(@"^Data\[(\d+)\]$", RegexOptions.CultureInvariant);

        /// <summary>The Romanian name of a field, null when it has none.</summary>
        public static string? Of(string name) =>
            Names.TryGetValue(name, out var known) ? known
            : name.StartsWith('#') ? "nr. " + name[1..]
            : Unnamed.Match(name) is { Success: true } m ? "Valoare fără nume, a " + (int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) + 1) + "-a"
            : null;

        /// <summary>The same name, read for the event it stands in: in 4688 „ProcessId” is the process that started the new one.</summary>
        internal static string? Of(string name, bool processCreation) =>
            processCreation && name == "ProcessId" ? "ID-ul procesului care l-a pornit"
            : processCreation && name == "NewProcessId" ? "ID-ul procesului nou"
            : Of(name);

        /// <summary>The fields in the order they are shown: the properties of the row, the other groups as they come, what has no Romanian name last.</summary>
        internal static IReadOnlyList<ShownField> Show(IEnumerable<DetailField> fields, bool processCreation = false)
        {
            var shown = fields.SelectMany(f => One(f, processCreation)).ToList();
            var groups = shown.Select(f => f.Group).Distinct().OrderBy(g => g == TechnicalGroup ? 2 : g == Properties ? 0 : 1).ToList();
            return groups.SelectMany(g => shown.Where(f => f.Group == g)).ToList();
        }

        private static IEnumerable<ShownField> One(DetailField f, bool processCreation)
        {
            var label = Of(f.Name, processCreation && f.Section == "EventData");
            // the names the sheet itself writes are in Romanian
            if (OwnGroups.Contains(f.Section)) return [new ShownField(f.Section, label ?? f.Name, Worded(f.Name, f.Value))];
            bool plain = f.Section == Properties || EventParts.ContainsKey(f.Section);
            var group = f.Section == Properties ? Properties : EventParts.GetValueOrDefault(f.Section) ?? Of(f.Section);
            var technical = plain ? f.Name : $"{group ?? f.Section}, {label ?? f.Name}";   // which part of the row it belongs to
            if (group is null || label is null) group = TechnicalGroup;
            if (f.Parts.Count == 0) return [new ShownField(group, group == TechnicalGroup ? technical : label!, Worded(f.Name, f.Value))];
            var (named, rest) = Parts(f.Value, f.Parts);
            return new[] { new ShownField(group, group == TechnicalGroup ? technical : label!, named), new ShownField(TechnicalGroup, technical, rest) }.Where(x => x.Value.Length > 0);
        }

        // words the engines write in English
        private static string Worded(string name, string value) => name switch
        {
            "Severity" or "PotentialCriticality" or "Severitate" => Severity(value),
            "SuspicionLevel" or "Nivel de suspiciune" or "Impact" => Severity(value, masculine: true),
            "Level" when !value.All(char.IsDigit) => EventLevelText.Romanian(value),
            _ => value,
        };

        /// <summary>
        /// „EventId=7045; TimeCreated=…” with the names in Romanian, apart from those that have none. The passwords were hidden before this: only names are written anew. From a name that is
        /// not found on, the text stays.
        /// </summary>
        private static (string Named, string Technical) Parts(string text, IReadOnlyList<string> names)
        {
            List<string> named = [], technical = [];
            for (int i = 0; i < names.Count; i++)
            {
                if (!text.StartsWith(names[i] + "=", StringComparison.Ordinal)) break;
                int value = names[i].Length + 1, end = i + 1 < names.Count ? text.IndexOf("; " + names[i + 1] + "=", value, StringComparison.Ordinal) : text.Length;
                if (end < 0) break;
                if (end > value) (Of(names[i]) is null ? technical : named).Add($"{Of(names[i]) ?? names[i]}: {Worded(names[i], text[value..end])}");   // an empty one says nothing
                text = end < text.Length ? text[(end + 2)..] : "";
            }
            if (text.Length > 0) technical.Add(text);
            return (string.Join("; ", named), string.Join("; ", technical));
        }

        /// <summary>The severity words of the engines in Romanian; anything else as it is.</summary>
        internal static string Severity(string value, bool masculine = false) => value.Trim().ToLowerInvariant() switch
        {
            "critical" => masculine ? "Critic" : "Critică", "high" => masculine ? "Ridicat" : "Ridicată", "medium" or "moderate" => masculine ? "Mediu" : "Medie",
            "low" => masculine ? "Scăzut" : "Scăzută", "info" or "informational" or "information" => masculine ? "Informativ" : "Informativă", _ => value,
        };

        private static readonly Dictionary<string, string> Names = new(StringComparer.Ordinal)
        {
            // ---- the rows of the application
            ["Accepted"] = "Acceptat", ["AccessedBy"] = "Accesat de", ["Accesses"] = "Accesări", ["Account"] = "Cont", ["ConnectionKind"] = "Felul urmei", ["RemoteAddress"] = "Adresa celuilalt calculator", ["RemoteUserName"] = "Numele de utilizator de acolo", ["SavedSession"] = "Sesiunea salvată", ["SavedPassword"] = "Parolă salvată", ["SearchedText"] = "Textul căutat", ["AccountChangesMade"] = "Modificări de conturi făcute",
            ["AcquiredAtUtc"] = "Ora colectării (UTC)", ["AcquisitionMethod"] = "Metoda de colectare", ["Action"] = "Acțiune", ["ActionText"] = "Acțiune", ["ActionType"] = "Felul acțiunii", ["Actions"] = "Acțiuni",
            ["ActiveHours"] = "Ore active", ["ActiveSeenUtc"] = "Văzut activ (UTC)", ["Activity"] = "Activitate", ["ActivityType"] = "Felul activității", ["Actor"] = "Cine", ["ActorName"] = "Numele grupului",
            ["After"] = "După", ["AfterText"] = "După", ["AirGap"] = "Stație izolată (air-gap)", ["AlertText"] = "Textul alertei", ["Algorithms"] = "Algoritmi", ["Aliases"] = "Alte nume",
            ["AlternativeExplanations"] = "Alte explicații posibile", ["AnomalyType"] = "Felul abaterii", ["AnomalyReason"] = "De ce este neobișnuit", ["Answer"] = "Răspuns", ["ApplicationVersion"] = "Versiunea aplicației",
            ["Approved"] = "Aprobat", ["Approver"] = "Aprobat de", ["Area"] = "Domeniu", ["ArticleOrControl"] = "Articol sau control", ["Assignee"] = "Responsabil", ["AtUtc"] = "Ora (UTC)",
            ["Attack"] = "Tehnica MITRE ATT&CK", ["AttackType"] = "Felul atacului", ["AttributeName"] = "Atribut", ["AuditTrail"] = "Istoricul acțiunilor", ["Availability"] = "Disponibilitate",
            ["Before"] = "Înainte", ["BeforeText"] = "Înainte", ["BinaryName"] = "Program", ["BitLockerVolumeId"] = "ID volum BitLocker", ["BlockedAttempts"] = "Încercări blocate", ["Bus"] = "Magistrală",
            ["Bytes"] = "Octeți", ["CapacityBytes"] = "Capacitate (octeți)", ["CapacityText"] = "Capacitate", ["CaseClassification"] = "Clasificarea cazului", ["CaseId"] = "ID caz", ["Category"] = "Categorie", ["Cause"] = "Cauză",
            ["Channel"] = "Jurnal", ["Check"] = "Verificare", ["CheckId"] = "ID verificare", ["Checks"] = "Verificări", ["Children"] = "Procese pornite de el", ["Choice"] = "Alegere", ["Citations"] = "Trimiteri la probe",
            ["Class"] = "Clasă", ["ClassText"] = "Clasă", ["Classification"] = "Tipul probei", ["ClassificationReason"] = "De ce are acest tip", ["ClientIp"] = "Adresa IP a clientului", ["ClosedUtc"] = "Închis la (UTC)",
            ["Code"] = "Cod", ["CollectedUtc"] = "Colectat la (UTC)", ["Collector"] = "Colector", ["CollectorCount"] = "Câte colectoare", ["CollectorVersion"] = "Versiunea colectorului", ["Collectors"] = "Colectoare",
            ["CommandLine"] = "Linia de comandă", ["ComplianceTag"] = "Cerință", ["Condition"] = "Condiție", ["Confidence"] = "Încredere", ["ConnectedNow"] = "Conectat acum", ["ConnectedText"] = "Conectat",
            ["ConnectedUser"] = "Utilizator conectat", ["Connections"] = "Conexiuni", ["ConnectionsText"] = "Conexiuni", ["ContainmentActionRo"] = "Cum se limitează", ["Content"] = "Conținut",
            ["ContradictingEvidence"] = "Probe care contrazic", ["Contradictions"] = "Contradicții", ["ControlId"] = "ID control", ["ControlTitle"] = "Titlul controlului", ["Copies"] = "Copii", ["Count"] = "Câte",
            ["CountText"] = "Câte", ["CoveragePercentage"] = "Acoperire (%)", ["CreatedAt"] = "Creat la", ["CreatedBy"] = "Creat de", ["CreatedUtc"] = "Creat la (UTC)", ["Current"] = "Acum", ["DateText"] = "Data",
            ["DateTime"] = "Data și ora", ["Deadline"] = "Termen", ["DecisionText"] = "Decizie", ["Deleted"] = "Șters", ["Description"] = "Descriere", ["Desired"] = "Cerut", ["DesiredValue"] = "Valoarea cerută",
            ["Destination"] = "Destinație", ["DestinationStation"] = "Stația de destinație", ["Detail"] = "Detaliu", ["Details"] = "Detalii", ["DetectedAt"] = "Detectat la", ["DetectedTechniquesCount"] = "Tehnici găsite",
            ["Device"] = "Dispozitiv", ["DeviceObject"] = "Obiectul dispozitivului", ["Direction"] = "Direcție", ["DiskSignature"] = "Semnătura discului", ["Display"] = "Afișat", ["DisplayName"] = "Nume afișat",
            ["DisplayState"] = "Stare", ["Dns"] = "Nume căutate (DNS)", ["Doc"] = "Document", ["Domain"] = "Domeniu", ["Drive"] = "Unitate", ["DriveLetter"] = "Litera unității", ["DriveLetters"] = "Literele unităților",
            ["DuplicateSerial"] = "Serie repetată", ["EligibleForAutoContainment"] = "Se poate limita automat", ["Enabled"] = "Activat", ["Encryption"] = "Criptare", ["EndLocalText"] = "Sfârșit (ora României)",
            ["EndUtc"] = "Sfârșit (UTC)", ["EnrolledBy"] = "Înregistrat de", ["Entries"] = "Intrări", ["Entry"] = "Intrare", ["EntryHash"] = "Amprenta intrării", ["Event"] = "Eveniment", ["EventId"] = "ID eveniment",
            ["Event ID"] = "ID eveniment", ["Events"] = "Evenimente", ["Evidence"] = "Probe", ["EvidenceId"] = "ID probă", ["EvidenceIds"] = "ID-urile probelor", ["EvidenceReference"] = "Trimitere la probă",
            ["EvidenceSource"] = "Sursa probei", ["EvidenceSummary"] = "Ce s-a găsit", ["Exists"] = "Există", ["Exits"] = "Ieșiri", ["ExitsText"] = "Ieșiri", ["Explanation"] = "Explicație",
            ["FailedLogons"] = "Autentificări eșuate", ["Family"] = "Familie", ["FamilyId"] = "ID familie", ["Fields"] = "Câmpuri", ["File"] = "Fișier", ["FileName"] = "Numele fișierului", ["FilePath"] = "Calea fișierului",
            ["FileSystem"] = "Sistem de fișiere", ["Files"] = "Fișiere", ["FindingId"] = "ID constatare", ["FindingType"] = "Felul constatării", ["Findings"] = "Constatări", ["FinishedUtc"] = "Terminat la (UTC)",
            ["FirewallRules"] = "Reguli de firewall", ["FirstConnectedUtc"] = "Prima conectare (UTC)", ["FirstLogonUtc"] = "Prima autentificare (UTC)", ["FirstSeenText"] = "Văzut prima dată", ["FirstSeenUtc"] = "Văzut prima dată (UTC)",
            ["Folder"] = "Folder", ["Framework"] = "Standard sau lege", ["From"] = "De la", ["FromText"] = "De la", ["FromTo"] = "De la – la", ["GenericSerial"] = "Serie generică", ["GroupName"] = "Grup",
            ["Hash"] = "Amprentă", ["Hashes"] = "Amprente", ["Heading"] = "Titlu", ["Headline"] = "Titlu", ["High"] = "Ridicate", ["HighConfidence"] = "Încredere ridicată", ["HiveType"] = "Fișierul de registry (hive)", ["Hive"] = "Fișierul de registry (hive)",
            ["Holder"] = "Deținător", ["Host"] = "Stație", ["Hosts"] = "Stații", ["HoursText"] = "Ore", ["HumanFamily"] = "Familie", ["HumanName"] = "Nume pe înțeles", ["HumanSummary"] = "Rezumat pe înțeles",
            ["Id"] = "ID", ["Identity"] = "Identitate", ["Impact"] = "Impact", ["ImportedUtc"] = "Importat la (UTC)", ["IncidentId"] = "ID incident", ["Info"] = "Informații", ["InfoText"] = "Informații",
            ["Inputs"] = "Date de intrare", ["Installed"] = "Instalat", ["InstanceId"] = "ID-ul dispozitivului în Windows", ["Integrity"] = "Integritate", ["IntegrityOk"] = "Integritate verificată",
            ["InteractiveLogons"] = "Autentificări la tastatură", ["InventoryNumber"] = "Număr de inventar", ["Ip"] = "Adresă IP", ["IsDeletion"] = "Este ștergere", ["IsIncomplete"] = "Este incomplet", ["IsNew"] = "Este nou",
            ["IsProblem"] = "Este o problemă", ["IsRare"] = "Este rar", ["IsRelevant"] = "Este relevant", ["IsStorageMedium"] = "Este suport de stocare", ["IsTestAlert"] = "Este alertă de probă", ["IsTrusted"] = "Este de încredere",
            ["IsVerified"] = "Este verificat", ["Issuer"] = "Emitent", ["Issues"] = "Probleme", ["ItemCount"] = "Câte elemente", ["Key"] = "Cheie", ["KeyPath"] = "Calea cheii", ["Kind"] = "Fel", ["KindText"] = "Fel",
            ["Known"] = "Cunoscut", ["Label"] = "Etichetă", ["LastAccessText"] = "Ultimul acces", ["LastConnectedText"] = "Ultima conectare", ["LastConnectedUtc"] = "Ultima conectare (UTC)",
            ["LastDisconnectedText"] = "Ultima deconectare", ["LastDisconnectedUtc"] = "Ultima deconectare (UTC)", ["LastLogonUtc"] = "Ultima autentificare (UTC)", ["LastOpenedLocalText"] = "Deschis ultima dată",
            ["LastRemovedUtc"] = "Scos ultima dată (UTC)", ["LastSeenUtc"] = "Văzut ultima dată (UTC)", ["LastTimestamp"] = "Ultima oră", ["LastWriteTime"] = "Ultima scriere", ["LegalJustification"] = "Temeiul legal",
            ["Letter"] = "Literă", ["Level"] = "Nivel", ["LevelText"] = "Nivel", ["LibraryPath"] = "Calea bibliotecii", ["Limitations"] = "Limite", ["Lines"] = "Rânduri", ["LocalText"] = "Ora României",
            ["Locator"] = "Locul în probă", ["LockCount"] = "Blocări ale ecranului", ["LockedHours"] = "Ore cu ecranul blocat", ["LockedText"] = "Ecran blocat", ["LogoffText"] = "Ieșire", ["LogoffTime"] = "Ora ieșirii",
            ["LogonText"] = "Intrare", ["LogonTime"] = "Ora intrării", ["Logons"] = "Autentificări", ["MachineName"] = "Calculator", ["ManifestSha256"] = "Amprenta manifestului (SHA-256)", ["Manufacturer"] = "Producător",
            ["ManufacturerText"] = "Producător", ["Match"] = "Potrivire", ["MatchCount"] = "Câte potriviri", ["MatchText"] = "Față de registru", ["MatchedTechniques"] = "Tehnici potrivite", ["Meaning"] = "Ce înseamnă",
            ["Measure"] = "Măsură", ["Medium"] = "Suport", ["MediumRegistration"] = "Înregistrarea suportului", ["MediumSerial"] = "Seria suportului", ["MediumType"] = "Felul suportului", ["Message"] = "Mesaj",
            ["MessageId"] = "ID mesaj", ["MissingEvidence"] = "Probe care lipsesc", ["MitreId"] = "Tehnica MITRE ATT&CK", ["MitreTacticName"] = "Tactica MITRE ATT&CK", ["MitreTags"] = "Tehnici MITRE ATT&CK",
            ["MitreTechniqueId"] = "Tehnica MITRE ATT&CK", ["Mode"] = "Mod", ["Model"] = "Model", ["ModifiedBy"] = "Modificat de", ["Name"] = "Nume", ["NameHistory"] = "Nume anterioare", ["Names"] = "Nume",
            ["NeedsAttention"] = "Cere atenție", ["NeedsDeadline"] = "Are nevoie de termen", ["NeedsMeasure"] = "Are nevoie de măsură", ["NeedsRegistration"] = "Trebuie înregistrat", ["NeedsResponsible"] = "Are nevoie de responsabil",
            ["NewValue"] = "Valoarea nouă", ["NoUniqueSerial"] = "Fără serie unică", ["NotEncrypted"] = "Necriptat", ["Note"] = "Notă", ["Notes"] = "Note", ["ObjectClass"] = "Felul obiectului", ["ObjectDn"] = "Obiectul din domeniu",
            ["Observations"] = "Observații", ["OfficialDescription"] = "Descriere", ["OldValue"] = "Valoarea veche", ["Omitted"] = "Rânduri nearătate", ["OpenedUtc"] = "Deschis la (UTC)", ["Operation"] = "Operație",
            ["Operator"] = "Operator", ["Origin"] = "Proveniență", ["OriginalName"] = "Numele original", ["OriginalPath"] = "Calea originală", ["OtherId"] = "Celălalt ID", ["OtherLabel"] = "Cu", ["OtherType"] = "Felul celuilalt",
            ["Outcome"] = "Rezultat", ["OutcomeText"] = "Rezultat", ["PID"] = "ID proces", ["Pid"] = "ID proces", ["Ppid"] = "ID-ul procesului părinte", ["ParentPid"] = "ID-ul procesului părinte", ["PackageId"] = "ID pachet",
            ["Page"] = "Pagină", ["Pages"] = "Pagini", ["ParentEvidenceId"] = "ID-ul probei din care provine", ["ParentProcess"] = "Procesul părinte", ["Parser"] = "Citit cu", ["ParserId"] = "Citit cu", ["ParserIds"] = "Citit cu",
            ["ParserStatus"] = "Starea citirii", ["ParserStatusLabel"] = "Starea citirii", ["ParserVersion"] = "Versiunea cititorului", ["Path"] = "Cale", ["Pending"] = "În așteptare", ["Persisted"] = "Salvat",
            ["Person"] = "Persoană", ["PersonFunction"] = "Funcție", ["Places"] = "Locuri", ["Plain"] = "Ce s-a întâmplat", ["PlainWhat"] = "Ce s-a întâmplat", ["PolicySha256"] = "Amprenta politicii (SHA-256)",
            ["PotentialCriticality"] = "Gravitate posibilă", ["Present"] = "Prezent", ["PreviousEntryHash"] = "Amprenta intrării anterioare", ["Privileged"] = "Drepturi de administrator",
            ["PrivilegedReason"] = "De ce are drepturi de administrator", ["PrivilegedSessions"] = "Sesiuni de administrator", ["Process"] = "Proces", ["ProcessIdentity"] = "Identitatea procesului", ["ProcessName"] = "Numele procesului",
            ["ForegroundBytesRead"] = "Citit de pe disc, în prim-plan (octeți)", ["ForegroundBytesWritten"] = "Scris pe disc, în prim-plan (octeți)", ["ForegroundCycleTime"] = "Cicluri de procesor, în prim-plan",
            ["BackgroundBytesRead"] = "Citit de pe disc, în fundal (octeți)", ["BackgroundBytesWritten"] = "Scris pe disc, în fundal (octeți)", ["BackgroundCycleTime"] = "Cicluri de procesor, în fundal",
            ["Hours"] = "Ore", ["Records"] = "Înregistrări", ["FirstHourUtc"] = "Prima oră (UTC)", ["LastHourUtc"] = "Ultima oră (UTC)", ["AtLeast"] = "Valorile pot fi mai mari",
            ["ProcessSuspended"] = "Proces suspendat", ["Profile"] = "Profil", ["ProgramPath"] = "Calea programului", ["Proposed"] = "Propus", ["Protected"] = "Protejat", ["ProtectedText"] = "Protejat", ["Provenance"] = "Proveniență",
            ["Provider"] = "Furnizor", ["ProviderName"] = "Furnizor", ["Quote"] = "Citat", ["Rank"] = "Rang", ["ReadError"] = "Eroare la citire", ["ReadOnly"] = "Doar pentru citire", ["Reader"] = "Cititor", ["Reason"] = "Motiv",
            ["ReasonLine"] = "Motiv", ["Reasons"] = "Motive", ["Recipients"] = "Destinatari", ["Recommendation"] = "Recomandare", ["RecommendedNextSteps"] = "Pașii următori", ["ReferenceUrl"] = "Referință",
            ["RegistrationNumber"] = "Număr de înregistrare", ["Registry"] = "Registru", ["RegistryText"] = "Registru", ["RegisterClassification"] = "Clasificarea din registru", ["RelatedEvents"] = "Evenimente legate",
            ["RelatedFindingIds"] = "Constatări legate", ["Relation"] = "Relație", ["RelativePath"] = "Calea relativă", ["Relevance"] = "Relevanță", ["RemediationActionRo"] = "Ce trebuie făcut",
            ["RemoteEndpoints"] = "Adrese la distanță", ["RemoteIp"] = "Adresa IP de la distanță", ["RemoteLogons"] = "Autentificări de la distanță", ["RemotePort"] = "Portul de la distanță", ["RemoteSources"] = "Surse de la distanță",
            ["Report"] = "Raport", ["RequiredAction"] = "Ce trebuie făcut", ["Requirement"] = "Cerință", ["ResolvedPath"] = "Calea găsită", ["Responsible"] = "Responsabil", ["Restored"] = "Refăcut", ["Result"] = "Rezultat",
            ["ResultRomanian"] = "Rezultat", ["ResultText"] = "Rezultat", ["Reviewer"] = "Verificat de", ["RiskWeight"] = "Pondere în risc", ["Role"] = "Rol", ["Romanian"] = "În română", ["Root"] = "Rădăcină", ["Rows"] = "Rânduri",
            ["RuleContent"] = "Textul regulii", ["RuleId"] = "ID regulă", ["RuleName"] = "Regulă", ["RunId"] = "ID rulare", ["Scan"] = "Căutare", ["Scenario"] = "Scenariu", ["Section"] = "Secțiune",
            ["SecurityImpact"] = "Efectul asupra securității", ["Seen"] = "Văzut", ["Sender"] = "Expeditor", ["Sensitivity"] = "Sensibilitate", ["Seq"] = "Număr de ordine", ["Sequence"] = "Secvență",
            ["SequenceNumber"] = "Număr de ordine", ["Serial"] = "Serie", ["ServerHost"] = "Server", ["Service"] = "Serviciu", ["SessionFileHashes"] = "Amprentele fișierelor sesiunii", ["SessionStatus"] = "Starea sesiunii",
            ["Setting"] = "Setare", ["SetupClass"] = "Clasa dispozitivului", ["Severity"] = "Severitate", ["SeverityText"] = "Severitate", ["Sha256"] = "Amprentă (SHA-256)", ["ShaShort"] = "Amprentă (prescurtat)",
            ["SharePathOrFileName"] = "Partajare sau fișier", ["ShortId"] = "ID (prescurtat)", ["ShortThumbprint"] = "Amprenta certificatului (prescurtat)", ["Sid"] = "SID", ["SidHistory"] = "SID-uri anterioare", ["Signals"] = "Semne",
            ["SignatureKind"] = "Felul semnăturii", ["SignatureStatus"] = "Starea semnăturii", ["SignatureValid"] = "Semnătură validă", ["Signer"] = "Semnat de", ["SignerFingerprint"] = "Amprenta cheii de semnare", ["SignerName"] = "Semnat de",
            ["Size"] = "Mărime", ["SizeText"] = "Mărime", ["Source"] = "Sursă", ["SourceLabel"] = "Sursă", ["SourceNote"] = "Despre sursă", ["SourceProcessOrDevice"] = "Program sau dispozitiv", ["SourceSha256"] = "Amprenta sursei (SHA-256)",
            ["SourceStation"] = "Stația de unde vine", ["SourceType"] = "Felul sursei", ["Sources"] = "Surse", ["Spellings"] = "Forme în care apare", ["StageIndex"] = "Numărul etapei", ["StageName"] = "Etapă", ["StagedBy"] = "Pregătit de",
            ["StagedUtc"] = "Pregătit la (UTC)", ["StartLocalText"] = "Început (ora României)", ["StartUtc"] = "Început (UTC)", ["State"] = "Stare", ["StateDisplay"] = "Stare", ["StateLabel"] = "Stare", ["StateName"] = "Stare",
            ["StateText"] = "Stare", ["Station"] = "Stație", ["StationLabel"] = "Stație", ["Status"] = "Stare", ["StatusText"] = "Stare", ["StoredPath"] = "Calea copiei păstrate", ["Subject"] = "Subiect", ["Subjects"] = "Subiecte",
            ["Subcategory"] = "Subcategorie", ["Summary"] = "Rezumat", ["SupersededBy"] = "Înlocuit de", ["Support"] = "Probă sau derivare", ["SupportingEvidence"] = "Probe care susțin", ["SuspicionLevel"] = "Nivel de suspiciune",
            ["Suspicious"] = "Suspect", ["Table"] = "Tabel", ["TacticId"] = "ID tactică", ["TacticName"] = "Tactică", ["TacticalExample"] = "Ce faceți", ["Tags"] = "Etichete", ["TargetAccount"] = "Contul vizat",
            ["TargetAccountOrResource"] = "Contul sau resursa vizată", ["TargetEventIds"] = "ID-urile evenimentelor căutate", ["TargetHost"] = "Stația vizată", ["Task"] = "Sarcină", ["TaskId"] = "ID sarcină", ["Technical"] = "Detalii tehnice",
            ["TechnicalSummary"] = "Rezumat tehnic", ["Technique"] = "Tehnică", ["TechniqueId"] = "ID tehnică", ["Techniques"] = "Tehnici", ["TechniquesText"] = "Tehnici", ["Text"] = "Text", ["Thumbprint"] = "Amprenta certificatului",
            ["Time"] = "Ora", ["TimeCreated"] = "Ora", ["TimeMeaning"] = "Ce înseamnă ora", ["TimeSemantics"] = "Ce înseamnă ora", ["TimeSource"] = "De unde este ora", ["TimeText"] = "Ora", ["TimeUncertainty"] = "Cât de sigură este ora",
            ["TimeUtc"] = "Ora (UTC)", ["TimeZoneBasis"] = "Fusul orar folosit", ["Timestamp"] = "Ora", ["TimestampUtc"] = "Ora (UTC)", ["Timezone"] = "Fus orar", ["Title"] = "Titlu", ["To"] = "Până la", ["ToText"] = "Până la",
            ["ToVerify"] = "De verificat", ["Tool"] = "Instrument", ["TotalBytes"] = "Octeți în total", ["TotalTechniques"] = "Tehnici în total", ["Totals"] = "Totaluri", ["Transfer"] = "Transfer", ["TransferDirection"] = "Direcția transferului",
            ["Trigger"] = "Ce l-a declanșat", ["Trusted"] = "De încredere", ["Type"] = "Tip", ["UndatedCount"] = "Fără dată", ["Unjustified"] = "Nejustificat", ["UnlockCount"] = "Deblocări ale ecranului", ["Unreadable"] = "Nu s-a putut citi",
            ["Usage"] = "Folosire", ["User"] = "Utilizator", ["UserOrHost"] = "Utilizator sau stație", ["Username"] = "Utilizator", ["Utc"] = "Ora (UTC)", ["Value"] = "Valoare", ["ValueData"] = "Datele valorii", ["ValueName"] = "Numele valorii",
            ["Verdict"] = "Concluzie", ["Verification"] = "Verificare", ["VerificationText"] = "Verificare", ["Version"] = "Versiune", ["Vid"] = "Codul producătorului (VID)", ["VidPid"] = "Codurile producătorului și produsului (VID/PID)",
            ["VolumeLabel"] = "Eticheta volumului", ["VolumeLetters"] = "Literele volumelor", ["VolumeName"] = "Numele volumului", ["VolumeSerial"] = "Seria volumului", ["VolumeSerials"] = "Seriile volumelor", ["Warning"] = "Avertisment",
            ["DeviceSerialNumber"] = "Seria discului", ["BusType"] = "Felul legăturii discului (cod)", ["DismountReason"] = "Motivul demontării (scris de Windows)", ["VolumeCorrelationId"] = "ID-ul montării",
            ["AvailabeSpaceMinStr"] = "Cel mai mic spațiu liber", ["AvailabeSpaceMaxStr"] = "Cel mai mare spațiu liber", ["LowestFreeSpaceInBytes"] = "Cel mai mic spațiu liber (octeți)", ["HighestFreeSpaceInBytes"] = "Cel mai mare spațiu liber (octeți)",
            ["WeightPoints"] = "Puncte în scor", ["What"] = "Ce", ["WhatToDo"] = "Ce trebuie făcut", ["When"] = "Când", ["WhenUtc"] = "Când (UTC)", ["WhenLocal"] = "Când (ora României)", ["Where"] = "Unde", ["Who"] = "Cine", ["WhoText"] = "Cine",
            ["Why"] = "De ce", ["Witness"] = "Martor", ["Workstation"] = "Stație", ["ZoneName"] = "Zonă DNS", ["Channels"] = "Canale", ["ObjectName"] = "Obiect", ["Authorized"] = "Autorizat", ["Owner"] = "Proprietar",
            ["Offset"] = "Poziția în fișier", ["RecordId"] = "Numărul înregistrării", ["Line"] = "Rând", ["Uncertainty"] = "Cât de sigură este", ["Remotes"] = "Adrese la distanță",

            // ---- the header of a Windows event
            ["Provider.Name"] = "Furnizor", ["Provider.Guid"] = "ID-ul furnizorului", ["Provider.EventSourceName"] = "Sursa evenimentului", ["EventID"] = "ID eveniment", ["TimeCreated.SystemTime"] = "Ora (UTC)", ["EventRecordID"] = "Numărul înregistrării",
            ["Correlation.ActivityID"] = "ID-ul activității", ["Execution.ProcessID"] = "ID-ul procesului care a scris evenimentul", ["Execution.ThreadID"] = "ID-ul firului care a scris evenimentul", ["Computer"] = "Calculator",
            ["Security.UserID"] = "SID-ul contului", ["Opcode"] = "Operația", ["Keywords"] = "Cuvinte-cheie",

            // ---- the data of the usual Windows events (Security, System, PowerShell, Sysmon, Task Scheduler)
            ["SubjectUserSid"] = "SID-ul contului care a cerut", ["SubjectUserName"] = "Contul care a cerut", ["SubjectDomainName"] = "Domeniul contului care a cerut", ["SubjectLogonId"] = "Sesiunea contului care a cerut",
            ["TargetUserSid"] = "SID-ul contului vizat", ["TargetSid"] = "SID-ul contului vizat", ["TargetUserName"] = "Contul vizat", ["TargetDomainName"] = "Domeniul contului vizat", ["TargetLogonId"] = "Sesiunea contului vizat",
            ["TargetLinkedLogonId"] = "Sesiunea legată", ["TargetServerName"] = "Serverul vizat", ["TargetOutboundUserName"] = "Contul folosit în rețea", ["TargetOutboundDomainName"] = "Domeniul contului folosit în rețea",
            ["LogonType"] = "Felul autentificării", ["LogonId"] = "Sesiune", ["LogonGuid"] = "ID-ul autentificării", ["LogonProcessName"] = "Procesul de autentificare", ["AuthenticationPackageName"] = "Metoda de autentificare",
            ["LmPackageName"] = "Versiunea NTLM", ["KeyLength"] = "Lungimea cheii", ["WorkstationName"] = "Stația de unde vine", ["IpAddress"] = "Adresa IP", ["IpPort"] = "Portul", ["ImpersonationLevel"] = "Nivelul de împrumutare a identității",
            ["RestrictedAdminMode"] = "Modul administrator restricționat", ["ElevatedToken"] = "Cu drepturi ridicate", ["VirtualAccount"] = "Cont virtual", ["TransmittedServices"] = "Servicii intermediare", ["SubStatus"] = "Codul detaliat al stării",
            ["FailureReason"] = "Motivul eșecului", ["PrivilegeList"] = "Privilegii", ["MemberName"] = "Membru", ["MemberSid"] = "SID-ul membrului", ["SamAccountName"] = "Numele contului", ["AccountName"] = "Contul", ["AccountExpires"] = "Contul expiră la",
            ["UserAccountControl"] = "Opțiunile contului", ["OldUacValue"] = "Opțiunile vechi ale contului", ["NewUacValue"] = "Opțiunile noi ale contului", ["PasswordLastSet"] = "Parola schimbată la", ["PrimaryGroupId"] = "Grupul principal",
            ["NewProcessId"] = "ID-ul procesului pornit", ["NewProcessName"] = "Programul pornit", ["ParentProcessName"] = "Programul care l-a pornit", ["ProcessId"] = "ID proces", ["ParentProcessId"] = "ID-ul procesului părinte",
            ["TokenElevationType"] = "Felul drepturilor", ["MandatoryLabel"] = "Nivelul de integritate", ["ObjectServer"] = "Componenta care păzește obiectul", ["ObjectType"] = "Felul obiectului", ["ObjectValueName"] = "Numele valorii",
            ["HandleId"] = "ID-ul deschiderii", ["AccessMask"] = "Drepturile cerute (cod)", ["AccessList"] = "Drepturile cerute", ["AccessReason"] = "De ce s-a permis", ["OperationType"] = "Felul operației", ["TransactionId"] = "ID-ul tranzacției",
            ["OldValueType"] = "Felul valorii vechi", ["NewValueType"] = "Felul valorii noi", ["ShareName"] = "Partajare", ["ShareLocalPath"] = "Folderul partajat", ["RelativeTargetName"] = "Fișierul din partajare",
            ["ServiceName"] = "Numele serviciului", ["ServiceFileName"] = "Programul serviciului", ["ServiceType"] = "Felul serviciului", ["ServiceStartType"] = "Pornirea serviciului", ["ServiceAccount"] = "Contul serviciului",
            ["ImagePath"] = "Programul", ["StartType"] = "Pornire", ["TicketOptions"] = "Opțiunile biletului Kerberos", ["TicketEncryptionType"] = "Criptarea biletului Kerberos", ["PreAuthType"] = "Preautentificarea Kerberos",
            ["TaskName"] = "Sarcina planificată", ["TaskContent"] = "Conținutul sarcinii", ["TaskContentNew"] = "Conținutul nou al sarcinii", ["ActionName"] = "Acțiunea sarcinii", ["ResultCode"] = "Codul rezultatului",
            ["DeviceId"] = "ID-ul dispozitivului", ["DeviceDescription"] = "Descrierea dispozitivului", ["ClassId"] = "ID-ul clasei", ["ClassName"] = "Clasa", ["VendorIds"] = "ID-urile producătorului", ["CompatibleIds"] = "ID-uri compatibile",
            ["LocationInformation"] = "Locul conectării", ["RuleAttr"] = "Atributul regulii", ["Application"] = "Aplicația", ["Protocol"] = "Protocol", ["LayerName"] = "Nivelul filtrării", ["FilterRTID"] = "ID-ul filtrului",
            ["SourceAddress"] = "Adresa sursă", ["SourcePort"] = "Portul sursă", ["DestAddress"] = "Adresa de destinație", ["DestPort"] = "Portul de destinație", ["ClientAddress"] = "Adresa clientului", ["ClientName"] = "Numele clientului",
            ["ScriptBlockText"] = "Textul scriptului", ["ScriptBlockId"] = "ID-ul scriptului", ["MessageNumber"] = "Bucata", ["MessageTotal"] = "Câte bucăți", ["ContextInfo"] = "Contextul", ["Payload"] = "Ce s-a executat",
            ["HostApplication"] = "Programul-gazdă", ["PreviousTime"] = "Ora veche", ["NewTime"] = "Ora nouă", ["AuditPolicyChanges"] = "Modificările auditului", ["SubcategoryGuid"] = "ID-ul subcategoriei", ["SubcategoryId"] = "ID subcategorie",
            ["CategoryId"] = "ID categorie", ["UtcTime"] = "Ora (UTC)", ["ProcessGuid"] = "ID-ul unic al procesului", ["ParentProcessGuid"] = "ID-ul unic al procesului părinte", ["Image"] = "Programul", ["ParentImage"] = "Programul care l-a pornit",
            ["ParentCommandLine"] = "Linia de comandă a programului părinte", ["ParentUser"] = "Contul programului părinte", ["CurrentDirectory"] = "Folderul de lucru", ["IntegrityLevel"] = "Nivelul de integritate", ["TerminalSessionId"] = "Sesiunea Windows",
            ["OriginalFileName"] = "Numele original al fișierului", ["FileVersion"] = "Versiunea fișierului", ["Product"] = "Produs", ["Company"] = "Firma", ["TargetFilename"] = "Fișierul scris", ["CreationUtcTime"] = "Creat la (UTC)",
            ["PreviousCreationUtcTime"] = "Creat la, înainte de modificare (UTC)", ["TargetObject"] = "Cheia sau valoarea", ["EventType"] = "Felul evenimentului", ["SourceImage"] = "Programul care a acționat", ["TargetImage"] = "Programul vizat",
            ["SecondsElapsed"] = "Intervalul numărat (secunde)", ["TotalCountDeleteFile"] = "Fișiere șterse, în total", ["TotalCountDeleteFileLogged"] = "Dintre ele, cu numele programului", ["CountDeleteFile"] = "Fișiere șterse de acest program",
            ["ProcessNamesArray"] = "Programele (nume scurtate)", ["CountDeletesInDesktopArray"] = "Șterse din Desktop", ["CountDeletesInDocumentsArray"] = "Șterse din Documente", ["CountDeletesInDownloadsArray"] = "Șterse din Descărcări",
            ["CountDeletesInMusicArray"] = "Șterse din Muzică", ["CountDeletesInPicturesArray"] = "Șterse din Imagini", ["CountDeletesInVideosArray"] = "Șterse din Videoclipuri", ["CountDeletesInOtherArray"] = "Șterse din alte foldere", ["EulaAccepted"] = "Licență acceptată (1 = da, 0 = nu)",
            ["SourceProcessId"] = "ID-ul procesului care a acționat", ["TargetProcessId"] = "ID-ul procesului vizat", ["SourceProcessGuid"] = "ID-ul unic al procesului care a acționat", ["TargetProcessGuid"] = "ID-ul unic al procesului vizat",
            ["GrantedAccess"] = "Drepturile primite (cod)", ["CallTrace"] = "Urma apelurilor", ["ImageLoaded"] = "Biblioteca încărcată", ["Signed"] = "Semnat digital", ["Signature"] = "Semnătura digitală", ["SourceIp"] = "Adresa IP sursă",
            ["SourceHostname"] = "Numele sursei", ["DestinationIp"] = "Adresa IP de destinație", ["DestinationHostname"] = "Numele destinației", ["DestinationPort"] = "Portul de destinație", ["Initiated"] = "Pornită de pe stație",
            ["QueryName"] = "Numele căutat", ["QueryResults"] = "Răspunsul", ["QueryStatus"] = "Starea căutării", ["PipeName"] = "Canalul (pipe)", ["Consumer"] = "Consumatorul WMI", ["Filter"] = "Filtrul WMI", ["Query"] = "Interogarea", ["Archived"] = "Arhivat",
        };
    }
}
