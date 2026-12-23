using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Core.Services.Edition;
using LogAnalyzer.Infrastructure.Services;
using LogAnalyzer.UI.ViewModels;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>T16-3 in an edition for a network: nothing found in the log of a workstation is not „none”, because only a domain controller writes the events that show these signs.</summary>
[Collection(GlobalStateCollection.Name)]     // the edition is one for the whole process
public sealed class SessionReportDomainSignsTests : IDisposable
{
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "la-signs-" + Guid.NewGuid().ToString("N"));

    public SessionReportDomainSignsTests()
    {
        StationPostureContext.ResetForTests();
        StationPostureContext.Initialize(StationPosture.IsolatedNetwork);
    }

    public void Dispose()
    {
        StationPostureContext.ResetForTests();
        if (!Directory.Exists(_dir)) return;
        foreach (var file in Directory.EnumerateFiles(_dir)) File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(_dir, true);
    }

    private static ParsedEvent Event(int id) => new()
    {
        EventId = id, TimeCreated = new DateTime(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc).AddSeconds(id), Level = "Information", ProviderName = "Microsoft-Windows-Security-Auditing", MachineName = "LAB-PC", Message = "-",
    };

    [Fact]
    public void Signs_that_could_not_be_found_in_the_loaded_log_are_not_said_to_be_none()
    {
        var db = new DatabaseService(_dir, [.. Enumerable.Range(1, 32).Select(i => (byte)i)]);
        db.InitializeDatabase();
        var vm = (MainViewModel)RuntimeHelpers.GetUninitializedObject(typeof(MainViewModel));
        void Set(string field, object value) => (typeof(MainViewModel).GetField(field, Hidden) ?? throw new MissingFieldException(field)).SetValue(vm, value);
        object? Call(string method) => typeof(MainViewModel).GetMethod(method, Hidden)!.Invoke(vm, null);
        Set("_databaseService", db);
        Set("_workspaceGate", new SemaphoreSlim(1, 1));
        Set("_toWindow", (Action<Action>)(_ => { }));
        Set("_workspaceSourceLine", MainViewModel.NoCaseSourceLine);
        Set("_securityLogRead", true);
        vm.KerberosFindings = [];
        string Told()
        {
            ((IDisposable)Call("HoldDataForExport")!).Dispose();
            return string.Join("\n", (IReadOnlyList<string>)Call("SessionScope")!);
        }

        db.SaveEvents([Event(4688)]);
        Assert.Contains(MainViewModel.NoKerberosEvents, Told());

        vm.KerberosFindings.Add(new KerberosAdFinding { AttackType = "Replicare", Severity = "High" });     // seen in another event of the controller
        Assert.DoesNotContain(MainViewModel.NoKerberosEvents, Told());
        Assert.Contains("cu severitate ridicată. Nu este în lista alertelor; se vede în aplicație pe pagina „Active Directory”.", Told());

        vm.KerberosFindings.Clear();
        db.SaveEvents([Event(4769)]);
        Assert.DoesNotContain("(Kerberos)", Told());
    }
}
