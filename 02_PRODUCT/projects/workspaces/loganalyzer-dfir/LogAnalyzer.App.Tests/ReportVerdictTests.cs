using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using LogAnalyzer.Dfir.Reporting;
using LogAnalyzer.UI.ViewModels;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>Wave 15, T4-6: „Verifică un raport…” answers under the button, in Romanian, with a colour that goes with the words; „Setări” has the same button.</summary>
[Collection("Global authentication state")]
public sealed class ReportVerdictTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("la-verdict-").FullName;

    public ReportVerdictTests() => InvestigationViewModel.SigningSettingsPathOverride = Path.Combine(_dir, "report_signing.json");

    public void Dispose()
    {
        InvestigationViewModel.SigningSettingsPathOverride = null;
        Directory.Delete(_dir, true);
    }

    private string Signed(string name, out string publicKey)
    {
        var (secret, open) = ReportSignature.GenerateKey();
        publicKey = open;
        var pdf = Path.Combine(_dir, name);
        File.WriteAllText(pdf, "%PDF-1.7 raport");
        using var key = ReportSignature.LoadPrivateKey(secret);
        ReportSignature.Sign(pdf, key, "Operator");
        return pdf;
    }

    [Fact]
    public void Every_verdict_is_said_once_in_Romanian_and_the_word_for_the_command_line_stays()
    {
        void Says(string expected, string word, string pdf, params string[] keys)
        {
            var r = ReportSignature.Verify(pdf, keys);
            Assert.Equal(word, r.Word);
            Assert.StartsWith(expected, r.Verdict);
            Assert.DoesNotMatch("UNKNOWN|MODIFIED|MISSING|INVALID|SEMNĂTURĂ VALIDĂ — |RAPORT MODIFICAT — |NECUNOSCUTĂ — ", r.Verdict);
        }

        var pdf = Signed("Raport — 2026.pdf", out var key);   // the dash of the name is not the one after the word
        Says("VALID: fișierul nu a fost modificat de la semnare.", "VALID", pdf, key);
        Says("CHEIE NECUNOSCUTĂ: raportul este semnat de „Operator”", "UNKNOWN KEY", pdf);
        File.AppendAllText(pdf, "x");
        Says("MODIFICAT: SHA-256 actual ", "MODIFIED", pdf, key);
        File.WriteAllText(pdf + ".sig", "{ stricat");
        Says("SEMNĂTURĂ STRICATĂ: fișierul de semnătură nu poate fi citit", "INVALID", pdf, key);
        File.Delete(pdf + ".sig");
        Says("FĂRĂ SEMNĂTURĂ: raportul nu are fișier de semnătură (Raport — 2026.pdf.sig).", "MISSING", pdf, key);
        // nothing was compared: that is no verdict about the report
        File.Delete(pdf);
        Says("NEVERIFICAT: raportul nu există: Raport — 2026.pdf", "MISSING", pdf, key);
    }

    [Fact]
    public void Only_a_valid_report_is_green_and_a_changed_one_is_red()
    {
        var pdf = Signed("raport.pdf", out var key);
        Assert.Equal("Warn", InvestigationViewModel.VerdictOf(pdf).Tone);   // no trusted key: nothing is proven
        new ReportSigningSettings { TrustedPublicKeys = [key] }.Save(InvestigationViewModel.SigningSettingsPathOverride!);
        Assert.Equal("Good", InvestigationViewModel.VerdictOf(pdf).Tone);
        File.AppendAllText(pdf, "x");
        Assert.Equal("Bad", InvestigationViewModel.VerdictOf(pdf).Tone);
        File.WriteAllText(pdf + ".sig", "{ stricat");
        Assert.Equal("Bad", InvestigationViewModel.VerdictOf(pdf).Tone);
        File.Delete(pdf + ".sig");
        Assert.Equal("Warn", InvestigationViewModel.VerdictOf(pdf).Tone);
        File.WriteAllText(InvestigationViewModel.SigningSettingsPathOverride!, "{ stricat");
        var (text, tone) = InvestigationViewModel.VerdictOf(pdf);
        Assert.StartsWith("Raportul nu a fost verificat: ", text);
        Assert.Equal("Warn", tone);
    }

    [Theory]
    [InlineData("InvestigationView.xaml", "{Binding VerifyReportCommand}")]
    [InlineData("SettingsView.xaml", "{Binding VerifyReportCommand}")]
    public void The_verdict_stands_directly_under_the_button(string view, string command)
    {
        var page = XDocument.Load(Path.Combine(AppSource.Dir(), "Views", view));
        var button = page.Descendants().Single(e => CaseTableLayoutTests.Of(e, "Command") == command);
        Assert.Equal("Verifică un raport…", CaseTableLayoutTests.Of(button, "Content"));
        var row = button.Parent!.Name.LocalName == "WrapPanel" ? button.Parent : button;
        var under = row.ElementsAfterSelf().First();
        Assert.Equal("{Binding VerifyStatus, Mode=OneWay}", CaseTableLayoutTests.Of(under, "Text"));
        Assert.Equal("{StaticResource VerdictStyle}", CaseTableLayoutTests.Of(under, "Style"));
        var style = page.Descendants().Single(e => e.Name.LocalName == "Style" && CaseTableLayoutTests.Of(e, "Key") == "VerdictStyle");
        foreach (var (tone, brush) in new[] { ("Good", "SuccessBrush"), ("Bad", "DangerBrush") })
            Assert.Equal("{StaticResource " + brush + "}", CaseTableLayoutTests.Of(style.Descendants().Single(e => CaseTableLayoutTests.Of(e, "Binding") == "{Binding VerifyTone}" && CaseTableLayoutTests.Of(e, "Value") == tone).Elements().Single(), "Value"));
    }
}
