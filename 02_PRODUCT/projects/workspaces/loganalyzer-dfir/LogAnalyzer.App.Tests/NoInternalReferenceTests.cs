using System.IO;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>
/// What the user reads names no internal reference: no owner decision number, planner item, work package, review round or repository document.
/// Scans the attributes a window shows (Text, Content, ToolTip, Header, Title, AutomationProperties.Name) and the strings written in the application's code
/// (dialogs, status lines, notes).
/// </summary>
public sealed class NoInternalReferenceTests
{
    private static readonly Regex Internal = new(
        @"[Dd]ecizi[ae] ?(din )?[0-9]|planner ?#?[0-9]|\bWP ?[0-9]+|\(P[1-4][,)]|\(F[2-9]\)|audit(ul)? 202[0-9]-|(owner|proprietar(ului)?) 202[0-9]-|docs/(dfir|design)/|\b[A-Z_]+\.md\b(?<!THIRD_PARTY_NOTICES\.md)|\brunda [0-9]",
        RegexOptions.Compiled);

    private static readonly Regex Literal = new("\"(?:\\\\.|[^\"\\\\\r\n])*\"", RegexOptions.Compiled);

    private static string AppDir()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "LogAnalyzer.App", "MainWindow.xaml"))) return Path.Combine(dir.FullName, "LogAnalyzer.App");
        throw new DirectoryNotFoundException("LogAnalyzer.App");
    }

    private static IEnumerable<string> Files(string pattern) =>
        Directory.EnumerateFiles(AppDir(), pattern, SearchOption.AllDirectories).Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"));

    [Fact]
    public void No_window_text_names_an_internal_reference()
    {
        var found = Files("*.xaml").SelectMany(f => XDocument.Load(f).Descendants().SelectMany(e => e.Attributes())
                .Where(a => a.Name.LocalName is "Text" or "Content" or "ToolTip" or "Header" or "Title" or "AutomationProperties.Name" && Internal.IsMatch(a.Value))
                .Select(a => $"{Path.GetFileName(f)}: {a.Value}")).ToList();
        Assert.True(found.Count == 0, string.Join("\n", found));
    }

    [Fact]
    public void No_string_of_the_application_code_names_an_internal_reference()
    {
        var found = Files("*.cs").SelectMany(f => File.ReadLines(f)
                .Where(l => !l.TrimStart().StartsWith("//", StringComparison.Ordinal) && !l.TrimStart().StartsWith('['))
                .SelectMany(l => Literal.Matches(l).Select(m => m.Value)).Where(s => Internal.IsMatch(s))
                .Select(s => $"{Path.GetFileName(f)}: {s}")).ToList();
        Assert.True(found.Count == 0, string.Join("\n", found));
    }

    [Theory]
    [InlineData("nu există (decizia 21)")]
    [InlineData("(decizia din 2026-10-16)")]
    [InlineData("planner #9")]
    [InlineData("înainte de WP18")]
    public void The_scan_recognises_the_references_it_is_for(string text) => Assert.Matches(Internal, text);
}
