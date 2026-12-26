using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Core.Services;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Infrastructure.Services;
using SecretMask = LogAnalyzer.Dfir.Privacy.SecretMask;

namespace LogAnalyzer.UI.ViewModels
{
    /// <summary>What the advanced pages show from a case and from its events in plain words.</summary>
    public static class AdvancedCaseData
    {
        // ---------------------------------------------------------------- the timeline

        /// <summary>A plain line for an event whose meaning is known, from its named fields; null = the raw text is all that is said.</summary>
        public static string? PlainLine(ParsedEvent e)
        {
            string Who() => EventFacts.Actor(e) is { Length: > 0 } a ? $"Contul {a}" : "Un cont care nu este numit în eveniment";
            if (EventFacts.Process(e) is { } p)
            {
                var program = p.Image.Length > 0 ? p.Image : p.Command.Program;
                var line = p.Command.Text.Length > 0 ? $"linia de comandă: {EventFacts.Shown(p.Command.Text)}" : "linia de comandă nu este în eveniment";
                var parent = p.ParentImage.Length > 0 ? $", pornit de {p.ParentImage}" : "";
                return $"{Who()} a pornit programul {program}{parent} ({line}).";
            }
            if (EventFacts.Service(e) is { } s)
                return $"S-a instalat {(s.IsDriver ? "driverul" : "serviciul")} „{s.Name}” (fișier: {(s.File.Length > 0 ? EventFacts.Shown(s.File) : "nespecificat")}).";
            if (EventFacts.Script(e) is not null)
                return "S-a executat un script PowerShell; textul lui este mai jos.";
            if (!EventFacts.From(e, "Security")) return null;
            string? Target(string section) => EventFacts.Target(e, section);
            string From() => EventFacts.Field(e, "IpAddress", "Source Network Address") is { Length: > 1 } ip && ip != "-" ? $" de la adresa {ip}" : "";
            string LogonType() => EventFacts.Field(e, "LogonType", "Logon Type") is { Length: > 0 } t ? $", tip de autentificare {t}" : "";
            return e.EventId switch
            {
                4624 when Target("New Logon") is { } t => $"S-a autentificat contul {t}{From()}{LogonType()}.",
                4625 when Target("Account For Which Logon Failed") is { } t => $"Autentificare eșuată pentru contul {t}{From()}{LogonType()}.",
                4720 when Target("New Account") is { } t => $"{Who()} a creat contul {t}.",
                4726 when Target("Target Account") is { } t => $"{Who()} a șters contul {t}.",
                4698 when EventFacts.Field(e, "TaskName", "Task Name") is { } task => $"{Who()} a creat activitatea planificată {task}.",
                1102 => $"{Who()} a golit jurnalul de securitate.",
                _ => null,
            };
        }

        /// <summary>The text of a timeline card: the plain line first, the event's own text under it; an unknown event keeps only its own text.</summary>
        public static string TimelineText(ParsedEvent e)
        {
            var own = CommandEvents.Contains(e.EventId) ? SecretMask.Apply(e.Message ?? "-") : e.Message ?? "-";
            return PlainLine(e) is { } plain ? plain + Environment.NewLine + own : own;
        }

        /// <summary>The events whose own text holds a command or a script, so it can hold a password: process start, service, scheduled task, PowerShell.</summary>
        private static readonly HashSet<int> CommandEvents = [1, 400, 403, 600, 800, 4103, 4104, 4688, 4697, 4698, 4702, 7045];

        // ---------------------------------------------------------------- the case timeline, when no log file gave events

        /// <summary>In the place of an event's XML, for a record taken from the case timeline: the analysis engines do not count such records.</summary>
        public const string CaseTimelineMarker = "<FromCaseTimeline/>";

        private const string SeverityNotSet = "nestabilită";

        /// <summary>The summary next to the timeline: a row without a time is not „01.01.0001”, and rows without a severity are not „Informativ”.</summary>
        public static TimelineSummary PageSummary(IReadOnlyList<TimelineItem> items)
        {
            static TimelineItem Utc(TimelineItem i) => new() { Timestamp = StoredTime.ToUtc(i.Timestamp), Severity = i.Severity };
            var all = TimelineSummary.From(items.Select(Utc));
            if (items.Count == 0) return all;
            var timed = TimelineSummary.From(items.Where(i => i.Timestamp.Ticks != 0).Select(Utc));
            var noTime = timed.Count == 0 ? "ora necunoscută" : null;
            return all with
            {
                First = noTime ?? timed.First, Last = noTime ?? timed.Last,
                Peak = items.All(i => i.Severity == SeverityNotSet) ? "nestabilită (cronologia cazului nu dă severitate rândurilor)" : all.Peak,
            };
        }

