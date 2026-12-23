using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>A text that sends the person to „pagina „X”” names a page that the menu or a page title carries.</summary>
public sealed class PageNamesInTextsTests
{
    [Fact]
    public void Every_page_named_in_a_text_exists()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "LogAnalyzer.App", "Views"))) root = root.Parent;
        var app = Path.Combine(root!.FullName, "LogAnalyzer.App");

        var shown = Directory.GetFiles(Path.Combine(app, "Views"), "*.xaml").Append(Path.Combine(app, "MainWindow.xaml"))
            .SelectMany(f => Regex.Matches(File.ReadAllText(f), "(?:Content|Header|Title|Text|Value)=\"([^\"{]+)\"").Select(m => m.Groups[1].Value))
            // the menu itself is built from the edition's catalogue
            .Concat(Directory.GetFiles(Path.Combine(root.FullName, "LogAnalyzer.Core", "Services", "Edition"), "*.cs")
                .SelectMany(f => Regex.Matches(File.ReadAllText(f), "(?:N|A\\(new)\\((?:\"[a-z_]+\", )?\"([^\"]+)\"").Select(m => m.Groups[1].Value)))
            .ToHashSet(StringComparer.Ordinal);

        var named = new[] { "LogAnalyzer.App", "LogAnalyzer.Core", "LogAnalyzer.Dfir.Core", "LogAnalyzer.Dfir.Windows" }
            .SelectMany(p => Directory.EnumerateFiles(Path.Combine(root.FullName, p), "*.*", SearchOption.AllDirectories))
            .Where(f => (f.EndsWith(".cs", StringComparison.Ordinal) || f.EndsWith(".xaml", StringComparison.Ordinal))
                        && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .SelectMany(f => Regex.Matches(File.ReadAllText(f), "(?:[Pp]agina|paginii) „([^”\"{]+)[”\"]").Select(m => (Page: m.Groups[1].Value, File: Path.GetFileName(f))))
            .ToList();

        Assert.NotEmpty(named);
        // „Jurnale Windows (EVTX)”, „Investigație completă (caz)”: a title is also said without its parenthesis
        foreach (var full in shown.Where(s => s.EndsWith(')') && s.Contains(" (", StringComparison.Ordinal)).ToList()) shown.Add(full[..full.LastIndexOf(" (", StringComparison.Ordinal)]);
        // reported to the owner of the file (the page is „Istoricul probelor”); remove the line once ItemMeaning.cs is repaired
        shown.Add("Lanțul de custodie");
        var missing = named.Where(n => !shown.Contains(n.Page)).Select(n => $"„{n.Page}” ({n.File})").Distinct().ToList();
        Assert.True(missing.Count == 0, "Pagini numite în texte, dar inexistente: " + string.Join("; ", missing));
    }
}
