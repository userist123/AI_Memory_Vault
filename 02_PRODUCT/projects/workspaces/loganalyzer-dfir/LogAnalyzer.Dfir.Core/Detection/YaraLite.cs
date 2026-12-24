using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace LogAnalyzer.Dfir.Detection;

/// <summary>
/// A documented subset of the YARA rule language, implemented here (not libyara). Supported: <c>rule name [: tags] { meta:
/// strings: condition: }</c>; text strings with ascii / wide / nocase / fullword and the escapes <c>\" \\ \t \n \r \xNN</c> (one byte);
/// anonymous <c>$</c> strings; hex strings with <c>??</c> and jumps <c>[n-m]</c> (no modifiers); regular expressions <c>/…/is</c> with
/// ascii / nocase (evaluated with .NET regex over the bytes as Latin-1; non-ASCII characters must be written as <c>\xNN</c>);
/// conditions with <c>$a</c>, <c>#a op N</c>, <c>any|all|N of them</c>, <c>any|all|N of ($p*)</c>, <c>filesize op N[KB|MB]</c>,
/// <c>and</c>, <c>or</c>, <c>not</c>, parentheses. Anything else — other modifiers, <c>import</c>, <c>global</c> / <c>private</c>, text between
/// rules — is a parse error, never silently ignored. Every string pattern is
/// compiled with a match timeout; a rule whose pattern times out on a file is not evaluated on it and the timeout is reported
/// (<see cref="RuleTimeout"/>), never counted as a match or as a clean file.
/// </summary>
public sealed class YaraLite
{
    public sealed record YaraString(string Id, Regex Pattern);
    public sealed record YaraRule(string Name, IReadOnlyList<string> Tags, IReadOnlyDictionary<string, string> Meta,
                                  IReadOnlyList<YaraString> Strings, string Condition, DetectionRule Identity);
    public sealed record YaraMatch(YaraRule Rule, IReadOnlyDictionary<string, int> Counts, IReadOnlyDictionary<string, long> FirstOffsets);

    /// <summary>Per-pattern match timeout. Longer than for Sigma: a pattern is run over the whole content of a file (up to 256 MB).</summary>
    public static readonly TimeSpan DefaultMatchTimeout = TimeSpan.FromSeconds(10);

    /// <summary>Caps of an untrusted rule text, checked when it is loaded (the condition parser is recursive; a stack overflow cannot be caught).</summary>
    public const int MaxTextChars = 1024 * 1024;
    public const int MaxConditionChars = 4096;
    public const int MaxConditionDepth = 32;
    public const int MaxStringChars = 8192;
    public const int MaxRegexChars = 2048;
    private const string ConditionToken = @"\(\s*\$[A-Za-z0-9_]*\*?\s*(?:,\s*\$[A-Za-z0-9_]*\*?\s*)*\)|#[A-Za-z0-9_]+|\$[A-Za-z0-9_]*|\d+(?:KB|MB)?|>=|<=|==|!=|[<>()]|[A-Za-z_]+";

    public IReadOnlyList<YaraRule> Rules { get; }
    public string Source { get; }

    private YaraLite(IReadOnlyList<YaraRule> rules, string source) => (Rules, Source) = (rules, source);

    /// <summary>Parses a rule file. Every refusal is a <see cref="FormatException"/>.</summary>
    public static YaraLite Parse(string text, string source = "inline", TimeSpan? matchTimeout = null)
    {
        var name = Path.GetFileName(source);
        if (text.Length > MaxTextChars) throw new FormatException($"{name}: fișierul depășește limita de {LogAnalyzer.Dfir.Language.RoText.Count(MaxTextChars, "caracter", "caractere")}.");
        try { return ParseText(text, source, matchTimeout); }
        catch (RegexMatchTimeoutException ex) { throw new FormatException($"{name}: textul regulii nu a putut fi analizat în timpul permis.", ex); }
        catch (OverflowException ex) { throw new FormatException($"{name}: un număr din condiție este prea mare.", ex); }
        catch (ArgumentException ex) { throw new FormatException($"{name}: textul regulii nu este valid.", ex); }
    }

