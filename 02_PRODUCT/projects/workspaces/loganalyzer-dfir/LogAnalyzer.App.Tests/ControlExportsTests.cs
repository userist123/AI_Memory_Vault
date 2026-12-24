using System.IO;
using System.Security.Cryptography;
using LogAnalyzer.Dfir.Auth;
using LogAnalyzer.Dfir.Reporting;
using LogAnalyzer.Dfir.Windows.Audit;
using LogAnalyzer.UI.Services;
using LogAnalyzer.UI.ViewModels;
using Xunit;
using Answer = LogAnalyzer.UI.ViewModels.StationControlViewModel.ExportDestinationAnswer;

namespace LogAnalyzer.App.Tests;

/// <summary>„Salvează o copie…” and „Exportă pentru ofițer”: what is written, what is refused, and what the page says about it.</summary>
[Collection("Global authentication state")]
public sealed class ControlExportsTests : IDisposable
{
    private readonly ControlBench _b = new(audit: true);
    private readonly string _stick;

    public ControlExportsTests()
    {
        AuthApp.Record("test.prime", "x");
        _stick = Path.Combine(_b.Dir, "stick");
        Directory.CreateDirectory(_stick);
        _b.Finish();
    }

    public void Dispose() => _b.Dispose();

    private static string Sha(string file) => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(file)));
    private static List<string> Written() => ControlBench.Audited(OperationAudit.ExportUnmasked).Where(d => d.Contains("phase=written", StringComparison.Ordinal)).ToList();
    private string SavedReport()
    {
        _b.Vm.SaveReportCommand.Execute(null);
        return _b.Reports.Single();
    }

    // ---- „Salvează o copie…” ----

    [Fact]
    public void A_copy_goes_with_its_signature_file_and_is_in_the_audit()
    {
        var pdf = SavedReport();
        File.WriteAllText(ReportSignature.SigPath(pdf), "semnătura");
        var copy = Path.Combine(_stick, "copie.pdf");
        _b.Vm.PickReportCopy = _ => copy;
        _b.Vm.SaveReportCopyCommand.Execute(null);
        Assert.Equal(File.ReadAllText(pdf), File.ReadAllText(copy));
        Assert.Equal("semnătura", File.ReadAllText(ReportSignature.SigPath(copy)));
        Assert.Contains(copy, _b.Vm.Status);
        Assert.Contains(Written(), d => d.Contains("sha256=" + Sha(copy), StringComparison.Ordinal));
        Assert.Single(_b.Reports);                              // the saved report was copied, not made again
    }

    [Fact]
    public void A_copy_after_a_change_is_of_a_new_report_never_of_the_old_one()
    {
        SavedReport();
        _b.Vm.Notes = "schimbat după salvare";
        var copy = Path.Combine(_stick, "copie.pdf");
        _b.Vm.PickReportCopy = _ => copy;
        _b.Vm.SaveReportCopyCommand.Execute(null);
        Assert.Equal(2, _b.Reports.Count);
        Assert.Equal("raport: schimbat după salvare", File.ReadAllText(copy));
    }

    [Fact]
    public void A_copy_is_refused_when_the_audit_cannot_be_written()
    {
        SavedReport();
        var copy = Path.Combine(_stick, "copie.pdf");
        _b.Vm.PickReportCopy = _ => copy;
        using (ControlBench.AuditUnwritable()) _b.Vm.SaveReportCopyCommand.Execute(null);
        Assert.StartsWith("Copia nu a fost salvată: Exportul nu s-a făcut: jurnalul de audit nu poate fi scris", _b.Vm.Status);
        Assert.Empty(Directory.GetFiles(_stick));
    }

    [Fact]
    public void A_copy_that_cannot_be_written_is_said_and_the_report_stays()
    {
        var pdf = SavedReport();
        _b.Vm.PickReportCopy = _ => Path.Combine(_stick, "scos", "copie.pdf");   // the medium was pulled out after the dialog
        _b.Vm.SaveReportCopyCommand.Execute(null);
        Assert.StartsWith("Copia nu a fost salvată: ", _b.Vm.Status);
        Assert.EndsWith("Raportul din caz a rămas neschimbat.", _b.Vm.Status);
        Assert.True(File.Exists(pdf));
        Assert.Contains(ControlBench.Audited(OperationAudit.ExportUnmasked), d => d.Contains("phase=failed", StringComparison.Ordinal));
    }

    [Fact]
    public void The_report_of_the_case_is_not_its_own_copy_and_a_closed_dialog_writes_nothing()
    {
        var pdf = SavedReport();
        var before = File.ReadAllText(pdf);
        _b.Vm.PickReportCopy = p => p;
        _b.Vm.SaveReportCopyCommand.Execute(null);
        Assert.StartsWith("Copia nu a fost salvată: locul ales este chiar raportul din caz.", _b.Vm.Status);
        Assert.Equal(before, File.ReadAllText(pdf));
        _b.Vm.PickReportCopy = _ => null;
        _b.Vm.SaveReportCopyCommand.Execute(null);
        Assert.Empty(ControlBench.Audited(OperationAudit.ExportUnmasked));
    }

    // ---- „Exportă pentru ofițer” ----

    private (string Folder, IReadOnlyList<string> Files) Export(Func<string, IReadOnlyList<string>, Answer>? answer = null)
    {
        (string, IReadOnlyList<string>) shown = ("", []);
        _b.Vm.OfficerExportRoot = _ => _stick;
        StationControlViewModel.ConfirmExportDestination = (folder, files) => { shown = (folder, files); return answer?.Invoke(folder, files) ?? Answer.Export; };
        _b.Vm.ExportForOfficerCommand.Execute(null);
        return shown;
    }

    [Fact]
    public void The_folder_for_the_officer_has_every_file_that_was_confirmed_and_each_is_in_the_audit()
    {
        var pdf = SavedReport();
        File.WriteAllText(ReportSignature.SigPath(pdf), "semnătura");
        File.WriteAllText(Path.ChangeExtension(pdf, null) + "_semnat_ofiter_1.pdf", "raportul semnat");
        var (_, files) = Export();
        var folder = Assert.Single(Directory.GetDirectories(_stick));
        Assert.StartsWith("Export pentru ofițer făcut în " + folder, _b.Vm.Status);
        // every line shown before the export names a file or a folder that is there
        foreach (var name in files.Select(f => f.Split(" — ")[0])) Assert.True(Path.Exists(Path.Combine(folder, name)), $"„{name}” was confirmed and is missing: {string.Join(", ", Directory.GetFileSystemEntries(folder))}");
        Assert.Equal(6, files.Count);                           // report, its signature file, the signed report, the STIG list, the log, the readme
        Assert.DoesNotContain(files, f => f.Contains("încă nesemnat", StringComparison.Ordinal));
        var written = Written();
        foreach (var f in Directory.GetFiles(folder, "*", SearchOption.AllDirectories))
            Assert.Contains(written, d => d.Contains("sha256=" + Sha(f), StringComparison.Ordinal));
        Assert.Single(ControlBench.Audited(OperationAudit.AnchorExported));
        Assert.Contains(Path.GetFileName(pdf), File.ReadAllText(Path.Combine(folder, OfficerExport.ReadmeFile)));
    }

    [Fact]
    public void A_report_the_officer_has_not_signed_is_named_as_unsigned_before_the_export_and_in_the_folder()
    {
        var (_, files) = Export();
        Assert.Contains("încă nesemnat de ofițer", files[0]);
        Assert.Contains("încă nesemnat de ofițer", File.ReadAllText(Path.Combine(Directory.GetDirectories(_stick).Single(), OfficerExport.ReadmeFile)));
    }

    [Fact]
    public void Giving_up_writes_nothing_and_another_folder_is_asked_for_when_wanted()
    {
        Export((_, _) => Answer.Cancel);
        Assert.Equal("Exportul pentru ofițer a fost anulat; nu s-a scris nimic.", _b.Vm.Status);
        Assert.Empty(Directory.GetFileSystemEntries(_stick));

        var other = Path.Combine(_b.Dir, "alt-stick");
        Directory.CreateDirectory(other);
        var shown = new List<string>();
        _b.Vm.OfficerExportRoot = another => another ? other : _stick;
        StationControlViewModel.ConfirmExportDestination = (folder, _) => { shown.Add(folder); return shown.Count == 1 ? Answer.ChooseAnother : Answer.Export; };
        _b.Vm.ExportForOfficerCommand.Execute(null);
        Assert.Equal([_stick, other], shown.Select(Path.GetDirectoryName));   // the new place is shown before anything is written there
        Assert.Empty(Directory.GetFileSystemEntries(_stick));
        Assert.Single(Directory.GetDirectories(other));
    }

    [Fact]
    public void Nothing_is_written_for_the_officer_when_the_audit_cannot_be_written()
    {
        SavedReport();
        using (ControlBench.AuditUnwritable()) Export();
        Assert.StartsWith("Pentru ofițer nu s-a scris nimic. Exportul nu s-a făcut: jurnalul de audit nu poate fi scris", _b.Vm.Status);
        Assert.Empty(Directory.GetFileSystemEntries(_stick));
        Assert.Equal("", _b.Vm.OfficerInfo);
    }

    [Fact]
    public void An_export_that_stops_half_way_says_that_the_folder_must_not_be_handed_over()
    {
        var pdf = SavedReport();
        var signed = Path.ChangeExtension(pdf, null) + "_semnat_ofiter_1.pdf";
        File.WriteAllText(signed, "raportul semnat");
        Export((_, _) => { File.Delete(signed); return Answer.Export; });   // gone between the question and the copy
        var folder = Assert.Single(Directory.GetDirectories(_stick));
        Assert.StartsWith("Exportul pentru ofițer s-a oprit: ", _b.Vm.Status);
        Assert.Contains($"Folderul {folder} este incomplet: nu îl predați ofițerului", _b.Vm.Status);
        Assert.False(File.Exists(Path.Combine(folder, OfficerExport.ReadmeFile)));
        Assert.Equal("", _b.Vm.OfficerInfo);
    }
}
