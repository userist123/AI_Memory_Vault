using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using LogAnalyzer.Core.Interfaces;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Core.Services;
using LogAnalyzer.Core.Services.Details;
using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Infrastructure.Engines;

namespace LogAnalyzer.Infrastructure
{
    /// <summary>
    /// The analysis of the open session. Every event is judged by the rules shared with the live alerts (<see cref="EventRules"/>), on its named fields; failed logons count as
    /// a series (<see cref="FailedLogons"/>); events of the same kind on the same station make one alert (<see cref="AlertGroups"/>). A hit of a Sigma or YARA rule is never
    /// dropped: the alert that already holds the event names the rule, other events get the alert of the rule itself. All the events are judged, however many there are: they are read
    /// in parts, and of a part that is over only what the alerts show and what must wait for other events stays in memory (<see cref="Session"/>).
    /// </summary>
    public class AnalysisEngine : IAnalysisEngine
    {
        private readonly SigmaRuleEngine _sigmaEngine = new();
        private readonly YaraRuleEngine _yaraEngine = new();
        private readonly AnomalyDetectionEngine _anomalyEngine = new();

        public SigmaRuleEngine SigmaEngine => _sigmaEngine;
        public YaraRuleEngine YaraEngine => _yaraEngine;
        public AnomalyDetectionEngine AnomalyEngine => _anomalyEngine;

        /// <summary>Approved accounts and maintenance windows from the procedure profile (WP15a); <c>null</c> = no profile, log clears stay NotAssessed.</summary>
        public LogMaintenancePolicy? MaintenancePolicy { get; set; }

        /// <summary>
        /// The events some rule of this analysis reads, and the only ones it reads: whoever chooses events for it asks for exactly these, so that no rule waits for an event
        /// that is never given to it.
        /// </summary>
        public static readonly IReadOnlyList<int> EventIds =
            [1, 6, 8, 10, 104, 400, 1102, 4104, 4624, 4625, 4656, 4663, 4688, 4697, 4719, 4720, 4728, 4732, 4756, 7045, 20101, 20102, 20103, 20105, 20107, 20109];

        /// <summary>About how many events are read and judged at once.</summary>
        internal int PartSize { get; init; } = 20_000;

        /// <summary>How many events may wait for what comes after them. Above it the older ones are judged with what is known by then: a series is told in two, and nothing is lost.</summary>
        internal int WaitingLimit { get; init; } = 200_000;

        /// <summary>What the result of an import adds when only a part was analysed; "" when everything was.</summary>
        /// <param name="events">All the events with one of the <see cref="EventIds"/>, <paramref name="analysedEvents"/> of them analysed.</param>
        public static string ScopeText(int analysedEvents, int events, int analysedValues, int values) =>
            (events > analysedEvents ? $" Regulile de aici au analizat cele mai noi {RoText.Number(analysedEvents)} din {RoText.Count(events, "eveniment", "evenimente")} pe care le citesc; investigația completă le analizează pe toate." : "") +
            (values > analysedValues ? $" Din {RoText.Count(values, "valoare de registru", "valori de registru")} au fost analizate numai primele {RoText.Number(analysedValues)}." : "");

        public IEnumerable<DetectedIssue> AnalyzeEvents(IEnumerable<ParsedEvent> events) => Analyze(events, newestFirst: false, whole: false);

        /// <inheritdoc/>
        public IEnumerable<DetectedIssue> AnalyzeStored(IEnumerable<ParsedEvent> oldestFirst) => Analyze(oldestFirst, newestFirst: true, whole: false);

