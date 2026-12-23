using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using LogAnalyzer.Core.Models;

namespace LogAnalyzer.Core.Services.Details
{
    /// <summary>One field as it was read, with the name the program or Windows gives it; <see cref="DetailSheet.Shown"/> is what a person reads.</summary>
    public sealed record DetailField(string Section, string Name, string Value)
    {
        /// <summary>The names inside a value that holds a whole row („EventId=7045; Level=…”), in their order; empty for a plain value.</summary>
        internal IReadOnlyList<string> Parts { get; init; } = [];
    }

    public sealed record RelatedItem(DateTime TimeUtc, string Kind, string Summary, string Link, object Source);

    /// <summary>Everything the detail window and its PDF show for one item: fields, meaning, related items, raw form.</summary>
    public sealed class DetailSheet
    {
        public string Title { get; init; } = "";
        public string Kind { get; init; } = "";
        public DateTime? TimeUtc { get; init; }
        public List<DetailField> Fields { get; } = new();
        /// <summary>The fields with their Romanian names (<see cref="FieldNames"/>); those without one stand last.</summary>
        public IReadOnlyList<ShownField> Shown => FieldNames.Show(Fields, ProcessCreation);
        /// <summary>4688: <c>ProcessId</c> there is the process that started the new one.</summary>
        private bool ProcessCreation => Source is ParsedEvent { EventId: 4688 } e && EventFacts.From(e, "Security");
        public List<string> Meaning { get; } = new();
        public List<RelatedItem> Related { get; } = new();
        /// <summary>Where related events were looked for and how far; empty when the item is not correlated at all.</summary>
        public string RelatedScope { get; set; } = "";
        public string Raw { get; set; } = "";
        public object? Source { get; init; }

        public string TimeText => TimeUtc is { } t
            ? $"{t:yyyy-MM-dd HH:mm:ss} UTC  ·  {LogAnalyzer.Dfir.Language.StationClock.Romanian(new DateTimeOffset(DateTime.SpecifyKind(t, DateTimeKind.Utc)), "yyyy-MM-dd HH:mm:ss")} ora României"
            // a check of the station is not a moment in time: nothing is said about the time it does not have
            : Source?.GetType().Name == "ControlCheck" ? ""
            : "fără timestamp (nu se completează cu ora curentă)";

        public string ToPlainText()
        {
            var sb = new StringBuilder();
            sb.AppendLine($"{Title}  [{Kind}]");
            sb.AppendLine(TimeText);
            foreach (var g in Shown.GroupBy(f => f.Group))
            {
                sb.AppendLine().AppendLine(g.Key.ToUpperInvariant());
                foreach (var f in g) sb.AppendLine($"  {f.Label}: {f.Value}");
            }
            if (Meaning.Count > 0)
            {
                sb.AppendLine().AppendLine("CE ÎNSEAMNĂ");
                foreach (var m in Meaning) sb.AppendLine("  " + m);
            }
            if (Related.Count > 0 || RelatedScope.Length > 0)
            {
                sb.AppendLine().AppendLine("CORELATE");
                if (RelatedScope.Length > 0) sb.AppendLine("  " + RelatedScope);
                foreach (var r in Related) sb.AppendLine($"  {EventTimeText.Utc(r.TimeUtc)}  {r.Kind}  {r.Summary}  ({r.Link})");
            }
            if (Raw.Length > 0) sb.AppendLine().AppendLine("BRUT").AppendLine(Raw);
            return sb.ToString();
        }
    }

    /// <summary>Builds a <see cref="DetailSheet"/> for any item the application shows in a grid.</summary>
    public static class DetailSheetBuilder
    {
        /// <summary>Events loaded in the session, used to find related events. Set by the main view model.</summary>
        public static Func<IEnumerable<ParsedEvent>>? EventCorpus { get; set; }

        public static DetailSheet Build(object item) => DetailSheetPasswords.Hide(WithEverything(item));

        private static DetailSheet WithEverything(object item) => item switch
        {
            ParsedEvent ev => ForEvent(ev),
            RegistryArtifact ra => ForRegistry(ra),
            TimelineItem ti => ForTimeline(ti),
            _ => ForObject(item),
        };