    private static YaraLite ParseText(string text, string source, TimeSpan? matchTimeout)
    {
        var timeout = matchTimeout ?? DefaultMatchTimeout;
        var sha = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
        var clean = StripComments(Path.GetFileName(source), text);
        var rules = new List<YaraRule>();
        // NonBacktracking: the header is searched in the whole hostile text
        var header = new Regex(@"\brule\s+([A-Za-z_][A-Za-z0-9_]*)\s*(?::\s*([A-Za-z0-9_\s]+?))?\s*\{", RegexOptions.NonBacktracking);
        int pos = 0;
        while (header.Match(clean, pos) is { Success: true } m)
        {
            // whatever stands before a rule (a wrong header, "private", "import") would change what the file means: never skipped
            RefuseText(source, clean[pos..m.Index]);
            var rule = m.Groups[1].Value;
            int depth = 1, i = m.Index + m.Length;
            for (; i < clean.Length && depth > 0; i++)
            {
                if (clean[i] == '"' || clean[i] == '/' && PrevNonSpace(clean, i) == '=') i = SkipLiteral(rule, clean, i);
                else if (clean[i] == '{') depth++;
                else if (clean[i] == '}') depth--;
            }
            if (depth != 0) throw new FormatException($"Regula {rule}: acoladă neînchisă.");
            var body = clean[(m.Index + m.Length)..(i - 1)];
            if (rules.Any(r => r.Name == rule)) throw new FormatException($"Regula {rule} este definită de două ori în același fișier.");
            rules.Add(ParseRule(rule, m.Groups[2].Value, body, sha, source, timeout));
            pos = i;
        }
        RefuseText(source, clean[pos..]);
        if (rules.Count == 0) throw new FormatException("Nicio regulă YARA în text.");
        return new YaraLite(rules, source);
    }

    private static void RefuseText(string source, string between)
    {
        var text = between.Trim().TrimStart('\uFEFF').Trim();
        if (text.Length == 0) return;
        var line = text.Split('\n')[0].Trim();
        throw new FormatException($"{Path.GetFileName(source)}: text neacceptat în afara regulilor: „{(line.Length > 60 ? line[..60] + "…" : line)}” " +
            "(import, global, private și antetele de regulă greșite nu sunt acceptate; fișierul nu a fost încărcat).");
    }

