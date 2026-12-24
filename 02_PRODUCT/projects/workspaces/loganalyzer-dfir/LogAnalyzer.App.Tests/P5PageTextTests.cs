using System.IO;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>Texts found by the final read of the P5 pages: none of them claims more than the application checked.</summary>
public sealed class P5PageTextTests
{
    private static string Text(params string[] parts)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "LogAnalyzer.App", "MainWindow.xaml"))) return File.ReadAllText(Path.Combine([dir.FullName, .. parts]));
        throw new DirectoryNotFoundException();
    }

    [Theory]
    [InlineData("LogAnalyzer.Core/Services/ForensicEventKnowledgeService.cs", "Incident de Securitate Confirmat")]
    [InlineData("LogAnalyzer.Core/Services/ForensicEventKnowledgeService.cs", "aproape exclusiv de intruși")]
    [InlineData("LogAnalyzer.Core/Services/StandaloneSamAuditEngine.cs", "Indicator cert")]
    [InlineData("LogAnalyzer.Core/Services/Network/LiveSecurityMonitoringEngine.cs", "Un atacator interceptează")]
    [InlineData("LogAnalyzer.App/Views/AlertDetailWindow.xaml", "NIS2 / DNSC")]
    [InlineData("LogAnalyzer.App/Views/KerberosAndLateralMovementView.xaml", "lanț de custodie pentru")]
    public void The_claim_is_gone(string file, string claim) => Assert.DoesNotContain(claim, Text(file.Split('/')), StringComparison.Ordinal);

    [Fact]
    public void The_live_feed_says_that_it_shows_only_the_newest_rows() =>
        Assert.Contains("{Binding LiveFeedLimitText}", Text("LogAnalyzer.App", "Views", "LiveSocView.xaml"));
}
