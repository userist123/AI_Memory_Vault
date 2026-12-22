using System.IO;
using System.Reflection;
using LogAnalyzer.Core.Services;
using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.Registers;
using LogAnalyzer.Dfir.Reporting;
using LogAnalyzer.Dfir.Windows.Audit;
using LogAnalyzer.UI.Services;
using LogAnalyzer.UI.ViewModels;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>What is refused before a signature or before a signed register is used, and the reason that is said (review M3, point 8).</summary>
[Collection("LicenseGate")]
public sealed class SignedExportRefusalsTests : IDisposable
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "la-refusals-" + Guid.NewGuid().ToString("N"));
    private readonly OfficerStore _damaged, _none;
    private readonly SignedMediaRegisterStore _store;
    private readonly string _unread = UnreadControlInputs.Sentence(UnreadControlInputs.Officers, "x").Split('(')[0];

    public SignedExportRefusalsTests()
    {
        Directory.CreateDirectory(_dir);
        LicenseGate.Configure(null);
        var path = Path.Combine(_dir, "officers.json");
        File.WriteAllText(path, "{ nu e json");
        _damaged = new OfficerStore(path);
        _none = new OfficerStore(Path.Combine(_dir, "lipsa.json"));
        _store = new SignedMediaRegisterStore(Path.Combine(_dir, "media"));
    }

    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private string Case(bool register, bool signature)
    {
        var root = Path.Combine(_dir, "caz-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var file = Path.Combine(root, SignedMediaRegister.FileName(1));
        if (register) File.WriteAllText(file, "{}");
        if (signature) File.WriteAllText(file + SignedMediaRegister.SignatureExtension, "nu este o semnătură");
        return root;
    }

    // ---- the signed register of a case ----

    [Fact]
    public void A_case_without_a_register_has_none_whatever_the_officer_list_says()
    {
        Assert.Null(MediaRegisterFlows.FromCase(Case(register: false, signature: false), _store, _none));
        Assert.Null(MediaRegisterFlows.FromCase(Case(register: false, signature: false), _store, _damaged));
        Assert.Null(MediaRegisterFlows.FromCase(Path.Combine(_dir, "nu-exista"), _store, _none));
    }

    [Fact]
    public void A_register_without_its_signature_or_with_a_wrong_one_is_not_used_and_the_reason_is_said()
    {
        var unsigned = MediaRegisterFlows.FromCase(Case(register: true, signature: false), _store, _none)!;
        Assert.False(unsigned.Active.Usable);
        Assert.Contains("NU este folosit", unsigned.Note);
        Assert.Contains("lipsește semnătura", unsigned.Note);
        var wrong = MediaRegisterFlows.FromCase(Case(register: true, signature: true), _store, _none)!;
        Assert.False(wrong.Active.Usable);
        Assert.Contains("NU este folosit", wrong.Note);
    }

    [Fact]
    public void An_unread_officer_list_is_the_reason_not_an_unknown_signer()
    {
        var r = MediaRegisterFlows.FromCase(Case(register: true, signature: true), _store, _damaged)!;
        Assert.False(r.Active.Usable);
        Assert.Contains("NU este folosit", r.Note);
        Assert.Contains(_unread, r.Note);
        Assert.Contains(_unread, r.Active.Problem);
    }

    // ---- „Semnează și exportă” the media register ----

    private SignedMediaRegisterViewModel Register(OfficerStore officers) => new(_store, () => []) { OfficerList = officers };

    [Fact]
    public void An_empty_draft_is_not_signed()
    {
        var vm = Register(_none);
        vm.SignAndExportCommand.Execute(null);
        Assert.Equal("Ciorna este goală: apăsați întâi „Înrolează mediile conectate”.", vm.Status);
        Assert.Equal("", vm.Result);
    }

    [Fact]
    public void The_register_is_not_signed_while_the_officer_list_cannot_be_read()
    {
        var vm = Register(_damaged);
        vm.Draft.Add(new MediaEnrollmentRow(new SignedMediaEntry { InventoryNumber = "INV-1", UsbSerial = "TEST0001", VidPid = "0000:0001", Classification = "NECLASIFICAT", Holder = "titular" }, isNew: true));
        vm.SignAndExportCommand.Execute(null);
        Assert.StartsWith("Registrul NU a fost semnat. " + _unread, vm.Status);
        Assert.Single(vm.Draft);                 // what was typed stays
        Assert.False(_store.Installed() is not null, "nothing was installed");
    }

    [Fact]
    public void A_register_with_missing_data_is_refused_before_the_card_is_asked_for()
    {
        var vm = Register(_none);
        vm.Draft.Add(new MediaEnrollmentRow(new SignedMediaEntry { UsbSerial = "TEST0001", VidPid = "0000:0001" }, isNew: true));
        vm.SignAndExportCommand.Execute(null);
        Assert.StartsWith("Registrul nu poate fi semnat: ", vm.Status);
        Assert.Single(vm.Draft);
    }

    // ---- the signed report of the reconciliation between stations ----

    [Fact]
    public void The_reconciliation_report_needs_a_reconciliation()
    {
        var vm = new CrossStationViewModel { OfficerList = _none };
        vm.ExportSignedReportCommand.Execute(null);
        Assert.Equal("Faceți întâi confruntarea.", vm.Status);
    }

    [Fact]
    public void The_reconciliation_report_is_not_written_while_the_officer_list_cannot_be_read()
    {
        var vm = new CrossStationViewModel { OfficerList = _damaged };
        var settings = new CrossStationSettings { FromUtc = DateTimeOffset.UtcNow.AddDays(-1), ToUtc = DateTimeOffset.UtcNow };
        typeof(CrossStationViewModel).GetField("_settings", Private)!.SetValue(vm, settings);
        typeof(CrossStationViewModel).GetField("_result", Private)!.SetValue(vm, CrossStationReconciliation.Run([], null, "", settings));
        vm.ExportSignedReportCommand.Execute(null);
        Assert.StartsWith("Raportul NU a fost scris. " + _unread, vm.Status);
    }
}