        // ---- Windows events ------------------------------------------------------------------------------------

        private static DetailSheet ForEvent(ParsedEvent ev)
        {
            var sheet = new DetailSheet
            {
                Title = $"Eveniment {ev.EventId} — {ev.ProviderName}",
                Kind = "Eveniment Windows",
                TimeUtc = ev.TimeCreated == default ? null : EventTimeText.ToUtc(ev.TimeCreated),
                Source = ev,
            };
            Add(sheet, "Antet", "Event ID", ev.EventId.ToString());
            Add(sheet, "Antet", "Furnizor", ev.ProviderName);
            Add(sheet, "Antet", "Nivel", EventLevelText.Romanian(ev.Level));
            Add(sheet, "Antet", "Calculator", ev.MachineName);

            var data = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (TryParseXml(ev.XmlData, out var doc))
            {
                sheet.Raw = doc!.ToString();
                ReadEventXml(doc!, sheet, data);
            }
            else if (!string.IsNullOrWhiteSpace(ev.XmlData))
            {
                sheet.Raw = ev.XmlData!;
                Add(sheet, "Date", "Conținut", ev.XmlData);
            }
            if (!string.IsNullOrWhiteSpace(ev.Message)) Add(sheet, "Mesaj", "Text", ev.Message);

            EventMeaning.Explain(ev.EventId, ev.ProviderName ?? "", data, sheet.Meaning);
            // an event with a description below is not also called unexplained (tester T1, 22.12.2026)
            if (sheet.Meaning.Count == 0 && (CopiedText.From(ev) || string.IsNullOrWhiteSpace(ev.OfficialDescription)))
                sheet.Meaning.Add($"Evenimentul {ev.EventId} al sursei „{ev.ProviderName}” nu are încă o explicație scrisă în aplicație. Câmpurile lui sunt în fila câmpurilor, mesajul Windows în secțiunea „Mesaj”.");
            // Owner 2026-10-11: the knowledge base's sample event (another computer, another person) was shown as „Exemplu de abuz”. It is gone;
            // what remains of the external source is labelled as such and its severity word is translated.
            // events stored before the fix may still carry the sample event text: never shown
            if (!string.IsNullOrWhiteSpace(ev.TacticalExample) && !ev.TacticalExample.Contains("Security ID:", StringComparison.OrdinalIgnoreCase) && !ev.TacticalExample.Contains("Account Name:", StringComparison.OrdinalIgnoreCase))
                sheet.Meaning.Add("Ce faceți: " + ev.TacticalExample);
            // only the knowledge base sets a reference; every other description and rating was written by this application (the parsers)
            bool copied = CopiedText.From(ev), external = !copied && !string.IsNullOrWhiteSpace(ev.ReferenceUrl);
            if (!string.IsNullOrWhiteSpace(ev.PotentialCriticality))
                sheet.Meaning.Add(System.Text.RegularExpressions.Regex.IsMatch(ev.PotentialCriticality, @"\bT\d{4}\b")
                    ? "Tehnica MITRE ATT&CK asociată de aplicație: " + ev.PotentialCriticality + "."
                    : "Importanță (apreciere a aplicației sau a bazei de cunoștințe): " + ItemMeaning.Severity(ev.PotentialCriticality) + ".");
            if (!copied && !string.IsNullOrWhiteSpace(ev.OfficialDescription))
                sheet.Meaning.Add((external ? "Descriere din sursa externă (în engleză): " : "Explicația aplicației: ") + ev.OfficialDescription);
            if (external) sheet.Meaning.Add("Referință: " + ev.ReferenceUrl);

            FindRelated(ev, data.Count > 0 ? data : TextFields(ev), sheet);
            return sheet;
        }

