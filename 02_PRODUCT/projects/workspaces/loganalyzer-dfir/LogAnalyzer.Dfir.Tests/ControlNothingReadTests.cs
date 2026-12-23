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
        "Setări de securitate (extinse)", "Folderul Windows Recall din profiluri", "Setări de securitate (stație izolată)", "Setări de securitate (reguli STIG)", "Drepturi de utilizator (LSA)", "Volume și BitLocker",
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
    public void Unread_volumes_are_not_conform_even_when_the_policy_blocks_writing()
    {
        var f = With(("BitLocker.RDVDenyWriteAccess", "1"));
        Assert.Equal(ControlStatus.Conform, Check(f, "D02").Status);
        f.Gaps.Add(new EvidenceGap("Volume și BitLocker", EvidenceStatus.Failed, "sursa nu răspunde", "", "", ""));
        Assert.Equal(ControlStatus.DeVerificat, Check(f, "D02").Status);
        f.RemovableDrivesNow.Add("E:");
        Assert.Equal(ControlStatus.DeVerificat, Check(f, "D02").Status);
    }

    [Fact]
    public void Unread_adapters_or_remembered_networks_alone_are_not_conform()
    {
        Assert.Equal(ControlStatus.Nedeterminat, Check(With(("Wlan.ProfileCount", "0")), "N03").Status);
        var f = With(("Wifi.AdapterCount", "0"), ("Wlan.ProfileCount", "0"));
        Assert.Equal(ControlStatus.Conform, Check(f, "N03").Status);
        f.Gaps.Add(new EvidenceGap("Profiluri de rețea", EvidenceStatus.Failed, "sursa nu răspunde", "", "", ""));
        Assert.Equal(ControlStatus.Nedeterminat, Check(f, "N03").Status);
    }

    [Fact]
    public void An_unread_Application_log_alone_does_not_make_the_interventions_conform()
    {
        var f = Empty(StationPosture.Standalone, false);
        f.InterventionRegister = [new() { Date = "2020-01-01" }];   // a register in use, nothing in the period
        Assert.Equal(ControlStatus.DeVerificat, Check(f, "S08").Status);
        f.Coverage.Add(new ChannelCoverage("Application", Now.AddDays(-90), 100, true, ""));
        Assert.Equal(ControlStatus.Conform, Check(f, "S08").Status);
    }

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

    [Fact]
    public void Start_message_present_is_conform_and_recommendations_are_not_broken_rules()
    {
        var f = With(("LegalNotice.Caption", "SECRET"), ("LegalNotice.Text", "Stația tratează informații clasificate."), ("Stig.NoLMHash", "0"), ("Stig.LmCompatibilityLevel", "3"), ("Stig.LlmnrEnableMulticast", "1"));
        var p26 = Check(f, "P26");
        Assert.Equal(ControlStatus.Conform, p26.Status);
        Assert.Contains("nu poate judeca", p26.Detail);
        Assert.Equal(ControlStatus.DeVerificat, Check(f, "P41").Status);
        Assert.Equal(ControlStatus.DeVerificat, Check(f, "P46").Status);
        Assert.Equal(ControlStatus.DeVerificat, Check(With(("LegalNotice.Caption", "SECRET")), "P26").Status);
        Assert.StartsWith("Cereți ca la pornire", Check(With(("LegalNotice.Caption", StationFactCollector.Absent), ("LegalNotice.Text", StationFactCollector.Absent)), "P26").Recommendation);
    }

    [Fact]
    public void Advice_fits_what_was_found()
    {
        var f = With(("Winlogon.AutoAdminLogon", "1"), ("Winlogon.DefaultUserName", StationFactCollector.Absent));
        Assert.DoesNotContain("în contul .", Check(f, "P05").Detail);
        Assert.DoesNotContain("în contul", Check(f, "P05").Detail);
        Assert.DoesNotContain("persoana din contul", Check(f, "A05").Recommendation);
        Assert.DoesNotContain("cine s-a conectat", Check(f, "U03").Recommendation);
        Assert.Contains("„Registru utilizatori”", Check(f, "U07").Recommendation);
        f.AuditPolicy = new Dictionary<string, LogAnalyzer.Dfir.Windows.Native.AuditSetting>();
        Assert.Contains("Removable Storage", Check(f, "A14").Recommendation);
    }
}
