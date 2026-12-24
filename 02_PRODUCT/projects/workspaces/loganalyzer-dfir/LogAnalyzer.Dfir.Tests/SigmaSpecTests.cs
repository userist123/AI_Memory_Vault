using System.Diagnostics;
using System.Text.RegularExpressions;
using LogAnalyzer.Dfir.Detection;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Testing;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>The Sigma specification for string values, null and the other features the loader accepts.</summary>
public sealed class SigmaSpecTests
{
    private static TimelineEvent E(params (string K, string V)[] f) => new()
    {
        Time = Timestamp.Unknown(), Source = "EventLog:System", EventId = "1", Host = "LAB-PC", EvidenceId = "EV-1", Locator = "EventRecordID=7", Summary = "s",
        Fields = f.ToDictionary(x => x.K, x => x.V, StringComparer.OrdinalIgnoreCase),
    };

    private static string Rule(string detection, string extra = "") =>
        $"title: t\nlogsource: {{ product: windows, service: system }}\n{extra}detection:\n{detection}";

    private static bool Hits(string test, TimelineEvent e) =>
        SigmaLite.Load(("r.yml", Rule($"  sel:\n    {test}\n  condition: sel\n"))).Match([e]).Any();

    /// <summary>YAML single quotes keep backslashes as written, so the pattern below is exactly what Sigma sees.</summary>
    [Theory]
    [InlineData("", @"*\powershell.exe", @"C:\Windows\System32\powershell.exe", true)]
    [InlineData("", @"*\powershell.exe", @"C:\Windows\powershell.exe.bak", false)]
    [InlineData("", @"*\PowerShell.EXE", @"c:\x\powershell.exe", true)]
    [InlineData("", "a*c", "ac", true)]
    [InlineData("", "a?c", "abc", true)]
    [InlineData("", "a?c", "ac", false)]
    [InlineData("", "a?c", "abbc", false)]
    [InlineData("", @"a\*c", "a*c", true)]
    [InlineData("", @"a\*c", "abc", false)]
    [InlineData("", @"a\?c", "a?c", true)]
    [InlineData("", @"a\?c", "abc", false)]
    [InlineData("", @"a\\c", @"a\c", true)]
    [InlineData("", @"a\\*", @"a\bcd", true)]
    [InlineData("", @"a\\*", "a*", false)]
    [InlineData("", @"a\c", @"a\c", true)]
    [InlineData("", @"C:\Temp\", @"C:\Temp\", true)]
    [InlineData("|contains", "enc*cmd", "x -ENCODED cmd y", true)]
    [InlineData("|contains", "enc*cmd", "cmd enc", false)]
    [InlineData("|contains", @"\Temp\", @"C:\Temp\a", true)]
    [InlineData("|startswith", "C:?Users", @"c:\users\user", true)]
    [InlineData("|startswith", "Users*", @"C:\Users", false)]
    [InlineData("|endswith", @"\cmd?exe", @"C:\x\cmd.exe", true)]
    [InlineData("|endswith", @"*.exe", "a.exe.txt", false)]
    [InlineData("|endswith", @"\*", @"a*", true)]          // \* is a literal asterisk
    [InlineData("|re", @"a\*c", "a*c", true)]              // not for regular expressions: they keep their own syntax
    [InlineData("|re", "a*c", "xxc", true)]
    public void Wildcards_and_escapes_follow_the_specification(string modifier, string pattern, string value, bool expected) =>
        Assert.Equal(expected, Hits($"F{modifier}: '{pattern}'", E(("F", value))));

    [Fact]
    public void All_applies_to_wildcard_values()
    {
        var e = E(("CommandLine", "powershell -nop -enc AAAA"));
        Assert.True(Hits("CommandLine|contains|all: ['-n?p', '-e*AA']", e));
        Assert.False(Hits("CommandLine|contains|all: ['-n?p', '-z*']", e));
    }

    [Fact]
    public void The_glob_matcher_agrees_with_a_naive_reference()
    {
        var random = new Random(20261222);
        const string alphabet = "aAb\\*?.";
        string Text(int max) => new(Enumerable.Range(0, random.Next(max)).Select(_ => alphabet[random.Next(alphabet.Length)]).ToArray());
        for (int n = 0; n < 40_000; n++)
        {
            string pattern = Text(8), value = Text(10);
            var regex = "";
            for (int i = 0; i < pattern.Length; i++)
            {
                char c = pattern[i];
                if (c == '\\' && i + 1 < pattern.Length && pattern[i + 1] is '*' or '?' or '\\') regex += Regex.Escape(pattern[++i].ToString());
                else regex += c == '*' ? ".*" : c == '?' ? "." : Regex.Escape(c.ToString());
            }
            foreach (var (modifier, reference) in new[] { ("", $"^(?:{regex})\\z"), ("|contains", regex), ("|startswith", $"^(?:{regex})"), ("|endswith", $"(?:{regex})\\z") })
            {
                var expected = Regex.IsMatch(value, reference, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline);
                Assert.True(expected == Hits($"F{modifier}: '{pattern}'", E(("F", value))), $"{modifier} „{pattern}” pe „{value}”");
            }
        }
    }

    [Fact]
    public void Many_stars_against_a_long_value_do_not_blow_up()
    {
        var value = new string('a', 16 * 1024 * 1024);
        var pattern = string.Concat(Enumerable.Repeat("a*", 1000)) + "b";
        var clock = WorkClock.StartNew();
        Assert.False(Hits($"F: '{pattern}'", E(("F", value))));
        Assert.True(Hits($"F|contains: '{pattern[..^1]}'", E(("F", value))));
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), clock.Elapsed.ToString());
        Assert.Throws<FormatException>(() => SigmaLite.Load(("r.yml", Rule($"  sel:\n    F: '{new string('a', 3000)}*'\n  condition: sel\n"))));
    }

    [Theory]
    [InlineData("F: null", null, true)]
    [InlineData("F: ~", "", true)]
    [InlineData("F:", null, true)]
    [InlineData("F: null", "null", false)]
    [InlineData("F: 'null'", "null", true)]
    [InlineData("F: 'null'", null, false)]
    [InlineData("F: ''", "", true)]
    [InlineData("F: ''", null, false)]
    [InlineData("F: ''", "x", false)]
    [InlineData("F: [null, 'x']", null, true)]
    [InlineData("F: [null, 'x']", "x", true)]
    [InlineData("F: [null, 'x']", "y", false)]
    [InlineData("F: '*'", "", true)]
    [InlineData("F: '*'", null, false)]
    public void Null_means_absent_or_empty_and_quoted_text_stays_text(string test, string? value, bool expected) =>
        Assert.Equal(expected, Hits(test, value is null ? E() : E(("F", value))));

    [Theory]
    [InlineData("F|contains: null")]
    [InlineData("F|re:")]
    [InlineData("F|all: [null, x]")]
    [InlineData("'|all': [x, y]")]
    public void Values_without_a_meaning_are_refused(string test) =>
        Assert.Throws<FormatException>(() => Hits(test, E()));

    [Theory]
    [InlineData("  keywords:\n    - mimikatz\n  condition: keywords\n")]
    [InlineData("  keywords: mimikatz\n  condition: keywords\n")]
    public void Keyword_selections_are_refused(string detection)
    {
        var ex = Assert.Throws<FormatException>(() => SigmaLite.Load(("k.yml", Rule(detection))));
        Assert.Contains("cuvinte-cheie", ex.Message);
    }

    [Theory]
    [InlineData("all of them", true)]                    // _helper is not part of "them"
    [InlineData("1 of sel*", true)]
    [InlineData("sel or other and not sel", true)]       // not, then and, then or
    [InlineData("(sel or other) and not sel", false)]
    [InlineData("_helper", false)]
    public void Conditions_follow_the_specification(string condition, bool expected) => Assert.Equal(expected,
        SigmaLite.Load(("r.yml", Rule($"  sel: {{ EventID: 1 }}\n  other: {{ EventID: 1 }}\n  _helper: {{ EventID: 2 }}\n  condition: {condition}\n"))).Match([E()]).Any());

    [Theory]
    [InlineData("eventid: 1")]
    [InlineData("Channel: System")]
    [InlineData("Computer: LAB-PC")]
    [InlineData("EventRecordID: 7")]
    public void Header_fields_can_match(string test) => Assert.True(Hits(test, E()));

    [Fact]
    public void A_header_field_the_application_does_not_keep_is_noted()
    {
        var s = SigmaLite.Load(("r.yml", Rule("  sel: { Keywords: '0x8010000000000000' }\n  condition: sel\n")));
        Assert.Contains("câmpul Keywords nu există în evenimentele citite de aplicație", Assert.Single(s.Notes));
        Assert.Equal(["Keywords"], Assert.Single(s.Rules).Fields);
    }

    [Theory]
    [InlineData("tags:\n", 0)]
    [InlineData("tags: ''\n", 0)]
    [InlineData("tags: attack.t1059\n", 1)]
    [InlineData("tags: [attack.t1059, attack.execution]\n", 2)]
    [InlineData("falsepositives:\nreferences: http://example.invalid\n", 0)]
    public void Empty_or_single_text_tags_load(string extra, int count) =>
        Assert.Equal(count, Assert.Single(SigmaLite.Load(("r.yml", Rule("  sel: { EventID: 1 }\n  condition: sel\n", extra))).Rules).Tags.Count);

    [Fact]
    public void An_unsupported_status_is_refused() =>
        Assert.Throws<FormatException>(() => SigmaLite.Load(("r.yml", Rule("  sel: { EventID: 1 }\n  condition: sel\n", "status: unsupported\n"))));
}

/// <summary>YARA rule text: comments are removed in one pass that knows literals, and hostile text is refused quickly.</summary>
public sealed class YaraTextTests
{
    [Theory]
    [InlineData("\"a/*b*/c\"", "a/*b*/c")]
    [InlineData("\"http://x\"", "http://x")]
    [InlineData("/a\\/*b/", "a///b")]
    [InlineData("\"abc\" // text /* not a block", "abc")]
    [InlineData("/* c */ \"abc\" /* \" */", "abc")]
    [InlineData("{ 61 /* 7A */ 62 // 7A\n 63 }", "abc")]
    public void Comments_are_not_cut_out_of_literals(string definition, string data)
    {
        var rules = YaraLite.Parse($"rule r {{ // one /*\n strings: $a = {definition}\n condition: $a // trailing\n }}");
        Assert.Single(rules.Scan(System.Text.Encoding.ASCII.GetBytes(data)));
    }

    [Theory]
    [InlineData("/*", "")]
    [InlineData("rule a : ", " ")]
    [InlineData("rule a { meta: ", "w")]
    [InlineData("rule a { strings: $a = ", "\n ")]
    [InlineData("", "rule ")]
    [InlineData("", "// x\n\n")]
    [InlineData("", "= / ")]
    public void Hostile_text_is_refused_quickly(string start, string filler)
    {
        var text = start + string.Concat(Enumerable.Repeat(filler, (YaraLite.MaxTextChars - 64) / Math.Max(1, filler.Length)));
        if (filler.Length == 0) text = string.Concat(Enumerable.Repeat(start, 500_000));
        if (start.Contains('{')) text += "x condition: zz }";
        var clock = WorkClock.StartNew();
        Assert.Throws<FormatException>(() => YaraLite.Parse(text));
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(3), clock.Elapsed.ToString());
    }
}

/// <summary>The shipped rules keep their meaning, and the rule lab names the fields no event has.</summary>
public sealed class ShippedRuleTests
{
    private static TimelineEvent E(string channel, string id, params (string K, string V)[] f) => new()
    {
        Time = Timestamp.Unknown(), Source = "EventLog:" + channel, EventId = id, EvidenceId = "EV-1", Locator = "EventRecordID=" + id, Summary = "s",
        Fields = f.ToDictionary(x => x.K, x => x.V, StringComparer.OrdinalIgnoreCase),
    };

