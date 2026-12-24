using Xunit;
using LogAnalyzer.Core.Services.Edition;
using LogAnalyzer.Dfir.Windows.Audit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>T1-9: one source that fails leaves its checks NEDETERMINAT with a reason; the control goes on to the report.</summary>
public class ControlBrokenSourceTests
{
    private static StationFacts Facts() => new()
    {
        PeriodStartUtc = DateTimeOffset.UtcNow.AddDays(-30), PeriodEndUtc = DateTimeOffset.UtcNow,
        IsAdministrator = true, Posture = StationPosture.Standalone,
    };

    public static TheoryData<Exception> Failures => new()
    {
        new System.ComponentModel.Win32Exception(5), new PlatformNotSupportedException("x"), new NotSupportedException("x"), new TypeLoadException("x"),
        new DllNotFoundException("x"), new TimeoutException("x"), new NullReferenceException(), new System.Runtime.InteropServices.COMException("x"),
        new System.Net.NetworkInformation.NetworkInformationException(5), new TypeInitializationException("T", new InvalidOperationException("x")),
    };

    [Theory]
    [MemberData(nameof(Failures))]
    public void Whatever_a_source_throws_becomes_its_gap(Exception error)
    {
        var f = Facts();
        StationFactCollector.Try(f, "Interfețe de rețea", () => throw error);
        var gap = Assert.Single(f.Gaps);
        Assert.Equal("Interfețe de rețea", gap.Artifact);
        Assert.NotEmpty(gap.Reason);
        Assert.NotEmpty(ControlEvaluator.Evaluate(f).Checks);
    }

    [Fact]
    public void A_cancelled_control_is_still_cancelled() =>
        Assert.Throws<OperationCanceledException>(() => StationFactCollector.Try(Facts(), "x", () => throw new OperationCanceledException()));

    [Fact]
    public void A_refused_registry_branch_leaves_only_its_own_setting_unread()
    {
        var f = Facts();
        StationFactCollector.Setting(f, "USBSTOR.Start", @"SYSTEM\USBSTOR\Start", () => throw new System.Security.SecurityException("Requested registry access is not allowed."));
        StationFactCollector.Setting(f, "RemovableStorage.DenyAll", @"x\Deny_All", () => null);
        StationFactCollector.Setting(f, "UAC.EnableLUA", @"x\EnableLUA", () => "1");
        Assert.False(f.Settings.ContainsKey("USBSTOR.Start"));
        Assert.Equal("1", f.Settings["UAC.EnableLUA"]);
        f.ApprovedTransferMedia = ["hârtie"];
        var p14 = Assert.Single(ControlEvaluator.Evaluate(f).Checks, c => c.Id == "P14");
        Assert.Equal(ControlStatus.Nedeterminat, p14.Status);
        Assert.DoesNotContain("este permisă", p14.Detail);
    }

    [Fact]
    public void A_refused_SMB_client_value_does_not_give_CONFORM()
    {
        var f = Facts();
        f.Settings["SMB1.Server"] = "0";
        StationFactCollector.Setting(f, "SMB1.ClientDriverStart", @"SYSTEM\CurrentControlSet\Services\mrxsmb10\Start", () => throw new UnauthorizedAccessException());
        Assert.Equal(ControlStatus.Nedeterminat, Assert.Single(ControlEvaluator.Evaluate(f).Checks, c => c.Id == "P12").Status);
    }

    [Fact]
    public void Unlisted_interfaces_are_not_reported_as_none_active()
    {
        var f = Facts();
        f.Coverage.Add(new ChannelCoverage("Microsoft-Windows-NetworkProfile/Operational", DateTimeOffset.UtcNow.AddDays(-60), 0, true, ""));
        StationFactCollector.Try(f, "Interfețe de rețea", () => throw new System.Net.NetworkInformation.NetworkInformationException(5));
        var n01 = Assert.Single(ControlEvaluator.Evaluate(f).Checks, c => c.Id == "N01");
        Assert.Equal(ControlStatus.Nedeterminat, n01.Status);
        Assert.DoesNotContain("nicio interfață activă acum", n01.Detail);
    }

    /// <summary>Every source of the collector runs inside Try: a new unguarded read would end the whole control again.</summary>
    [Theory]
    [InlineData("AppInstallTraces.ReadInstall()")]
    [InlineData("AuditPolicy.Query()")]
    [InlineData("ReadFolderAudits(classifiedFolders)")]
    [InlineData("ClassifiedFactCollector.ClassifiedEventFilter(")]
    [InlineData("ReadAccounts()")]
    [InlineData("LocalPasswordPolicy.Query()")]
    [InlineData("ReadSettings(facts)")]
    [InlineData("ReadVolumes(facts)")]
    [InlineData("EgressPathCollector.Collect(")]
    [InlineData("ReadNetworkProfiles()")]
    [InlineData("ReadConnectedInterfaces()")]
    [InlineData("ReadUsbStor()")]
    [InlineData("DeviceInventory.Collect()")]
    public void Each_source_call_is_guarded(string call)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "LogAnalyzer.Dfir.Windows", "Audit", "StationFacts.cs"))) dir = dir.Parent;
        Assert.NotNull(dir);
        var source = File.ReadAllText(Path.Combine(dir!.FullName, "LogAnalyzer.Dfir.Windows", "Audit", "StationFacts.cs")).Replace("\r\n", "\n");
        var body = source[source.IndexOf("public static StationFacts Collect(", StringComparison.Ordinal)..source.IndexOf("public static void Try(", StringComparison.Ordinal)];
        var at = body.IndexOf(call, StringComparison.Ordinal);
        Assert.True(at >= 0, call);
        var before = body[..at];
        var guard = before.LastIndexOf("Try(facts,", StringComparison.Ordinal);
        Assert.True(guard >= 0, call);
        var between = before[guard..];
        // still inside that Try: on its line, or in its block that has not been closed
        Assert.True(!between.Contains('\n') || between.Count(c => c == '{') > between.Count(c => c == '}'), call);
    }
}