        /// <summary>One row of the case timeline as the page „Cronologia evenimentelor” shows it. The timeline has no severity, so none is claimed.</summary>
        public static TimelineItem TimelineRow(TimelineEvent e) => new()
        {
            Timestamp = e.Time.Utc?.UtcDateTime ?? default,
            Source = e.Source,
            Title = e.Source.StartsWith("EventLog:", StringComparison.Ordinal) ? "Jurnal Windows: " + e.Source["EventLog:".Length..] : Meaning(e.Source),
            Category = int.TryParse(e.EventId, out var id) ? $"EID {id}" : Meaning(e.Source),
            Severity = SeverityNotSet,
            Description = SecretMask.Apply(e.Summary) + (TimeMeaning(e.TimeSemantics) is { Length: > 0 } m ? $" (ora este {m})" : ""),
            UserOrHost = e.User.Length > 0 ? e.User : e.Host.Length > 0 ? e.Host : "-",
        };

        /// <summary>The row as a Windows log record when it is one; null otherwise. It carries what the timeline has, not the whole event.</summary>
        public static ParsedEvent? EventRecord(TimelineEvent e) =>
            e.Source.StartsWith("EventLog:", StringComparison.Ordinal) && int.TryParse(e.EventId, out var id)
                ? new ParsedEvent
                {
                    EventId = id, TimeCreated = e.Time.Utc?.UtcDateTime ?? default, ProviderName = e.Provider.Length > 0 ? e.Provider : e.Source["EventLog:".Length..],
                    MachineName = e.Host.Length > 0 ? e.Host : null, Message = SecretMask.Apply(e.Summary), XmlData = CaseTimelineMarker,
                }
                : null;

        /// <summary>What „Analiza riscului” says when no score is shown for the open case.</summary>
        public static (string Level, string Summary) NoCaseScore(int eventsRead) => eventsRead > 0
            ? ("NEDETERMINAT (scorul nu s-a calculat)",
               "Scorul de risc nu se calculează singur la deschiderea unui caz. Constatările cazului, cu gravitatea fiecăreia, sunt în „Investigație completă”, secțiunea „Constatări”, și în raport. Butonul de analiză calculează scorul din evenimentele încărcate.")
            : ("NEDETERMINAT (cazul nu are jurnale Windows citite)",
               "Scorul de risc se calculează din evenimente citite din fișiere de jurnal Windows (.evtx), iar cazul deschis nu are niciunul citit: nu s-a calculat. Constatările cazului sunt în „Investigație completă”, secțiunea „Constatări”, și în raport.");

        // ---------------------------------------------------------------- the registry records of a case

        private static readonly string[] HivePrefixes = ["SYSTEM\\", "SOFTWARE\\", "NTUSER\\", "UsrClass\\", "Amcache.hve\\", "SAM\\", "SECURITY\\"];

        /// <summary>A timeline event a registry parser made: its locator names a place in a hive (the locator survives a reopened case, the parser fields do not).</summary>
        public static bool IsRegistryRecord(TimelineEvent e) => HivePrefixes.Any(p => e.Locator.StartsWith(p, StringComparison.OrdinalIgnoreCase));

        private static string Meaning(string source) => source switch
        {
            "RunKey" => "Persistență · program pornit automat (cheie Run)",
            "Service" => "Persistență · serviciu",
            "TaskCache" => "Persistență · activitate planificată",
            "Winlogon" => "Persistență · valoare Winlogon",
            "IFEO" => "Persistență · depanator atașat unui program (IFEO)",
            "SystemConfig" => "Configurație · setare de sistem",
            "Instalare Windows" => "Configurație · instalarea Windows",
            "USB" => "Dispozitiv USB",
            "MountedVolume" => "Volum montat",
            "Ecrane" => "Ecran legat la stație",
            "Locație și captură de ecran" => "Locație sau captură de ecran folosită de un program",
            "Legătura cu telefonul" => "Telefon legat la stație",
            LogAnalyzer.Dfir.Devices.VolumeLabels.EventSource => "Eticheta unui volum",
            "MountPoints2" => "Volum folosit de un cont",
            LogAnalyzer.Dfir.RemoteTools.ConnectionsFromHere.EventSource => "Calculator la care s-a pornit o conexiune sau adresă salvată",
            "BAM" => "Program rulat (BAM)",
            "ShimCache" => "Program văzut de sistem (ShimCache: nu dovedește rularea)",
            "Amcache" => "Program inventariat (Amcache: nu dovedește rularea)",
            "UserAssist" => "Program pornit de utilizator",
            "FeatureUsage" => "Program folosit de pe bara de activități (numai numărul, fără oră)",
            "MUICache" => "Program folosit de utilizator (MUICache)",
            "Sysinternals" => "Unealtă Sysinternals a unui cont",
            "ShellBags" => "Folder deschis în Explorer",
            "RecentDocs" => "Document folosit recent",
            LogAnalyzer.Dfir.Analysis.UserActivityAnalysis.Searches => "Text căutat în File Explorer",
            "OfficeMRU" => "Document deschis în Office",
            "OpenSaveMRU" or "LastVisitedMRU" or "CIDSizeMRU" => "Fereastra Deschide/Salvează",
            "DeletedRegistryKey" => "Urmă de cheie ștearsă",
            _ => source,
        };

