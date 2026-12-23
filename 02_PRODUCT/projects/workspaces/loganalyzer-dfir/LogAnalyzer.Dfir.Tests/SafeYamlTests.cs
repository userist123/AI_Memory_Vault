using System.Diagnostics;
using System.Text;
using LogAnalyzer.Dfir.Compliance;
using LogAnalyzer.Dfir.Detection;
using LogAnalyzer.Dfir.IO;
using LogAnalyzer.Dfir.Policy;
using LogAnalyzer.Testing;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>Untrusted YAML: every hostile shape is a fast, clear <see cref="FormatException"/> from every loader.</summary>
public sealed class SafeYamlTests
{
    private const string Rule = "title: t\nlogsource:\n  product: windows\n  service: system\ndetection:\n  sel:\n    EventID: '1'\n  condition: sel\n";

    private static string Bomb()
    {
        var s = new StringBuilder("a0: &a0 [x, x, x, x, x, x, x, x, x, x]\n");
        for (int i = 1; i < 10; i++) s.Append($"a{i}: &a{i} [").Append(string.Join(", ", Enumerable.Repeat($"*a{i - 1}", 10))).Append("]\n");
        return s.ToString();
    }

    public static TheoryData<string, string> Hostile => new()
    {
        { "bomb", Bomb() },
        { "flow sequences", "a: " + new string('[', 10_000) },
        { "flow mappings", string.Concat(Enumerable.Repeat("{a: ", 10_000)) },
        { "block mappings", string.Concat(Enumerable.Range(0, 2_000).Select(i => new string(' ', i) + "a:\n")) },
        { "alias", "a: &x 1\nb: *x\n" },
        { "anchor", "a: &x 1\n" },
        { "tag", "a: !!python/object 1\n" },
        { "custom tag", "a: !foo [1]\n" },
        { "tag directive", "%TAG !e! tag:example.com,2000:\n---\na: 1\n" },
        { "merge key", "a:\n  <<: {b: 1}\n" },
        { "duplicate key", "a: 1\na: 2\n" },
        { "several documents", "a: 1\n---\nb: 2\n" },
        { "complex key", "? [a, b]\n: 1\n" },
        { "nul", "a: \"x\0y\"\n" },
        { "tab indent", "a:\n\tb: 1\n" },
        { "broken", "a: [1, 2\n" },
        { "huge scalar", "a: " + new string('x', 200_000) },
        { "huge input", "a: " + new string('x', 50 * 1024 * 1024) },
        { "too many nodes", "a: [" + string.Join(",", Enumerable.Repeat("1", 60_000)) + "]" },
    };

