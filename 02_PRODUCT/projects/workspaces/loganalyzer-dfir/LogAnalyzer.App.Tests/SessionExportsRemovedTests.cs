using System.IO;
using LogAnalyzer.UI.ViewModels;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>Audit 2026-12-22: commands of the main window that no page used and that invented data (a process id, a C2 destination, a case) are gone.</summary>
public sealed class SessionExportsRemovedTests
{
    internal static string MainViewModelSource()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Combine(dir, "LogAnalyzer.slnx"))) dir = Path.GetDirectoryName(dir);
        Assert.NotNull(dir);
        var folder = Path.Combine(dir!, "LogAnalyzer.App", "ViewModels");
        return string.Concat(Directory.GetFiles(folder, "MainViewModel*.cs").Select(File.ReadAllText));
    }

    [Theory]
    [InlineData("GenerateHostIsolationScript")]
    [InlineData("GenerateKillProcessScript")]
    [InlineData("RunC2BeaconingAnalysis")]
    [InlineData("ExportToCsv")]
    [InlineData("ExportHtmlReport")]
    [InlineData("ExportNis2EarlyWarning")]
    [InlineData("ExportNis2Notification")]
    [InlineData("ExportCaseUcoJson")]
    [InlineData("VerifyProvenanceChain")]
    [InlineData("ExportSuperTimeline")]
    public void The_command_that_no_page_used_is_removed(string name)
    {
        Assert.Null(typeof(MainViewModel).GetProperty(name + "Command"));
    }

    [Theory]
    [InlineData("SuspiciousProcess.exe")]
    [InlineData("c2.malicious-domain.com")]
    [InlineData("198.51.100.24")]
    [InlineData("Unitate Forenzică / Echipa SOC")]
    [InlineData("Guid.NewGuid().ToString(\"N\").Substring(0, 8)")]
    public void No_invented_process_or_destination_is_left(string value) => Assert.DoesNotContain(value, MainViewModelSource());

    [Fact]
    public void With_no_case_open_nothing_is_sealed_and_the_operator_is_told_what_to_do()
    {
        var said = "";
        MainViewModel.SealOpenCase(new InvestigationViewModel(), m => said = m);
        Assert.Equal(MainViewModel.NoOpenCaseForArchive, said);
        Assert.StartsWith("Deschideți sau creați un caz în pagina Investigație", said);
    }
}