        /// <summary>Reads the events in parts as long as they come in the order of time; a list in another order is one part.</summary>
        private List<DetectedIssue> Analyze(IEnumerable<ParsedEvent> events, bool newestFirst, bool whole)
        {
            var read = EventIds.ToHashSet();
            var session = new Session(this, newestFirst);
            var part = new List<ParsedEvent>();
            long last = 0;
            foreach (var e in events)
            {
                if (e is null || !read.Contains(e.EventId)) continue;
                var at = EventTimeText.ToUtc(e.TimeCreated).Ticks;
                if (at < last && !whole)
                {
                    if (session.Parts > 0) return Analyze(events, newestFirst, whole: true);   // it belongs to a part that is over: from the beginning, in one part
                    whole = true;
                }
                // never cut inside one second: the two copies of one logon have the same one (OneLogon)
                if (!whole && part.Count >= PartSize && (at == 0 || at / TimeSpan.TicksPerSecond != last / TimeSpan.TicksPerSecond))
                {
                    session.Add(part);
                    part = [];
                }
                part.Add(e);
                last = at;
            }
            session.Add(part);
            return session.End();
        }

        /// <summary>
        /// What stays of a session while its events are read in parts: its alerts, and the events that cannot be judged before others are read. Every event has its place in the whole
        /// session, so the alerts are the same however it was cut.
        /// </summary>
        /// <param name="newestFirst">The alerts are told as for the list that begins with the newest event, although the oldest are read first.</param>
        private sealed class Session(AnalysisEngine engine, bool newestFirst)
        {
            private readonly AlertGroups _alerts = new();
            private readonly AnomalyDetectionEngine.Alerts _observations = new();
            private readonly FailedLogons.InParts _logons = new();
            private readonly YaraRuleEngine.Run _yara = new();
            private readonly Dictionary<string, RuleHits> _rules = new(StringComparer.Ordinal);
            // Security 4697 writes the installation of a service a second time: an ordinary one is told from it only when the System log does not have it, so it waits for the whole log
            private readonly HashSet<string> _services = new(StringComparer.OrdinalIgnoreCase);
            private readonly List<(ParsedEvent Event, long Place, EventJudgement Judgement)> _installed = [];
            /// <summary>Hits of a rule on events whose alert can still come.</summary>
            private readonly List<(RuleHits Rule, ParsedEvent Event, long Place)> _waiting = [];
            private List<ParsedEvent> _networkLogons = [];
            private long _count;

            public int Parts { get; private set; }

            /// <summary>What a Sigma or YARA rule matched.</summary>
            /// <param name="first">Where the rule stands among the others.</param>
            private sealed class RuleHits(string name, (long Place, int Order) first)
            {
                public string Name => name;
                public (long Place, int Order) First = first;
                public SigmaRuleDefinition? Sigma;
                public YaraRule? Yara;
                public int Matches;
                public readonly EventMatches Alone = new();   // no alert holds them
                public readonly List<DetectedIssue> NotEvaluated = [];
            }

            private RuleHits Hits(string name, (long Place, int Order) first)
            {
                if (!_rules.TryGetValue(name, out var hits)) _rules[name] = hits = new RuleHits(name, first);
                if (first.CompareTo(hits.First) < 0) hits.First = first;
                return hits;
            }

            public void Add(List<ParsedEvent> part)
            {
                Parts++;
                if (newestFirst) part.Reverse();
                var list = OneLogon.Once(part);
                var from = newestFirst ? -_count - list.Count : _count;
                _count += list.Count;
                var places = new Dictionary<ParsedEvent, long>(list.Count, ReferenceEqualityComparer.Instance);
                for (int i = 0; i < list.Count; i++) places.TryAdd(list[i], from + i);

                foreach (var e in list) if (e.EventId == 7045) _services.Add(ServiceKey(e));
                var raise = SigmaCorrelationEngine.RaiseAfterNetworkLogon(_networkLogons.Concat(list), out _networkLogons);
                for (int i = 0; i < list.Count; i++)
                {
                    var e = list[i];
                    if (EventRules.Judge(e, engine.MaintenancePolicy) is { } judgement) _alerts.Add(raise(e, judgement), [e], from + i);
                    else if (e.EventId == 4697 && !_services.Contains(ServiceKey(e)) && EventRules.NewService(e) is { } service) _installed.Add((e, from + i, raise(e, service)));
                }
                _logons.Add(list, from);

                for (int i = 0; i < engine._sigmaEngine.Rules.Count; i++) engine._sigmaEngine.Rules[i].MatchCount = 0;
                foreach (var (rule, matched) in engine._sigmaEngine.Match(list))
                {
                    var hits = Hits($"regula Sigma „{rule.Title}”", (long.MinValue, engine._sigmaEngine.Rules.ToList().IndexOf(rule)));
                    hits.Sigma = rule;
                    Name(hits, matched, places);
                }
                AddTextRules(list, places);
                int order = 0;
                foreach (var observation in engine._anomalyEngine.DetectAnomalies(list)) _observations.Add(observation, places[observation.RelatedEvents[0]], order++);

                if (_installed.Count + _logons.Count + _waiting.Count > engine.WaitingLimit) JudgeWaiting(more: true);
                _alerts.ForgetEvents();
            }

