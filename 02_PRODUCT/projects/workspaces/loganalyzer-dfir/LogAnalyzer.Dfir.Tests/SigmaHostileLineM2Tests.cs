using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Xunit;
using YamlDotNet.RepresentationModel;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>Every expression of the shipped Sigma rules ends on command lines of 32,000 characters written to make it backtrack.</summary>
public sealed class SigmaHostileLineM2Tests
{
    private const int Length = 32000;

    private static IEnumerable<(string Rule, string Pattern)> Patterns()
    {
        foreach (var file in Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "Rules", "sigma"), "*.yml"))
        {
            var yaml = new YamlStream();
            yaml.Load(new StringReader(File.ReadAllText(file)));
            var queue = new Queue<YamlNode>(yaml.Documents.Select(d => d.RootNode));
            while (queue.TryDequeue(out var node))
                if (node is YamlSequenceNode list) foreach (var x in list) queue.Enqueue(x);
                else if (node is YamlMappingNode map)
                    foreach (var (key, value) in map.Children)
                    {
                        if (key is not YamlScalarNode { Value: { } name } || !name.EndsWith("|re") && !name.Contains("|re|")) { queue.Enqueue(value); continue; }
                        foreach (var x in value is YamlSequenceNode many ? many.Cast<YamlNode>() : [value])
                            yield return (Path.GetFileName(file), ((YamlScalarNode)x).Value!);
                    }
        }
    }

    private static string Repeated(string unit)
    {
        var text = new StringBuilder();
        while (text.Length < Length) text.Append(unit);
        return text.ToString();
    }

    [Fact]
    public void Every_expression_is_fast_on_hostile_lines()
    {
        string[] units = [" ", "a", "a ", "\"", "\"a", ".", "-", "- ", "/", "\\", "%", "=", "'", "C:\\a\\Temp\\", "C:\\a\\Temp\\ ", "\\Downloads\\", "%TEMP%", "http://", " -e ", " /c ", "x.vb "];
        var patterns = Patterns().ToList();
        Assert.NotEmpty(patterns);
        var slow = new List<string>();
        foreach (var (rule, pattern) in patterns)
        {
            var regex = new Regex(pattern, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
            var words = Regex.Matches(pattern.Replace("(?i)", ""), @"[A-Za-z]{3,}").Select(m => m.Value).Distinct().SelectMany(w => new[] { w + " ", " -" + w });
            foreach (var unit in units.Concat(words))
                foreach (var line in new[] { Repeated(unit), "C:\\ " + Repeated(unit) + "x.vb", "cmd " + Repeated(unit) })
                {
                    try { regex.IsMatch(line); }
                    catch (RegexMatchTimeoutException) { slow.Add($"{rule}: „{unit}”"); goto next; }
                }
            next:;
        }
        Assert.True(slow.Count == 0, string.Join("\n", slow));
    }
}