        private static void ReadEventXml(XDocument doc, DetailSheet sheet, Dictionary<string, string> data)
        {
            var root = doc.Root!;
            var system = root.Elements().FirstOrDefault(e => e.Name.LocalName == "System");
            if (system is not null)
            {
                foreach (var e in system.Elements())
                {
                    string name = e.Name.LocalName;
                    if (e.HasAttributes && !e.HasElements && string.IsNullOrEmpty(e.Value))
                        foreach (var a in e.Attributes()) Add(sheet, "System", $"{name}.{a.Name.LocalName}", a.Value);
                    else Add(sheet, "System", name, e.Value);
                }
            }
            foreach (var section in root.Elements().Where(e => e.Name.LocalName is "EventData" or "UserData" or "RenderingInfo"))
            {
                int unnamed = 0;
                foreach (var d in section.Descendants().Where(x => !x.HasElements))
                {
                    var name = d.Attribute("Name")?.Value ?? (d.Name.LocalName == "Data" ? $"Data[{unnamed++}]" : d.Name.LocalName);
                    var value = d.Value;
                    data[name] = value;
                    Add(sheet, section.Name.LocalName, name, Annotate(name, value));
                }
            }
        }

        /// <summary>Adds a plain-language reading next to codes the investigator would otherwise look up.</summary>
        private static string Annotate(string name, string value)
        {
            var n = name.ToLowerInvariant();
            if (n == "logontype" && EventMeaning.LogonTypes.TryGetValue(value, out var lt)) return $"{value} ({lt})";
            if ((n is "status" or "substatus" or "failurereason") && EventMeaning.NtStatus.TryGetValue(value.ToLowerInvariant(), out var st)) return $"{value} ({st})";
            if (n.EndsWith("sid", StringComparison.Ordinal) && EventMeaning.WellKnownSids.TryGetValue(value, out var sid)) return $"{value} ({sid})";
            if (n is "tokenelevationtype" && EventMeaning.ElevationTypes.TryGetValue(value, out var el)) return $"{value} ({el})";
            return value;
        }

        /// <summary>
        /// Which fields may be compared with which: only values of the same kind relate two events (a process id with a process id, never with the
        /// <c>Level</c> or another number of the System part, which is not read here). Process and logon ids are numbers of one computer.
        /// </summary>
        private static readonly (string Kind, string[] Fields)[] CorrelationKinds =
        {
            ("logon", ["TargetLogonId", "SubjectLogonId", "LogonId", "TargetLinkedLogonId"]),
            ("process", ["NewProcessId", "ProcessId", "ParentProcessId", "SourceProcessId", "TargetProcessId"]),
            ("address", ["IpAddress", "SourceIp", "DestinationIp", "SourceAddress", "DestAddress", "ClientAddress"]),
            ("account", ["TargetUserName", "SubjectUserName", "AccountName", "User", "UserName", "SamAccountName"]),
            ("computer", ["WorkstationName", "Workstation"]),
            ("file", ["NewProcessName", "ParentProcessName", "Image", "ParentImage", "SourceImage", "TargetImage", "ImagePath", "ImageLoaded", "TargetFilename"]),
        };

        /// <summary>The value as two events are compared, or null when it says nothing about which events belong together.</summary>
        private static string? Comparable(string kind, string value)
        {
            var v = value.Trim();
            if (!IsMeaningful(v)) return null;
            if (kind is "process" or "logon")
            {
                long n;
                bool read = v.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                    ? long.TryParse(v.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out n)
                    : long.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out n);
                if (!read) return null;
                // 0 and 4 are the idle and System processes; 0x3e4..0x3e7 are the service logons every computer always has
                return n <= 4 || (kind == "logon" && n is >= 0x3e4 and <= 0x3e7) ? null : n.ToString(CultureInfo.InvariantCulture);
            }
            if (kind == "address")
            {
                if (v.StartsWith("::ffff:", StringComparison.OrdinalIgnoreCase)) v = v[7..];
                return v is "127.0.0.1" or "0.0.0.0" or "::" ? null : v;
            }
            if (kind == "account")
            {
                v = v[(v.LastIndexOf('\\') + 1)..];
                return IsMeaningful(v) ? v : null;
            }
            // the programs of Windows itself are started all the time and relate nothing
            if (kind == "file") return v.Contains('\\') && !v.Contains(@"\Windows\", StringComparison.OrdinalIgnoreCase) ? v : null;
            return v;
        }