            /// <summary>Names the rule on the alerts that hold the events. The other events are the rule's own, unless their alert can still come: a series of logons, a service told by two logs.</summary>
            private void Name(RuleHits rule, IReadOnlyCollection<ParsedEvent> matched, Dictionary<ParsedEvent, long> places)
            {
                rule.Matches += matched.Count;
                foreach (var e in _alerts.Recognised(rule.Name, matched))
                    if (e.EventId is 4624 or 4625 or 4697) _waiting.Add((rule, e, places[e]));
                    else rule.Alone.Add(e, places[e]);
            }

            /// <summary>
            /// The YARA rules look for words, so they get only text that was run: a command, a script without its comments. The message of the event, file names and comments, which
            /// anyone can write, never reach them. A hit nothing else confirms says only that the text is there.
            /// </summary>
            private void AddTextRules(List<ParsedEvent> events, Dictionary<ParsedEvent, long> places)
            {
                var original = ExecutedText(events);
                var rules = engine._yaraEngine.Rules;
                foreach (var found in engine._yaraEngine.Evaluate(original.Keys, _yara).GroupBy(i => i.Title))
                {
                    var at = rules.FindIndex(r => r.Name.Length > 0 && found.Key.EndsWith(r.Name, StringComparison.Ordinal));
                    var given = found.SelectMany(i => i.RelatedEvents).Select(e => original[e]).ToList();
                    var first = (given.Count == 0 ? long.MinValue + 1 : given.Min(e => places[e]), at);
                    if (at < 0 || found.Any(i => i.MatchCount == 0))   // „neevaluată”: the engine says itself what it could not check
                    {
                        foreach (var issue in found)
                        {
                            issue.RelatedEvents = issue.RelatedEvents.Select(e => original[e]).ToList();
                            Hits(found.Key, first).NotEvaluated.Add(issue);
                        }
                        continue;
                    }
                    var hits = Hits($"regula YARA „{rules[at].Name}”", first);
                    hits.Yara = rules[at];
                    Name(hits, given, places);
                }
            }

            /// <param name="more">More of the session follows, but too many events wait: those that can wait no longer are judged with what is known.</param>
            private void JudgeWaiting(bool more)
            {
                foreach (var (e, place, service) in _installed)
                    if (!_services.Contains(ServiceKey(e))) _alerts.Add(service, [e], place);
                _installed.Clear();
                foreach (var (judgement, series) in _logons.Judge(more)) _alerts.Add(judgement, series);
                foreach (var hits in _waiting.GroupBy(w => w.Rule))
                {
                    var places = new Dictionary<ParsedEvent, long>(ReferenceEqualityComparer.Instance);
                    foreach (var (_, e, place) in hits) places.TryAdd(e, place);
                    foreach (var e in _alerts.Recognised(hits.Key.Name, hits.Select(h => h.Event))) hits.Key.Alone.Add(e, places[e]);
                }
                _waiting.Clear();
            }

