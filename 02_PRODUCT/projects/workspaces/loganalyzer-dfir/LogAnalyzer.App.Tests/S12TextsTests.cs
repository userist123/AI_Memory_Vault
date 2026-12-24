using System.Security.Cryptography;
using LogAnalyzer.Dfir.Windows.Investigation;
using LogAnalyzer.UI.ViewModels;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>Wave 15 S12: sizes under 1 MB in KB, and advice that fits the error at key creation.</summary>
public sealed class S12TextsTests
{
    [Fact]
    public void A_family_under_one_megabyte_is_said_in_kilobytes()
    {
        Assert.EndsWith("KB)", new IncomingFamily("evtx", "Jurnale Windows", 3, 70_000).Text);
        Assert.EndsWith("MB)", new IncomingFamily("evtx", "Jurnale Windows", 3, 3 * 1024 * 1024).Text);
        Assert.EndsWith("octeți)", new IncomingFamily("evtx", "Jurnale Windows", 1, 40).Text);
    }

    [Fact]
    public void An_encryption_error_does_not_advise_another_folder()
    {
        Assert.DoesNotContain("alt folder", SettingsViewModel.KeyAdvice(new CryptographicException()));
        Assert.Contains("alt folder", SettingsViewModel.KeyAdvice(new System.IO.IOException()));
    }
}
