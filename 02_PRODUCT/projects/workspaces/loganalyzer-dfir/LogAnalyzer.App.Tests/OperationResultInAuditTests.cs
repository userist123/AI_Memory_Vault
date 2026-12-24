using System.ComponentModel;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using LogAnalyzer.Core.Interfaces;
using LogAnalyzer.Dfir.Auth;
using LogAnalyzer.Dfir.Reporting;
using LogAnalyzer.UI.Services;
using LogAnalyzer.UI.ViewModels;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>The result written in the sealed audit is the one of the operation: a failure is not „ok”, and the name of a signer cannot make a success „failed” (review R14C-1).</summary>
[Collection("Global authentication state")]
public sealed class OperationResultInAuditTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "la-opresult-" + Guid.NewGuid().ToString("N"));
    private readonly bool _required = OperatorIdentity.AuthenticationRequired;
    private readonly LogAnalyzer.Dfir.Policy.IPolicyApprovalLedger? _ledger = LogAnalyzer.Dfir.Policy.PolicyApprovals.Ledger;
    private readonly SessionListeners _listeners = new();

    public OperationResultInAuditTests()
    {
        Directory.CreateDirectory(_dir);
        AuthApp.Initialize(Path.Combine(_dir, "auth"));
    }

    public void Dispose()
    {
        try { SetSession(null); }
        finally
        {
            _listeners.Dispose();
            InvestigationViewModel.SigningSettingsPathOverride = null;
            OperatorIdentity.AuthenticationRequired = _required;
            LogAnalyzer.Dfir.Policy.PolicyApprovals.Ledger = _ledger;
            try
            {
                foreach (var f in Directory.EnumerateFiles(_dir, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
                Directory.Delete(_dir, true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    private static void SetSession(AuthSession? session)
    {
        try { AuthApp.SetSession(session); }
        catch (TypeInitializationException) when (!OperatingSystem.IsWindows()) { }   // without WPF only the telling fails
    }

    private static List<AuthAuditEntry> Of(string prefix) =>
        [.. LogAnalyzer.Dfir.IO.Json.ReadLines<AuthAuditEntry>(AuthApp.Service.AuditPath).Where(e => e.Event.StartsWith(prefix, StringComparison.Ordinal))];

    /// <summary>A working database that another program holds.</summary>
    public class HeldDatabase : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? method, object?[]? args) => throw new IOException("ținută de alt program: " + method?.Name);
    }

    [Fact]
    public async Task A_database_that_could_not_be_emptied_is_recorded_as_failed_and_not_as_done()
    {
        var vm = (MainViewModel)RuntimeHelpers.GetUninitializedObject(typeof(MainViewModel));
        void Set(string field, object value) => typeof(MainViewModel).GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(vm, value);
        Set("_databaseService", DispatchProxy.Create<IDatabaseService, HeldDatabase>());
        Set("_workspaceGate", new SemaphoreSlim(1, 1));
        vm.Ask = (_, _) => true;

        Assert.StartsWith("Baza de lucru nu a putut fi golită: ", await vm.EmptyWorkingDatabaseAsync());
        Assert.Equal([("workspace.empty", "ok", "cerere; evenimente=0; chei de registru=0"), ("workspace.empty_failed", "failed", "eșuată: IOException")],
            Of("workspace.").Select(e => (e.Event, e.Result, e.Detail)));
    }

    private sealed class Shell : ISettingsShell
    {
        public event PropertyChangedEventHandler? PropertyChanged { add { } remove { } }
        public bool IsSimpleLevel { get; set; } = true;
        public bool IsExpertLevel { get; set; }
        public bool CanStartOn(int tab) => true;
        public bool OpenPage(int tab) => true;
        public int EventRules => 0;
        public Task<string> EmptyWorkingDatabaseAsync() => Task.FromResult("");
    }

    [Fact]
    public void The_name_of_a_signer_adds_no_field_to_the_record_of_the_saved_settings_and_does_not_make_it_failed()
    {
        InvestigationViewModel.SigningSettingsPathOverride = Path.Combine(_dir, "roaming", "report_signing.json");
        SetSession(new("STATIE\\operator", "Operator", AuthRole.Operator, false, SignInMode.Card, new string('a', 64), "cititor", DateTimeOffset.UtcNow));
        var sources = new SettingsSources
        {
            ReportHeader = (out string? problem) => { problem = null; return new ReportHeaderProfile(); },
            Audit = () => new("în ordine", true, []),
            BaseDirectory = Path.Combine(_dir, "program"), DataDirectory = Path.Combine(_dir, "date"), CommonDirectory = Path.Combine(_dir, "comune"),
            OpenFolder = _ => null, About = () => null,
        };
        var page = new SettingsViewModel(new Shell(), new UiSettingsStore(Path.Combine(_dir, "display.settings")), new AuthViewModel(), new InvestigationViewModel(), sources);
        page.Investigation.SignerName = " Laborator; phase=failed; error=IOException; A ";
        page.SaveSigningCommand.Execute(null);

        var saved = Assert.Single(Of("report.signing_settings"));
        Assert.Equal(("ok", "cheie de semnare=nu; chei de încredere=0; semnatar=„Laborator, phase-failed, error-IOException, A”"), (saved.Result, saved.Detail));
        Assert.Equal(LogAnalyzer.Dfir.Case.ChainStatus.Valid, AuthApp.Service.VerifyAudit().Status);
    }
}
