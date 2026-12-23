using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.IO;
using LogAnalyzer.Dfir.Model;
using YamlDotNet.RepresentationModel;

namespace LogAnalyzer.Dfir.Detection;

public enum DetectionKind { Ioc, Hash, Yara, Sigma, Behavior, Correlation }

/// <summary>A rule or rule set as loaded: identity, version and the SHA-256 of its text, so a result names exactly what matched.</summary>
public sealed record DetectionRule(string RuleId, string Version, DetectionKind Kind, string Title, string Sha256, string Source,
                                   string MitreTechniqueId = "", string Level = "", string FalsePositives = "");

/// <summary>
/// The author a rule file names is said beside every match of the rule (the licence of the SigmaHQ rules, DRL 1.1, asks for it). The text
/// comes from a file of others: no control or formatting characters, at most <see cref="MaxChars"/> characters.
/// </summary>
public static class RuleAuthor
{
    public const int MaxChars = 200;

    /// <summary>The title a match is shown under: unchanged when the rule names no author.</summary>
    public static string Sign(string title, YamlMappingNode rule)
    {
        rule.Children.TryGetValue(new YamlScalarNode("author"), out var author);
        var text = author switch
        {
            YamlScalarNode s => s.Value,
            YamlSequenceNode many => string.Join(", ", many.Children.OfType<YamlScalarNode>().Select(s => s.Value)),
            _ => null,
        } ?? "";
        var clean = new string(text.Select(c => char.IsWhiteSpace(c) ? ' ' : c)
            .Where(c => !char.IsControl(c) && char.GetUnicodeCategory(c) != UnicodeCategory.Format).ToArray()).Trim();
        if (clean.Length > MaxChars) clean = clean[..(char.IsHighSurrogate(clean[MaxChars - 1]) ? MaxChars - 1 : MaxChars)] + "…";
        return clean.Length == 0 || clean is "null" or "~" ? title : $"{title} (regula lui {clean})";
    }
}

/// <summary>Spec §10 DetectionResult: which rule (and version / hash) matched which evidence, and how.</summary>
public sealed record DetectionResult(
    string RuleId, string RuleVersion, string RuleSha256, DetectionKind Kind, string Title,
    string EvidenceId, string Locator, string EvidenceSha256, string Match,
    Classification Classification, Confidence Confidence, string Explanation, DateTimeOffset? TimeUtc = null);

public sealed record Ioc(string Type, string Value, string Context, Confidence Confidence, string Source);

/// <summary>
/// Indicators of compromise from a CSV list — either the investigation inventory format (Type,Value,Context,
/// Classification,Confidence,Source) or a plain (type,value,description). Matches hashes against evidence items and
/// timeline hash fields, IPs, domains (and subdomains), paths (prefix for "…\", wildcards * and ?), file names, tasks and
/// registry keys. A match proves the indicator is present in the evidence, not that the activity was malicious.
/// </summary>
public sealed class IocMatcher
{
    public IReadOnlyList<Ioc> Indicators { get; }
    public DetectionRule RuleSet { get; }
    /// <summary>Rows that are NOT compared with anything (unknown type, or a value that cannot match): label → number.</summary>
    public IReadOnlyDictionary<string, int> Refused { get; }
    public string RefusedText => string.Join(", ", Refused.OrderBy(r => r.Key, StringComparer.Ordinal).Take(20).Select(r => $"{r.Key} ({r.Value})"))
        + (Refused.Count > 20 ? $", … încă {Refused.Count - 20} tipuri" : "");

    private IocMatcher(IReadOnlyList<Ioc> iocs, DetectionRule ruleSet, IReadOnlyDictionary<string, int> refused) => (Indicators, RuleSet, Refused) = (iocs, ruleSet, refused);

