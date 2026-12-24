using System.IO;
using System.Reflection;
using LogAnalyzer.Core.Services;
using LogAnalyzer.Dfir.Auth;
using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Policy;
using LogAnalyzer.Dfir.Reporting;
using LogAnalyzer.Dfir.Windows.Audit;
using LogAnalyzer.UI.Services;
using LogAnalyzer.UI.ViewModels;

namespace LogAnalyzer.App.Tests;

/// <summary>
/// A control that was run, in a case in a temporary folder: what the buttons of „Control stație” need without a card, a dialog or the station itself.
/// With <c>audit: true</c> the application's sealed audit is a real one, also in that folder. Only for tests in a collection that runs alone.
/// </summary>
internal sealed class ControlBench : IDisposable
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    private readonly string? _header = StationControlViewModel.ReportHeaderPath;
    private readonly Func<string, IReadOnlyList<string>, StationControlViewModel.ExportDestinationAnswer> _confirm = StationControlViewModel.ConfirmExportDestination;
    private readonly bool _required = OperatorIdentity.AuthenticationRequired;
    private readonly IPolicyApprovalLedger? _ledger = PolicyApprovals.Ledger;
    private readonly Func<string, OperationAudit.ExportMedium>? _medium;
    private static readonly FieldInfo Service = typeof(AuthApp).GetField("_service", BindingFlags.Static | BindingFlags.NonPublic)!;
    private readonly object? _service = Service.GetValue(null);
    private readonly Func<string, string, bool>? _sink = CollectorExec.Sink;
    private readonly bool _audit;

    public string Dir { get; } = Path.Combine(Path.GetTempPath(), "la-control-" + Guid.NewGuid().ToString("N"));
    public StationControlViewModel Vm { get; }
    /// <summary>The PDF files written in the case, oldest first.</summary>
    public List<string> Reports { get; } = [];

    public ControlBench(bool audit = false)
    {
        Directory.CreateDirectory(Dir);
        LicenseGate.Configure(null);
        _audit = audit;
        if (audit)
        {
            AuthApp.Initialize(Path.Combine(Dir, "auth"));
            System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(typeof(ExportAudit).TypeHandle);
            _medium = OperationAudit.MediumOf;
            if (!OperatingSystem.IsWindows()) OperationAudit.MediumOf = null;   // which disk a file is on is asked from Windows
        }
        StationControlViewModel.ReportHeaderPath = Path.Combine(Dir, "report_header.json");
        ReportHeaderProfile.Save(new ReportHeaderProfile { Unit = "U.M. 01234", InspectorFunction = "ofițer" }, StationControlViewModel.ReportHeaderPath);
        var ws = CaseWorkspace.Create(Path.Combine(Dir, "case"), new CaseInfo { CaseId = "CASE-CTRL", Name = "control", CreatedAtUtc = DateTimeOffset.UtcNow,
            Scope = new CaseScope { Purpose = "test", PeriodFromUtc = DateTimeOffset.UtcNow.AddDays(-30), PeriodToUtc = DateTimeOffset.UtcNow, SystemsInScope = ["LAB-PC"], Approver = "approver-1",
                                    LegalBasis = LegalBasis.Incident, Network = NetworkCategory.StandalonePc, Classification = ClassificationLevel.Unclassified } });
        Vm = new StationControlViewModel { ReportCase = () => ws };
        Vm.SaveReportFiles = (_, _, _, notes, _, _, _, _, _) =>
        {
            var pdf = Path.Combine(Dir, $"Raport_control_LAB-PC_20261222_{Reports.Count + 1}.pdf");
            File.WriteAllText(pdf, "raport: " + notes);
            Reports.Add(pdf);
            return (Path.ChangeExtension(pdf, ".json"), pdf);
        };
    }

    public object? Field(string name) => typeof(StationControlViewModel).GetField(name, Private)!.GetValue(Vm);
    public void Set(string name, object? value) => typeof(StationControlViewModel).GetField(name, Private)!.SetValue(Vm, value);
    public bool HasControl => Field("_report") is not null;

    /// <summary>What a finished run leaves on the page: its report and one row of measures per NECONFORM check.</summary>
    public void Finish(params string[] neconform)
    {
        var at = DateTimeOffset.UtcNow;
        var r = new ControlReport { Facts = new StationFacts { Host = "LAB-PC", CollectedUtc = at, PeriodStartUtc = at.AddDays(-30) } };
        foreach (var id in neconform) r.Checks.Add(new ControlCheck(id, "Parole", "Verificarea " + id, ControlStatus.Neconform, "", [], ""));
        Set("_report", r);
        typeof(StationControlViewModel).GetMethod("RebuildCorrectiveActions", Private)!.Invoke(Vm, null);
    }

    /// <summary>The audit cannot be written until this is disposed: a folder is in the place of its file (refused at once, without the wait for a locked file).</summary>
    public static IDisposable AuditUnwritable() => new Blocked(AuthApp.Service.AuditPath);

    private sealed class Blocked : IDisposable
    {
        private readonly string _path;
        public Blocked(string path) { _path = path; File.Move(path, path + ".aside"); Directory.CreateDirectory(path); }
        public void Dispose() { Directory.Delete(_path); File.Move(_path + ".aside", _path); }
    }

    public static List<string> Audited(string ev) =>
        LogAnalyzer.Dfir.IO.Json.ReadLines<AuthAuditEntry>(AuthApp.Service.AuditPath).Where(e => e.Event == ev).Select(e => e.Detail).ToList();

    public void Dispose()
    {
        StationControlViewModel.ReportHeaderPath = _header;
        StationControlViewModel.ConfirmExportDestination = _confirm;
        if (_audit)
        {
            // the tests that run after this one must not write (and so make again) the audit of a folder that is deleted here
            Service.SetValue(null, _service);
            CollectorExec.Sink = _sink;
            OperationAudit.MediumOf = _medium;
        }
        OperatorIdentity.AuthenticationRequired = _required;   // AuthApp.Initialize sets process-wide gates: put them back
        PolicyApprovals.Ledger = _ledger;
        try { Directory.Delete(Dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
