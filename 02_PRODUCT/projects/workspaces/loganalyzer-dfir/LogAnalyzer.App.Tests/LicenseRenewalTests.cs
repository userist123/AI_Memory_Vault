using System.IO;
using LogAnalyzer.UI.Services;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>A renewal in the running application asks, and closes only through the main window's own closing path.</summary>
public sealed class LicenseRenewalTests
{
    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 0)]
    public void The_application_is_closed_only_when_the_user_says_yes(bool answer, int closes)
    {
        var closed = 0;
        LicenseRenewal.AfterActivation((question, _) => { Assert.EndsWith("Închideți aplicația acum?", question); return answer; }, () => closed++);
        Assert.Equal(closes, closed);
    }

    [Fact]
    public void The_main_window_never_shuts_the_application_down_on_renewal()
    {
        var code = File.ReadAllText(LicenseSavedRefusalTests.Source("LogAnalyzer.App", "MainWindow.xaml.cs"));
        Assert.DoesNotContain("Shutdown(", code);
        Assert.Contains("LicenseRenewal.AfterActivation(", code);
    }
}
