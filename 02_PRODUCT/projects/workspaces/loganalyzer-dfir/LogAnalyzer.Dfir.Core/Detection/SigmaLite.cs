using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using LogAnalyzer.Dfir.IO;
using LogAnalyzer.Dfir.Model;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;
using LogAnalyzer.Dfir.Language;

namespace LogAnalyzer.Dfir.Detection;

/// <summary>
/// A documented subset of Sigma (implemented here, not pySigma) evaluated directly on timeline events. Supported:
/// logsource product windows with service security | system | application | powershell | windefend | taskscheduler |
/// sysmon | firewall; detection with selections as a map (AND of fields, list values OR) or a list of maps (OR);
/// field modifiers contains, startswith, endswith, all, re; condition with selection names, and, or, not, parentheses,
/// "1 of name*", "all of name*", "1 of them", "all of them" (names starting with "_" are not part of "them"). Field names are the event's
/// EventData names; EventID, Provider_Name, Channel, Computer, Level and EventRecordID also come from the event header. Strings compare
/// case-insensitively and take the Sigma wildcards (<see cref="SigmaGlob"/>); <c>null</c> (or an empty unquoted value) means the field is
/// absent or empty; every other test needs the field to be present. Anything else is a load
/// error, never ignored. Every <c>|re</c> pattern is compiled at load (an invalid one is a load error) with a match timeout:
/// a pattern that times out on an event is recorded as a <see cref="RuleTimeout"/>, the rule is not evaluated on that event
/// (never a match, and never a silent "no match"), and it is stopped for the rest of that run.
/// </summary>
public sealed class SigmaLite
{
    private static readonly Dictionary<string, string> Channels = new(StringComparer.OrdinalIgnoreCase)
    {
        ["security"] = "Security", ["system"] = "System", ["application"] = "Application",
        ["powershell"] = "Microsoft-Windows-PowerShell/Operational", ["windefend"] = "Microsoft-Windows-Windows Defender/Operational",
        ["taskscheduler"] = "Microsoft-Windows-TaskScheduler/Operational", ["sysmon"] = "Microsoft-Windows-Sysmon/Operational",
        ["firewall"] = "Microsoft-Windows-Windows Firewall With Advanced Security/Firewall",
    };

    /// <summary>Per-pattern match timeout of <c>|re</c> field tests (a field value is short; this is generous for a sane pattern).</summary>
    public static readonly TimeSpan DefaultMatchTimeout = TimeSpan.FromSeconds(2);

    /// <summary>After this many events on which a rule ran out of time, it is stopped.</summary>
    internal const int MaxTimedOutEvents = 8;

    /// <summary>Caps of the condition text, checked when the rule is loaded: the condition parser is recursive, and a stack overflow cannot be caught.</summary>
    public const int MaxConditionChars = 4096;
    public const int MaxConditionDepth = 32;
    public const int MaxPatternChars = 2048;
    private const string ConditionToken = @"\(|\)|[A-Za-z0-9_\*]+";

    /// <summary>Header fields of a Windows event that the application's readers do not keep: only an EventData field of the same name can fill them.</summary>
    private static readonly HashSet<string> HeaderFieldsNotKept = new(StringComparer.OrdinalIgnoreCase)
        { "Keywords", "Opcode", "Task", "ThreadID", "Qualifiers", "ActivityID", "RelatedActivityID" };

    private sealed record FieldTest(string Field, bool All, Func<string?, bool>[] Values, string[]? EventIds = null);   // arrays: walked once per event, without an enumerator object   // a null argument: the field is absent
    private sealed record Selection(string Name, FieldTest[][] Alternatives)    // OR of ANDs
    {
        public bool Holds(TimelineEvent e)
        {
            foreach (var and in Alternatives)
            {
                bool all = true;
                foreach (var t in and)
                    if (!Test(e, t)) { all = false; break; }
                if (all) return true;
            }
            return false;
        }
    }

