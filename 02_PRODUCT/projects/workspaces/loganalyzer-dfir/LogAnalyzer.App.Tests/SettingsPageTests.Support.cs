using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using LogAnalyzer.Dfir.Auth;
using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.Windows.Investigation;
using LogAnalyzer.UI.Services;
using LogAnalyzer.UI.ViewModels;
using Xunit;

namespace LogAnalyzer.App.Tests;

public sealed partial class SettingsPageTests
{
    /// <summary>What must never leave the station in a package for the support, planted in every place the package reads.</summary>
    private static readonly string[] Personal =
    [
        "Ionescu", "Ana Popescu", @"CORPDOM\ana.pop", "ana.pop", "LAB-PC07", "Unitatea Militară de Probă", "Compartimentul Documente", "AA00BB11CC22DD33", "0123456789ABCDEF",
        @"C:\Users\ana.pop\Documents", "Cazul Ionescu", "ana.pop@exemplu.invalid", "LIC-2026-0042", "S-1-5-21-1111111111-2222222222-3333333333-1001", "10.20.30.40", "00:1A:2B:3C:4D:5E", @"\\FILESRV9\dosare",
    ];

    private string PlantedLogs()
    {
        var logs = Path.Combine(_dir, "logs");
        Directory.CreateDirectory(logs);
        var all = string.Join(" | ", Personal);
        var text = new StringBuilder("OnStartup starting...\n")
            .Append("     12 ms  Building ServiceProvider...\n")
            .Append("     40 ms  Mode: AirGapped (override: False) — ").Append(all).Append('\n')
            .Append("Connectivity: NoNetwork via probe: ").Append(all).Append('\n')
            .Append("Station role: Ionescu ").Append(all).Append('\n')
            .Append("     48 ms  Auth setup state: Ready\n")
            .Append("     55 ms  Atenție .NET: ").Append(all).Append('\n')
            .Append("     90 ms  Auth audit seal not recorded: ").Append(all).Append('\n')
            .Append("   1200 ms  Dispatcher unhandled exception (ContinueWithMessage): System.IO.FileNotFoundException: Could not find file '").Append(all).Append("'.\n")
            .Append("File name: '").Append(all).Append("'\n")
            .Append("   at System.IO.Strategies.FileStreamHelpers.ValidateHandle(SafeFileHandle handle) in C:\\Users\\ana.pop\\src\\Ionescu.cs:line 45\n")
            .Append("   at LogAnalyzer.UI.ViewModels.MainViewModel.<>c__DisplayClass5_0.<LoadAsync>b__0(String[] files)\n")
            .Append("   at Ionescu.Modul.Popescu.Main(String[] args)\n")
            .Append(" ---> Microsoft.Data.Sqlite.SqliteException (0x80004005): SQLite Error 14: '").Append(all).Append("'.\n")
            .Append("   --- End of inner exception stack trace ---\n");
        foreach (var p in Personal) text.Append(p).Append('\n').Append("   2000 ms  ").Append(p).Append('\n').Append("2026-12-20T10:00:00.0000000+02:00  Investigation run failed: ").Append(p).Append('\n').Append("   at ").Append(p).Append("()\n");
        File.WriteAllText(Path.Combine(logs, "startup_debug.log"), text.ToString());
        File.WriteAllText(Path.Combine(logs, "startup_crash.log"), "CRASH: System.InvalidOperationException: " + all + "\n   at LogAnalyzer.UI.App.OnStartup(StartupEventArgs e)\n" + all);
        return logs;
    }