            public List<DetectedIssue> End()
            {
                JudgeWaiting(more: false);
                var rules = _rules.Values.OrderBy(r => r.First).ToList();
                foreach (var rule in engine._sigmaEngine.Rules) rule.MatchCount = rules.Find(r => r.Sigma == rule)?.Matches ?? 0;
                foreach (var rule in rules) if (rule.Yara is { } yara) yara.MatchCount = rule.Matches;

                var issues = _alerts.Issues([.. rules.Select(r => r.Name)]).ToList();   // the rules above are named on them
                foreach (var rule in rules)
                {
                    issues.AddRange(rule.NotEvaluated);
                    if (rule.Alone.Count > 0) issues.Add(rule.Sigma is { } sigma ? SigmaRuleEngine.Alert(sigma, rule.Alone) : TextFound(rule.Yara!, rule.Alone));
                }
                foreach (var issue in issues.Where(i => i.ComplianceTag.Length == 0)) issue.ComplianceTag = Requirement(issue.MitreTechniqueId);
                // the rule of the cleared logs says why it asks for a check, not what to check
                foreach (var issue in issues.Where(i => i.MitreTechniqueId == "T1070.001" && i.SeverityRank >= 2 && AlertSteps.Of(i.Explanation).Length == 0)) issue.Explanation += " " + AfterLogClear;
                issues.AddRange(_observations.Issues());
                return issues;
            }
        }

        private const string AfterLogClear = "Întrebați cine administrează stația dacă golirea era planificată. Dacă nu era, păstrați copii ale jurnalelor rămase și căutați ce s-a făcut pe stație înainte de ea.";

        private static string ServiceKey(ParsedEvent e) => $"{e.MachineName}|{EventFacts.Service(e)?.Name}";

        // ---------------------------------------------------------------- the YARA rules

        /// <summary>
        /// How many events have executed text (the same as the alerts look at: a command, a script without its comments) that a YARA rule matches, and the rules that
        /// could not be evaluated. Words in a message, a file name or a comment are not counted.
        /// </summary>
        public (int Events, IReadOnlyList<DetectedIssue> NotEvaluated) CountTextRuleMatches(IEnumerable<ParsedEvent> events)
        {
            var issues = _yaraEngine.Evaluate(ExecutedText(events).Keys);
            return (issues.Where(i => i.MatchCount > 0).SelectMany(i => i.RelatedEvents).Distinct(ReferenceEqualityComparer.Instance).Count(),
                issues.Where(i => i.MatchCount == 0).ToList());
        }

        /// <summary>Events that carry only the executed text, each with the event it came from.</summary>
        private static Dictionary<ParsedEvent, ParsedEvent> ExecutedText(IEnumerable<ParsedEvent> events)
        {
            var original = new Dictionary<ParsedEvent, ParsedEvent>(ReferenceEqualityComparer.Instance);
            foreach (var e in events)
                if (e is not null && Code(e) is { Length: > 0 } code)
                    original.Add(new ParsedEvent { EventId = e.EventId, MachineName = e.MachineName, TimeCreated = e.TimeCreated, ProviderName = e.ProviderName, Message = code }, e);
            return original;
        }

        /// <summary>The alert of a YARA rule for the events that no other alert holds.</summary>
        private static DetectedIssue TextFound(YaraRule rule, EventMatches matches)
        {
            var first = matches.Earliest!;
            var text = Code(first)!;
            int at = rule.StringPatterns.Select(p => text.IndexOf(p, StringComparison.OrdinalIgnoreCase)).Where(i => i >= 0).DefaultIfEmpty(0).Min();
            var own = new DetectedIssue
            {
                Title = $"Text căutat de regula YARA „{rule.Name}”",
                Severity = rule.Severity == "Critical" ? "Medium" : "Low",
                Explanation = $"{(string.IsNullOrWhiteSpace(first.MachineName) ? "Pe o stație nenumită în eveniment" : $"Pe [{first.MachineName}]")}, {(first.EventId == 4104 ? "codul unui script PowerShell" : "o comandă")} conține un text pe care îl caută regula: " +
                              $"„{(at > 40 ? "…" : "")}{EventFacts.ShownFrom(text, Math.Max(0, at - 40), 240)}”. Regula caută numai cuvinte și nicio altă regulă a aplicației nu recunoaște aici o acțiune: același text apare și în scripturi de administrare sau de verificare. " +
                              $"Citiți {(first.EventId == 4104 ? "scriptul întreg" : "comanda întreagă")} înainte de a trage o concluzie. Evenimente potrivite: {RoText.Number(matches.Count)}.",
            };   // no technique: a word is not the use of one
            matches.AttachTo(own);
            return own;
        }

