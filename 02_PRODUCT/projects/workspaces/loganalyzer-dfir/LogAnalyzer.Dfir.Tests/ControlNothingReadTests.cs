using LogAnalyzer.Core.Services.Edition;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Windows.Audit;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>Tester T7-5, T7-6, T7-12: a check is CONFORM only when something was read, and it names what was read.</summary>
public class ControlNothingReadTests
{
    private static readonly DateTimeOffset Now = new(2026, 9, 30, 0, 0, 0, TimeSpan.Zero);

    private static readonly string[] Sources =
    [
        "Data instalării aplicației", "Programe aprobate (amprente SHA-256)", "Conturi locale", "Politica de parole", "Politica de audit", "Setări de securitate",
        "Setări de securitate (extinse)", "Setări de securitate (stație izolată)", "Setări de securitate (reguli STIG)", "Drepturi de utilizator (LSA)", "Volume și BitLocker",
        "Arhivele jurnalului Security", "Căi spre internet (configurație locală)", "Apartenența la domeniu", "Regulile de audit ale folderelor clasificate",
        "Profiluri de rețea", "Interfețe de rețea", "Dispozitive USB (USBSTOR)",
    ];

    /// <summary>CONFORM allowed with nothing read, with the reason: N14 judges the edition of the application itself, not a fact of the station.</summary>
    private static readonly string[] ConformWithoutSources = ["N14"];

    private static StationFacts Empty(StationPosture posture, bool gaps, bool admin = true)
    {
        var f = new StationFacts { Host = "LAB-PC", PeriodStartUtc = Now.AddDays(-30), PeriodEndUtc = Now, CollectedUtc = Now, IsAdministrator = admin, Posture = posture };
        if (gaps)
            foreach (var s in Sources) f.Gaps.Add(new EvidenceGap(s, EvidenceStatus.Failed, "sursa nu răspunde", "", "", ""));
        return f;
    }

    [Theory]
    [InlineData(StationPosture.Standalone, true)]
    [InlineData(StationPosture.Standalone, false)]
    [InlineData(StationPosture.IsolatedNetwork, true)]
    [InlineData(StationPosture.Internet, true)]
    public void Nothing_read_gives_no_conform_check(StationPosture posture, bool gaps)
    {
        var conform = ControlEvaluator.Evaluate(Empty(posture, gaps)).Checks.Where(c => c.Status == ControlStatus.Conform && !ConformWithoutSources.Contains(c.Id));
        Assert.Empty(conform.Select(c => c.Id + ": " + c.Detail));
    }

    [Fact]
    public void An_administrator_is_never_told_to_run_as_administrator()
    {
        var checks = ControlEvaluator.Evaluate(Empty(StationPosture.Standalone, true)).Checks;
        Assert.Empty(checks.Where(c => (c.Detail + c.Recommendation).Contains("ca administrator și repetați", StringComparison.Ordinal)
            || c.Detail.Contains("Rulați aplicația ca administrator", StringComparison.Ordinal)
            || c.Detail.Contains("(necesită administrator)", StringComparison.Ordinal)).Select(c => c.Id + ": " + c.Detail + " | " + c.Recommendation));
        var limited = ControlEvaluator.Evaluate(Empty(StationPosture.Standalone, true, admin: false)).Checks;
        Assert.Contains(limited, c => c.Detail.Contains("Rulați aplicația ca administrator și repetați controlul", StringComparison.Ordinal));
    }

    private static StationFacts With(params (string K, string V)[] settings)
    {
        var f = Empty(StationPosture.Standalone, false);
        foreach (var (k, v) in settings) f.Settings[k] = v;
        return f;
    }

    private static ControlCheck Check(StationFacts f, string id) => Assert.Single(ControlEvaluator.Evaluate(f).Checks, c => c.Id == id);

    [Fact]
    public void No_adapter_beside_an_unread_adapter_list_is_not_conform()
    {
        Assert.Equal(ControlStatus.Nedeterminat, Check(With(("Net.AdapterCount", "0")), "N05").Status);
        var read = Check(With(("Net.AdapterCount", "0"), ("Wifi.AdapterCount", "0")), "N05");
        Assert.Equal(ControlStatus.Conform, read.Status);
        Assert.DoesNotContain("cele 0", read.Detail);
        Assert.All(read.Evidence, e => Assert.DoesNotContain("Win32_PnPEntity", e));
    }

    [Theory]
    [InlineData("P29", "Print.LogEnabled", "1")]
    [InlineData("N07", "RA.AllowToGetHelp", "0")]
    [InlineData("N08", "WinRM.State", "Stopped")]
    public void One_source_alone_missing_is_not_conform(string id, string key, string value) =>
        Assert.NotEqual(ControlStatus.Conform, Check(With((key, value)), id).Status);

    [Fact]
    public void Right_held_by_nobody_is_said_so()
    {
        var c = Check(With(("UserRights.SeTcbPrivilege", "(niciunul)"), ("UserRights.SeCreateTokenPrivilege", "(niciunul)"), ("UserRights.SeDebugPrivilege", "(niciunul)")), "P42");
        Assert.DoesNotContain("doar grupului Administrators", c.Detail);
    }
}