    /// <summary>A compiled rule: the condition is a tree built once at load.</summary>
    /// <param name="EventIds">The event ids without one of which the condition cannot hold; null = any event of the channel may match.</param>
    internal sealed record CompiledRule(SigmaRule Rule, Func<TimelineEvent, bool> Condition, bool HasRegex, IReadOnlySet<string>? EventIds = null);

    private readonly record struct Node(Func<TimelineEvent, bool> Holds, HashSet<string>? Ids);

    /// <summary>One document of a multi-document file that did not load, while the others did.</summary>
    public sealed record RefusedDocument(string File, string Document, string Reason);
    private readonly List<RefusedDocument> _refused = [];
    public IReadOnlyList<RefusedDocument> Refused => _refused;

    public sealed record SigmaRule(string Title, string Id, string Level, string Channel, string Condition,
                                   IReadOnlyList<string> Tags, DetectionRule Identity, string Description, string Name = "")
    {
        /// <summary>Field names (without modifiers) of the tests that only a present field can satisfy (no null alternative).</summary>
        public IReadOnlyList<string> Fields { get; init; } = [];
        /// <summary>The declared <c>status</c>, lower case; empty = none (treated as experimental).</summary>
        public string Status { get; init; } = "";
        /// <summary>The rule's own <c>falsepositives</c>, without the status caveat that <see cref="DetectionRule.FalsePositives"/> carries.</summary>
        public string OwnFalsePositives { get; init; } = "";
    }

    /// <summary>A correlation document found in a loaded file; it is resolved against the base rules by <see cref="SigmaCorrelation.Parse"/> once every file is loaded.</summary>
    public sealed record PendingCorrelation(string File, string Yaml, string Id, string Name);

    private readonly List<PendingCorrelation> _correlations = [];
    /// <summary>Correlation documents (top-level <c>correlation:</c>) seen in the loaded text. SigmaLite itself never evaluates them: <see cref="DetectionEngine"/> does.</summary>
    public IReadOnlyList<PendingCorrelation> Correlations => _correlations;

    private readonly List<CompiledRule> _rules = [];
    internal IReadOnlyList<CompiledRule> Compiled => _rules;
    private readonly List<string> _notes = [];
    /// <summary>What a loaded rule cannot do (a field the application does not keep): shown next to the results.</summary>
    public IReadOnlyList<string> Notes => _notes;
    private readonly TimeSpan _matchTimeout;

    private SigmaLite(TimeSpan matchTimeout) => _matchTimeout = matchTimeout;
    public IReadOnlyList<SigmaRule> Rules => _rules.Select(r => r.Rule).ToList();

    public static SigmaLite Load(params (string Name, string Yaml)[] documents) => Load(DefaultMatchTimeout, documents);

    public static SigmaLite Load(TimeSpan matchTimeout, params (string Name, string Yaml)[] documents)
    {
        var s = new SigmaLite(matchTimeout);
        foreach (var (name, yaml) in documents) s.Add(name, yaml);
        return s;
    }

    public static SigmaLite LoadDirectory(string dir) =>
        Load(Directory.GetFiles(dir, "*.yml").Concat(Directory.GetFiles(dir, "*.yaml")).Order(StringComparer.Ordinal)
             .Select(f => (Path.GetFileName(f), SafeYaml.ReadFile(f, SafeYamlLimits.Rule))).ToArray());

    /// <summary>
    /// Splits a YAML text at lines that are exactly <c>---</c>; segments with no content (blank or comments only) are dropped.
    /// A text with one document is returned whole, so its SHA-256 is the hash of the file as before multi-document support.
    /// </summary>
    private static readonly Regex DocSeparator = new(@"^(?:---|\.\.\.)\s*(?:#.*)?$", RegexOptions.CultureInvariant);
    internal static List<string> SplitDocuments(string yaml)
    {
        var segments = new List<string>();
        var cur = new List<string>();
        void Flush()
        {
            if (cur.Any(l => l.Trim() is { Length: > 0 } t && !t.StartsWith('#'))) segments.Add(string.Join("\n", cur));
            cur.Clear();
        }
        foreach (var line in yaml.Split('\n'))
        {
            if (DocSeparator.IsMatch(line.TrimEnd('\r'))) Flush(); else cur.Add(line.TrimEnd('\r'));
        }
        Flush();
        return segments;
    }