        private static List<(string Kind, string Field, string Value, string Shown)> CorrelationValues(Dictionary<string, string> data)
        {
            var found = new List<(string, string, string, string)>();
            foreach (var (kind, fields) in CorrelationKinds)
                foreach (var field in fields)
                    if (data.TryGetValue(field, out var raw) && Comparable(kind, raw) is { } v) found.Add((kind, field, v, raw));
            return found;
        }

        /// <summary>The named fields of the data part of an event's XML; empty when there is no XML. The System part is never read.</summary>
        private static Dictionary<string, string> DataFields(string? xml)
        {
            var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (!TryParseXml(xml, out var doc) || doc is null) return fields;
            foreach (var section in doc.Root!.Elements().Where(e => e.Name.LocalName is "EventData" or "UserData"))
                foreach (var d in section.Descendants().Where(x => !x.HasElements))
                    fields[d.Attribute("Name")?.Value ?? d.Name.LocalName] = d.Value;
            return fields;
        }

        /// <summary>
        /// What an event of a CSV export says in its text with certainty (the labels of a Security event): the accounts, the logon sessions and the address. An event with its XML gives nothing here.
        /// </summary>
        private static Dictionary<string, string> TextFields(ParsedEvent ev)
        {
            var found = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (!FromText(ev) || !EventFacts.From(ev, "Security")) return found;
            void Take(string name, string? value) { if (!string.IsNullOrWhiteSpace(value)) found[name] = value; }
            Take("SubjectUserName", EventFacts.Field(ev, "SubjectUserName", "Account Name", "Subject"));
            Take("TargetUserName", EventFacts.Field(ev, "TargetUserName", "Account Name", "New Logon"));
            Take("SubjectLogonId", EventFields.Line(ev.Message, "Logon ID", "Subject"));
            Take("TargetLogonId", EventFields.Line(ev.Message, "Logon ID", "New Logon"));
            Take("IpAddress", EventFacts.Field(ev, "IpAddress", "Source Network Address"));
            return found;
        }

        private static bool FromText(ParsedEvent ev) => string.IsNullOrWhiteSpace(ev.XmlData) && !string.IsNullOrWhiteSpace(ev.Message);

        private static void FindRelated(ParsedEvent ev, Dictionary<string, string> data, DetailSheet sheet)
        {
            var corpus = EventCorpus?.Invoke();
            if (corpus is null) return;
            var keys = CorrelationValues(data);
            var window = TimeSpan.FromMinutes(10);
            var events = corpus.ToList();
            if (keys.Count == 0)
            {
                sheet.RelatedScope = FromText(ev)
                    ? "Evenimentul vine dintr-un export CSV: nu are câmpuri separate, iar din textul lui nu s-a citit cu certitudine un cont, o sesiune sau o adresă; legăturile se pot căuta după numele contului. Nu s-au căutat evenimente corelate."
                    : "Evenimentul nu are câmpuri după care să fie corelat (cont, sesiune, proces, adresă); nu s-au căutat evenimente corelate.";
                return;
            }
            var at = EventTimeText.ToUtc(ev.TimeCreated);
            if (ev.TimeCreated == default)
            {
                sheet.RelatedScope = "Evenimentul nu are oră; nu s-au căutat evenimente corelate.";
                return;
            }
            sheet.RelatedScope = $"Căutate numai printre cele {events.Count} evenimente afișate în aplicație în acest moment, la cel mult 10 minute distanță.";
            if (FromText(ev)) sheet.RelatedScope += " Evenimentul vine dintr-un export CSV: contul, sesiunea și adresa au fost citite din textul lui.";
            foreach (var other in events)
            {
                if (ReferenceEquals(other, ev) || other.TimeCreated == default) continue;
                var time = EventTimeText.ToUtc(other.TimeCreated);
                if ((time - at).Duration() > window) continue;
                string? reason = null;
                var theirs = CorrelationValues(FromText(other) ? TextFields(other) : DataFields(other.XmlData));
                bool otherComputer = !string.IsNullOrEmpty(ev.MachineName) && !string.IsNullOrEmpty(other.MachineName)
                                     && !ev.MachineName.Equals(other.MachineName, StringComparison.OrdinalIgnoreCase);
                foreach (var key in keys)
                {
                    if (otherComputer && key.Kind is "process" or "logon") continue;
                    if (!theirs.Any(t => t.Kind == key.Kind && t.Value.Equals(key.Value, StringComparison.OrdinalIgnoreCase))) continue;
                    reason = $"{FieldNames.Of(key.Field, sheet.Source is ParsedEvent { EventId: 4688 }) ?? key.Field}: {key.Shown}";
                    break;
                }
                if (reason is null) continue;
                sheet.Related.Add(new RelatedItem(time, $"EID {other.EventId}", Shorten(other.Message ?? other.ProviderName ?? "", 140), reason, other));
                if (sheet.Related.Count >= 200) { sheet.RelatedScope += " Lista este trunchiată la primele 200."; break; }
            }
            if (sheet.Related.Count == 0) sheet.RelatedScope += " Niciunul dintre ele nu a fost găsit corelat.";
            sheet.Related.Sort((a, b) => a.TimeUtc.CompareTo(b.TimeUtc));
        }

