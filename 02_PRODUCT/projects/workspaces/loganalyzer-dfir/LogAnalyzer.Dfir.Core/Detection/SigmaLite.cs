using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using LogAnalyzer.Dfir.IO;
using LogAnalyzer.Dfir.Model;
using YamlDotNet.RepresentationModel;

namespace LogAnalyzer.Dfir.Detection;

/// <summary>
/// A documented subset of Sigma (implemented here, not pySigma) evaluated directly on timeline events. Supported:
/// logsource product windows with service security | system | application | powershell | windefend | taskscheduler |
/// sysmon | firewall; detection with selections as a map (AND of fields, list values OR) or a list of maps (OR);
/// field modifiers contains, startswith, endswith, all, re; condition with selection names, and, or, not, parentheses,
/// "1 of name*", "all of name*", "1 of them", "all of them". Field names are the event's EventData names; EventID and
/// Provider_Name map to the event header. Strings compare case-insensitively, as in Sigma. Anything else is a load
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

    /// <summary>Caps of the condition text, checked when the rule is loaded: the condition parser is recursive, and a stack overflow cannot be caught.</summary>
    public const int MaxConditionChars = 4096;
    public const int MaxConditionDepth = 32;
    public const int MaxPatternChars = 2048;
    private const string ConditionToken = @"\(|\)|[A-Za-z0-9_\*]+";

    private sealed record FieldTest(string Field, string Modifier, bool All, IReadOnlyList<string> Values, IReadOnlyList<Regex> Patterns);
    private sealed record Selection(string Name, IReadOnlyList<IReadOnlyList<FieldTest>> Alternatives);   // OR of ANDs

    public sealed record SigmaRule(string Title, string Id, string Level, string Channel, string Condition,
                                   IReadOnlyList<string> Tags, DetectionRule Identity, string Description, string Name = "");

    /// <summary>A correlation document found in a loaded file; it is resolved against the base rules by <see cref="SigmaCorrelation.Parse"/> once every file is loaded.</summary>
    public sealed record PendingCorrelation(string File, string Yaml, string Id, string Name);

    private readonly List<PendingCorrelation> _correlations = [];
    /// <summary>Correlation documents (top-level <c>correlation:</c>) seen in the loaded text. SigmaLite itself never evaluates them: <see cref="DetectionEngine"/> does.</summary>
    public IReadOnlyList<PendingCorrelation> Correlations => _correlations;

    private readonly List<(SigmaRule Rule, Dictionary<string, Selection> Selections)> _rules = [];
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
        return segments.Count == 1 ? [yaml] : segments;
    }

    private void Add(string name, string yaml)
    {
        if (yaml.Length > SafeYamlLimits.Rule.MaxChars) throw new FormatException($"{name}: fișierul depășește limita de {SafeYamlLimits.Rule.MaxChars:N0} de caractere.");
        var segments = SplitDocuments(yaml);
        if (segments.Count == 0) throw new FormatException($"{name}: nu este o regulă Sigma.");
        foreach (var seg in segments) AddDocument(name, seg);
    }

    internal static string Value(TimelineEvent e, string field) => field switch
    {
        "EventID" => e.EventId,
        "Provider_Name" => e.Provider,
        _ => e.Fields.TryGetValue(field, out var v) ? v : "",
    };

    private void AddDocument(string name, string yaml)
    {
        if (SafeYaml.Load(yaml, SafeYamlLimits.Rule, name) is not YamlMappingNode root) throw new FormatException($"{name}: nu este o regulă Sigma.");
        string S(YamlMappingNode m, string k) => SafeYaml.Text(m, k, name) ?? "";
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
        if (!Channels.TryGetValue(S(ls, "service"), out var channel)) throw new FormatException($"{name}: service „{S(ls, "service")}” nu este acceptat.");
        if (!root.Children.TryGetValue(new YamlScalarNode("detection"), out var detNode) || detNode is not YamlMappingNode det) throw new FormatException($"{name}: lipsește detection.");

        var selections = new Dictionary<string, Selection>(StringComparer.Ordinal);
        string condition = "";
        foreach (var (k, v) in det.Children)
        {
            var key = ((YamlScalarNode)k).Value!;
            if (key == "condition") { condition = v is YamlScalarNode c ? c.Value ?? "" : throw new FormatException($"{name}: condiția trebuie să fie un text."); continue; }
            if (key == "timeframe") throw new FormatException($"{name}: timeframe nu este acceptat.");
            if (v is YamlMappingNode { Children.Count: 0 } or YamlSequenceNode { Children.Count: 0 }) throw new FormatException($"{name}: selecția {key} este goală.");
            selections[key] = new Selection(key, v switch
            {
                YamlMappingNode m => [Fields(name, m)],
                YamlSequenceNode seq => seq.Children.Select(x => x is YamlMappingNode { Children.Count: > 0 } mm ? Fields(name, mm) : throw new FormatException($"{name}: selecția {key} conține un element care nu este o hartă cu câmpuri.")).ToList(),
                _ => throw new FormatException($"{name}: selecția {key} are o formă neacceptată."),
            });
        }
        if (condition.Length == 0) throw new FormatException($"{name}: lipsește condition.");
        if (condition.Length > MaxConditionChars) throw new FormatException($"{name}: condiția depășește {MaxConditionChars} de caractere.");
        if (Regex.Replace(condition, ConditionToken, "").Trim() is { Length: > 0 } extra)
            throw new FormatException($"{name}: condiția conține caractere neacceptate („{extra[..1]}”).");
        var falsePositives = root.Children.TryGetValue(new YamlScalarNode("falsepositives"), out var fpNode)
            ? fpNode switch { YamlSequenceNode fs => string.Join("; ", fs.Children.Select(x => SafeYaml.Item(x, "falsepositives", name)).Where(x => x.Length > 0)), YamlScalarNode fv => fv.Value ?? "", _ => throw new FormatException($"{name}: falsepositives trebuie să fie un text sau o listă.") } : "";
        var tags = !root.Children.TryGetValue(new YamlScalarNode("tags"), out var t) ? []
            : t is YamlSequenceNode ts ? ts.Children.Select(x => SafeYaml.Item(x, "tags", name)).ToList()
            : throw new FormatException($"{name}: tags trebuie să fie o listă.");
        var sha = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(yaml)));
        var mitre = tags.FirstOrDefault(x => Regex.IsMatch(x, @"^attack\.t\d{4}", RegexOptions.IgnoreCase))?[7..].ToUpperInvariant() ?? "";
        var rule = new SigmaRule(title, S(root, "id"), S(root, "level"), channel, condition, tags,
            new DetectionRule($"SIGMA:{(S(root, "id") is { Length: > 0 } id ? id : name)}", S(root, "modified") is { Length: > 0 } mod ? mod : S(root, "date") is { Length: > 0 } d ? d : sha[..12],
                DetectionKind.Sigma, title, sha, name, mitre, S(root, "level"), falsePositives), S(root, "description"), S(root, "name"));
        var entry = (rule, selections);
        _ = Evaluate(entry, null);                                     // condition syntax checked at load time
        _rules.Add(entry);
    }

    private List<FieldTest> Fields(string rule, YamlMappingNode m) => m.Children.Select(kv =>
    {
        var parts = ((YamlScalarNode)kv.Key).Value!.Split('|');
        var mods = parts.Skip(1).Select(p => p.ToLowerInvariant()).ToList();
        if (mods.Except(["contains", "startswith", "endswith", "all", "re"]).FirstOrDefault() is { } bad) throw new FormatException($"{rule}: modificatorul „{bad}” nu este acceptat.");
        if (mods.Count(x => x != "all") > 1) throw new FormatException($"{rule}: câmpul {parts[0]} are mai mulți modificatori care nu se pot combina.");
        var values = kv.Value switch
        {
            YamlScalarNode s => [s.Value ?? ""],
            YamlSequenceNode { Children.Count: > 0 } seq => seq.Children.Select(x => SafeYaml.Item(x, parts[0], rule)).ToList(),
            _ => throw new FormatException($"{rule}: valoare neacceptată pentru {parts[0]} (un text sau o listă de texte, cu cel puțin un element)."),
        };
        var modifier = mods.FirstOrDefault(x => x != "all") ?? "equals";
        if (modifier == "re" && values.Any(v => v.Length > MaxPatternChars))
            throw new FormatException($"{rule}: expresia regulată din câmpul {parts[0]} depășește {MaxPatternChars} de caractere.");
        var patterns = modifier == "re" ? values.Select(v => RuleRegex.Create(rule, $"câmpul {parts[0]}", v, RegexOptions.None, _matchTimeout)).ToList() : [];
        return new FieldTest(parts[0], modifier, mods.Contains("all"), values, patterns);
    }).ToList();

    /// <param name="events">Timeline events to test.</param>
    /// <param name="timeouts">Receives each regex timeout. When null, a timeout throws <see cref="RuleEvaluationTimeoutException"/> instead of being dropped.</param>
    public IEnumerable<(SigmaRule Rule, TimelineEvent Event)> Match(IEnumerable<TimelineEvent> events, ICollection<RuleTimeout>? timeouts = null)
    {
        var byChannel = _rules.ToLookup(r => "EventLog:" + r.Rule.Channel, StringComparer.OrdinalIgnoreCase);
        var stopped = new Dictionary<string, (SigmaRule Rule, int Skipped)>(StringComparer.Ordinal);   // rules that timed out in this run
        foreach (var e in events)
            foreach (var r in byChannel[e.Source])
            {
                var ruleKey = r.Rule.Identity.RuleId + "|" + r.Rule.Identity.Sha256;
                if (stopped.TryGetValue(ruleKey, out var st)) { stopped[ruleKey] = (st.Rule, st.Skipped + 1); continue; }
                bool hit;
                try { hit = Evaluate(r, e); }
                catch (RegexMatchTimeoutException ex)
                {
                    var timeout = new RuleTimeout(r.Rule.Identity.RuleId, r.Rule.Title,
                        $"expresia regulată a depășit {ex.MatchTimeout.TotalSeconds:0.##} s pe evenimentul {e.EventId}; regula nu a fost evaluată pe acesta și este oprită pentru restul evenimentelor",
                        e.EvidenceId, e.Locator);
                    if (timeouts is null) throw new RuleEvaluationTimeoutException(timeout, ex);
                    timeouts.Add(timeout);
                    stopped.Add(ruleKey, (r.Rule, 0));
                    continue;
                }
                if (hit) yield return (r.Rule, e);
            }
        foreach (var (rule, skipped) in stopped.Values.Where(v => v.Skipped > 0))      // what the stop cost: events never evaluated
            timeouts!.Add(new RuleTimeout(rule.Identity.RuleId, rule.Title, $"{LogAnalyzer.Dfir.Language.RoText.Count(skipped, "eveniment", "evenimente")} ulterioare nu au fost evaluate cu această regulă după timeout"));
    }

    public IEnumerable<DetectionResult> Detect(IEnumerable<TimelineEvent> events, ICollection<RuleTimeout>? timeouts = null) => Match(events, timeouts).Select(m => ToResult(m.Rule, m.Event));

    public static DetectionResult ToResult(SigmaRule rule, TimelineEvent e) => new(
        rule.Identity.RuleId, rule.Identity.Version, rule.Identity.Sha256, DetectionKind.Sigma, rule.Title,
        e.EvidenceId, e.Locator, e.SourceSha256, $"{e.Source} {e.EventId}: {e.Summary}",
        Classification.Direct, rule.Level is "high" or "critical" ? Confidence.High : Confidence.Medium,
        $"Evenimentul îndeplinește regula Sigma „{rule.Title}”. {rule.Description}", e.Time.Utc);

    private static bool Test(TimelineEvent e, FieldTest t)
    {
        var actual = Value(e, t.Field);
        bool One(int i)
        {
            var expected = t.Values[i];
            return t.Modifier switch
            {
                "contains" => actual.Contains(expected, StringComparison.OrdinalIgnoreCase),
                "startswith" => actual.StartsWith(expected, StringComparison.OrdinalIgnoreCase),
                "endswith" => actual.EndsWith(expected, StringComparison.OrdinalIgnoreCase),
                "re" => t.Patterns[i].IsMatch(actual),                          // may throw RegexMatchTimeoutException: the whole rule is then not evaluated
                _ => actual.Equals(expected, StringComparison.OrdinalIgnoreCase),
            };
        }
        var indexes = Enumerable.Range(0, t.Values.Count);
        return t.All ? indexes.All(One) : indexes.Any(One);
    }

    /// <summary>With a null event only the condition syntax is checked.</summary>
    private static bool Evaluate((SigmaRule Rule, Dictionary<string, Selection> Selections) r, TimelineEvent? e)
    {
        var tokens = Regex.Matches(r.Rule.Condition, ConditionToken).Select(m => m.Value).ToList();
        int p = 0, depth = 0;
        void Deeper()
        {
            if (++depth > MaxConditionDepth) throw new FormatException($"{r.Rule.Title}: condiția are peste {MaxConditionDepth} niveluri de paranteze sau „not”.");
        }
        string Peek() => p < tokens.Count ? tokens[p] : "";
        string Next() => p < tokens.Count ? tokens[p++] : throw new FormatException($"{r.Rule.Title}: condiție incompletă.");
        bool Sel(string name)
        {
            if (!r.Selections.TryGetValue(name, out var s)) throw new FormatException($"{r.Rule.Title}: selecția „{name}” nu există.");
            return e is not null && s.Alternatives.Any(and => and.All(t => Test(e, t)));
        }
        bool Or() { var v = And(); while (Peek() == "or") { Next(); var x = And(); v = v || x; } return v; }
        bool And() { var v = Not(); while (Peek() == "and") { Next(); var x = Not(); v = v && x; } return v; }
        bool Not() { if (Peek() == "not") { Next(); Deeper(); var v = !Not(); depth--; return v; } return Primary(); }
        bool Primary()
        {
            var t = Next();
            if (t == "(") { Deeper(); var v = Or(); depth--; if (Next() != ")") throw new FormatException($"{r.Rule.Title}: paranteză neînchisă."); return v; }
            if (t is "1" or "all" && Peek() == "of")
            {
                Next();
                var target = Next();
                var names = target == "them" ? r.Selections.Keys.ToList()
                          : target.EndsWith('*') ? r.Selections.Keys.Where(k => k.StartsWith(target[..^1], StringComparison.Ordinal)).ToList()
                          : [target];
                if (names.Count == 0) throw new FormatException($"{r.Rule.Title}: „{target}” nu corespunde niciunei selecții.");
                return t == "1" ? names.Any(Sel) : names.All(Sel);
            }
            return Sel(t);
        }
        var result = Or();
        if (p != tokens.Count) throw new FormatException($"{r.Rule.Title}: text în plus în condiție („{tokens[p]}”).");
        return result;
    }
}
