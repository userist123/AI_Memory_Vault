using System.IO;
using System.Text.RegularExpressions;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>
/// The message of an exception is English on every Windows: a text a person reads goes through <c>ErrorText.Of(ex)</c>. This test reads the sources of the product
/// and counts the places that still take the message (or the whole exception) itself; each file that has some is listed with the reason.
/// </summary>
public sealed class RawErrorTextTests
{
    /// <summary>Places that stay: file, how many, why.</summary>
    private static readonly (string File, int Places, string Why)[] Allowed =
    [
        ("LogAnalyzer.App/App.xaml.cs", 1, "jurnalul tehnic de pornire"),
        ("LogAnalyzer.App/Edition/Unclassified/DomainInvestigationViewModel.cs", 1, "NetworkBlockedException: textul nostru"),
        ("LogAnalyzer.App/Services/AuthApp.cs", 1, "SealingKeyUnavailableException: textul nostru"),
        ("LogAnalyzer.App/ViewModels/AboutViewModel.cs", 1, "HardwareIdUnavailableException: textul nostru"),
        ("LogAnalyzer.App/ViewModels/AdvancedCaseData.cs", 2, "mesajul unui eveniment"),
        ("LogAnalyzer.App/ViewModels/CrossStationViewModel.cs", 1, "CardException: textul nostru"),
        ("LogAnalyzer.App/ViewModels/EventSummary.cs", 2, "mesajul unui eveniment"),
        ("LogAnalyzer.App/ViewModels/InvestigationViewModel.cs", 1, "jurnalul tehnic de pornire"),
        ("LogAnalyzer.App/ViewModels/MainViewModel.Search.cs", 1, "mesajul unui eveniment"),
        ("LogAnalyzer.App/ViewModels/RuleWorkbench.cs", 2, "mesajul unui eveniment"),
        ("LogAnalyzer.App/ViewModels/SignedMediaRegisterViewModel.cs", 2, "CardException: textul nostru"),
        ("LogAnalyzer.App/ViewModels/TableCsv.cs", 1, "mesajul unui eveniment"),
        ("LogAnalyzer.App/Views/ActivationWindow.xaml.cs", 2, "HardwareIdUnavailableException: textul nostru"),
        ("LogAnalyzer.App/Views/SignInWindow.xaml.cs", 1, "CardException: textul nostru"),
        ("LogAnalyzer.Connectors/Domain/UserInvestigation.cs", 1, "semn intern (_XmlError), nu se afișează"),
        ("LogAnalyzer.Core/Services/AdAttributeDeltaEngine.cs", 1, "mesajul unui eveniment"),
        ("LogAnalyzer.Core/Services/EmployeeActivityAuditEngine.cs", 1, "mesajul unui eveniment"),
        ("LogAnalyzer.Core/Services/EventFacts.cs", 10, "mesajul unui eveniment din jurnal, nu al unei erori"),
        ("LogAnalyzer.Core/Services/EventFields.cs", 1, "mesajul unui eveniment din jurnal, nu al unei erori"),
        ("LogAnalyzer.Core/Services/EventRules.cs", 1, "mesajul unui eveniment din jurnal, nu al unei erori"),
        ("LogAnalyzer.Core/Services/SessionIndicators.cs", 1, "mesajul unui eveniment"),
        ("LogAnalyzer.Core/Services/StandaloneSamAuditEngine.cs", 1, "mesajul unui eveniment"),
        ("LogAnalyzer.Dfir.ChainWorker/Program.cs", 1, "ieșirea de erori a procesului ajutător"),
        ("LogAnalyzer.Dfir.Core/Auth/AuthService.cs", 2, "CardException: textul nostru"),
        ("LogAnalyzer.Dfir.Core/Language/ErrorText.cs", 10, "ErrorText însuși: citește mesajul ca să îl traducă"),
        ("LogAnalyzer.Dfir.Core/Motor/MotorProcess.cs", 3, "text scris de motor (MotorException), deja românesc"),
        ("LogAnalyzer.Dfir.Core/Registers/MediaHistoryReconciliation.cs", 1, "FormatException a exportului: textul nostru"),
        ("LogAnalyzer.Dfir.Core/Registers/SignedMediaRegisterImport.cs", 1, "FormatException a registrului: textul nostru"),
        ("LogAnalyzer.Dfir.Core/Reporting/ReportSignature.cs", 1, "ReportKeyNotOpenedException: textul nostru"),
        ("LogAnalyzer.Dfir.Windows/Audit/StationFacts.cs", 1, "semn intern (_XmlError), nu se afișează"),
        ("LogAnalyzer.Dfir.Windows/Investigation/MotorSelfTest.cs", 2, "text scris de motor (MotorException)"),
        ("LogAnalyzer.Dfir.Windows/Parsers/EvtxParser.cs", 2, "text scris de motor (MotorException)"),
        ("LogAnalyzer.Dfir.Windows/Parsers/SrumNetworkParser.cs", 8, "textul cititorului nostru de baze ESE, cu codul JET"),
        ("LogAnalyzer.Infrastructure/Services/DatabaseService.cs", 1, "oprirea cerută de om, spusă mai departe ca oprire"),
        ("LogAnalyzer.Response/Defense/SystemDefenseExecutionService.cs", 2, "jurnalul tehnic al comenzii de firewall"),
    ];

