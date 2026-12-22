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
    public void The_command_that_no_page_used_is_removed(string name)
    {
        Assert.Null(typeof(MainViewModel).GetProperty(name + "Command"));
    }

    [Theory]
    [InlineData("SuspiciousProcess.exe")]
    [InlineData("c2.malicious-domain.com")]
    [InlineData("198.51.100.24")]
    public void No_invented_process_or_destination_is_left(string value) => Assert.DoesNotContain(value, MainViewModelSource());
}