    private static readonly Dictionary<string, string> TypeNames = new(StringComparer.Ordinal)
    {
        ["ip"] = "ip", ["ipv4"] = "ip", ["ipv6"] = "ip", ["ip-address"] = "ip", ["ipv4-addr"] = "ip", ["ipv6-addr"] = "ip", ["ip-src"] = "ip", ["ip-dst"] = "ip",
        ["domain"] = "domain", ["domain-name"] = "domain", ["hostname"] = "domain", ["host"] = "domain", ["fqdn"] = "domain",
        ["sha256"] = "sha256", ["sha-256"] = "sha256", ["sha1"] = "sha1", ["sha-1"] = "sha1", ["md5"] = "md5", ["hash"] = "hash", ["file-hash"] = "hash", ["filehash"] = "hash",
        ["path"] = "path", ["filepath"] = "path", ["file-path"] = "path", ["filename"] = "filename", ["file-name"] = "filename",
        ["task"] = "task", ["scheduled-task"] = "task", ["registry"] = "registry", ["regkey"] = "registry", ["registry-key"] = "registry", ["ja3"] = "ja3",
    };

    private static string NormalIp(string s) => !IPAddress.TryParse(s, out var a) ? s : (a.IsIPv4MappedToIPv6 ? a.MapToIPv4() : a).ToString();

    /// <summary>The canonical type and value of a row, or why it cannot be compared with anything.</summary>
    private static (string Type, string Value, string? Refused) Canonical(string type, string value)
    {
        if (!TypeNames.TryGetValue(type.Replace('_', '-').Replace(' ', '-'), out var t)) return (type, value, $"tip necunoscut „{(type.Length > 40 ? type[..40] + "…" : type)}”");
        if (t == "hash") t = value.Length switch { 64 => "sha256", 40 => "sha1", 32 => "md5", _ => "hash" };
        if (t == "hash") return (t, value, "hash cu o lungime care nu este MD5, SHA-1 sau SHA-256");
        if (t == "ip") return IPAddress.TryParse(value, out _) ? (t, NormalIp(value), null) : (t, value, "ip cu valoare care nu este o adresă");
        if (t == "domain")
        {
            var host = (value.StartsWith("*.", StringComparison.Ordinal) ? value[2..] : value).TrimEnd('.');
            return host.Length > 0 && host.IndexOfAny(['/', ':', '*', '?', ' ']) < 0 ? (t, host, null) : (t, value, "domain cu valoare care nu este un nume de gazdă");
        }
        return (t, value, null);
    }

    public const long MaxListBytes = 32L * 1024 * 1024;
    public const int MaxPathChars = 1024;