    private static Dictionary<string, List<string>> Found()
    {
        var root = Path.GetDirectoryName(AppSource.Dir())!;
        var found = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var project in Directory.EnumerateDirectories(root, "LogAnalyzer.*"))
        {
            // the tests, and the two tools of the seller, are not the product
            var name = Path.GetFileName(project);
            if (name.Contains("Tests", StringComparison.Ordinal) || name is "LogAnalyzer.KeyGen" or "LogAnalyzer.LicenseManager") continue;
            foreach (var file in Directory.EnumerateFiles(project, "*.cs", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
                if (relative.Split('/').Any(part => part is "bin" or "obj" or "check")) continue;
                var text = File.ReadAllText(file);
                var names = Regex.Matches(text, @"catch\s*\(\s*[\w.]*Exception\s+(\w+)\s*\)").Select(m => m.Groups[1].Value).Concat(["ex", "e", "exception", "args.Exception"]).Distinct();
                var raw = new Regex(@"(?<![\w.])(?:" + string.Join("|", names.Select(Regex.Escape)) + @")(?:\??\.InnerException)?\??\.Message\b|GetBaseException\(\)\??\.Message\b|(?<![\w.])(?:ex|exception)\.ToString\(\)");
                foreach (var line in text.Split('\n').Select(l => l.Trim()).Where(l => !l.StartsWith("//", StringComparison.Ordinal)))
                    for (var n = raw.Matches(line).Count; n > 0; n--)
                    {
                        if (!found.TryGetValue(relative, out var lines)) found[relative] = lines = [];
                        lines.Add(line);
                    }
            }
        }
        return found;
    }

    [Fact]
    public void No_new_raw_message_of_an_exception_reaches_a_text_and_the_list_does_not_rot()
    {
        var found = Found();
        var wrong = new List<string>();
        foreach (var (file, places, why) in Allowed)
            if (found.GetValueOrDefault(file)?.Count is var n && n != places) wrong.Add($"{file}: lista permite {places} ({why}), în sursă sunt {n ?? 0}");
        var listed = Allowed.Select(a => a.File).ToHashSet(StringComparer.Ordinal);
        foreach (var (file, lines) in found)
            if (!listed.Contains(file)) wrong.Add($"{file}: folosiți ErrorText.Of(ex) în loc de mesajul erorii: {lines[0]}");
        Assert.True(wrong.Count == 0, string.Join(Environment.NewLine, wrong));
    }
}