        private static bool IsMeaningful(string v) =>
            !string.IsNullOrWhiteSpace(v) && v is not ("-" or "0x0" or "0" or "::1" or "127.0.0.1" or "SYSTEM" or "LOCAL SERVICE" or "NETWORK SERVICE" or "0x3e7" or "0x3e5" or "0x3e4");

        // ---- registry / timeline ----------------------------------------------------------------------------

        private static DetailSheet ForRegistry(RegistryArtifact ra)
        {
            var sheet = new DetailSheet { Title = $"Registry — {ra.ValueName ?? ra.KeyPath}", Kind = "Artefact registry", TimeUtc = ra.LastWriteTime?.ToUniversalTime(), Source = ra };
            Add(sheet, "Cheie", "Cale", ra.KeyPath);
            Add(sheet, "Cheie", "Hive", ra.HiveType);
            Add(sheet, "Valoare", "Nume", ra.ValueName);
            Add(sheet, "Valoare", "Date", ra.ValueData);
            Add(sheet, "Evaluare", "Categorie", ra.Category);
            Add(sheet, "Evaluare", "Nivel de suspiciune", ra.SuspicionLevel);
            ItemMeaning.ExplainRegistry(ra.KeyPath, ra.ValueName, ra.ValueData, ra.SuspicionLevel, sheet.Meaning);
            if (ra.LastWriteTime is null) sheet.Meaning.Add("Ora ultimei scrieri a cheii nu este disponibilă în această sursă.");
            else sheet.Meaning.Add("Ora afișată este ultima scriere a CHEII (LastWriteTime), nu neapărat momentul în care a fost setată această valoare.");
            var path = (ra.KeyPath ?? "").ToLowerInvariant();
            // \Run, \RunOnce, \RunServices only: "\RunMRU" is what the user typed in Win+R, not a start-up entry (senior review A.5)
            if (System.Text.RegularExpressions.Regex.IsMatch(path, @"\\run(once|services)?(\\|$)")) sheet.Meaning.Add("Cheie de pornire automată: programul din valoare rulează la fiecare autentificare/pornire. Mecanism frecvent de persistență (MITRE T1547.001).");
            if (path.Contains(@"\services\")) sheet.Meaning.Add("Configurație de serviciu Windows: ImagePath/ServiceDll indică ce rulează ca serviciu (MITRE T1543.003).");
            if (path.Contains("userassist")) sheet.Meaning.Add("UserAssist: programe lansate din interfața grafică de utilizator (numele sunt codate ROT13).");
            sheet.Raw = JsonSerializer.Serialize(ra, new JsonSerializerOptions { WriteIndented = true });
            return sheet;
        }

        private static DetailSheet ForTimeline(TimelineItem ti)
        {
            var sheet = new DetailSheet { Title = string.IsNullOrEmpty(ti.Title) ? ti.Category : ti.Title, Kind = "Element de cronologie", TimeUtc = ti.Timestamp == default ? null : EventTimeText.ToUtc(ti.Timestamp), Source = ti };
            Add(sheet, "Element", "Sursă", ti.Source);
            Add(sheet, "Element", "Categorie", ti.Category);
            Add(sheet, "Element", "Severitate", ti.Severity);
            Add(sheet, "Element", "Utilizator / stație", ti.UserOrHost);
            Add(sheet, "Element", "MITRE", ti.MitreTags);
            Add(sheet, "Descriere", "Text", ti.Description);
            ItemMeaning.Explain(ti, sheet.Meaning);
            var corpus = EventCorpus?.Invoke();
            if (corpus is not null && ti.Timestamp != default)
            {
                var at = EventTimeText.ToUtc(ti.Timestamp);
                var events = corpus.ToList();
                var near = events.Where(e => e.TimeCreated != default && (EventTimeText.ToUtc(e.TimeCreated) - at).Duration() <= TimeSpan.FromMinutes(2)).ToList();
                foreach (var ev in near.Take(100))
                    sheet.Related.Add(new RelatedItem(EventTimeText.ToUtc(ev.TimeCreated), $"EID {ev.EventId}", Shorten(ev.Message ?? "", 140), "±2 minute", ev));
                sheet.RelatedScope = $"Căutate numai printre cele {events.Count} evenimente afișate în aplicație în acest moment (±2 minute)."
                    + (near.Count > 100 ? $" Sunt listate 100 din {near.Count}." : near.Count == 0 ? " Niciunul dintre ele nu este în acest interval." : "");
            }
            sheet.Raw = JsonSerializer.Serialize(ti, new JsonSerializerOptions { WriteIndented = true });
            return sheet;
        }

        // ---- anything else ----------------------------------------------------------------------------------

        private static DetailSheet ForObject(object item)
        {
            var type = item.GetType();
            var sheet = new DetailSheet { Title = DisplayName(item), Kind = ItemMeaning.KindName(type.Name), TimeUtc = FindTime(item), Source = item };
            ItemMeaning.Explain(item, sheet.Meaning);
            foreach (var p in type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.GetIndexParameters().Length == 0))
            {
                object? v;
                try { v = p.GetValue(item); }
                catch (TargetInvocationException) { continue; }
                if (v is null) continue;
                // a time of a case is one value with its own words, not a row of parts („Ora, IsKnown”)
                if (v is LogAnalyzer.Dfir.Model.Timestamp time) { Add(sheet, "Proprietăți", p.Name, time.Utc is { } utc ? Format(utc) : "oră necunoscută"); continue; }
                // „cause unknown” says nothing
                if (v is Enum && v.GetType().Name == "UndeterminedCause" && v.ToString() == "Necunoscuta") continue;
                if (p.Name == "TimeSemantics" && v is string semantics) { Add(sheet, "Proprietăți", p.Name, LogAnalyzer.Dfir.Language.TimeSources.Ro(semantics)); continue; }
                if (v is string or ValueType) { Add(sheet, "Proprietăți", p.Name, Words(v)); continue; }
                if (v is IEnumerable e)
                {
                    int i = 0;
                    foreach (var x in e)
                    {
                        if (i++ >= 200) break;
                        if (x is string or ValueType) Add(sheet, p.Name, $"#{i}", Format(x));
                        else if (Flatten(x) is { Count: > 0 } parts) sheet.Fields.Add(new DetailField(p.Name, $"#{i}", string.Join("; ", parts.Select(v => $"{v.Name}={v.Value}"))) { Parts = parts.ConvertAll(v => v.Name) });
                    }
                    continue;
                }
                foreach (var sp in v.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(sp => sp.GetIndexParameters().Length == 0))
                {
                    object? sv;
                    try { sv = sp.GetValue(v); } catch (TargetInvocationException) { continue; }
                    if (sv is string or ValueType) Add(sheet, p.Name, sp.Name, Format(sv));
                }
            }
            try { sheet.Raw = JsonSerializer.Serialize(item, item.GetType(), new JsonSerializerOptions { WriteIndented = true, MaxDepth = 16 }); }
            catch (Exception ex) when (ex is NotSupportedException or JsonException or InvalidOperationException) { sheet.Raw = item.ToString() ?? ""; }
            return sheet;
        }

        /// <summary>The enum values a person would read as a name from the code, in words.</summary>
        private static string Words(object v) => v switch
        {
            LogAnalyzer.Dfir.Model.Classification c => LogAnalyzer.Dfir.Language.RoLabels.Classification(c),
            LogAnalyzer.Dfir.Model.Confidence c => c switch { LogAnalyzer.Dfir.Model.Confidence.High => "ridicată", LogAnalyzer.Dfir.Model.Confidence.Medium => "medie", _ => "scăzută" },
            LogAnalyzer.Dfir.Model.TemporalType t => LogAnalyzer.Dfir.Language.RoLabels.Temporal(t),
            Enum e when e.GetType().Name == "UndeterminedCause" => e.ToString() switch
            {
                "SursaNecitita" => "o sursă necesară nu a putut fi citită",
                "RegulaInstitutiei" => "lipsește regula instituției",
                "RegistrulInstitutiei" => "lipsește registrul instituției",
                "CodulAnterior" => "nu s-a introdus codul de ancorare de pe procesul-verbal anterior",
                _ => Format(e),
            },
            _ => Format(v),
        };

        private static string DisplayName(object item)
        {
            if (item is LogAnalyzer.Dfir.Model.TimelineEvent row && ItemMeaning.IsUsnDeletion(row) && row.Path.Length > 0) return "Șters: " + row.Path;
            foreach (var n in new[] { "Title", "Name", "IncidentId", "FindingId", "Path", "ProgramPath", "Summary" })
                if (item.GetType().GetProperty(n)?.GetValue(item) is string s && s.Length > 0) return s;
            return ItemMeaning.KindName(item.GetType().Name);
        }

        private static DateTime? FindTime(object item)
        {
            foreach (var n in new[] { "TimeUtc", "TimeCreated", "Timestamp", "CreatedUtc", "CreatedAt", "FirstSeenUtc", "Time" })
            {
                var v = item.GetType().GetProperty(n)?.GetValue(item);
                switch (v)
                {
                    case DateTime d when d != default: return d.Kind == DateTimeKind.Local ? d.ToUniversalTime() : d;
                    case DateTimeOffset o: return o.UtcDateTime;
                }
                if (v?.GetType().GetProperty("Utc")?.GetValue(v) is DateTimeOffset u) return u.UtcDateTime;
            }
            return null;
        }

        /// <summary>The simple properties of a row inside a list, in their order.</summary>
        private static List<(string Name, string Value)> Flatten(object x)
        {
            var parts = new List<(string, string)>();
            foreach (var p in x.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.GetIndexParameters().Length == 0))
            {
                object? v;
                try { v = p.GetValue(x); }
                catch (TargetInvocationException) { continue; }
                if (v is string or ValueType) parts.Add((p.Name, Format(v)));
            }
            return parts;
        }