        private static string? Code(ParsedEvent e) =>
            EventFacts.Process(e)?.Command.Text ?? EventFacts.Script(e)?.Code ?? EventFacts.Service(e)?.File
            ?? (e.EventId == 20109 && EventFacts.From(e, "Triage") ? EventFields.Xml(e.XmlData, "Command") : null);

        // ---------------------------------------------------------------- the registry

        /// <summary>The values of the imported registry files. They show how the station is set, not since when nor by whom, and the texts say so.</summary>
        public IEnumerable<DetectedIssue> AnalyzeRegistry(IEnumerable<RegistryArtifact> artifacts)
        {
            var issues = new List<DetectedIssue>();
            foreach (var reg in artifacts)
            {
                if (reg is null || reg.KeyPath is not { Length: > 0 } key || key[0] == '-') continue;   // „[-key]” in a .reg file deletes the key
                bool Under(string end) => ("\\" + key.TrimEnd('\\')).EndsWith(end, StringComparison.OrdinalIgnoreCase);
                bool Is(string name, long number) => name.Equals(reg.ValueName, StringComparison.OrdinalIgnoreCase) && Number(reg.ValueData) == number;
                void Setting(string severity, string technique, string requirement, string title, string text) => issues.Add(new DetectedIssue
                {
                    Title = title, Severity = severity, MitreTechniqueId = technique, MitreTacticName = EventRules.TacticOf(technique), ComplianceTag = requirement,
                    Explanation = $"În registrul importat, [{key}] are {reg.ValueName} = {Number(reg.ValueData)}. {text} Valoarea este cea din momentul în care a fost făcut fișierul; nu arată de când este așa și nici cine a pus-o.",
                });

                if (Under(@"\CurrentVersion\Run") || Under(@"\CurrentVersion\RunOnce") || Under(@"\CurrentVersion\Policies\Explorer\Run"))
                {
                    if (EventRules.JudgeRunValue(key, reg.ValueName ?? "", Text(reg)) is { } start)
                        issues.Add(new DetectedIssue
                        {
                            Title = start.Title, Severity = start.Severity, Explanation = start.Explanation, MitreTechniqueId = start.Technique, MitreTacticName = EventRules.TacticOf(start.Technique),
                            ComplianceTag = Requirement(start.Technique),
                        });
                }
                else if (Under(@"\Control\SecurityProviders\WDigest") && Is("UseLogonCredential", 1))
                    Setting("High", "", "NIST SP 800-53 - IA-5", "WDigest este setat să păstreze parolele în clar în memorie: UseLogonCredential = 1",
                        "Windows păstrează parola utilizatorilor conectați, în clar, în memoria procesului LSASS; un program cu drepturi de administrator o poate citi. Setarea o cer uneori aplicații vechi de autentificare, dar o pun și atacatorii. Întrebați administratorul stației dacă o aplicație are nevoie de această setare; dacă nu, valoarea trebuie să fie 0.");
                else if (Under(@"\Microsoft\Windows Defender") && Is("DisableAntiSpyware", 1))
                    // outside the policies the value can be the state Windows keeps by itself while another antivirus is installed
                    Setting(Under(@"\Policies\Microsoft\Windows Defender") ? "High" : "Medium", "T1562.001", "NIST SP 800-53 - SI-3", "Windows Defender este oprit în registru: DisableAntiSpyware = 1",
                        "Registrul cere oprirea antivirusului Defender. Motivul poate fi alt antivirus sau politica organizației, dar așa procedează și programele rele. Versiunile noi de Windows pot ignora valoarea: verificați pe stație starea reală a protecției.");
                else if (Under(@"\CurrentVersion\Policies\System") && Is("EnableLUA", 0))
                    Setting("High", "", "NIST SP 800-53 - AC-6", "UAC este dezactivat: EnableLUA = 0",
                        "Controlul contului de utilizator (UAC) este oprit: programele pornite de un administrator au drepturi depline, fără nicio întrebare. Poate fi o alegere a administratorului, pentru programe vechi. Întrebați administratorul stației dacă el a oprit controlul contului și de ce; dacă nu, valoarea trebuie să fie 1.");
                else if (Under(@"\Control\Terminal Server\WinStations\RDP-Tcp") && Is("UserAuthentication", 0))
                    Setting("Medium", "", "ISO/IEC 27001:2022 - A.8.20", "Autentificarea la nivel de rețea (NLA) nu este cerută pentru RDP: UserAuthentication = 0",
                        "Ecranul de autentificare de la distanță se deschide înainte ca utilizatorul să fie verificat, ceea ce ușurează încercarea parolelor. Contează numai dacă Desktop la distanță este pornit; o politică de grup poate cere altceva.");
            }
            return issues;
        }

