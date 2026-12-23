using System.IO;
using LogAnalyzer.UI.ViewModels;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>Tester T6-8: the page tells the whole way of a collection made on another station, and which folder the import expects.</summary>
public sealed class RemoteStepsTests
{
    [Fact]
    public void The_steps_name_the_folder_the_command_and_the_result_folder()
    {
        var path = Path.Combine(Path.GetTempPath(), "Colectare", "Colectare_STATIE-07.ps1");
        var steps = InvestigationViewModel.RemotePackageSteps(path, "STATIE-07", ["LAB-PC"]);
        foreach (var expected in new[]
                 {
                     "1. Copiați pe un stick tot folderul", "2. Duceți stickul", "ca administrator", "3. Scrieți comanda",
                     "powershell.exe -ExecutionPolicy RemoteSigned -File \"E:\\Colectare\\Colectare_STATIE-07.ps1\"", "numai acestei porniri",
                     "4. Așteptați", "LA_STATIE-07_", "5. Aduceți stickul", "Verifică și importă pachetul…", "numește „LAB-PC”",
                 })
            Assert.Contains(expected, steps);
        Assert.DoesNotContain("numește", InvestigationViewModel.RemotePackageSteps(path, "STATIE-07", ["statie-07"]));
    }

    [Fact]
    public void A_parent_folder_or_one_without_manifest_is_refused_by_naming_the_folder_expected()
    {
        var root = Directory.CreateTempSubdirectory("remote-steps-").FullName;
        try
        {
            var empty = InvestigationViewModel.WrongPackageFolder(root, "STATIE-07");
            Assert.Contains("LA_STATIE-07_<data și ora>", empty);
            var package = Directory.CreateDirectory(Path.Combine(root, "LA_STATIE-07_20261223T100000Z")).FullName;
            File.WriteAllText(Path.Combine(package, "manifest.json"), "{}");
            Assert.Contains("LA_STATIE-07_20261223T100000Z", InvestigationViewModel.WrongPackageFolder(root, "STATIE-07"));
            Assert.Null(InvestigationViewModel.WrongPackageFolder(package, "STATIE-07"));
        }
        finally { Directory.Delete(root, true); }
    }
}
