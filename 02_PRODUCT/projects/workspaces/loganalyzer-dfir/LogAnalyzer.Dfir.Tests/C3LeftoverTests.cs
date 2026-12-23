using Xunit;

namespace LogAnalyzer.Dfir.Tests;

public sealed class C3LeftoverTests
{
    private static string Core()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "LogAnalyzer.slnx"))) dir = dir.Parent;
        return Path.Combine(dir!.FullName, "LogAnalyzer.Dfir.Core");
    }

    [Fact]
    public void The_footprint_counts_in_Romanian()
    {
        var text = string.Join("\n", new LogAnalyzer.Dfir.Case.AnalysisFootprint("x", true, 1, 1, 21, 0, 0).Lines());
        Assert.Contains("1 jurnal exportat", text);
        Assert.Contains("1 copie de registru (hive)", text);
        Assert.Contains("21 de alte copii de fișiere", text);
        // tester P3-21: 25 were said to be reports; the files of the analysis are among them
        Assert.Contains("Fișiere scrise în caz de aplicație (analiză și rapoarte, înregistrate în custodie): 25.", new LogAnalyzer.Dfir.Case.AnalysisFootprint("x", false, 0, 0, 0, 0, 25).Lines());
    }

    [Fact]
    public void No_capability_sentence_says_hive_alone() =>
        Assert.DoesNotContain(File.ReadAllLines(Path.Combine(Core(), "Analysis", "ParserCapabilities.cs")).Where(l => !l.TrimStart().StartsWith("//")),
            l => System.Text.RegularExpressions.Regex.IsMatch(l, @"""[^""]*(?<![(\w])[Hh]ive(-ul)?(?![\w)])[^""]*"""));
}