    /// <summary>
    /// Removes /* */ and // comments in one pass that knows where a comment cannot start: inside a "text" string and inside a /regex/
    /// (a "/" after "="). A block comment becomes a space; a line comment ends before the line break.
    /// </summary>
    private static string StripComments(string name, string text)
    {
        var clean = new StringBuilder(text.Length);
        char previous = '\0';                                         // last character outside comments that is not white space
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i], next = i + 1 < text.Length ? text[i + 1] : '\0';
            if (c == '/' && next == '*')
            {
                int end = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                if (end < 0) throw new FormatException($"{name}: comentariu /* neînchis.");
                clean.Append(' ');
                i = end + 1;
                continue;
            }
            if (c == '/' && next == '/')
            {
                int end = text.IndexOf('\n', i + 2);
                if (end < 0) break;
                clean.Append('\n');
                i = end;
                continue;
            }
            clean.Append(c);
            if (c == '"' || c == '/' && previous == '=')
            {
                // to the closing delimiter; a literal does not cross a line (an unclosed one is refused by the parser below)
                for (i++; i < text.Length; i++)
                {
                    clean.Append(text[i]);
                    if (text[i] == '\\' && i + 1 < text.Length) clean.Append(text[++i]);
                    else if (text[i] == c || text[i] == '\n') break;
                }
            }
            if (!char.IsWhiteSpace(c)) previous = c;
        }
        return clean.ToString();
    }

    private static YaraRule ParseRule(string name, string tags, string body, string fileSha, string source, TimeSpan timeout)
    {
        var meta = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var strings = new List<YaraString>();
        string condition = "";
        foreach (var (section, content) in Sections(name, body))
            switch (section)
            {
                case "meta":
                    foreach (Match mm in Regex.Matches(content, @"(\w+)\s*=\s*(""(?:[^""\\]|\\.)*""|\S+)", RegexOptions.NonBacktracking))
                        meta[mm.Groups[1].Value] = mm.Groups[2].Value.Trim('"');
                    break;
                case "strings":
                    int anonymous = 0;
                    foreach (var def in StringDefinitions(name, content))
                    {
                        var str = ParseString(name, def, timeout);
                        // every "$" is its own string; "#" cannot be written in a name, so no condition can name one of them by accident
                        if (str.Id == "$") str = str with { Id = $"$#{++anonymous}" };
                        else if (strings.Any(x => x.Id == str.Id)) throw new FormatException($"Regula {name}: șirul {str.Id} este definit de două ori.");
                        strings.Add(str);
                    }
                    break;
                case "condition":
                    condition = content.Trim();
                    break;
            }
        if (condition.Length == 0) throw new FormatException($"Regula {name} nu are condiție.");
        if (condition.Length > MaxConditionChars) throw new FormatException($"Regula {name}: condiția depășește {MaxConditionChars} de caractere.");
        if (Regex.Replace(condition, ConditionToken, "").Trim() is { Length: > 0 } extra)
            throw new FormatException($"Regula {name}: condiția conține caractere neacceptate („{extra[..1]}”).");
        var version = meta.GetValueOrDefault("version", fileSha[..12]);
        var identity = new DetectionRule($"YARA:{name}", version, DetectionKind.Yara, meta.GetValueOrDefault("description", name), fileSha, source,
            meta.GetValueOrDefault("mitre", ""), meta.GetValueOrDefault("severity", ""),
            RuleStatus.Limits(meta.GetValueOrDefault("falsepositives", ""), meta.GetValueOrDefault("status", "")));
        var rule = new YaraRule(name, tags.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries), meta, strings, condition, identity);
        _ = Evaluate(rule, new Dictionary<string, int>(), 0);      // validates the condition syntax now, not at scan time
        return rule;
    }

    /// <summary>Splits a rule body at meta:/strings:/condition: found outside string, hex and regex literals.</summary>
    private static List<(string Section, string Content)> Sections(string rule, string body)
    {
        var cuts = new List<(int At, int ContentStart, string Name)>();
        for (int i = 0; i < body.Length; i++)
        {
            i = SkipLiteral(rule, body, i);
            if (i >= body.Length) break;
            foreach (var kw in new[] { "meta", "strings", "condition" })
                if (string.CompareOrdinal(body, i, kw, 0, kw.Length) == 0 && (i == 0 || !char.IsLetterOrDigit(body[i - 1]) && body[i - 1] != '_'))
                {
                    int j = i + kw.Length;
                    while (j < body.Length && char.IsWhiteSpace(body[j])) j++;
                    if (j < body.Length && body[j] == ':') { cuts.Add((i, j + 1, kw)); i = j; break; }
                }
        }
        if (cuts.Count > 0 && body[..cuts[0].At].Trim() is { Length: > 0 } before)
            throw new FormatException($"Regula {rule}: text neacceptat înaintea primei secțiuni („{(before.Length > 40 ? before[..40] + "…" : before)}”).");
        if (cuts.GroupBy(c => c.Name).FirstOrDefault(g => g.Count() > 1) is { } twice)
            throw new FormatException($"Regula {rule}: secțiunea „{twice.Key}” apare de două ori.");
        return cuts.Select((c, k) => (c.Name, body[c.ContentStart..(k + 1 < cuts.Count ? cuts[k + 1].At : body.Length)])).ToList();
    }

    /// <summary>Index of the last char of a literal starting at i ("…", {…} or /…/ after '='), or i itself.</summary>
    private static int SkipLiteral(string rule, string s, int i)
    {
        char c = s[i];
        char close = c switch { '"' => '"', '{' => '}', '/' when PrevNonSpace(s, i) == '=' => '/', _ => '\0' };
        if (close == '\0') return i;
        for (int j = i + 1; j < s.Length; j++)
        {
            if (s[j] == '\\' && close != '}') { j++; continue; }
            if (s[j] == close) return j;
        }
        throw new FormatException($"Regula {rule}: literal neînchis ({c}).");
    }

    private static char PrevNonSpace(string s, int i)
    {
        for (int j = i - 1; j >= 0; j--) if (!char.IsWhiteSpace(s[j])) return s[j];
        return '\0';
    }

    /// <summary>"$a = "x" nocase $b = { 4D } …" → one definition per string, whatever the line layout.</summary>
    private static IEnumerable<string> StringDefinitions(string rule, string content)
    {
        int i = 0;
        while (true)
        {
            while (i < content.Length && char.IsWhiteSpace(content[i])) i++;
            if (i >= content.Length) yield break;
            if (content[i] != '$') throw new FormatException($"Regula {rule}: în strings se aștepta „$”, nu „{content[i]}”.");
            int start = i;
            int eq = content.IndexOf('=', i);
            if (eq < 0) throw new FormatException($"Regula {rule}: lipsește „=” în strings.");
            i = eq + 1;
            while (i < content.Length && char.IsWhiteSpace(content[i])) i++;
            if (i >= content.Length) throw new FormatException($"Regula {rule}: șir fără valoare.");
            i = SkipLiteral(rule, content, i) + 1;
            // modifiers: words up to the next "$" (start of the next definition)
            while (i < content.Length && content[i] != '$') i++;
            yield return content[start..i].Trim();
        }
    }

    private static YaraString ParseString(string rule, string line, TimeSpan timeout)
    {
        var m = Regex.Match(line, @"^(\$[A-Za-z0-9_]*)\s*=\s*(.+)$", RegexOptions.NonBacktracking | RegexOptions.Singleline);
        if (!m.Success) throw new FormatException($"Regula {rule}: șir invalid „{line}”.");
        var id = m.Groups[1].Value;
        var def = m.Groups[2].Value.Trim();
        // only a hex string may be written over several lines
        if (!def.StartsWith('{') && def.Contains('\n')) throw new FormatException($"Regula {rule}: șir invalid „{id}”.");
        var cap = def.StartsWith('/') ? MaxRegexChars : MaxStringChars;
        if (def.Length > cap) throw new FormatException($"Regula {rule}: șirul {id} depășește {cap} de caractere.");
        if (def.StartsWith('"'))
        {
            int end = SkipLiteral(rule, def, 0);
            var bytes = Unescape(rule, id, def[1..end]);
            var mods = Modifiers(rule, id, def[(end + 1)..], ["ascii", "wide", "nocase", "fullword"]);
            if (bytes.Length == 0) throw new FormatException($"Regula {rule}: șirul {id} este gol.");
            bool nocase = mods.Contains("nocase"), full = mods.Contains("fullword"), wide = mods.Contains("wide");
            // YARA's "wide" puts a zero byte after each byte; for a letter such as „ă” typed directly that is not UTF-16 and would never be found
            if (wide && def[1..end].Any(c => c > 0x7F))
                throw new FormatException($"Regula {rule}: șirul {id}: „wide” cu litere din afara ASCII nu ar găsi text UTF-16; scrieți octeții UTF-16 ca șir hex.");
            var forms = new List<string>();
            if (!wide || mods.Contains("ascii"))
            {
                var alt = string.Concat(bytes.Select(b => Byte(b, nocase)));
                forms.Add(full ? $"(?<![A-Za-z0-9]){alt}(?![A-Za-z0-9])" : alt);
            }
            if (wide)
            {
                var alt = string.Concat(bytes.Select(b => Byte(b, nocase) + @"\x00"));
                forms.Add(full ? $@"(?<![A-Za-z0-9]\x00){alt}(?![A-Za-z0-9]\x00)" : alt);
            }
            // ASCII case only, as in YARA: written into the pattern, not left to RegexOptions.IgnoreCase (which also folds é / É)
            return new YaraString(id, RuleRegex.Create(rule, $"șirul {id}", string.Join("|", forms), Options(false), timeout));
        }
        if (def.StartsWith('{'))
        {
            int close = def.IndexOf('}');
            if (close < 0) throw new FormatException($"Regula {rule}: șirul hex {id} nu e închis.");
            Modifiers(rule, id, def[(close + 1)..], []);
            var hex = def[1..close];
            var sb = new StringBuilder();
            foreach (Match t in Regex.Matches(hex, @"\[\s*(\d+)\s*-\s*(\d+)\s*\]|\[\s*(\d+)\s*\]|\?\?|[0-9A-Fa-f]{2}|\S"))
            {
                if (t.Value == "??") sb.Append("[\\x00-\\xFF]");
                else if (t.Groups[1].Success) sb.Append($"[\\x00-\\xFF]{{{t.Groups[1].Value},{t.Groups[2].Value}}}");
                else if (t.Groups[3].Success) sb.Append($"[\\x00-\\xFF]{{{t.Groups[3].Value}}}");
                else if (t.Value.Length == 2 && Uri.IsHexDigit(t.Value[0]) && Uri.IsHexDigit(t.Value[1])) sb.Append($"\\x{t.Value.ToUpperInvariant()}");
                else throw new FormatException($"Regula {rule}: element hex neacceptat „{t.Value}” în {id}.");
            }
            if (sb.Length == 0) throw new FormatException($"Regula {rule}: șirul hex {id} este gol.");
            return new YaraString(id, RuleRegex.Create(rule, $"șirul hex {id}", sb.ToString(), Options(false), timeout));
        }
        if (def.StartsWith('/'))
        {
            int end = SkipLiteral(rule, "=" + def, 1) - 1;
            var body = def[1..end];
            var rest = def[(end + 1)..];
            // the flags /i and /s are written right after the closing slash; the words come after a space
            int flags = 0;
            while (flags < rest.Length && !char.IsWhiteSpace(rest[flags])) flags++;
            if (rest[..flags].FirstOrDefault(c => c is not ('i' or 's')) is var unknown and not '\0')
                throw new FormatException($"Regula {rule}: indicatorul de regex „{unknown}” din {id} nu este acceptat (numai i și s).");
            var mods = Modifiers(rule, id, rest[flags..], ["ascii", "nocase"]);
            if (body.FirstOrDefault(c => c > 0x7F) is var high and not '\0')
                throw new FormatException($"Regula {rule}: regex-ul {id} conține „{high}”, care nu ar fi găsit în octeți; scrieți octeții cu \\xNN.");
            var options = Options(mods.Contains("nocase") || rest[..flags].Contains('i'));
            // as in YARA, "." stops at a line end unless the /s flag is given
            if (!rest[..flags].Contains('s')) options &= ~RegexOptions.Singleline;
            return new YaraString(id, RuleRegex.Create(rule, $"regex-ul {id}", body, options, timeout));
        }
        throw new FormatException($"Regula {rule}: tip de șir necunoscut pentru {id}.");
    }

    /// <summary>The words after a string. Only those this implementation honours exactly; anything else is refused by name.</summary>
    private static HashSet<string> Modifiers(string rule, string id, string text, string[] allowed)
    {
        var words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
        if (words.FirstOrDefault(w => !allowed.Contains(w)) is { } bad) throw new FormatException($"Regula {rule}: modificator neacceptat „{bad}” la șirul {id}.");
        return words;
    }

    /// <summary>The bytes of a text string: UTF-8 for what is typed directly, exactly one byte for <c>\xNN</c>.</summary>
    private static byte[] Unescape(string rule, string id, string literal)
    {
        var bytes = new List<byte>();
        int from = 0;
        for (int i = 0; i < literal.Length; i++)
        {
            if (literal[i] != '\\') continue;
            bytes.AddRange(Encoding.UTF8.GetBytes(literal[from..i]));
            char e = i + 1 < literal.Length ? literal[++i] : '\0';
            switch (e)
            {
                case '"': case '\\': bytes.Add((byte)e); break;
                case 't': bytes.Add(9); break;
                case 'n': bytes.Add(10); break;
                case 'r': bytes.Add(13); break;
                case 'x' when i + 2 < literal.Length && Uri.IsHexDigit(literal[i + 1]) && Uri.IsHexDigit(literal[i + 2]):
                    bytes.Add(Convert.ToByte(literal.Substring(i + 1, 2), 16));
                    i += 2;
                    break;
                default: throw new FormatException($"Regula {rule}: secvența „\\{e}” din șirul {id} nu este acceptată.");
            }
            from = i + 1;
        }
        bytes.AddRange(Encoding.UTF8.GetBytes(literal[from..]));
        return [.. bytes];
    }

    private static string Byte(byte b, bool nocase) => nocase && char.IsAsciiLetter((char)b) ? $"[{char.ToLowerInvariant((char)b)}{char.ToUpperInvariant((char)b)}]" : $@"\x{b:X2}";

    private static RegexOptions Options(bool nocase) =>
        RegexOptions.CultureInvariant | RegexOptions.Singleline | (nocase ? RegexOptions.IgnoreCase : RegexOptions.None);

    private static string Latin1(byte[] b) => Encoding.Latin1.GetString(b);

    /// <summary>Scans content (bytes read as Latin-1, one char per byte) and returns the rules whose condition holds.</summary>
    /// <param name="data">The content to scan.</param>
    /// <param name="timeouts">Receives a <see cref="RuleTimeout"/> for each rule that did not finish. When null, a timeout throws
    /// <see cref="RuleEvaluationTimeoutException"/> instead of being dropped.</param>
    public IReadOnlyList<YaraMatch> Scan(byte[] data, ICollection<RuleTimeout>? timeouts = null, string evidenceId = "") => Scan(data, timeouts, evidenceId, null);

    /// <param name="meterOf">The time of each rule inside a run; a rule that is out of time is left out, and its meter says so.</param>
    internal IReadOnlyList<YaraMatch> Scan(byte[] data, ICollection<RuleTimeout>? timeouts, string evidenceId, Func<YaraRule, RuleMeter>? meterOf)
    {
        var text = Latin1(data);
        var result = new List<YaraMatch>();
        foreach (var rule in Rules)
        {
            var counts = new Dictionary<string, int>();
            var first = new Dictionary<string, long>();
            var meter = meterOf?.Invoke(rule);
            meter?.Resume();
            if (meter?.Expired() == true) continue;
            try
            {
                bool expired = false;
                foreach (var s in rule.Strings)
                {
                    if (meter?.Expired() == true) { expired = true; break; }
                    // counted without building a match object per hit: a one-byte pattern on a large file must not fill the memory
                    int hits = 0;
                    foreach (var hit in s.Pattern.EnumerateMatches(text))
                    {
                        if (hits++ == 0) first[s.Id] = hit.Index;
                        if (meter is not null && hits % 4096 == 0 && meter.Expired()) { expired = true; break; }
                    }
                    counts[s.Id] = hits;
                    if (expired) break;
                }
                meter?.Pause();
                // counts cut short must not decide the condition; the file counts as not evaluated
                if (expired) continue;
            }
            catch (RegexMatchTimeoutException ex)
            {
                var timeout = new RuleTimeout(rule.Identity.RuleId, rule.Identity.Title,
                    $"un șir al regulii {rule.Name} a depășit {LogAnalyzer.Dfir.Language.RoText.Number(ex.MatchTimeout.TotalSeconds, "0.##")} s pe {LogAnalyzer.Dfir.Language.RoText.Count(data.LongLength, "octet", "octeți")}; regula nu a fost evaluată pe acest conținut", evidenceId, "file");
                if (timeouts is null) throw new RuleEvaluationTimeoutException(timeout, ex);
                timeouts.Add(timeout);
                meter?.Pause();
                continue;                                                  // neither a match nor a clean result for this rule
            }
            if (meter is not null) meter.Evaluated++;
            if (Evaluate(rule, counts, data.LongLength)) result.Add(new YaraMatch(rule, counts, first));
        }
        return result;
    }

    // ------------------------------------------------------------------ condition

    private static bool Evaluate(YaraRule rule, IReadOnlyDictionary<string, int> counts, long filesize)
    {
        var tokens = Regex.Matches(rule.Condition, ConditionToken)
            .Select(t => t.Value).ToList();
        int p = 0, depth = 0;
        void Deeper()
        {
            if (++depth > MaxConditionDepth) throw new FormatException($"Regula {rule.Name}: condiția are peste {MaxConditionDepth} niveluri de paranteze sau „not”.");
        }
        string Peek() => p < tokens.Count ? tokens[p] : "";
        string Next() => p < tokens.Count ? tokens[p++] : throw new FormatException($"Regula {rule.Name}: condiție incompletă.");
        int Count(string id) => counts.TryGetValue(id, out var c) ? c
            : rule.Strings.Any(s => s.Id == id) ? 0 : throw new FormatException($"Regula {rule.Name}: șirul {id} nu este definit.");
        long Number(string t) => t.EndsWith("KB") ? checked(long.Parse(t[..^2], CultureInfo.InvariantCulture) * 1024)
                               : t.EndsWith("MB") ? checked(long.Parse(t[..^2], CultureInfo.InvariantCulture) * 1024 * 1024)
                               : long.Parse(t, CultureInfo.InvariantCulture);
        bool Compare(long a, string op, long b) => op switch
        {
            ">" => a > b, "<" => a < b, ">=" => a >= b, "<=" => a <= b, "==" => a == b, "!=" => a != b,
            _ => throw new FormatException($"Regula {rule.Name}: operator „{op}”."),
        };
        bool Or()
        {
            var v = And();
            while (Peek() == "or") { Next(); var r = And(); v = v || r; }
            return v;
        }
        bool And()
        {
            var v = Not();
            while (Peek() == "and") { Next(); var r = Not(); v = v && r; }
            return v;
        }
        bool Not()
        {
            if (Peek() == "not") { Next(); Deeper(); var v = !Not(); depth--; return v; }
            return Primary();
        }
        bool Primary()
        {
            var t = Next();
            if (t == "(") { Deeper(); var v = Or(); depth--; if (Next() != ")") throw new FormatException($"Regula {rule.Name}: paranteză neînchisă."); return v; }
            if (t.StartsWith('$')) return Count(t) > 0;
            if (t.StartsWith('#')) { var op = Next(); return Compare(Count("$" + t[1..]), op, Number(Next())); }
            if (t == "filesize") { var op = Next(); return Compare(filesize, op, Number(Next())); }
            if (t is "any" or "all" || char.IsDigit(t[0]))
            {
                if (Next() != "of") throw new FormatException($"Regula {rule.Name}: lipsește „of”.");
                var set = Next();
                var ids = set == "them" ? rule.Strings.Select(s => s.Id).ToList()
                        : set.Trim('(', ')').Split(',').Select(x => x.Trim())
                             .SelectMany(x => x.EndsWith('*') ? rule.Strings.Where(s => s.Id.StartsWith(x[..^1], StringComparison.Ordinal)).Select(s => s.Id) : [x]).ToList();
                if (ids.Count == 0) throw new FormatException($"Regula {rule.Name}: mulțime goală în „{set}”.");
                if (t is not ("any" or "all") && int.Parse(t, CultureInfo.InvariantCulture) == 0)
                    throw new FormatException($"Regula {rule.Name}: „0 of” s-ar potrivi cu orice fișier și nu este acceptat.");
                int hit = ids.Count(id => Count(id) > 0);
                return t == "any" ? hit > 0 : t == "all" ? hit == ids.Count : hit >= int.Parse(t, CultureInfo.InvariantCulture);
            }
            if (t is "true") return true;
            if (t is "false") return false;
            throw new FormatException($"Regula {rule.Name}: element de condiție neacceptat „{t}”.");
        }
        var result = Or();
        if (p != tokens.Count) throw new FormatException($"Regula {rule.Name}: text în plus după condiție („{tokens[p]}”).");
        return result;
    }
}