    private void Add(string name, string yaml)
    {
        if (yaml.Length > SafeYamlLimits.Rule.MaxChars) throw new FormatException($"{name}: fișierul depășește limita de {RoText.Count(SafeYamlLimits.Rule.MaxChars, "caracter", "caractere")}.");
        var segments = SplitDocuments(yaml);
        if (segments.Count == 0) throw new FormatException($"{name}: nu este o regulă Sigma.");
        // one document: the hash stays the hash of the file, and a "---" at its start or end does not make it a second document
        if (segments.Count == 1) { AddDocument(name, segments[0], yaml); return; }
        // "action: global / repeat / reset" spreads parts of one document over the others: loading them one by one would change what they mean
        if (segments.Any(x => Regex.IsMatch(x, @"^action[ \t]*:", RegexOptions.Multiline)))
            throw new FormatException($"{name}: documentele cu „action” (colecții Sigma) nu sunt acceptate.");
        var refused = new List<RefusedDocument>();
        for (int i = 0; i < segments.Count; i++)
        {
            try { AddDocument(name, segments[i], segments[i]); }
            catch (Exception ex) when (ex is not (OutOfMemoryException or OperationCanceledException))
            {
                var title = Regex.Match(segments[i], @"^title:[ \t]*(.{1,120}?)[ \t]*\r?$", RegexOptions.Multiline);
                refused.Add(new RefusedDocument(name, title.Success ? $"„{title.Groups[1].Value}”" : $"documentul {i + 1}",
                    ex is FormatException or InvalidDataException ? ErrorText.Of(ex) : $"documentul nu a putut fi prelucrat ({ex.GetType().Name})"));
            }
        }
        if (refused.Count == segments.Count) throw new FormatException(string.Join("; ", refused.Select(r => r.Reason)));
        _refused.AddRange(refused);
    }

    internal static string Value(TimelineEvent e, string field) => Present(e, field) ?? "";

    /// <summary>The value of a field, or null when the event does not have it.</summary>
    internal static string? Present(TimelineEvent e, string field)
    {
        static string? Some(string v) => v.Length > 0 ? v : null;
        static bool Is(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);
        if (Is(field, "EventID")) return Some(e.EventId);
        if (Is(field, "Provider_Name")) return Some(e.Provider);
        if (e.Fields.TryGetValue(field, out var v)) return v;
        if (Is(field, "Channel")) return e.Source.StartsWith("EventLog:", StringComparison.OrdinalIgnoreCase) ? Some(e.Source[9..]) : null;
        if (Is(field, "Computer")) return Some(e.Host);
        if (Is(field, "Level")) return e.Fields.TryGetValue("_xLevel", out var level) ? level : null;
        if (Is(field, "EventRecordID") && e.Locator.StartsWith("EventRecordID=", StringComparison.Ordinal)) return Some(e.Locator[14..].Split(';')[0]);
        return null;
    }

    /// <summary>YAML null, decided from the scalar style: a quoted 'null' is text.</summary>
    private static bool IsNull(YamlNode node) =>
        node is YamlScalarNode { Style: ScalarStyle.Plain, Value: null or "" or "~" or "null" or "Null" or "NULL" };

    /// <summary>Absent, null or an empty text = no items; one text = one item; otherwise a list of texts.</summary>
    internal static List<string> TextList(YamlMappingNode map, string key, string what)
    {
        if (!map.Children.TryGetValue(new YamlScalarNode(key), out var v) || IsNull(v)) return [];
        return v switch
        {
            YamlSequenceNode seq => seq.Children.Where(x => !IsNull(x)).Select(x => SafeYaml.Item(x, key, what)).Where(x => x.Length > 0).ToList(),
            YamlScalarNode s => s.Value is { Length: > 0 } one ? [one] : [],
            _ => throw new FormatException($"{what}: {key} trebuie să fie un text sau o listă."),
        };
    }