        private static string Format(object? v) => v switch
        {
            null => "",
            // a time with a known kind is shown in UTC with its zone; a plain date keeps what it says
            DateTime d => d.Kind == DateTimeKind.Unspecified ? d.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) : EventTimeText.Utc(d),
            DateTimeOffset o => o.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture),
            bool b => b ? "da" : "nu",
            _ => Convert.ToString(v, CultureInfo.InvariantCulture) ?? "",
        };

        private static bool TryParseXml(string? xml, out XDocument? doc)
        {
            doc = null;
            if (string.IsNullOrWhiteSpace(xml) || !xml.TrimStart().StartsWith('<')) return false;
            try { doc = LogAnalyzer.Dfir.IO.SafeXml.Parse(xml); return doc.Root is not null; }
            catch (System.Xml.XmlException) { return false; }
        }

        private static void Add(DetailSheet s, string section, string name, string? value)
        {
            if (!string.IsNullOrEmpty(value)) s.Fields.Add(new DetailField(section, name, value));
        }

        private static string Shorten(string s, int n)
        {
            s = LogAnalyzer.Dfir.Privacy.SecretMask.Apply(s).ReplaceLineEndings(" ");   // before the cut: half a password is not recognised
            return s.Length <= n ? s : s[..n] + "…";
        }
    }
}
