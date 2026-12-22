using System.Text;
using LogAnalyzer.Dfir.Detection;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>What YaraLite accepts behaves as in YARA; everything else is refused by name, never silently different.</summary>
public sealed class YaraSubsetTests
{
    private static bool Hits(string rules, byte[] data) => YaraLite.Parse(rules).Scan(data).Count > 0;
    private static string One(string definition, string condition = "$a") => $"rule r {{ strings: $a = {definition} condition: {condition} }}";
    private static byte[] A(string s) => Encoding.ASCII.GetBytes(s);

    [Theory]
    [InlineData("/evil/ wide", "wide")]
    [InlineData("/evil/ fullword", "fullword")]
    [InlineData("/evil/ xor", "xor")]
    [InlineData("/evil/x", "x")]
    [InlineData("\"evil\" private", "private")]
    [InlineData("{ 4D 5A } nocase", "nocase")]
    [InlineData("\"a\\qb\"", "\\q")]
    [InlineData("\"parolă\" wide", "wide")]
    [InlineData("/parolă/", "ă")]
    public void What_is_not_supported_is_refused_with_its_name(string definition, string word)
    {
        var ex = Assert.Throws<FormatException>(() => YaraLite.Parse(One(definition)));
        Assert.Contains(word, ex.Message);
    }

    [Fact]
    public void The_words_ascii_and_wide_do_not_switch_on_nocase_for_a_regex()
    {
        Assert.False(Hits(One("/evil/ ascii"), A("EVIL")));
        Assert.True(Hits(One("/evil/ ascii"), A("evil")));
        Assert.True(Hits(One("/evil/ nocase"), A("EVIL")));
        Assert.True(Hits(One("/evil/i"), A("EVIL")));
        Assert.False(Hits(One("/a.b/"), A("a\nb")));
        Assert.True(Hits(One("/a.b/s"), A("a\nb")));
    }

    [Fact]
    public void Hex_escapes_are_single_bytes_and_text_follows_yara_for_wide_fullword_and_case()
    {
        Assert.True(Hits(One("\"\\xE9\\xFF\""), [0x00, 0xE9, 0xFF]));
        Assert.True(Hits(One("\"C:\\\\Temp\\\\\""), A(@"C:\Temp\x")));
        Assert.True(Hits(One("\"evil\" fullword"), A("_evil_")));                       // YARA: only letters and digits join a word
        Assert.False(Hits(One("\"evil\" wide fullword"), Encoding.Unicode.GetBytes("xevil")));
        Assert.True(Hits(One("\"evil\" wide fullword"), Encoding.Unicode.GetBytes(" evil ")));
        Assert.True(Hits(One("\"evil\" wide nocase"), Encoding.Unicode.GetBytes("EViL")));
        Assert.False(Hits(One("\"\\xE9\" nocase"), [0xC9]));                            // ASCII case only
    }

    [Fact]
    public void Anonymous_strings_count_separately_and_duplicate_names_are_refused()
    {
        const string r = "rule r { strings: $ = \"aa\" $ = \"bb\" condition: all of them }";
        Assert.False(Hits(r, A("aa")));
        Assert.True(Hits(r, A("aa bb")));
        Assert.True(Hits(r.Replace("all of them", "2 of ($*)"), A("aa bb")));
        Assert.Contains("$a", Assert.Throws<FormatException>(() => YaraLite.Parse("rule r { strings: $a = \"x\" $a = \"y\" condition: $a }")).Message);
    }

    [Theory]
    [InlineData("rule a { condition: true }\nrule b-2 { condition: true }", "rule b-2")]
    [InlineData("rule a { condition: true }\nrule b { condition: true } junk", "junk")]
    [InlineData("private rule a { condition: true }", "private")]
    [InlineData("global rule a { condition: true }", "global")]
    [InlineData("import \"pe\"\nrule a { condition: true }", "import")]
    [InlineData("rule a { junk condition: true }", "junk")]
    [InlineData("rule a { condition: true }\nrule a { condition: false }", "două ori")]
    public void Nothing_between_or_around_rules_is_silently_skipped(string text, string word) =>
        Assert.Contains(word, Assert.Throws<FormatException>(() => YaraLite.Parse(text)).Message);

    [Fact]
    public void Comments_between_rules_and_braces_inside_a_regex_are_fine() =>
        Assert.Equal(2, YaraLite.Parse("/* a */\nrule a : t1\n t2 { strings: $r = /x\\{/ condition: $r }\n// b\nrule b { condition: true }\n").Rules.Count);
}