    private SettingsSources SupportSources(string logs) => new()
    {
        ReportHeader = (out string? problem) => { problem = null; return new() { Unit = "Unitatea Militară de Probă", Structure = "Compartimentul Documente" }; },
        Audit = () => new("în ordine", true, []), About = () => null, OpenFolder = _ => null,
        BaseDirectory = Package(("LogAnalyzer.exe", "MZ"), ("a.dll", "1")), DataDirectory = Path.Combine(_dir, "date"), CommonDirectory = Path.Combine(_dir, "comune"),
        LogDirectory = logs,
        SupportFacts = () => new() { Version = "1.0.0", Audit = ChainStatus.Valid, LicenceUntil = new DateTime(2027, 5, 1) },
        SelfChecks = _ => [SelfCheckNames.Of(new SelfTest.Step("pdf", true, string.Join(" ", Personal))), SelfCheckNames.Of(new SelfTest.Step("sqlcipher", false, "IOException: " + string.Join(" ", Personal))),
            SelfCheckNames.Of(new SelfTest.Step("Ionescu", false, string.Join(" ", Personal)))],
    };

    [Fact]
    public async Task Nothing_personal_is_in_the_support_package_nor_in_the_names_of_its_files()
    {
        var page = Page(new Shell(), SupportSources(PlantedLogs()));
        File.WriteAllText(Path.Combine(_dir, "program", "Ionescu.dll"), "x");
        await page.PrepareSupportCommand.ExecuteAsync(null);
        Assert.True(page.HasSupport);
        var path = Path.Combine(_dir, "pachet.zip");
        System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(typeof(ExportAudit).TypeHandle);
        var medium = OperationAudit.MediumOf;
        if (!OperatingSystem.IsWindows()) OperationAudit.MediumOf = null;   // which disk the file is on is asked from Windows
        try { Assert.Contains("a fost salvat", page.SaveSupportTo(path)); }
        finally { OperationAudit.MediumOf = medium; }

        using var zip = ZipFile.OpenRead(path);
        Assert.Equal(["informatii.txt", "startup_debug.txt", "startup_crash.txt"], zip.Entries.Select(e => e.FullName));
        var all = new StringBuilder();
        foreach (var e in zip.Entries)
        {
            using var r = new StreamReader(e.Open(), Encoding.UTF8);
            var text = r.ReadToEnd();
            // what the person read on the page is what was written
            Assert.Equal(page.SupportFiles.Single(f => f.Name == e.FullName).Text, text);
            all.Append(e.FullName).Append('\n').Append(text);
        }
        var content = all.ToString();
        foreach (var p in Personal.Concat(Personal.SelectMany(p => Regex.Split(p, @"[\\/@ ]+")).Where(w => w.Length > 5 && w is not ("Users" or "Documents"))))
            Assert.False(content.Contains(p, StringComparison.OrdinalIgnoreCase), $"„{p}” a ajuns în pachet:\n{content}");
        // the file that is not in the package is counted, not named; a Release build counts the native libraries this folder lacks too
        var installed = InstalledFiles.Check(Path.Combine(_dir, "program"));
        Assert.Contains(installed.Details, d => d.Contains("Ionescu.dll"));
        // and what helps is there
        foreach (var useful in new[] { "Versiunea: 1.0.0", "     12 ms  Building ServiceProvider...", "Mode: AirGapped", "Connectivity: NoNetwork", "Auth setup state: Ready", "System.IO.FileNotFoundException", "Microsoft.Data.Sqlite.SqliteException (0x80004005)", "FileStreamHelpers.ValidateHandle, linia 45",
                     "MainViewModel.<>c__DisplayClass5_0.<LoadAsync>b__0", "CRASH: System.InvalidOperationException", "Raportul PDF: în regulă", "Baza de date criptată: NU a reușit (IOException)", $"diferențe: {installed.Differences}", "Rânduri scoase" })
            Assert.Contains(useful, content);
        Assert.Contains("pachet pentru asisten", AuditText());
    }