    [Theory]
    [MemberData(nameof(Hostile), DisableDiscoveryEnumeration = true)]
    public void A_hostile_text_is_refused_fast_with_a_FormatException(string what, string yaml)
    {
        var clock = WorkClock.StartNew();
        var ex = Assert.Throws<FormatException>(() => SafeYaml.Load(yaml, SafeYamlLimits.Rule, "regula.yml"));
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(1), $"{what}: {clock.Elapsed}");
        Assert.StartsWith("regula.yml", ex.Message);
    }

    [Theory]
    [InlineData("a: &x [1]\nb: *x\n")]
    [InlineData("a: 1\na: 2\n")]
    [InlineData("title: [a]\n")]
    [InlineData("a: [1, 2\n")]
    [InlineData("? [a]\n: 1\n")]
    public void Every_loader_lets_only_FormatException_out(string yaml)
    {
        Assert.Throws<FormatException>(() => SigmaLite.Load(("r.yml", yaml)));
        Assert.Throws<FormatException>(() => SigmaCorrelation.Parse("r.yml", yaml, [], []));
        Assert.Throws<FormatException>(() => PolicyLoader.Parse(yaml));
        var policy = new PolicyDocument("p", "1", "t", "a", "", "", "", [], [], "00", "lapolicy", "");
        Assert.Throws<FormatException>(() => BenchmarkLoader.Parse(yaml, policy));
    }

    [Theory]
    [InlineData("title: [a, b]", "title: t")]
    [InlineData("  service: [system]", "  service: system")]
    [InlineData("  product: windows\n  category: [x]", "  product: windows")]
    [InlineData("    EventID: [[1]]", "    EventID: '1'")]
    [InlineData("    EventID|all: []", "    EventID: '1'")]
    [InlineData("    EventID|contains|endswith: '1'", "    EventID: '1'")]
    [InlineData("  sel: {}", "  sel:\n    EventID: '1'")]
    public void A_rule_with_the_wrong_shape_is_refused(string bad, string good)
    {
        Assert.Contains(good, Rule);
        Assert.Throws<FormatException>(() => SigmaLite.Load(("r.yml", Rule.Replace(good, bad))));
    }

    [Theory]
    [InlineData("tags: {a: b}")]   // one text is one tag (SigmaSpecTests); a map is still refused
    [InlineData("tags: [[x]]")]
    [InlineData("description: {a: b}")]
    public void A_wrong_optional_value_is_refused(string line) => Assert.Throws<FormatException>(() => SigmaLite.Load(("r.yml", Rule + line + "\n")));

    [Theory]
    [InlineData("{ min: abc }")]
    [InlineData("{ min: 99999999999999999999 }")]
    [InlineData("{ min: 5, max: 1 }")]
    [InlineData("{ equals: 1, min: 2 }")]
    [InlineData("{ in: [[1]] }")]
    public void A_policy_bound_that_is_not_usable_is_refused_at_load(string desired) =>
        Assert.Throws<FormatException>(() => PolicyLoader.Parse($"policy: {{ id: p }}\ncontrols:\n  - id: c\n    detection: {{ type: service, name: s }}\n    desired_state: {desired}\n"));

    [Fact]
    public void A_large_imported_policy_still_loads()
    {
        var y = new StringBuilder("policy: { id: p, version: '1' }\ncontrols:\n");
        for (int i = 0; i < 5_000; i++)
            y.Append($"  - id: c{i}\n    title: 'HKLM\\SOFTWARE\\Policies\\Vendor\\Value{i}'\n    scope: machine\n    detection: {{ type: registry, hive: HKLM, key: 'SOFTWARE\\Policies\\Vendor', value: 'V{i}', value_type: dword }}\n    desired_state: {{ equals: '1' }}\n    remediation: set\n    verification: reread\n    references: ['Machine/registry.pol']\n");
        Assert.Equal(5_000, PolicyLoader.Parse(y.ToString()).Controls.Count);
    }

    [Fact]
    public void A_file_is_decoded_strictly_and_a_byte_order_mark_is_accepted()
    {
        using var dir = new TempDir();
        string File_(string n, byte[] b) { var p = Path.Combine(dir.Path, n); File.WriteAllBytes(p, b); return p; }
        foreach (var enc in new Encoding[] { new UTF8Encoding(true), Encoding.Unicode, Encoding.BigEndianUnicode })
            Assert.Equal("a: ș", SafeYaml.ReadFile(File_($"ok{enc.CodePage}.yml", [.. enc.GetPreamble(), .. enc.GetBytes("a: ș")]), SafeYamlLimits.Rule));
        Assert.Throws<FormatException>(() => SafeYaml.ReadFile(File_("bad.yml", [0x61, 0x3A, 0x20, 0xC3, 0x28]), SafeYamlLimits.Rule));
        Assert.Throws<FormatException>(() => SafeYaml.ReadFile(File_("big.yml", new byte[3 * 1024 * 1024]), SafeYamlLimits.Rule));
        Assert.Throws<FormatException>(() => SafeYaml.Load(SafeYaml.ReadFile(File_("nobom16.yml", Encoding.Unicode.GetBytes("a: 1")), SafeYamlLimits.Rule), SafeYamlLimits.Rule, "x"));
        Assert.Null(SafeYaml.Load("", SafeYamlLimits.Rule, "gol"));
        Assert.NotNull(SafeYaml.Load("\uFEFF" + Rule, SafeYamlLimits.Rule, "bom"));
    }

    [Fact]
    public void YAML_is_parsed_only_by_SafeYaml()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "LogAnalyzer.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        var offenders = Directory.EnumerateFiles(root!.FullName, "*.cs", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(root.FullName, f).Replace('\\', '/'))
            .Where(f => !f.Contains("/obj/") && !f.Contains("/bin/") && !f.Split('/')[0].EndsWith("Tests", StringComparison.Ordinal) && !f.EndsWith("/IO/SafeYaml.cs", StringComparison.Ordinal))
            .Where(f => System.Text.RegularExpressions.Regex.IsMatch(File.ReadAllText(Path.Combine(root.FullName, f)), @"\bYamlStream\b|Deserializer(Builder)?\b\s*[(<]|new\s+Parser\s*\("))
            .ToList();
        Assert.Empty(offenders);
    }

    private sealed class TempDir : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("safeyaml-").FullName;
        public void Dispose() => Directory.Delete(Path, true);
    }
}