        /// <summary>A number as a .reg file („dword:00000001”) or a registry tool („0x1”, „1”) writes it; null for anything else.</summary>
        private static long? Number(string? data)
        {
            var d = (data ?? "").Trim();
            var hex = d.StartsWith("dword:", StringComparison.OrdinalIgnoreCase) ? d[6..] : d.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? d[2..] : null;
            return long.TryParse(hex ?? d, hex is null ? NumberStyles.None : NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var n) ? n : null;
        }

        /// <summary>A text value: a .reg file writes „\\” for „\” and „\"” for a quotation mark, and its parser takes off the outer quotation marks, the last one of the text too.</summary>
        internal static string Text(RegistryArtifact reg)
        {
            var data = reg.ValueData ?? "";
            if (reg.HiveType is null || !reg.HiveType.Contains(".REG", StringComparison.OrdinalIgnoreCase)) return data;
            if (data.StartsWith("hex", StringComparison.OrdinalIgnoreCase) && data.Contains(':')) return "";   // binary: the parser gives only its first line
            var text = new System.Text.StringBuilder(data.Length);
            for (int i = 0; i < data.Length; i++)
                if (data[i] != '\\') text.Append(data[i]);
                else if (i + 1 < data.Length) text.Append(data[++i]);
                else text.Append('"');
            return text.ToString();
        }

        /// <summary>The requirement an alert is about, by its technique; "" when there is none to name.</summary>
        private static string Requirement(string technique) => technique switch
        {
            "" => "",
            _ when technique.StartsWith("T1110", StringComparison.Ordinal) => "ISO/IEC 27001:2022 - A.8.15",
            "T1070.001" => "HG 585/2002 - Audit Securitate",
            "T1136" or "T1136.001" => "ISO/IEC 27001:2022 - A.5.16",
            "T1098" => "NIST SP 800-53 - AC-2",
            "T1543.003" or "T1569.002" => "NIST SP 800-53 - SI-4",
            "T1059" or "T1059.001" or "T1204.002" or "T1218.005" or "T1218.010" or "T1105" => "NIST SP 800-53 - CM-7",
            "T1490" => "ISO/IEC 27001:2022 - A.8.13",
            "T1068" => "NIST SP 800-53 - SI-7",
            "T1562.001" => "NIST SP 800-53 - SI-3",
            "T1053.005" or "T1547.001" => "ISO/IEC 27001:2022 - A.8.19",
            "T1003.001" or "T1555.003" => "NIST SP 800-53 - IA-5",
            _ => "",
        };
    }
}
