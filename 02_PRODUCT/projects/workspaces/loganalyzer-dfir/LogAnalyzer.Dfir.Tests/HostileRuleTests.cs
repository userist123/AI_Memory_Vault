using System.Diagnostics;
using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.Detection;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Windows.Acquisition;
using LogAnalyzer.Dfir.Windows.Investigation;
using LogAnalyzer.Testing;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>Hostile conditions, patterns, numbers and rule folders.</summary>
public sealed class HostileRuleTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("hostile-").FullName;
    public void Dispose()
    {
        foreach (var f in Directory.EnumerateFiles(_dir, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);   // the files of a case are read-only
        Directory.Delete(_dir, true);
    }

    private static string Sigma(string condition, string field = "EventID: '1'") =>
        $"title: t\nname: base\nlogsource:\n  product: windows\n  service: system\ndetection:\n  sel:\n    {field}\n  condition: '{condition}'\n";

    private static string Yara(string condition, string s = "\"abc\"") => $"rule r {{ strings: $a = {s} condition: {condition} }}";

    private static string Repeat(string s, int n) => string.Concat(Enumerable.Repeat(s, n));

    [Theory]
    [InlineData("not ", "")]
    [InlineData("(", ")")]
    public void A_deep_condition_is_refused_at_load_in_Sigma_and_YARA(string open, string close)
    {
        foreach (var n in new[] { 33, 100_000 })
        {
            var clock = WorkClock.StartNew();
            Assert.Throws<FormatException>(() => SigmaLite.Load(("r.yml", Sigma(Repeat(open, n) + "sel" + Repeat(close, n)))));
            Assert.Throws<FormatException>(() => YaraLite.Parse(Yara(Repeat(open, n) + "$a" + Repeat(close, n))));
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(1), clock.Elapsed.ToString());
        }
        Assert.Single(SigmaLite.Load(("r.yml", Sigma(Repeat(open, 8) + "sel" + Repeat(close, 8)))).Rules);
    }

    [Theory]
    [InlineData("1 of them and x")]
    [InlineData("all of x*")]
    [InlineData("other")]
    [InlineData("sel | count() > 5")]
    [InlineData("sel & sel")]
    public void A_condition_that_cannot_be_read_whole_is_refused(string condition) =>
        Assert.Throws<FormatException>(() => SigmaLite.Load(("r.yml", Sigma(condition))));

    [Theory]
    [InlineData("0 of them")]
    [InlineData("99999999999 of them")]
    [InlineData("filesize > 99999999999999999999")]
    [InlineData("filesize > 9999999999999999MB")]
    [InlineData("$a & $a")]
    public void A_YARA_number_or_character_that_cannot_be_used_is_refused(string condition) =>
        Assert.Throws<FormatException>(() => YaraLite.Parse(Yara(condition)));

    [Fact]
    public void Long_patterns_and_texts_are_refused()
    {
        Assert.Throws<FormatException>(() => SigmaLite.Load(("r.yml", Sigma("sel", $"CommandLine|re: '{new string('a', 3000)}'"))));
        Assert.Throws<FormatException>(() => YaraLite.Parse(Yara("$a", "/" + new string('a', 3000) + "/")));
        Assert.Throws<FormatException>(() => YaraLite.Parse(Yara("$a", "\"" + new string('a', 9000) + "\"")));
        Assert.Throws<FormatException>(() => YaraLite.Parse(Repeat("/*", 600_000)));
        Assert.Throws<FormatException>(() => YaraLite.Parse(Yara("$a", "\"\\q\"")));   // an invalid escape was a RegexParseException
    }

    [Fact]
    public void YARA_counts_many_hits_and_keeps_the_first_offset()
    {
        var m = Assert.Single(YaraLite.Parse(Yara("#a == 100000", "\"z\"")).Scan([(byte)'-', .. Enumerable.Repeat((byte)'z', 100_000)]));
        Assert.Equal(1, m.FirstOffsets["$a"]);
    }

    [Theory]
    [InlineData("999999999d", "gte: 2")]
    [InlineData("0s", "gte: 2")]
    [InlineData("-5m", "gte: 2")]
    [InlineData("367d", "gte: 2")]
    [InlineData("\u0663s", "gte: 2")]
    [InlineData("5m", "gte: 0")]
    [InlineData("5m", "gte: -1")]
    [InlineData("5m", "gte: 10001")]
    [InlineData("5m", "gt: 10000")]
    [InlineData("5m", "eq: 99999999999999999999")]
    public void A_correlation_number_that_cannot_work_is_refused(string timespan, string condition)
    {
        var bases = SigmaLite.Load(("r.yml", Sigma("sel"))).Rules;
        var yaml = $"title: c\ncorrelation:\n  type: event_count\n  rules: [base]\n  timespan: {timespan}\n  condition: {{ {condition} }}\n";
        Assert.Throws<FormatException>(() => SigmaCorrelation.Parse("c.yml", yaml, bases, []));
    }

    [Fact]
    public void A_wildcard_path_indicator_cannot_stall_the_matching()
    {
        var csv = Path.Combine(_dir, "p.csv");
        File.WriteAllText(csv, "type,value\npath," + Repeat("*a", 40) + "*b\n");
        var ioc = IocMatcher.LoadCsv(csv);
        var e = new TimelineEvent { Path = "C:\\" + new string('a', 20_000), EvidenceId = "E1", Source = "x", Summary = "", Time = default! };
        var clock = WorkClock.StartNew();
        Assert.Empty(ioc.MatchEvents([e]).ToList());
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(3), clock.Elapsed.ToString());
        File.WriteAllText(csv, "type,value\npath," + new string('a', 2000) + "\n");
        Assert.Throws<InvalidDataException>(() => IocMatcher.LoadCsv(csv));
    }

    private string RuleFolder(string root)
    {
        var sigma = Directory.CreateDirectory(Path.Combine(root, "sigma")).FullName;
        File.WriteAllText(Path.Combine(sigma, "good.yml"), Sigma("sel"));
        File.WriteAllText(Path.Combine(sigma, "bomb.yml"), "a: &a [x]\nb: [*a]\n");
        File.WriteAllText(Path.Combine(sigma, "deep.yaml"), Sigma(Repeat("not ", 100) + "sel"));
        File.WriteAllBytes(Path.Combine(sigma, "bytes.yml"), [0x74, 0x3A, 0x20, 0xC3, 0x28]);
        return root;
    }

    [Fact]
    public void A_bad_rule_is_listed_as_refused_and_the_others_still_load()
    {
        var engine = DetectionEngine.Load(RuleFolder(_dir));
        Assert.Single(engine.Rules);
        Assert.Equal(["Regulă bomb.yml", "Regulă bytes.yml", "Regulă deep.yaml"], engine.LoadErrors.Select(g => g.Artifact).Order(StringComparer.Ordinal));
        Assert.All(engine.LoadErrors, g =>
        {
            Assert.Equal(EvidenceStatus.Failed, g.Status);
            Assert.StartsWith("regulă refuzată: ", g.Reason);
            Assert.DoesNotContain("Exception", g.Reason);
        });
    }

    [Fact]
    public void A_refused_case_rule_is_in_the_result_and_in_findings_json()
    {
        var sample = Path.Combine(_dir, "note.txt");
        File.WriteAllText(sample, "x");
        var ws = InvestigationPipeline.NewCase(Path.Combine(_dir, "cases"), "hostile", TestScopes.Valid());
        InvestigationPipeline.Import(ws, [sample]);
        RuleFolder(Path.Combine(ws.Root, "Rules"));
        var r = new InvestigationPipeline().Run(ws, CollectionProfile.Quick, collect: false);
        Assert.Contains(r.Gaps, g => g.Artifact == "Regulă bomb.yml");
        Assert.Contains("bomb.yml", File.ReadAllText(r.FindingsJson));
    }
}

/// <summary>The stricter loader must not cost a shipped rule.</summary>
public sealed class ShippedRulesTests
{
    [Fact]
    public void Every_shipped_rule_loads()
    {
        var engine = DetectionEngine.Load(Path.Combine(AppContext.BaseDirectory, "Rules"));
        Assert.Empty(engine.LoadErrors);
        Assert.Equal(100, engine.Rules.Count);   // 95 Sigma documents and 5 YARA rules
        var ids = engine.Rules.Select(r => r.RuleId).ToList();
        foreach (var id in new[] { "SIGMA:8c3e2b4a-7d41-4f0e-9a6d-1d2b7f0e1116", "SIGMA:9e7b1c3d-4a2f-4d8e-b5c6-2e9f0a1d7045", "YARA:MSBuild_PropertyFunction_EntityObfuscation" })
            Assert.Contains(id, ids);
    }
}
