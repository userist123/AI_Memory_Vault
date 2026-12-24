using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using LogAnalyzer.Core.Services;
using LogAnalyzer.Core.Services.Edition;
using LogAnalyzer.Dfir.HashSets;
using LogAnalyzer.UI.ViewModels;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>An expired licence is read-only: every command that writes says so and does nothing (no dialog is reached).</summary>
[Collection("LicenseGate")]
public sealed class LicenseGateCommandTests : IDisposable
{
    private const string Refusal = "Licență expirată";
    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "la-licgatecmd-" + Guid.NewGuid().ToString("N"));

    public LicenseGateCommandTests()
    {
        Directory.CreateDirectory(_dir);
        const string hw = "0123456789ABCDEF";
        var file = Path.Combine(_dir, "license.lic");
        File.WriteAllText(file, LicenseService.SignV2(_key, hw, new DateTime(2020, 1, 1), LicenseFeatures.ModuleId(StationPosture.Internet), "Unitatea X",
            LicenseFeatures.DefaultFor(StationPosture.Internet), "LIC-CMD"));
        var svc = new LicenseService([Convert.ToBase64String(_key.ExportSubjectPublicKeyInfo())], file, () => hw, StationPosture.Internet);
        svc.CheckSaved();
        LicenseGate.Configure(svc);
        Assert.True(LicenseGate.IsReadOnly);
    }

    public void Dispose()
    {
        LicenseGate.Configure(null);
        _key.Dispose();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    [Fact]
    public void Case_reports_archive_and_closure_are_refused()
    {
        var vm = new InvestigationViewModel();
        foreach (var command in new[] { vm.ExportPdfCommand, vm.ExportMaskedPdfCommand, vm.ExportMaskedTimelineCommand, vm.ExportCaseArchiveCommand })
        {
            vm.ReportStatus = "";
            command.Execute(null);
            Assert.Contains(Refusal, vm.ReportStatus);
        }
        vm.CloseCaseCommand.Execute(null);
        Assert.Contains(Refusal, vm.ClosureText);
    }

    [Fact]
    public async System.Threading.Tasks.Task Hash_sets_are_neither_imported_nor_removed_and_reading_stays()
    {
        var lib = new HashSetLibrary(Path.Combine(_dir, "sets"));
        var vm = new HashSetsViewModel(lib);
        await vm.LoadTask;   // without a dispatcher the end of the first load would race with the status this test reads
        var source = Path.Combine(_dir, "a.txt");
        File.WriteAllText(source, new string('a', 64) + "\n");
        Assert.False(vm.ImportFile(source, "A").Ok);
        Assert.Contains(Refusal, vm.Status);
        Assert.False(Directory.Exists(lib.Dir));
        vm.RemoveCommand.Execute(null);
        Assert.Contains(Refusal, vm.Status);
        vm.Reload();
    }

    [Fact]
    public void A_policy_that_would_be_imported_into_the_library_is_refused_and_a_native_file_is_only_read()
    {
        Assert.True(PolicyViewModel.OpeningWrites(_dir));
        Assert.True(PolicyViewModel.OpeningWrites("registry.pol"));
        Assert.False(PolicyViewModel.OpeningWrites("p.LAPOLICY"));
        var vm = new PolicyViewModel();   // the refusal comes before the workbench is asked to read or write
        var source = Path.Combine(_dir, "lgpo.txt");
        File.WriteAllText(source, "Computer\n");
        typeof(PolicyViewModel).GetMethod("Open", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(vm, [source]);
        Assert.Contains(Refusal, vm.Status);
    }

    /// <summary>The commands whose view model or window cannot be driven here: the gate is the first statement of the method.</summary>
    [Theory]
    [InlineData("ViewModels/TransferViewModel.cs", "private void Report()", "ReportPv")]
    [InlineData("Edition/Unclassified/ContainmentViewModel.cs", "private void ExportPdf()", "ResponseHost")]
    [InlineData("Edition/Unclassified/ContainmentViewModel.cs", "private async Task RefreshBlocked()", "ResponseHost")]
    [InlineData("ViewModels/AuthViewModel.cs", "private void ImportCa()", "RequireWritable")]
    [InlineData("ViewModels/AuthViewModel.cs", "private void AcceptIntegrity()", "RequireWritable")]
    [InlineData("ViewModels/MainViewModel.cs", "private async Task ExportAdAuditReport()", "ReportPv")]
    [InlineData("ViewModels/MainViewModel.cs", "private async Task ExportAdAuditHtmlReport()", "ReportPv")]
    [InlineData("ViewModels/MainViewModel.cs", "private async Task ExportAdAuditPdfReport()", "ReportPv")]
    [InlineData("ViewModels/PolicyViewModel.cs", "private async Task Assess(string? mapping)", "RequireWritable")]
    [InlineData("ViewModels/PolicyViewModel.cs", "private async Task DryRun()", "RequireWritable")]
    [InlineData("ViewModels/PolicyViewModel.cs", "private void WithPolicy(", "RequireWritable")]
    [InlineData("Views/GenericDetailWindow.xaml.cs", "private void ExportPdf_Click(", "RequireWritable")]
    public void The_gate_is_the_first_statement(string file, string method, string gate)
    {
        var first = Body(file, method).Split('\n')[0];
        Assert.StartsWith("if (!LogAnalyzer.Core.Services.LicenseGate.", first);
        Assert.Contains(gate, first);
    }

    /// <summary>An expired licence must never keep a lost card or a former colleague's account active, nor stop a revocation list: only giving access back is gated.</summary>
    [Fact]
    public void Protective_account_actions_are_never_stopped_by_the_licence()
    {
        foreach (var method in new[] { "private void ToggleAccountDisabled()", "private void ToggleCardDisabled()" })
        {
            var body = Body("ViewModels/AuthViewModel.cs", method);
            body = body[..body.IndexOf("[RelayCommand]", StringComparison.Ordinal)];
            Assert.Contains("if (!disable && !LogAnalyzer.Core.Services.LicenseGate.RequireWritable(", body);
            Assert.Equal(1, body.Split("LicenseGate.").Length - 1);
        }
        var crl = Body("ViewModels/AuthViewModel.cs", "private void ImportCrl()");
        Assert.DoesNotContain("LicenseGate", crl[..crl.IndexOf("[RelayCommand]", StringComparison.Ordinal)]);
    }

    private static string Body(string file, string method)
    {
        var root = AppContext.BaseDirectory;
        while (root is not null && !File.Exists(Path.Combine(root, "LogAnalyzer.slnx"))) root = Path.GetDirectoryName(root);
        var code = File.ReadAllText(Path.Combine(root!, "LogAnalyzer.App", file)).Replace("\r\n", "\n");
        var at = code.IndexOf(method, StringComparison.Ordinal);
        Assert.True(at >= 0, $"{method} nu mai există în {file}");
        return code[(code.IndexOf('{', at) + 1)..].TrimStart();
    }
}
