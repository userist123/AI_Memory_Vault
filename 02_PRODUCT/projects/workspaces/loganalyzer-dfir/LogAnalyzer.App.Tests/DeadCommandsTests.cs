using System.IO;
using System.Text.RegularExpressions;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>
/// Every <c>[RelayCommand]</c> of a view model is reachable: its command is referenced by a XAML file or by code. A command nothing binds is a
/// function the product does not have, and its texts and side effects (firewall rules, station isolation) must not stay in the build.
/// </summary>
public sealed class DeadCommandsTests
{
    private static string Root()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "LogAnalyzer.App", "MainWindow.xaml"))) return dir.FullName;
        throw new DirectoryNotFoundException("LogAnalyzer.App");
    }

    private static IEnumerable<string> Sources(string pattern) =>
        Directory.EnumerateDirectories(Root(), "LogAnalyzer.App*").Where(d => !d.EndsWith(".Tests", StringComparison.Ordinal))
            .SelectMany(d => Directory.EnumerateFiles(d, pattern, SearchOption.AllDirectories))
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"));

    private static readonly Regex Declaration = new(@"\[RelayCommand[^\]]*\]\s*(?:\[[^\]]*\]\s*)*(?:(?:public|private|internal|protected|async)\s+)*[\w<>?\[\]]+\s+(\w+)\s*\(");

    /// <summary>Not bound today; each keeps a reason. The list only shrinks: an entry whose command got a binding must be removed.</summary>
    private static readonly Dictionary<string, string> Unbound = new(StringComparer.Ordinal)
    {
        ["HomeViewModel.CheckThisComputer"] = "start-card action of the Home page, driven by HomeViewModelTests; the owner of the Home page decides",
        ["HomeViewModel.AnalyzeEvidence"] = "start-card action of the Home page, driven by HomeViewModelTests; the owner of the Home page decides",
        ["HomeViewModel.OpenExistingCase"] = "the method is called by the Home page's intent switch; only the generated command is unbound",
        ["StationControlViewModel.RunQuick"] = "the Home page starts the quick control through IStationQuickControl (RunQuickAsync); only the generated command is unbound",
        ["StationControlViewModel.OpenReport"] = "the method is called through IStationQuickControl from HomeViewModel.OpenControlReport; only the generated command is unbound",
    };

    [Fact]
    public void Every_relay_command_of_a_view_model_is_referenced()
    {
        var all = string.Join("\n", Sources("*.xaml").Concat(Sources("*.cs")).Select(File.ReadAllText));
        var dead = new List<string>();
        int seen = 0;
        foreach (var f in Sources("*.cs").Where(f => f.Contains($"{Path.DirectorySeparatorChar}ViewModels{Path.DirectorySeparatorChar}")))
            foreach (Match m in Declaration.Matches(File.ReadAllText(f)))
            {
                seen++;
                var name = m.Groups[1].Value;
                if (name.EndsWith("Async", StringComparison.Ordinal)) name = name[..^5];
                var key = Path.GetFileName(f).Split('.')[0] + "." + name;
                bool referenced = Regex.IsMatch(all, $@"\b{name}Command\b");
                if (Unbound.ContainsKey(key)) Assert.False(referenced, key + " is referenced now: remove it from the allow-list");
                else if (!referenced) dead.Add($"{Path.GetFileName(f)}: {m.Groups[1].Value}");
            }
        Assert.True(seen > 50, $"only {seen} commands found: the scan no longer matches the declarations");
        Assert.True(dead.Count == 0, "commands nothing binds or calls:\n" + string.Join("\n", dead));
    }
}
