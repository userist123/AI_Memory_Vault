using LogAnalyzer.Dfir.Language;
using System.Text;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;
using YamlDotNet.RepresentationModel;

namespace LogAnalyzer.Dfir.IO;

/// <summary>Bounds of one kind of untrusted YAML file.</summary>
public sealed record SafeYamlLimits(int MaxChars, int MaxNodes, int MaxScalarChars = 64 * 1024, int MaxDepth = 32)
{
    // Caps measured against the shipped catalog (largest rule under 1 KB); imported policies are the large case (thousands of controls).
    public static readonly SafeYamlLimits Rule = new(1024 * 1024, 50_000);
    public static readonly SafeYamlLimits Policy = new(8 * 1024 * 1024, 500_000);
    public static readonly SafeYamlLimits Benchmark = new(4 * 1024 * 1024, 200_000);
}

/// <summary>
/// The only place where YAML is parsed. Rules, policies and compliance mappings come from outside and are read in an elevated process, so the
/// text is checked on the parser events, before any document is built: size, depth, node and scalar caps; no anchors, aliases, merge keys,
/// tags, tag directives, several documents, duplicate or non-text keys, NUL characters. Every refusal is a <see cref="FormatException"/>
/// naming the file, the line and the reason.
/// </summary>
public static class SafeYaml
{
    /// <returns>The root node, or null for a text with no document.</returns>
    public static YamlNode? Load(string text, SafeYamlLimits limits, string what)
    {
        CheckSize(text.Length, limits, what);
        if (text.Length > 0 && text[0] == '\uFEFF') text = text[1..];
        int nul = text.IndexOf('\0');
        if (nul >= 0) throw Refuse(what, 1 + text.AsSpan(0, nul).Count('\n'), "conține caracterul NUL");
        long line = 1;
        try
        {
            Validate(new Parser(new StringReader(text)), limits, what, ref line);
            var stream = new YamlStream();
            stream.Load(new StringReader(text));
            return stream.Documents.Count == 0 ? null : stream.Documents[0].RootNode;
        }
        catch (YamlException ex)
        {
            throw new FormatException($"{what}, linia {ex.Start.Line}: sintaxă YAML invalidă (coloana {ex.Start.Column}).", ex);
        }
        catch (Exception ex) when (ex is not FormatException and not OutOfMemoryException)
        {
            throw new FormatException($"{what}, linia {line}: textul YAML nu poate fi citit.", ex);
        }
    }

    private static void Validate(Parser parser, SafeYamlLimits limits, string what, ref long line)
    {
        // one entry per open collection: the keys seen (mappings only) and whether the next node is a key
        var open = new Stack<Frame>();
        int nodes = 0, documents = 0;
        while (parser.MoveNext())
        {
            var ev = parser.Current!;
            line = ev.Start.Line;
            if (ev is DocumentStart ds)
            {
                if (++documents > 1) throw Refuse(what, line, "conține mai multe documente YAML; se acceptă unul singur");
                if (ds.Tags is { } tags && tags.Any(t => !(t.Handle == "!" && t.Prefix == "!") && !(t.Handle == "!!" && t.Prefix == "tag:yaml.org,2002:")))
                    throw Refuse(what, line, "directivele %TAG nu sunt acceptate");
                continue;
            }
            if (ev is AnchorAlias) throw Refuse(what, line, "aliasurile YAML („*nume”) nu sunt acceptate");
            if (ev is MappingEnd or SequenceEnd) { open.Pop(); continue; }
            if (ev is not NodeEvent node) continue;

            if (!node.Anchor.IsEmpty) throw Refuse(what, line, "ancorele YAML („&nume”) nu sunt acceptate");
            if (!node.Tag.IsEmpty) throw Refuse(what, line, "etichetele de tip YAML („!…”) nu sunt acceptate");
            if (++nodes > limits.MaxNodes) throw Refuse(what, line, $"are peste {RoText.Count(limits.MaxNodes, "element", "elemente")}");
            if (node is Scalar s && s.Value.Length > limits.MaxScalarChars) throw Refuse(what, line, $"are o valoare de peste {RoText.Count(limits.MaxScalarChars, "caracter", "caractere")}");

            if (open.Count > 0 && open.Peek() is { Keys: { } keys } frame)
            {
                if (frame.AtKey)
                {
                    if (node is not Scalar key) throw Refuse(what, line, "cheia unei hărți trebuie să fie un text");
                    if (key.Value == "<<" && key.Style == ScalarStyle.Plain) throw Refuse(what, line, "cheia de îmbinare „<<” nu este acceptată");
                    if (!keys.Add(key.Value)) throw Refuse(what, line, $"cheia „{Short(key.Value)}” apare de două ori");
                }
                frame.AtKey = !frame.AtKey;
            }
            if (node is MappingStart or SequenceStart)
            {
                if (open.Count >= limits.MaxDepth) throw Refuse(what, line, $"imbricarea depășește {limits.MaxDepth} niveluri");
                open.Push(new Frame(node is MappingStart ? new HashSet<string>(StringComparer.Ordinal) : null));
            }
        }
    }

