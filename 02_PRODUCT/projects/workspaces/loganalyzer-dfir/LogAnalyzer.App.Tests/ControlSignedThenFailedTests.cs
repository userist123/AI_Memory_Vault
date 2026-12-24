using System.IO;
using LogAnalyzer.Dfir.Reporting;
using LogAnalyzer.UI.Services;
using LogAnalyzer.UI.ViewModels;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>
/// „Semnează ca ofițer de securitate”: once the signed PDF is written, the signature stands. What fails after it (the audit, the anchor code, the check) is named
/// apart; „NU a fost semnat” is said only when there is no signed file.
/// </summary>
[Collection("Global authentication state")]
public sealed class ControlSignedThenFailedTests : IDisposable
{
    private readonly ControlBench _b = new(audit: true);
    private readonly string _signed;

    public ControlSignedThenFailedTests()
    {
        AuthApp.Record("test.prime", "x");
        _signed = Path.Combine(_b.Dir, "Raport_control_LAB-PC_20261222_1_semnat_ofiter.pdf");
        _b.Finish();
    }

    public void Dispose() => _b.Dispose();

    private (string, OfficialVerification)? Sign(OfficialVerdict verdict)
    {
        File.WriteAllText(_signed, "semnat");
        return (_signed, new OfficialVerification(verdict, verdict == OfficialVerdict.Invalid ? "fișierul a fost schimbat" : "semnătura corespunde", [], "AB", "Ofițer", "a", "b", null));
    }

    /// <summary>The error as the page gets it: thrown and caught on the way, so it says which program wrote its text (ErrorText keeps ours as it is).</summary>
    private static IOException Thrown(string text)
    {
        try { throw new IOException(text); }
        catch (IOException ex) { return ex; }
    }

    private void AssertSignatureStands(string failed)
    {
        Assert.StartsWith("Raportul a fost semnat cu certificatul calificat de pe card. ATENȚIE, după semnare nu s-au putut face: ", _b.Vm.Status);
        Assert.Contains(failed, _b.Vm.Status);
        Assert.Contains(_signed, _b.Vm.Status);
        Assert.StartsWith("Raport semnat de ofițerul de securitate", _b.Vm.OfficerStatus);
        Assert.StartsWith("Raportul semnat: " + _signed, _b.Vm.OfficerInfo);
        Assert.Contains("Semnătura rămâne pe raport", _b.Vm.OfficerInfo);
        Assert.DoesNotContain("NU a fost semnat", _b.Vm.Status + _b.Vm.OfficerStatus + _b.Vm.OfficerInfo);
        Assert.DoesNotContain("treceți-l pe procesul-verbal", _b.Vm.OfficerInfo);   // there is no code to write on the paper
    }

    [Fact]
    public void An_audit_that_cannot_be_written_after_the_signature_is_named_and_the_signature_stands()
    {
        _b.Vm.SignReportFile = _ => Sign(OfficialVerdict.Oficial);
        using (ControlBench.AuditUnwritable()) _b.Vm.SignAsOfficerCommand.Execute(null);
        AssertSignatureStands("semnarea nu a putut fi trecută în jurnalul de audit al aplicației");
        Assert.Contains("codul de ancorare de după semnare nu a fost emis", _b.Vm.Status);
        Assert.Contains("OFICIAL", _b.Vm.OfficerStatus);
    }

    [Fact]
    public void An_error_thrown_by_the_audit_after_the_signature_does_not_take_it_back()
    {
        _b.Vm.SignReportFile = _ => Sign(OfficialVerdict.Oficial);
        _b.Vm.RecordSigned = (_, _) => throw new IOException("discul este plin");
        using (ControlBench.AuditUnwritable()) _b.Vm.SignAsOfficerCommand.Execute(null);
        AssertSignatureStands("semnarea nu a putut fi trecută în jurnalul de audit al aplicației (discul este plin)");
    }

    [Fact]
    public void A_signed_report_that_could_not_be_checked_is_signed_and_not_yet_verified()
    {
        _b.Vm.SignReportFile = _ => { Sign(OfficialVerdict.Oficial); throw new SignedButNotVerifiedException(_signed, Thrown("lista de revocare nu poate fi citită")); };
        bool recorded = false;
        _b.Vm.RecordSigned = (_, _) => recorded = true;
        _b.Vm.SignAsOfficerCommand.Execute(null);
        AssertSignatureStands("verificarea semnăturii nu s-a putut face: lista de revocare nu poate fi citită");
        Assert.Contains("NU a fost încă verificată", _b.Vm.OfficerStatus);
        Assert.False(recorded);   // the audit entry carries the verdict: there is none yet
    }

    [Fact]
    public void A_failure_before_the_signed_file_says_that_nothing_was_signed()
    {
        _b.Vm.SignReportFile = _ => throw new System.Security.Cryptography.CryptographicException("codul PIN a fost refuzat");
        _b.Vm.SignAsOfficerCommand.Execute(null);
        Assert.Equal("Raportul NU a fost semnat: codul PIN a fost refuzat", _b.Vm.Status);
        Assert.DoesNotContain("Raport semnat de", _b.Vm.OfficerStatus);
        Assert.Equal("", _b.Vm.OfficerInfo);
    }

    [Fact]
    public void An_invalid_signature_is_never_presented_as_a_good_one()
    {
        _b.Vm.SignReportFile = _ => Sign(OfficialVerdict.Invalid);
        _b.Vm.SignAsOfficerCommand.Execute(null);
        Assert.StartsWith("Raportul a fost semnat, dar verificarea spune că semnătura NU este valabilă: fișierul a fost schimbat.", _b.Vm.Status);
        Assert.Contains("INVALID", _b.Vm.OfficerStatus);
    }

    [Fact]
    public void When_everything_was_done_nothing_is_named_as_failed()
    {
        _b.Vm.SignReportFile = _ => Sign(OfficialVerdict.Oficial);
        _b.Vm.SignAsOfficerCommand.Execute(null);
        Assert.Single(ControlBench.Audited(LogAnalyzer.Dfir.Auth.OperationAudit.ReportOfficerSigned));
        Assert.DoesNotContain("semnarea nu a putut fi trecută", _b.Vm.Status);
        if (!OperatingSystem.IsWindows()) return;   // the anchor code needs the traces of the installation, which only Windows has
        Assert.DoesNotContain("ATENȚIE", _b.Vm.Status);
        Assert.Contains("Cod de ancorare după semnare", _b.Vm.OfficerInfo);
    }
}
