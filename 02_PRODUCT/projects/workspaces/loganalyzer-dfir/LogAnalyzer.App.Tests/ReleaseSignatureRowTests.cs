using Xunit;
using LogAnalyzer.Dfir.Integrity;
using LogAnalyzer.UI.Views;

namespace LogAnalyzer.App.Tests;

public sealed class ReleaseSignatureRowTests
{
    [Fact]
    public void The_sign_in_identity_adds_what_the_signature_check_established_and_nothing_without_a_result()
    {
        var rows = SignInWindow.IdentityRows("LAB-PC", "SECRET (S)", "1.0.0", ReleaseSignature.NotSignedBuildText);
        Assert.Equal(["Stația", "Nivelul stației", "Versiunea", "Licența", "Semnătura programului"], rows.Select(r => r.Label));
        Assert.Equal(ReleaseSignature.NotSignedBuildText, rows[^1].Value);
        Assert.DoesNotContain(SignInWindow.IdentityRows("LAB-PC", "SECRET (S)", "1.0.0"), r => r.Label == "Semnătura programului");
    }
}
