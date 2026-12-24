using System.Text.RegularExpressions;
using LogAnalyzer.Dfir.Analysis;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>The coverage line of the MITRE page is a promise to the buyer: the techniques it counts are read back from the sources of the rules.</summary>
public sealed class InvestigationTechniquesTests
{
    [Fact]
    public void The_list_is_exactly_what_the_rules_of_the_investigation_can_mark()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root.FullName, "LogAnalyzer.slnx"))) root = root.Parent ?? throw new DirectoryNotFoundException("LogAnalyzer.slnx");
        string[] folders = ["LogAnalyzer.Dfir.Core/Analysis", "LogAnalyzer.Dfir.Core/Memory", "LogAnalyzer.Dfir.Core/Network", "LogAnalyzer.Dfir.Windows/Investigation"];
        var inCode = folders.SelectMany(f => Directory.EnumerateFiles(Path.Combine(root.FullName, f), "*.cs", SearchOption.AllDirectories))
            .Where(f => Path.GetFileName(f) is not ("InvestigationTechniques.cs" or "AttackNumbers.cs"))   // the list itself, and the table „old number, number of today”
            .SelectMany(File.ReadLines).Where(l => !l.TrimStart().StartsWith("//"))
            .SelectMany(l => Regex.Matches(l, @"""(T1\d{3}(\.\d{3})?)""")).Select(m => m.Groups[1].Value);
        var inLists = Regex.Matches(File.ReadAllText(Path.Combine(root.FullName, "LogAnalyzer.Dfir.Core/Analysis/Data/rule_lists.json")), @"""mitre"":\s*""(T1\d{3}(\.\d{3})?)""").Select(m => m.Groups[1].Value);
        Assert.Equal(inCode.Concat(inLists).Distinct().Order(StringComparer.Ordinal), InvestigationTechniques.All);
    }
}