    [Fact]
    public void The_shipped_rules_load_and_match_as_before()
    {
        var engine = DetectionEngine.Load(Path.Combine(AppContext.BaseDirectory, "Rules"));
        Assert.Empty(engine.LoadErrors);
        TimelineEvent[] events =
        [
            E("Microsoft-Windows-Windows Defender/Operational", "1116"), E("Microsoft-Windows-Windows Defender/Operational", "1000"),
            E("System", "7045", ("ImagePath", @"C:\Users\user\AppData\Local\Temp\x.sys")), E("System", "7045", ("ImagePath", @"C:\Windows\x.sys")),
        ];
        var sigma = engine.Run(events, [], _ => []).Where(r => r.Kind == DetectionKind.Sigma).Select(r => r.Locator + " " + r.RuleId[6..14]).Order().ToList();
        Assert.Equal(["EventRecordID=1116 8c3e2b4a", "EventRecordID=7045 9e7b1c3d"], sigma);
        Assert.Contains(engine.Rules, r => r.RuleId == "YARA:MSBuild_PropertyFunction_EntityObfuscation");
    }

    [Theory]
    [InlineData("User: x", true)]
    [InlineData("Image|endswith: x", true)]
    [InlineData("User: null", false)]
    [InlineData("Channel: System", false)]
    public void The_rule_lab_names_the_fields_no_event_has(string test, bool noted)
    {
        var run = RuleLab.Test(RuleLabKind.Sigma, "r", $"title: t\nlogsource: {{ product: windows, service: system }}\ndetection:\n  sel:\n    {test}\n  condition: sel\n",
            [E("System", "1")], [], _ => []);
        Assert.True(run.Valid, run.Summary);
        Assert.Equal(noted, run.Notes.Any(n => n.Contains("niciun eveniment al cazului nu are câmpurile")));
    }
}
