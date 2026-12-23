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
        ("LogAnalyzer.App/ViewModels/AboutViewModel.cs", 1, "HardwareIdUnavailableException: textul nostru"),
        ("LogAnalyzer.App/ViewModels/AdvancedCaseData.cs", 2, "mesajul unui eveniment"),
        ("LogAnalyzer.App/ViewModels/CrossStationViewModel.cs", 1, "CardException: textul nostru"),
        ("LogAnalyzer.App/ViewModels/EventSummary.cs", 2, "mesajul unui eveniment"),
        ("LogAnalyzer.App/ViewModels/RuleWorkbench.cs", 2, "mesajul unui eveniment"),
        ("LogAnalyzer.App/ViewModels/SignedMediaRegisterViewModel.cs", 2, "CardException: textul nostru"),
        ("LogAnalyzer.App/ViewModels/StationControlViewModel.Officer.cs", 1, "CardException: textul nostru"),
        ("LogAnalyzer.App/ViewModels/TableCsv.cs", 1, "mesajul unui eveniment"),
        ("LogAnalyzer.App/Views/ActivationWindow.xaml.cs", 2, "HardwareIdUnavailableException: textul nostru"),
        ("LogAnalyzer.App/Views/SignInWindow.xaml.cs", 1, "CardException: textul nostru"),
        ("LogAnalyzer.Connectors/Domain/UserInvestigation.cs", 1, "semn intern (_XmlError), nu se afișează"),
        ("LogAnalyzer.Core/Services/AdAttributeDeltaEngine.cs", 1, "mesajul unui eveniment"),
        ("LogAnalyzer.Core/Services/EmployeeActivityAuditEngine.cs", 1, "mesajul unui eveniment"),
        ("LogAnalyzer.Core/Services/EventFacts.cs", 9, "mesajul unui eveniment din jurnal, nu al unei erori"),
        ("LogAnalyzer.Core/Services/EventFields.cs", 1, "mesajul unui eveniment din jurnal, nu al unei erori"),
        ("LogAnalyzer.Core/Services/SessionIndicators.cs", 1, "mesajul unui eveniment"),
        ("LogAnalyzer.Core/Services/StandaloneSamAuditEngine.cs", 1, "mesajul unui eveniment"),
        ("LogAnalyzer.Dfir.ChainWorker/Program.cs", 1, "ieșirea de erori a procesului ajutător"),
        ("LogAnalyzer.Dfir.Core/Language/ErrorText.cs", 10, "ErrorText însuși: citește mesajul ca să îl traducă"),
        ("LogAnalyzer.Dfir.Core/Motor/MotorProcess.cs", 3, "text scris de motor (MotorException), deja românesc"),
        ("LogAnalyzer.Dfir.Core/Reporting/ReportSignature.cs", 1, "ReportKeyNotOpenedException: textul nostru"),
        ("LogAnalyzer.Dfir.Windows/Audit/StationFacts.cs", 1, "semn intern (_XmlError), nu se afișează"),
        ("LogAnalyzer.Dfir.Windows/Investigation/MotorSelfTest.cs", 2, "text scris de motor (MotorException)"),
        ("LogAnalyzer.Response/Defense/SystemDefenseExecutionService.cs", 2, "jurnalul tehnic al comenzii de firewall"),
    ];

    /// <summary>Se schimbă în valul 14 (fișierele altor agenți): după unire se șterg rândurile. Aici numărul poate doar să scadă.</summary>
    private static readonly (string File, int Places)[] ChangingInWave14 =
    [
        ("LogAnalyzer.App/Edition/Unclassified/AiAnalysisViewModel.cs", 1),
        ("LogAnalyzer.App/Edition/Unclassified/DomainInvestigationViewModel.cs", 2),
        ("LogAnalyzer.App/Services/AuthApp.cs", 3),
        ("LogAnalyzer.App/Services/CollectAll.cs", 1),
        ("LogAnalyzer.App/Services/LiveCase.cs", 1),
        ("LogAnalyzer.App/ViewModels/AuthViewModel.cs", 2),
        ("LogAnalyzer.App/ViewModels/DeviceMonitorViewModel.cs", 3),
        ("LogAnalyzer.App/ViewModels/InvestigationViewModel.cs", 1),
        ("LogAnalyzer.App/ViewModels/MainViewModel.CaseWorkspace.cs", 3),
        ("LogAnalyzer.App/ViewModels/MainViewModel.DamagedDatabase.cs", 1),
        ("LogAnalyzer.App/ViewModels/MainViewModel.Exports.cs", 2),
        ("LogAnalyzer.App/ViewModels/MainViewModel.Import.cs", 2),
        ("LogAnalyzer.App/ViewModels/MainViewModel.Reload.cs", 5),
        ("LogAnalyzer.App/ViewModels/MainViewModel.Search.cs", 1),
        ("LogAnalyzer.App/ViewModels/MainViewModel.Workbench.cs", 2),
        ("LogAnalyzer.App/ViewModels/MainViewModel.cs", 17),
        ("LogAnalyzer.App/ViewModels/MediaCenterViewModel.cs", 1),
        ("LogAnalyzer.App/ViewModels/PolicyViewModel.cs", 4),
        ("LogAnalyzer.App/ViewModels/ProcedureProfileViewModel.cs", 4),
        ("LogAnalyzer.App/ViewModels/RegisterViewModel.cs", 2),
        ("LogAnalyzer.App/ViewModels/SettingsViewModel.Support.cs", 1),
        ("LogAnalyzer.App/ViewModels/StationControlViewModel.cs", 7),
        ("LogAnalyzer.App/ViewModels/TransferViewModel.cs", 3),
        ("LogAnalyzer.Dfir.Core/Auth/AuthService.Admin.cs", 2),
        ("LogAnalyzer.Dfir.Core/Auth/AuthService.cs", 5),
        ("LogAnalyzer.Dfir.Core/Auth/AuthStoreProtection.cs", 1),
        ("LogAnalyzer.Dfir.Core/Auth/CertificateTrust.cs", 1),
        ("LogAnalyzer.Dfir.Core/Devices/DeviceMonitorJournal.cs", 10),
        ("LogAnalyzer.Dfir.Core/Devices/PendingSealStore.cs", 2),
        ("LogAnalyzer.Dfir.Core/Devices/RemovableMediaInspector.cs", 1),
        ("LogAnalyzer.Dfir.Core/Policy/PolicyExecution.cs", 6),
        ("LogAnalyzer.Dfir.Core/Policy/PolicyFormats.cs", 1),
        ("LogAnalyzer.Dfir.Core/Policy/PolicyImport.cs", 1),
        ("LogAnalyzer.Dfir.Core/Profile/ProfileImport.cs", 1),
        ("LogAnalyzer.Dfir.Core/Profile/ProfileStore.cs", 1),
        ("LogAnalyzer.Dfir.Core/Registers/MediaHistoryExport.cs", 1),
        ("LogAnalyzer.Dfir.Core/Registers/MediaHistoryReconciliation.cs", 2),
        ("LogAnalyzer.Dfir.Core/Registers/MediaMatchSettings.cs", 1),
        ("LogAnalyzer.Dfir.Core/Registers/RegisterIo.cs", 2),
        ("LogAnalyzer.Dfir.Core/Registers/SignedMediaRegister.cs", 1),
        ("LogAnalyzer.Dfir.Core/Registers/SignedMediaRegisterCase.cs", 1),
        ("LogAnalyzer.Dfir.Core/Registers/SignedMediaRegisterImport.cs", 3),
        ("LogAnalyzer.Dfir.Windows/Acquisition/Collectors.cs", 9),
        ("LogAnalyzer.Dfir.Windows/Acquisition/UserHistoryCollector.cs", 9),
        ("LogAnalyzer.Dfir.Windows/Acquisition/WindowsSearchIndexCollector.cs", 4),
        ("LogAnalyzer.Dfir.Windows/Devices/DeviceInventory.cs", 6),
        ("LogAnalyzer.Dfir.Windows/Devices/DeviceWatcher.cs", 2),
        ("LogAnalyzer.Dfir.Windows/Devices/ImapiRecorders.cs", 1),
        ("LogAnalyzer.Dfir.Windows/Investigation/InvestigationPipeline.cs", 14),
        ("LogAnalyzer.Dfir.Windows/Parsers/EvtxParser.cs", 2),
        ("LogAnalyzer.Dfir.Windows/Parsers/SrumNetworkParser.cs", 8),
        ("LogAnalyzer.Dfir.Windows/Parsers/TaskCacheReader.cs", 4),
        ("LogAnalyzer.Dfir.Windows/Parsers/WindowsSearchGatherParser.cs", 2),
        ("LogAnalyzer.Dfir.Windows/Parsers/WindowsSearchIndexParser.cs", 2),
        ("LogAnalyzer.Infrastructure/Engines/YaraRuleEngine.cs", 1),
        ("LogAnalyzer.Infrastructure/Services/DatabaseService.cs", 1),
        ("LogAnalyzer.Verification/CaseFacts.cs", 10),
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
        foreach (var (file, places) in ChangingInWave14)
            if (found.GetValueOrDefault(file)?.Count is not int n) wrong.Add($"{file}: nu mai are niciun loc; ștergeți rândul din listă");
            else if (n > places) wrong.Add($"{file}: avea {places}, are {n}");
        var listed = Allowed.Select(a => a.File).Concat(ChangingInWave14.Select(a => a.File)).ToHashSet(StringComparer.Ordinal);
        foreach (var (file, lines) in found)
            if (!listed.Contains(file)) wrong.Add($"{file}: folosiți ErrorText.Of(ex) în loc de mesajul erorii: {lines[0]}");
        Assert.True(wrong.Count == 0, string.Join(Environment.NewLine, wrong));
    }
}