    private sealed class Frame(HashSet<string>? keys)
    {
        public HashSet<string>? Keys { get; } = keys;
        public bool AtKey { get; set; } = true;
    }

    /// <summary>
    /// Reads a rule or policy file with a size cap and a strict decoding (UTF-8, or UTF-16 with a byte order mark): an invalid byte is a refusal,
    /// never a replacement character that changes what a rule matches.
    /// </summary>
    public static string ReadFile(string path, SafeYamlLimits limits, string? what = null)
    {
        what ??= Path.GetFileName(path);
        long maxBytes = 2L * limits.MaxChars + 4;
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (fs.Length > maxBytes) CheckSize(fs.Length, limits, what);
        var bytes = new byte[fs.Length];
        fs.ReadExactly(bytes);
        var (encoding, skip) = bytes switch
        {
            [0xEF, 0xBB, 0xBF, ..] => ((Encoding)new UTF8Encoding(false, true), 3),
            [0xFF, 0xFE, ..] => (new UnicodeEncoding(false, false, true), 2),
            [0xFE, 0xFF, ..] => (new UnicodeEncoding(true, false, true), 2),
            _ => (new UTF8Encoding(false, true), 0),
        };
        string text;
        try { text = encoding.GetString(bytes, skip, bytes.Length - skip); }
        catch (ArgumentException ex) { throw new FormatException($"{what}: fișierul nu este text UTF-8 sau UTF-16 valid.", ex); }
        CheckSize(text.Length, limits, what);
        return text;
    }

    private static void CheckSize(long length, SafeYamlLimits limits, string what)
    {
        if (length > limits.MaxChars) throw new FormatException($"{what}: fișierul depășește limita de {RoText.Count(limits.MaxChars, "caracter", "caractere")}.");
    }

    private static string Short(string s) => s.Length <= 60 ? s : s[..60] + "…";

    private static FormatException Refuse(string what, long line, string reason) => new($"{what}, linia {line}: {reason}.");

    /// <summary>The text of a key that may be absent; a list or a map where a text is expected is a refusal, never read as empty.</summary>
    public static string? Text(YamlMappingNode map, string key, string what) =>
        !map.Children.TryGetValue(new YamlScalarNode(key), out var v) ? null
        : v is YamlScalarNode s ? s.Value ?? ""
        : throw Refuse(what, v.Start.Line, $"„{key}” trebuie să fie un text");

    /// <summary>A list item that must be a text.</summary>
    public static string Item(YamlNode node, string key, string what) =>
        node is YamlScalarNode s ? s.Value ?? "" : throw Refuse(what, node.Start.Line, $"„{key}” conține un element care nu este text");
}