        private static string TimeMeaning(string semantics) =>
            semantics.Contains("last written", StringComparison.OrdinalIgnoreCase) ? "ultima scriere a cheii"
            : semantics.Contains("snapshot", StringComparison.OrdinalIgnoreCase) || semantics.Contains("collection", StringComparison.OrdinalIgnoreCase) ? "momentul colectării"
            : semantics.Contains("first", StringComparison.OrdinalIgnoreCase) ? "prima apariție"
            : semantics.Contains("last present", StringComparison.OrdinalIgnoreCase) ? "ultima prezență dinaintea actualizării Windows"
            : semantics.Contains("removal", StringComparison.OrdinalIgnoreCase) ? "ultima deconectare"
            : semantics.Contains("arrival", StringComparison.OrdinalIgnoreCase) ? "ultima conectare"
            : semantics.Contains("run", StringComparison.OrdinalIgnoreCase) ? "ultima rulare" : "";

        /// <summary>Between the time and the text inside <see cref="RegistryArtifact.ValueData"/> (the working database has no time column).</summary>
        public const string TimeMark = " ▸ ";

        public static IEnumerable<RegistryArtifact> RegistryRecords(IEnumerable<TimelineEvent> timeline) =>
            timeline.Where(IsRegistryRecord).Select(e =>
            {
                var value = e.Fields.GetValueOrDefault("ValueName", "");
                var key = value.Length > 0 && e.Locator.EndsWith("\\" + value, StringComparison.Ordinal) ? e.Locator[..^(value.Length + 1)] : e.Locator;
                var time = e.Time.Utc is { } t
                    ? t.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + " UTC" + (TimeMeaning(e.TimeSemantics) is { Length: > 0 } m ? $" ({m})" : "")
                    : "oră necunoscută";
                return new RegistryArtifact
                {
                    Category = Meaning(e.Source), HiveType = key.Split('\\')[0], KeyPath = key, ValueName = value, ValueData = time + TimeMark + SecretMask.Apply(e.Summary),
                };
            });

        /// <summary>Why a case shows no registry record: no hive in it, or hives that gave nothing (with what could not be read).</summary>
        public static string NoRegistryText(string caseId, IReadOnlyList<EvidenceItem> evidence, IReadOnlyList<ParseResult> parsing)
        {
            var hives = evidence.Where(IsHive).ToList();
            if (hives.Count == 0)
                return $"Cazul {caseId} nu conține niciun fișier de registru (SYSTEM, SOFTWARE, NTUSER.DAT): registrul nu a fost colectat sau importat, deci nu s-a căutat nimic în el.";
            var ids = hives.Select(h => h.EvidenceId).ToHashSet(StringComparer.Ordinal);
            var bad = parsing.Where(p => ids.Contains(p.EvidenceId) && p.Status is EvidenceStatus.Failed or EvidenceStatus.Partial)
                .Select(p => $"{p.EvidenceId} ({SourceNames.Of(p.Parser)}): {p.Error}").Distinct().ToList();
            return $"Cazul {caseId} are {RoText.Count(hives.Count, "fișier de registru", "fișiere de registru")}, dar pagina nu are din ele nicio înregistrare."
                 + (bad.Count > 0 ? " Ce nu s-a putut citi: " + string.Join("; ", bad.Take(5)) + (bad.Count > 5 ? $"; și încă {bad.Count - 5} (vezi „Surse lipsă sau incomplete”)." : ".")
                                  : " Parserele nu au raportat erori.");
        }

        private static bool IsHive(EvidenceItem e) =>
            e.SourceType.EndsWith("_hive", StringComparison.OrdinalIgnoreCase) || e.Source.StartsWith("Registry:", StringComparison.OrdinalIgnoreCase)
            || e.OriginalName.ToUpperInvariant() is "SYSTEM" or "SOFTWARE" or "NTUSER.DAT" or "USRCLASS.DAT" or "AMCACHE.HVE";
    }
}
