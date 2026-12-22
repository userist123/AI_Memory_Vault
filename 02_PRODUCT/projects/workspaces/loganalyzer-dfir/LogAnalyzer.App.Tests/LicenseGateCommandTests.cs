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
    public void Hash_sets_are_neither_imported_nor_removed_and_reading_stays()
    {
        var lib = new HashSetLibrary(Path.Combine(_dir, "sets"));
        var vm = new HashSetsViewModel(lib);
        var source = Path.Combine(_dir, "a.txt");
        File.WriteAllText(source, new string('a', 64) + "\n");
        Assert.False(vm.ImportFile(source, "A").Ok);
        Assert.Contains(Refusal, vm.Status);
        Assert.False(Directory.Exists(lib.Dir));
        vm.RemoveCommand.Execute(null);
        Assert.Contains(Refusal, vm.Status);
        vm.Reload();
    }

    /// <summary>The commands whose view model or window cannot be driven here: the gate is the first statement of the method.</summary>
    [Theory]
    [InlineData("ViewModels/TransferViewModel.cs", "private void Report()", "ReportPv")]
    [InlineData("Edition/Unclassified/ContainmentViewModel.cs", "private void ExportPdf()", "ResponseHost")]
    [InlineData("Edition/Unclassified/ContainmentViewModel.cs", "private async Task RefreshBlocked()", "ResponseHost")]
    [InlineData("ViewModels/AuthViewModel.cs", "private void ToggleAccountDisabled()", "RequireWritable")]
    [InlineData("ViewModels/AuthViewModel.cs", "private void ToggleCardDisabled()", "RequireWritable")]
    [InlineData("ViewModels/AuthViewModel.cs", "private void ImportCrl()", "RequireWritable")]
    [InlineData("ViewModels/AuthViewModel.cs", "private void AcceptIntegrity()", "RequireWritable")]
    [InlineData("ViewModels/PolicyViewModel.cs", "private async Task Assess(string? mapping)", "RequireWritable")]
    [InlineData("ViewModels/PolicyViewModel.cs", "private void WithPolicy(", "RequireWritable")]
    [InlineData("Views/GenericDetailWindow.xaml.cs", "private void ExportPdf_Click(", "RequireWritable")]
    public void The_gate_is_the_first_statement(string file, string method, string gate)
    {
        var root = AppContext.BaseDirectory;
        while (root is not null && !File.Exists(Path.Combine(root, "LogAnalyzer.slnx"))) root = Path.GetDirectoryName(root);
        var code = File.ReadAllText(Path.Combine(root!, "LogAnalyzer.App", file));
        var body = code[(code.IndexOf('{', code.IndexOf(method, StringComparison.Ordinal)) + 1)..].TrimStart();
        var first = body.Split('\n')[0];
        Assert.StartsWith("if (!LogAnalyzer.Core.Services.LicenseGate.", first);
        Assert.Contains(gate, first);
    }
}