    private void AddDocument(string name, string yaml, string hashed)
    {
        if (SafeYaml.Load(yaml, SafeYamlLimits.Rule, name) is not YamlMappingNode root) throw new FormatException($"{name}: nu este o regulă Sigma.");
        string S(YamlMappingNode m, string k) => SafeYaml.Text(m, k, name) is var text && m.Children.TryGetValue(new YamlScalarNode(k), out var n) && IsNull(n) ? "" : text ?? "";
        var title = S(root, "title");
        if (title.Length == 0) throw new FormatException($"{name}: lipsește title.");
        if (root.Children.ContainsKey(new YamlScalarNode("correlation")))
        {
            if (root.Children.ContainsKey(new YamlScalarNode("detection"))) throw new FormatException($"{name}: „{title}” are și correlation, și detection.");
            _correlations.Add(new PendingCorrelation(name, yaml, S(root, "id"), S(root, "name")));
            return;
        }
        if (!root.Children.TryGetValue(new YamlScalarNode("logsource"), out var lsNode) || lsNode is not YamlMappingNode ls) throw new FormatException($"{name}: lipsește logsource.");
        if (S(ls, "product") is var product && product.Length > 0 && !product.Equals("windows", StringComparison.OrdinalIgnoreCase))
            throw new FormatException($"{name}: product „{product}” nu este acceptat.");
        if (S(ls, "category").Length > 0) throw new FormatException($"{name}: logsource.category nu este acceptat (doar service).");
        if (S(root, "status").Equals("unsupported", StringComparison.OrdinalIgnoreCase))
            throw new FormatException($"{name}: status „unsupported” înseamnă că regula nu poate fi folosită în forma ei; nu se încarcă.");
        if (!Channels.TryGetValue(S(ls, "service"), out var channel)) throw new FormatException($"{name}: service „{S(ls, "service")}” nu este acceptat.");
        if (!root.Children.TryGetValue(new YamlScalarNode("detection"), out var detNode) || detNode is not YamlMappingNode det) throw new FormatException($"{name}: lipsește detection.");

        var selections = new Dictionary<string, Selection>(StringComparer.Ordinal);
        var fields = new List<string>();
        bool hasRegex = false;
        string condition = "";
        foreach (var (k, v) in det.Children)
        {
            var key = ((YamlScalarNode)k).Value!;
            if (key == "condition") { condition = v is YamlScalarNode c ? c.Value ?? "" : throw new FormatException($"{name}: condiția trebuie să fie un text."); continue; }
            if (key == "timeframe") throw new FormatException($"{name}: timeframe nu este acceptat.");
            if (v is YamlMappingNode { Children.Count: 0 } or YamlSequenceNode { Children.Count: 0 }) throw new FormatException($"{name}: selecția {key} este goală.");
            selections[key] = new Selection(key, v switch
            {
                YamlMappingNode m => new[] { Fields(name, m, fields, ref hasRegex) },
                YamlSequenceNode seq => Maps(name, key, seq, fields, ref hasRegex),
                _ => throw new FormatException($"{name}: selecția {key} are o formă neacceptată (o hartă cu câmpuri sau o listă de hărți; căutarea după cuvinte-cheie nu este acceptată)."),
            });
        }
        if (condition.Length == 0) throw new FormatException($"{name}: lipsește condition.");
        if (condition.Length > MaxConditionChars) throw new FormatException($"{name}: condiția depășește {MaxConditionChars} de caractere.");
        if (Regex.Replace(condition, ConditionToken, "").Trim() is { Length: > 0 } extra)
            throw new FormatException($"{name}: condiția conține caractere neacceptate („{extra[..1]}”).");
        var falsePositives = string.Join("; ", TextList(root, "falsepositives", name));
        var tags = TextList(root, "tags", name);
        var sha = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(hashed)));
        var mitre = tags.FirstOrDefault(x => Regex.IsMatch(x, @"^attack\.t\d{4}", RegexOptions.IgnoreCase))?[7..].ToUpperInvariant() ?? "";
        var rule = new SigmaRule(title, S(root, "id"), S(root, "level"), channel, condition, tags,
            new DetectionRule($"SIGMA:{(S(root, "id") is { Length: > 0 } id ? id : name)}", S(root, "modified") is { Length: > 0 } mod ? mod : S(root, "date") is { Length: > 0 } d ? d : sha[..12],
                DetectionKind.Sigma, RuleAuthor.Sign(title, root), sha, name, mitre, S(root, "level"), RuleStatus.Limits(falsePositives, S(root, "status"))), S(root, "description"), S(root, "name"))
            { Fields = fields.Distinct(StringComparer.OrdinalIgnoreCase).ToList(), Status = RuleStatus.Normalize(S(root, "status")), OwnFalsePositives = falsePositives };
        var compiled = Compile(title, condition, selections);
        _rules.Add(new CompiledRule(rule, compiled.Holds, hasRegex, compiled.Ids is { Count: > 0 } ? compiled.Ids : null));
        foreach (var f in rule.Fields.Where(HeaderFieldsNotKept.Contains))
            _notes.Add($"{name}: „{title}”: câmpul {f} nu există în evenimentele citite de aplicație (ține de antetul evenimentului, care nu este păstrat): condiția pe el nu poate fi îndeplinită, deci regula nu poate potrivi prin ea, în afară de cazul în care evenimentul are în date un câmp cu același nume.");
    }

    private FieldTest[][] Maps(string rule, string key, YamlSequenceNode seq, List<string> fields, ref bool hasRegex)
    {
        var maps = new List<FieldTest[]>();
        foreach (var x in seq.Children)
            maps.Add(x is YamlMappingNode { Children.Count: > 0 } mm ? Fields(rule, mm, fields, ref hasRegex)
                : throw new FormatException($"{rule}: selecția {key} conține un element care nu este o hartă cu câmpuri (căutarea după cuvinte-cheie nu este acceptată)."));
        return maps.ToArray();
    }

    private FieldTest[] Fields(string rule, YamlMappingNode m, List<string> fields, ref bool hasRegex)
    {
        var tests = new List<FieldTest>();
        foreach (var kv in m.Children)
        {
            var parts = ((YamlScalarNode)kv.Key).Value!.Split('|');
            var field = parts[0];
            if (field.Trim().Length == 0) throw new FormatException($"{rule}: lipsește numele câmpului (căutarea după cuvinte-cheie nu este acceptată).");
            var mods = parts.Skip(1).Select(p => p.ToLowerInvariant()).ToList();
            if (mods.Except(["contains", "startswith", "endswith", "all", "re"]).FirstOrDefault() is { } bad) throw new FormatException($"{rule}: modificatorul „{bad}” nu este acceptat.");
            if (mods.Count(x => x != "all") > 1) throw new FormatException($"{rule}: câmpul {field} are mai mulți modificatori care nu se pot combina.");
            var nodes = kv.Value switch
            {
                YamlScalarNode s => [(YamlNode)s],
                YamlSequenceNode { Children.Count: > 0 } seq => seq.Children.ToList(),
                _ => throw new FormatException($"{rule}: valoare neacceptată pentru {field} (un text sau o listă de texte, cu cel puțin un element)."),
            };
            var modifier = mods.FirstOrDefault(x => x != "all") ?? "equals";
            var values = new List<Func<string?, bool>>();
            foreach (var node in nodes)
            {
                if (IsNull(node))
                {
                    if (mods.Count > 0) throw new FormatException($"{rule}: câmpul {field}: valoarea null (sau goală) nu se combină cu un modificator.");
                    values.Add(static actual => string.IsNullOrEmpty(actual));
                    continue;
                }
                var expected = SafeYaml.Item(node, field, rule);
                if (modifier == "re")
                {
                    if (expected.Length > MaxPatternChars) throw new FormatException($"{rule}: expresia regulată din câmpul {field} depășește {MaxPatternChars} de caractere.");
                    var regex = RuleRegex.Create(rule, $"câmpul {field}", expected, RegexOptions.None, _matchTimeout);
                    hasRegex = true;
                    values.Add(actual => actual is not null && regex.IsMatch(actual));   // may throw RegexMatchTimeoutException: that event is then skipped and counted
                    continue;
                }
                values.Add(Matcher(rule, field, modifier, expected));
            }
            if (!nodes.Any(IsNull)) fields.Add(field);
            string[]? ids = null;
            if (field.Equals("EventID", StringComparison.OrdinalIgnoreCase) && mods.Count == 0 && !nodes.Any(IsNull))
            {
                var texts = nodes.Select(n => SafeYaml.Item(n, field, rule)).ToArray();
                if (!texts.Any(t => t.IndexOfAny(['*', '?', '\\']) >= 0)) ids = texts;
            }
            tests.Add(new FieldTest(field, mods.Contains("all"), values.ToArray(), ids));
        }
        return tests.ToArray();
    }

    private static Func<string?, bool> Matcher(string rule, string field, string modifier, string value)
    {
        var glob = SigmaGlob.Parse(value, modifier is "contains" or "endswith", modifier is "contains" or "startswith", out var text);
        if (glob is not null)
        {
            if (value.Length > MaxPatternChars) throw new FormatException($"{rule}: valoarea cu metacaractere din câmpul {field} depășește {MaxPatternChars} de caractere.");
            return actual => actual is not null && glob.IsMatch(actual);
        }
        var expected = text!;
        return modifier switch
        {
            "contains" => actual => actual is not null && actual.Contains(expected, StringComparison.OrdinalIgnoreCase),
            "startswith" => actual => actual is not null && actual.StartsWith(expected, StringComparison.OrdinalIgnoreCase),
            "endswith" => actual => actual is not null && actual.EndsWith(expected, StringComparison.OrdinalIgnoreCase),
            _ => actual => actual is not null && actual.Equals(expected, StringComparison.OrdinalIgnoreCase),
        };
    }

    /// <param name="events">Timeline events to test.</param>
    /// <param name="timeouts">Receives each regex timeout. When null, a timeout throws <see cref="RuleEvaluationTimeoutException"/> instead of being dropped.</param>
    public IEnumerable<(SigmaRule Rule, TimelineEvent Event)> Match(IEnumerable<TimelineEvent> events, ICollection<RuleTimeout>? timeouts = null)
    {
        var byChannel = ByChannel(events);
        foreach (var r in _rules)
            foreach (var e in Matches(r, Of(byChannel, r), timeouts, null))
                yield return (r.Rule, e);
    }

    internal static Dictionary<string, List<TimelineEvent>> ByChannel(IEnumerable<TimelineEvent> events) =>
        events.GroupBy(e => e.Source, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

    internal static IReadOnlyList<TimelineEvent> Of(Dictionary<string, List<TimelineEvent>> byChannel, CompiledRule r) =>
        byChannel.TryGetValue("EventLog:" + r.Rule.Channel, out var list) ? list : [];

    /// <summary>The events of the rule's channel that match it, until the rule's time runs out or one of its regexes times out.</summary>
    internal IEnumerable<TimelineEvent> Matches(CompiledRule r, IReadOnlyList<TimelineEvent> events, ICollection<RuleTimeout>? timeouts, RuleMeter? meter)
    {
        // the clock is read every 256 events; a regex can take seconds on one event, so then before each one
        int interval = r.HasRegex ? 1 : 256;
        RuleTimeout? first = null;
        int timedOut = 0, unread = 0;
        for (int i = 0; i < events.Count; i++)
        {
            if (meter is not null && i % interval == 0 && meter.Expired()) { meter.Evaluated = i; Told(); yield break; }
            var e = events[i];
            bool hit;
            try { hit = r.Condition(e); }
            catch (RegexMatchTimeoutException ex)
            {
                var timeout = new RuleTimeout(r.Rule.Identity.RuleId, r.Rule.Title,
                    $"expresia regulată a depășit {RoText.Number(ex.MatchTimeout.TotalSeconds, "0.##")} s pe evenimentul {e.EventId}; regula nu a fost evaluată pe acesta",
                    e.EvidenceId, e.Locator);
                if (timeouts is null) throw new RuleEvaluationTimeoutException(timeout, ex);
                if (first is null) timeouts.Add(first = timeout);
                // one hostile event is skipped; a log full of them still ends
                if (++timedOut < MaxTimedOutEvents) continue;
                unread = events.Count - i - 1;
                break;
            }
            if (hit) yield return e;
        }
        Told();
        if (meter is not null) meter.Evaluated = events.Count;

        // what the timeouts cost: events never evaluated
        void Told()
        {
            if (first is null || timedOut == 1 && unread == 0) return;
            var detail = $"{LogAnalyzer.Dfir.Language.RoText.Count(timedOut, "eveniment nu a fost evaluat", "evenimente nu au fost evaluate")} cu această regulă din cauza timpului depășit";
            if (unread > 0) detail += $"; apoi regula a fost oprită, iar {LogAnalyzer.Dfir.Language.RoText.Count(unread, "eveniment ulterior nu a fost evaluat", "evenimente ulterioare nu au fost evaluate")}";
            timeouts!.Add(new RuleTimeout(first.RuleId, first.Title, detail));
        }
    }

    public IEnumerable<DetectionResult> Detect(IEnumerable<TimelineEvent> events, ICollection<RuleTimeout>? timeouts = null) => Match(events, timeouts).Select(m => ToResult(m.Rule, m.Event));

    public static DetectionResult ToResult(SigmaRule rule, TimelineEvent e) => new(
        rule.Identity.RuleId, rule.Identity.Version, rule.Identity.Sha256, DetectionKind.Sigma, rule.Identity.Title,
        e.EvidenceId, e.Locator, e.SourceSha256, $"{e.Source} {e.EventId}: {e.Summary}",
        Classification.Direct, RuleStatus.Of(rule.Level, RuleStatus.IsMature(rule.Status)),
        RuleStatus.Reason($"Evenimentul îndeplinește regula Sigma „{rule.Title}”. {rule.Description}", RuleStatus.Caveat(rule.Status)), e.Time.Utc);

    private static bool Test(TimelineEvent e, FieldTest t)
    {
        var unnamed = UnnamedData(e, t.Field);
        var actual = unnamed is null ? Present(e, t.Field) : null;
        foreach (var value in t.Values)
            if ((unnamed is null ? value(actual) : unnamed.Exists(x => value(x))) != t.All) return !t.All;
        return t.All;
    }

    /// <summary>
    /// "Data" in a rule means the values of EventData that have no name (classic logs); the parser names them Data0, Data1…
    /// Null when the field is not "Data", the event has a field of that very name, or it has no unnamed value.
    /// </summary>
    private static List<string>? UnnamedData(TimelineEvent e, string field)
    {
        if (!field.Equals("Data", StringComparison.OrdinalIgnoreCase) || e.Fields.ContainsKey(field)) return null;
        var values = e.Fields.Where(kv => kv.Value.Length > 0 && kv.Key.Length > 4 && kv.Key.StartsWith("Data", StringComparison.OrdinalIgnoreCase) && kv.Key.AsSpan(4).IndexOfAnyExceptInRange('0', '9') < 0)
            .Select(kv => kv.Value).ToList();
        return values.Count > 0 ? values : null;
    }

    internal static bool HasField(TimelineEvent e, string field) => Present(e, field) is not null || UnnamedData(e, field) is not null;

    /// <summary>The events of the rule's channel it could match at all (its event ids); empty = the rule has nothing to check.</summary>
    internal static IEnumerable<TimelineEvent> Checkable(IReadOnlyList<TimelineEvent> channel, CompiledRule r) =>
        r.EventIds is null ? channel : channel.Where(e => r.EventIds.Contains(e.EventId));

    /// <summary>Parses the condition once into a tree of delegates; every error is a load error.</summary>
    private static Node Compile(string title, string condition, Dictionary<string, Selection> selections)
    {
        var tokens = Regex.Matches(condition, ConditionToken).Select(m => m.Value).ToList();
        int p = 0, depth = 0;
        void Deeper()
        {
            if (++depth > MaxConditionDepth) throw new FormatException($"{title}: condiția are peste {MaxConditionDepth} niveluri de paranteze sau „not”.");
        }
        string Peek() => p < tokens.Count ? tokens[p] : "";
        string Next() => p < tokens.Count ? tokens[p++] : throw new FormatException($"{title}: condiție incompletă.");
        Node Sel(string name) =>
            selections.TryGetValue(name, out var s) ? new Node(s.Holds, IdsOf(s)) : throw new FormatException($"{title}: selecția „{name}” nu există.");
        static Node Any(List<Node> nodes)
        {
            if (nodes.Count == 1) return nodes[0];
            var parts = nodes.Select(n => n.Holds).ToList();
            var ids = nodes.All(n => n.Ids is not null) ? Union(nodes.Select(n => n.Ids!)) : null;
            return new Node(e =>
            {
                foreach (var part in parts) if (part(e)) return true;
                return false;
            }, ids);
        }
        static Node Every(List<Node> nodes)
        {
            if (nodes.Count == 1) return nodes[0];
            var parts = nodes.Select(n => n.Holds).ToList();
            HashSet<string>? ids = null;
            foreach (var n in nodes.Where(n => n.Ids is not null))
                if (ids is null) ids = new(n.Ids!, StringComparer.OrdinalIgnoreCase); else ids.IntersectWith(n.Ids!);
            return new Node(e =>
            {
                foreach (var part in parts) if (!part(e)) return false;
                return true;
            }, ids);
        }
        Node Or()
        {
            var parts = new List<Node> { And() };
            while (Peek() == "or") { Next(); parts.Add(And()); }
            return Any(parts);
        }
        Node And()
        {
            var parts = new List<Node> { Not() };
            while (Peek() == "and") { Next(); parts.Add(Not()); }
            return Every(parts);
        }
        Node Not()
        {
            if (Peek() != "not") return Primary();
            Next(); Deeper();
            var inner = Not();
            depth--;
            var negated = inner.Holds;
            return new Node(e => !negated(e), null);
        }
        Node Primary()
        {
            var t = Next();
            if (t == "(") { Deeper(); var v = Or(); depth--; if (Next() != ")") throw new FormatException($"{title}: paranteză neînchisă."); return v; }
            if (t is "1" or "all" && Peek() == "of")
            {
                Next();
                var target = Next();
                // the Sigma specification keeps names starting with "_" out of "them"
                var names = target is "them" or "*" ? selections.Keys.Where(k => !k.StartsWith('_')).ToList()
                          : target.EndsWith('*') ? selections.Keys.Where(k => k.StartsWith(target[..^1], StringComparison.Ordinal)).ToList()
                          : [target];
                if (names.Count == 0) throw new FormatException($"{title}: „{target}” nu corespunde niciunei selecții.");
                var parts = names.Select(Sel).ToList();
                return t == "1" ? Any(parts) : Every(parts);
            }
            return Sel(t);
        }
        var result = Or();
        if (p != tokens.Count) throw new FormatException($"{title}: text în plus în condiție („{tokens[p]}”).");
        return result;
    }

    private static HashSet<string> Union(IEnumerable<HashSet<string>> sets)
    {
        var all = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in sets) all.UnionWith(s);
        return all;
    }

    /// <summary>The event ids a selection requires; null when one of its alternatives accepts any id.</summary>
    private static HashSet<string>? IdsOf(Selection s)
    {
        var all = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var and in s.Alternatives)
        {
            if (and.FirstOrDefault(t => t.EventIds is not null) is not { EventIds: { } ids }) return null;
            all.UnionWith(ids);
        }
        return all;
    }
}