    [Fact]
    public async Task The_package_is_written_only_after_it_was_shown_and_never_without_the_audit()
    {
        var page = Page(new Shell(), SupportSources(Path.Combine(_dir, "fara-jurnale")));
        var path = Path.Combine(_dir, "pachet.zip");
        Assert.False(page.HasSupport);
        Assert.StartsWith("Pregătiți întâi", page.SaveSupportTo(path));
        Assert.False(File.Exists(path));
        await page.PrepareSupportCommand.ExecuteAsync(null);
        Assert.All(page.SupportFiles.Skip(1), f => Assert.Contains("nu a scris acest jurnal", f.Text));
        Assert.False(File.Exists(path));
        Directory.CreateDirectory(AuthApp.Service.AuditPath);   // a folder in the place of the journal: it cannot be written
        Assert.StartsWith("Exportul nu s-a făcut", page.SaveSupportTo(path));
        Assert.False(File.Exists(path));
        await page.RefreshAsync();                               // opened again: the content of an earlier visit is not saved by mistake
        Assert.False(page.HasSupport);
    }

    /// <summary>A step that the reduction does not know would disappear from the package: each beginning written in the sources is in its list.</summary>
    [Fact]
    public void Every_step_the_application_writes_in_its_log_is_known_to_the_package()
    {
        var found = 0;
        foreach (var file in new[] { "App.xaml.cs", "Services/SessionGuard.cs", "ViewModels/InvestigationViewModel.cs" })
        {
            foreach (Match call in Regex.Matches(Xaml(file), @"(?:(?<!static void )\bStep\(debugLogPath|StartupLog\.Append\().*?\);", RegexOptions.Singleline))
            {
                // the literal text at the start of each string of the call, up to the first value
                var texts = Regex.Matches(call.Value.Replace("{DateTime.Now:o}  ", ""), "\\$?\"((?:[^\"\\\\{]|\\\\.)*)[\"{]").Select(m => m.Groups[1].Value.Replace("\\n", ""))
                    .Where(t => t.Length > 5 && !t.EndsWith(".log", StringComparison.Ordinal)).ToList();
                if (texts.Count == 0) continue;   // the text comes from elsewhere: a line the package does not know, left out and counted
                found++;
                Assert.True(texts.Any(t => SupportLog.Steps.Any(k => t.TrimEnd().StartsWith(k.Replace(" (ContinueWithMessage)", "").Replace(" (CloseApplication)", ""), StringComparison.Ordinal))), $"{file}: „{call.Value}”");
            }
        }
        Assert.True(found >= 30, $"only {found} log lines found: the scan is broken");
    }

    [Fact]
    public void The_list_of_shortcuts_is_exactly_what_the_window_listens_to()
    {
        var bindings = Regex.Matches(Xaml("MainWindow.xaml"), "<KeyBinding Key=\"(\\w+)\"(?: Modifiers=\"([\\w+]+)\")? Command=").Select(m => (m.Groups[1].Value, m.Groups[2].Value)).Order().ToList();
        Assert.True(bindings.Count >= 8, "no key bindings found: the scan is broken");
        // F5, Ctrl+F and F6 need the page on screen, so they are not bindings of the window but listeners of their own
        Assert.Contains("PageShortcuts.Attach(this)", Xaml("MainWindow.xaml.cs"));
        Assert.Contains("AttachPageFocus(viewModel)", Xaml("MainWindow.xaml.cs"));
        var listener = Regex.Matches(Xaml("Views/Controls/PageShortcuts.cs") + Xaml("MainWindow.PageFocus.cs"), @"e\.Key == Key\.(\w+) && Keyboard\.Modifiers == ModifierKeys\.(\w+)").Select(m => (m.Groups[1].Value, m.Groups[2].Value == "None" ? "" : m.Groups[2].Value)).ToList();
        Assert.Equal(3, listener.Count);
        bindings = [.. bindings.Concat(listener).Order()];
        Assert.Equal(bindings, KeyboardShortcuts.All.Select(s => (s.Key, s.Modifiers)).Order().ToList());
        Assert.Equal(KeyboardShortcuts.All.Count, KeyboardShortcuts.All.Select(s => s.Keys).Distinct().Count());
    }
}
