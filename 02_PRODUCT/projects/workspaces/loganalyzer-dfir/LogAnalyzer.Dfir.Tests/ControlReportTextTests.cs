using System.Text.RegularExpressions;
using LogAnalyzer.Core.Services.Edition;
using LogAnalyzer.Dfir.Windows.Audit;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>The sentences an officer signs: names, sources, values, one clock, and nothing that sounds better than the facts.</summary>
public sealed class ControlReportTextTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 11, 0, 0, TimeSpan.Zero);

    private static StationFacts Station(params (string Key, string Value)[] settings)
    {
        var f = new StationFacts
        {
            Host = "LAB-PC", CollectedUtc = Now, PeriodStartUtc = Now.AddDays(-90), PeriodEndUtc = Now, IsAdministrator = true, Posture = StationPosture.Standalone,
        };
        foreach (var ch in new[] { "Security", "System", "Application" }) f.Coverage.Add(new ChannelCoverage(ch, Now.AddDays(-100), 10, true, ""));
        StationFactCollector.ReadPolicyOverrides(f.Settings, (_, _) => StationFactCollector.Absent);   // the policy keys were read and hold nothing
        foreach (var (k, v) in settings) f.Settings[k] = v;
        return f;
    }

    private static ControlCheck Check(ControlReport r, string id) => r.Checks.Single(c => c.Id == id);

    private static LogFact Log(string channel, int id, string provider, long record, params (string, string)[] data) =>
        new(channel, id, Now.AddDays(-1), record, "", data.ToDictionary(x => x.Item1, x => x.Item2)) { Provider = provider };

    [Theory]
    [InlineData("26100", "ServerDatacenter", "Server", "Windows Server 2025", "14.11.2034")]
    [InlineData("20348", "ServerStandard", "Server Core", "Windows Server 2022", "14.10.2031")]
    [InlineData("26100", "Professional", "Client", "Windows 11", "")]
    public void A_server_is_never_called_Windows_11(string build, string edition, string installation, string name, string ends)
    {
        var c = Check(ControlEvaluator.Evaluate(Station(("OS.Build", build), ("OS.EditionID", edition), ("OS.InstallationType", installation))), "S03");
        Assert.StartsWith(name, c.Detail);
        if (installation.StartsWith("Server")) { Assert.DoesNotContain("Windows 11", c.Detail); Assert.Contains(ends, c.Detail); }
    }

    [Theory]   // one table names Windows for both reports (WindowsLifecycle); the version is not repeated
    [InlineData("26100", "Professional", "Client", "24H2", "Windows 11 24H2, build 26100")]
    [InlineData("25398", "ServerDatacenter", "Server Core", "23H2", "Windows Server, versiunea 23H2, build 25398")]
    [InlineData("27999", "Professional", "Client", "26H1", "Windows (versiunea nu este în tabelul aplicației), versiunea 26H1, build 27999")]
    public void S03_names_Windows_from_the_shared_table(string build, string edition, string installation, string display, string start)
    {
        var c = Check(ControlEvaluator.Evaluate(Station(("OS.Build", build), ("OS.EditionID", edition), ("OS.InstallationType", installation), ("OS.DisplayVersion", display))), "S03");
        Assert.StartsWith(start, c.Detail);
    }

    [Fact]
    public void Without_the_installation_type_the_product_name_still_tells_a_server()
    {
        var c = Check(ControlEvaluator.Evaluate(Station(("OS.Build", "26100"), ("OS.ProductName", "Windows Server 2025 Datacenter"))), "S03");
        Assert.StartsWith("Windows Server 2025", c.Detail);
    }

    [Fact]
    public void Licensing_service_events_are_not_installed_programs()
    {
        var f = Station();
        f.Logs.Add(Log("Application", 1033, "Microsoft-Windows-Security-SPP", 1, ("Data0", "x")));
        f.Logs.Add(Log("Application", 1034, "Software Protection Platform Service", 2, ("Data0", "y")));
        var r = ControlEvaluator.Evaluate(f);
        Assert.Equal(ControlStatus.Conform, Check(r, "S01").Status);
        Assert.DoesNotContain(r.Actions, a => a.Action is "a instalat" or "a dezinstalat");

        var g = Station();
        g.Logs.Add(Log("Application", 1033, "MsiInstaller", 3, ("Data0", "Program")));
        Assert.Equal(ControlStatus.DeVerificat, Check(ControlEvaluator.Evaluate(g), "S01").Status);
    }

    [Fact]
    public void Another_source_with_the_same_id_is_not_a_cleared_log_or_a_new_service()
    {
        var f = Station();
        f.Logs.Add(Log("System", 104, "Some-Driver", 1));
        f.Logs.Add(Log("System", 7045, "Some-Driver", 2));
        var r = ControlEvaluator.Evaluate(f);
        Assert.Equal(ControlStatus.Conform, Check(r, "A05").Status);
        Assert.Equal(ControlStatus.Conform, Check(r, "S02").Status);
    }

    [Fact]
    public void Placeholder_DNS_addresses_are_not_a_way_out_and_the_report_says_they_were_left_out()
    {
        var f = Station(("Wlan.ProfileCount", "0"), ("ICS.Shared", "nu"), ("Net.AdapterCount", "1"));
        f.EgressPaths = [new("Server DNS", "fec0:0:0:ffff::1 pe vEthernet", true, true), new("Server DNS", "fec0:0:0:ffff::2 pe vEthernet", true, true),
                         new("Server DNS", "127.0.0.1 pe Loopback", true, true)];
        var c = Check(ControlEvaluator.Evaluate(f), "N11");
        Assert.Equal(ControlStatus.Conform, c.Status);
        Assert.Contains("Au fost ignorate 3 adrese", c.Detail);

        f.EgressPaths = [new("Gateway", "fe80::1%4 pe Ethernet", true, true), new("Server DNS", "10.0.0.1 pe Ethernet", true, true)];
        var real = Check(ControlEvaluator.Evaluate(f), "N11");
        Assert.Equal(ControlStatus.Neconform, real.Status);
        Assert.StartsWith("2 căi", real.Detail);
    }

    [Fact]
    public void A_conform_check_carries_no_recommendation()
    {
        var r = ControlEvaluator.Evaluate(Station(("RDP.fDenyTSConnections", "1"), ("Firewall.Domain", "activ"), ("Firewall.Private", "activ"), ("Firewall.Public", "activ")));
        Assert.All(r.Checks.Where(c => c.Status == ControlStatus.Conform), c => Assert.Equal("", c.Recommendation));
        Assert.Equal(ControlStatus.Conform, Check(r, "P07").Status);
    }

    [Fact]
    public void Values_are_said_in_Romanian()
    {
        var f = Station(("Defender.AntivirusEnabled", "True"), ("Defender.RealTime", "False"), ("Firewall.Domain", "activ"), ("Firewall.Private", "activ"), ("Firewall.Public", "activ"));
        f.Logs.Add(Log("System", 1074, "User32", 4, ("param1", "wininit.exe"), ("param3", "No title for this reason could be found")));
        var r = ControlEvaluator.Evaluate(f);
        Assert.Contains("protecție în timp real: nu", Check(r, "P08").Detail);
        Assert.Contains("profilul de domeniu", Check(r, "P07").Detail);
        Assert.Contains(r.Actions, a => a.Detail.Contains("fără motiv trecut de Windows"));
    }

    [Fact]
    public void No_ISO_date_is_printed_in_the_body_and_the_zone_is_said_once()
    {
        var f = Station(("Time.Type", "NTP"), ("OS.Build", "26100"), ("OS.ProductType", "ServerNT"), ("OS.LastUpdateDate", "2026-12-09"), ("Defender.SignaturesUtc", "2026-12-21T10:00:00Z"));
        f.Coverage[0] = new ChannelCoverage("Security", Now.AddDays(-8), 5, true, "jurnalul începe după începutul perioadei");
        f.Accounts.Add(new LocalAccount("admin", "S-1-5-21-1-500", false, true, true, false, Now.AddDays(-1), true, false, ""));
        f.AppInstalledUtc = Now.AddHours(-1);
        f.AppInstallBasis = "data instalării aplicației = cea mai veche urmă a aplicației (fișier, 2026-12-22 10:00 UTC)";
        f.Logs.Add(Log("System", 104, "Microsoft-Windows-Eventlog", 5));
        var r = ControlEvaluator.Evaluate(f);
        var box = ControlConclusion.Build(r);
        var header = ControlReportHeader.From(new(), f, "HW", "Pop Ion", "", "Stație", "", "");
        var body = r.Checks.SelectMany(c => c.Evidence.Append(c.Detail)).Concat(box.Serious).Concat(box.NotChecked)
            .Concat(header.Lines().Select(l => l.Value)).Concat(f.Coverage.Select(ControlReportPdf.CoverageLine))
            .Concat(ControlReportPdf.OfficerSectionLines(r)).ToList();
        Assert.All(body, line => Assert.DoesNotMatch(new Regex(@"\d{4}-\d{2}-\d{2}(?![\w\\/])|\bUTC \d"), line));
        Assert.DoesNotContain(header.Lines(), l => l.Value == "—");
    }

    [Fact]
    public void Page_one_names_what_was_found_not_the_title_of_the_good_state()
    {
        var f = Station();
        f.PasswordPolicy = new(0, TimeSpan.FromDays(42), TimeSpan.Zero, 0, 10, TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(10));
        var box = ControlConclusion.Build(ControlEvaluator.Evaluate(f));
        Assert.Contains(box.Serious, s => s.Contains("Parola poate avea 0 caractere; cerut: cel puțin 12."));
    }

    [Fact]
    public void No_history_and_unset_history_policies_are_to_be_verified()
    {
        var f = Station(("Activity.CachePresent", "nu"), ("Clipboard.HistoryUser", StationFactCollector.Absent), ("Clipboard.HistoryPolicy", StationFactCollector.Absent), ("Activity.FeedPolicy", StationFactCollector.Absent));
        f.PasswordPolicy = new(14, TimeSpan.FromDays(42), TimeSpan.Zero, 0, 10, TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(10));
        var r = ControlEvaluator.Evaluate(f);
        Assert.Equal(ControlStatus.DeVerificat, Check(r, "P03").Status);
        var p30 = Check(r, "P30");
        Assert.Equal(ControlStatus.DeVerificat, p30.Status);
        Assert.Contains("nu este oprit prin politică", p30.Detail);
    }

    [Fact]
    public void Service_identities_are_not_people()
    {
        var f = Station();
        f.Logs.Add(Log("Security", 4672, "", 6, ("SubjectUserName", "IUSR"), ("SubjectDomainName", "NT AUTHORITY"), ("SubjectUserSid", "S-1-5-17")));
        var r = ControlEvaluator.Evaluate(f);
        Assert.Empty(r.Users);
        Assert.DoesNotContain(r.Checks, c => c.Id == "U05");
    }

    [Fact]
    public void Nothing_read_is_never_conform()
    {
        var f = new StationFacts { Host = "LAB-PC", CollectedUtc = DateTimeOffset.UtcNow, PeriodStartUtc = DateTimeOffset.UtcNow.AddDays(-90), PeriodEndUtc = DateTimeOffset.UtcNow, Posture = StationPosture.Standalone };
        foreach (var ch in new[] { "Security", "System", "Application" }) f.Coverage.Add(new ChannelCoverage(ch, null, 0, false, "acces refuzat"));
        var r = ControlEvaluator.Evaluate(f);
        foreach (var id in new[] { "P05", "P06", "P12", "P13", "A07", "S01", "S02" })
            Assert.Equal(ControlStatus.Nedeterminat, Check(r, id).Status);
        Assert.DoesNotContain("ACTIVAT", Check(r, "P06").Detail);
    }
}