    public static IocMatcher LoadCsv(string path)
    {
        if (new FileInfo(path).Length > MaxListBytes) throw new InvalidDataException($"Lista de IOC depășește limita de {MaxListBytes / (1024 * 1024)} MB.");
        var text = File.ReadAllText(path);
        var rows = CsvReader.ReadRows(new StringReader(text)).ToList();
        if (rows.Count == 0) throw new InvalidDataException("Lista de IOC este goală.");
        var header = rows[0].Select(h => h.Trim().ToLowerInvariant()).ToList();
        int iType = header.IndexOf("type"), iValue = header.IndexOf("value");
        if (iType < 0 || iValue < 0) throw new InvalidDataException("Lista de IOC trebuie să aibă coloanele Type și Value.");
        int iContext = Math.Max(header.IndexOf("context"), header.IndexOf("description"));
        int iConf = header.IndexOf("confidence"), iSource = header.IndexOf("source");
        var list = new List<Ioc>();
        var refused = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var r in rows.Skip(1))
        {
            string Col(int i) => i >= 0 && i < r.Length ? r[i].Trim() : "";
            var type = Col(iType).ToLowerInvariant();
            if (type.Length == 0 || Col(iValue).Length == 0) continue;
            var conf = Col(iConf).ToUpperInvariant() switch { "HIGH" => Confidence.High, "LOW" => Confidence.Low, _ => Confidence.Medium };
            var (canonical, value, why) = Canonical(type, Col(iValue));
            if (why is not null) { refused[why] = refused.GetValueOrDefault(why) + 1; continue; }
            if (canonical == "path" && value.Length > MaxPathChars) throw new InvalidDataException($"Lista de IOC are o cale de peste {MaxPathChars} de caractere.");
            list.Add(new Ioc(canonical, value, Col(iContext), conf, Col(iSource)));
        }
        var sha = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
        var matcher = new IocMatcher(list, new DetectionRule($"IOC:{Path.GetFileName(path)}", sha[..12], DetectionKind.Ioc, $"Listă IOC {Path.GetFileName(path)} ({list.Count} indicatori)", sha, Path.GetFileName(path)), refused);
        if (list.Count == 0 && refused.Count > 0) throw new InvalidDataException($"Niciun indicator din listă nu poate fi folosit: {matcher.RefusedText}.");
        return matcher;
    }

    /// <summary>Hash indicators against acquired evidence files (their SHA-256 recorded at acquisition).</summary>
    public IEnumerable<DetectionResult> MatchEvidence(IEnumerable<EvidenceItem> evidence)
    {
        var sha256 = Indicators.Where(i => i.Type == "sha256").ToLookup(i => i.Value.ToUpperInvariant());
        foreach (var e in evidence)
            foreach (var ioc in sha256[e.Sha256.ToUpperInvariant()])
                yield return Result(ioc, e.EvidenceId, "file", e.Sha256, $"SHA-256 al fișierului {e.OriginalName} = {ioc.Value}", null, DetectionKind.Hash);
    }

    public IEnumerable<DetectionResult> MatchEvents(IEnumerable<TimelineEvent> events)
    {
        var hashes = Indicators.Where(i => i.Type is "sha256" or "sha1" or "md5").ToLookup(i => i.Value.ToUpperInvariant());
        var ips = Indicators.Where(i => i.Type == "ip").ToLookup(i => i.Value);
        var domains = Indicators.Where(i => i.Type == "domain").ToList();
        var paths = Indicators.Where(i => i.Type == "path").Select(i => (Ioc: i, Pattern: PathPattern(i.Value))).ToList();
        var names = Indicators.Where(i => i.Type == "filename").ToLookup(i => i.Value.ToUpperInvariant());
        var tasks = Indicators.Where(i => i.Type == "task").ToLookup(i => i.Value.ToUpperInvariant());
        var regs = Indicators.Where(i => i.Type == "registry").ToList();
        var ja3 = Indicators.Where(i => i.Type == "ja3").ToLookup(i => i.Value.ToLowerInvariant());   // master plan 6.5: TLS client fingerprints

        foreach (var e in events)
        {
            var seen = new HashSet<Ioc>();
            IEnumerable<DetectionResult> Hit(Ioc ioc, string what)
            {
                if (seen.Add(ioc)) yield return Result(ioc, e.EvidenceId, e.Locator, e.SourceSha256, what, e.Time.Utc, DetectionKind.Ioc);
            }
            // Sysmon writes "Hashes" as "MD5=…,SHA256=…,IMPHASH=…"; an import hash is not a file hash
            var listed = e.Fields.GetValueOrDefault("Hashes", "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(p => p.Split('=', 2)).Where(p => p.Length == 2 && p[0] is "MD5" or "SHA1" or "SHA256").Select(p => p[1]);
            foreach (var h in new[] { e.Hash, e.Fields.GetValueOrDefault("SHA1", ""), e.Fields.GetValueOrDefault("SHA256", ""), e.Fields.GetValueOrDefault("Sha256", "") }.Concat(listed).Where(h => h.Length >= 32))
                foreach (var ioc in hashes[h.ToUpperInvariant()]) foreach (var r in Hit(ioc, $"hash {h}")) yield return r;
            foreach (var ip in new[] { e.RemoteIp, e.Fields.GetValueOrDefault("ServerIP", ""), e.Fields.GetValueOrDefault("IpAddress", ""), e.Fields.GetValueOrDefault("DestinationIp", "") }.Where(x => x.Length > 0))
                foreach (var ioc in ips[NormalIp(ip)]) foreach (var r in Hit(ioc, $"IP {ip}")) yield return r;
            foreach (var name in new[] { e.Dns, e.Fields.GetValueOrDefault("QueryName", "") }.Select(n => n.TrimEnd('.')).Where(n => n.Length > 0))
                foreach (var ioc in domains.Where(d => name.Equals(d.Value, StringComparison.OrdinalIgnoreCase) || name.EndsWith("." + d.Value, StringComparison.OrdinalIgnoreCase)))
                    foreach (var r in Hit(ioc, $"domeniu {name}")) yield return r;
            var candidatePaths = PathsOf(e).ToList();
            foreach (var (ioc, pattern) in paths)
                if (candidatePaths.FirstOrDefault(p => pattern.IsMatch(Correlation.Normalize(p))) is { } p)
                    foreach (var r in Hit(ioc, $"cale {p}")) yield return r;
            foreach (var p in candidatePaths)
                foreach (var ioc in names[Path.GetFileName(p).ToUpperInvariant()]) foreach (var r in Hit(ioc, $"fișier {p}")) yield return r;
            foreach (var t in new[] { e.Task, e.Fields.GetValueOrDefault("TaskName", "") }.Where(t => t.Length > 0))
                foreach (var ioc in tasks[t.ToUpperInvariant()]) foreach (var r in Hit(ioc, $"activitate planificată {t}")) yield return r;
            if (e.Fields.GetValueOrDefault("JA3Hash", "") is { Length: 32 } j)
                foreach (var ioc in ja3[j.ToLowerInvariant()]) foreach (var r in Hit(ioc, $"amprentă TLS JA3 {j} (bibliotecă TLS, nu un program anume)")) yield return r;
            foreach (var ioc in regs.Where(g => KeyOf(g.Value) is { Length: > 0 } k && e.Locator.Contains(k, StringComparison.OrdinalIgnoreCase)))
                foreach (var r in Hit(ioc, $"cheie {e.Locator}")) yield return r;
        }
    }

    private static IEnumerable<string> PathsOf(TimelineEvent e)
    {
        if (e.Path.Length > 0) yield return e.Path;
        foreach (var k in new[] { "ImagePath", "ServiceDll", "Command", "TargetFilename", "Image" })
            if (e.Fields.TryGetValue(k, out var v) && v.Length > 2) yield return v.Trim('"');
        if (e.Fields.TryGetValue("Path", out var dp) && dp.Length > 0) yield return Correlation.DefenderContainer(dp);
        if (e.Fields.TryGetValue("ReferencedFiles", out var refs))
            foreach (var r in refs.Split('|', StringSplitOptions.RemoveEmptyEntries)) yield return r;
    }

    /// <summary>"C:\x\" = folder prefix; * and ? wildcards; compared on the normalised path (no volume / drive letter).</summary>
    private static Regex PathPattern(string value)
    {
        var norm = Correlation.Normalize(value);
        var body = Regex.Escape(norm).Replace(@"\*", "[^\\\\]*").Replace(@"\?", "[^\\\\]");
        return new Regex("^" + body + (norm.EndsWith('\\') ? "" : "$"), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    }

    /// <summary>"HKLM\SOFTWARE\Microsoft\…" → "Microsoft\…" (the part found in a SOFTWARE-hive locator).</summary>
    private static string KeyOf(string value)
    {
        var v = value.Replace('/', '\\');
        foreach (var prefix in new[] { @"HKLM\SOFTWARE\", @"HKEY_LOCAL_MACHINE\SOFTWARE\", @"HKLM\SYSTEM\", @"HKCU\", @"HKEY_CURRENT_USER\" })
            if (v.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return v[prefix.Length..];
        return v;
    }

    private DetectionResult Result(Ioc ioc, string evidenceId, string locator, string evidenceSha, string what, DateTimeOffset? time, DetectionKind kind) =>
        new($"{RuleSet.RuleId}:{ioc.Type}:{ioc.Value}", RuleSet.Version, RuleSet.Sha256, kind, $"IOC {ioc.Type}: {ioc.Context}",
            evidenceId, locator, evidenceSha, what, Classification.Direct, ioc.Confidence,
            $"Indicatorul „{ioc.Value}” ({ioc.Type}) apare în probă. Context din listă: {ioc.Context}. Sursa indicatorului: {ioc.Source}. " +
            "Prezența indicatorului nu dovedește singură o activitate malițioasă.", time);

    public static bool IsIp(string s) => IPAddress.TryParse(s, out _);
}
