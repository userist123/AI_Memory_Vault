using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Tests.Demo;
using LogAnalyzer.Dfir.Windows.Investigation;
using Xunit;
using static LogAnalyzer.Dfir.Tests.W11;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>Tester T5, point 2: „Au plecat date?” said nothing about the outgoing connections that the case has, and a finding said that they are missing.</summary>
public sealed class OutsideConnectionsTests(DemoFixture demo) : IClassFixture<DemoFixture>
{
    private const string Station = "10.0.0.5", Outside = "203.0.113.45";

    private static TimelineEvent Firewall(double minute, string dst, string path = "SEND", string action = "ALLOW", string src = Station, int port = 443, bool fields = true) => new()
    {
        Time = Timestamp.FromUtc(T0.AddMinutes(minute), "", "test"), Source = "Firewall:pfirewall.log", EventId = action, EvidenceId = "EV-000009", Locator = $"line={minute}",
        RemoteIp = path == "RECEIVE" ? src : dst, RemotePort = port, Summary = $"Firewall {action} TCP {src}:50211 → {dst}:{port}{(path.Length > 0 ? $" ({path})" : "")}",
        Fields = fields ? new(StringComparer.OrdinalIgnoreCase) { ["action"] = action, ["src-ip"] = src, ["dst-ip"] = dst, ["dst-port"] = port.ToString(), ["path"] = path } : [],
    };

    private static List<string> Lines(IReadOnlyList<Finding> findings, params TimelineEvent[] timeline) => [.. InvestigationReportText.DataLeft(findings, TimeZoneInfo.Utc, timeline)];

    [Theory]
    [InlineData("203.0.113.9", true)]
    [InlineData("8.8.8.8", true)]
    [InlineData("2001:db8::1", true)]
    [InlineData("10.0.0.9", false)]
    [InlineData("fd00::1", false)]
    [InlineData("127.0.0.1", false)]
    public void An_address_kept_for_documentation_is_an_outside_address(string ip, bool external) => Assert.Equal(external, IpClassifier.IsExternal(ip));

    [Fact]
    public void Only_allowed_connections_that_leave_the_network_count()
    {
        var found = Assert.Single(OutsideConnections.Of(
        [
            Firewall(1, Outside), Firewall(2, Outside), Firewall(9, Outside, fields: false),
            Firewall(3, Outside, action: "DROP"), Firewall(4, "10.0.0.20"), Firewall(5, "192.168.1.9"),
            Firewall(6, Station, path: "RECEIVE", src: "198.51.100.7"),
            Firewall(7, "198.51.100.20", src: "198.51.100.10"),   // a building that uses public addresses inside
        ]));
        Assert.Equal((Outside, 3), (found.Ip, found.Count));
        Assert.Equal((T0.AddMinutes(1), T0.AddMinutes(9)), (found.First!.Value.UtcDateTime, found.Last!.Value.UtcDateTime));
        Assert.Equal([443], found.Ports);
    }

    [Fact]
    public void Two_logs_of_the_same_connection_are_counted_once_and_name_the_program()
    {
        var sysmon = Sysmon(3, 1, ("Initiated", "true"), ("SourceIp", Station), ("DestinationIp", Outside), ("DestinationPort", "443"), ("Image", @"C:\Demo\sinc.exe"));
        var security = Sec(5156, 1, ("Direction", "%%14593"), ("SourceAddress", Station), ("DestAddress", Outside), ("DestPort", "443"), ("Application", @"\device\harddiskvolume3\demo\sinc.exe"));
        var lines = Lines([], Firewall(1, Outside), sysmon, security, Sec(5156, 2, ("Direction", "%%14592"), ("SourceAddress", Outside), ("DestAddress", Station)));
        Assert.StartsWith($"O conexiune permisă din stație către {Outside}, portul 443, la ", lines[0]);
        Assert.Contains("programul: sinc.exe", lines[0]);
        Assert.StartsWith("Nu se știe ce s-a trimis prin ea", lines[1]);
        Assert.Equal(2, lines.Count);
    }

    [Fact]
    public void An_address_named_by_a_finding_comes_first_and_the_rest_are_counted()
    {
        var busy = Enumerable.Range(1, 4).SelectMany(n => Enumerable.Range(0, 5).Select(m => Firewall(n * 10 + m, $"198.51.100.{n}"))).ToList();
        var named = new Finding { FindingId = "F-0007", RuleId = "R", Title = "t", Description = $"legat de {Outside}:443", Severity = Severity.Low };
        var lines = Lines([named], [.. busy, Firewall(90, Outside)]);
        Assert.Contains($"către {Outside}", lines[0]);
        Assert.Contains("adresa apare și la F-0007", lines[0]);
        Assert.Contains(lines, l => l.StartsWith("Încă 2 adrese din afara rețelei stației, cu 10 conexiuni permise", StringComparison.Ordinal));
    }

    /// <summary>A reopened case has no fields: the firewall rows are read from their text, and what cannot be read is said, not left out.</summary>
    [Fact]
    public void A_reopened_case_says_what_it_no_longer_knows()
    {
        var bare = new TimelineEvent { Time = Timestamp.FromUtc(T0, "", "test"), Source = "EventLog:Security", EventId = "5156", EvidenceId = "EV-1", Locator = "r=1", Summary = "s" };
        Assert.Contains("o înregistrare de conexiune fără adresă", Assert.Single(Lines([], bare)));
        Assert.Contains($"către {Outside}", Lines([], Firewall(1, Outside, fields: false), bare)[0]);
        Assert.Empty(Lines([], Firewall(1, "10.0.0.20")));
    }

    [Fact]
    public void Traffic_measured_without_an_address_is_told_as_such()
    {
        var row = Row("SRUM", 1, "sinc.exe", f: [("BytesSent", (12L * 1024 * 1024).ToString()), ("BytesRecvd", "10")]);
        var line = Assert.Single(Lines([], row));
        Assert.Contains("12 MB", line);
        Assert.Contains("„sinc.exe”", line);
        Assert.Contains("nu spune către ce adresă", line);
    }

    [Fact]
    public void Connections_that_are_in_the_case_are_not_said_to_be_missing()
    {
        const string text = "Jurnalele propriei unelte (sesiuni, parteneri), conexiunile de rețea, contul care a pornit-o.";
        Finding Tool() => new() { FindingId = "F-1", RuleId = "REMOTE-TOOL-EXECUTED", Title = "AnyDesk", Description = "d", File = @"C:\Demo\AnyDesk.exe", User = "ana", FirstSeenUtc = T0.AddMinutes(5), MissingEvidence = [text] };
        string Missing(params TimelineEvent[] timeline) { var f = Tool(); MissingEvidenceCheck.Correct([f], timeline); return string.Join(" ", f.MissingEvidence); }
        Assert.Contains("conexiunile de rețea", Missing());
        // the log of another day says nothing about the tool
        Assert.Contains("conexiunile de rețea", Missing(Firewall(3000, Outside)));
        var unnamed = Missing(Firewall(1, Outside), Firewall(9, Outside));
        Assert.DoesNotContain("conexiunile de rețea", unnamed);
        Assert.Contains("ce conexiuni a deschis chiar acest program", unnamed);
        Assert.Equal("Jurnalele propriei unelte (sesiuni, parteneri).", Missing(Sysmon(3, 5, ("Initiated", "true"), ("Image", @"C:\Demo\AnyDesk.exe"), ("DestinationIp", Outside))));
    }

    [Fact]
    public void The_demonstration_tells_the_connections_to_the_address_of_the_hosts_file()
    {
        var hosts = Assert.Single(demo.Result.Findings, f => f.RuleId == "HOSTS-REDIRECT");
        Assert.Contains("La această adresă stația a avut 4 conexiuni permise", hosts.Description);
        Assert.Equal(Severity.Low, hosts.Severity);
        var page1 = demo.PdfText[..demo.PdfText.IndexOf("Ce nu s-a putut verifica", StringComparison.Ordinal)];
        Assert.Contains($"4 conexiuni permise din stație către {Outside}, portul 443", page1);
        Assert.Contains($"în fișierul hosts, la numele „{DemoStory.Domain}” ({hosts.FindingId})", page1);
        Assert.Contains("Nu se știe ce s-a trimis prin ele", page1);
        Assert.DoesNotContain("onexiunile de rețea.", string.Join("\n", demo.Result.Findings.SelectMany(f => f.MissingEvidence)));
        // the printer beside the station is not outside
        Assert.Single(OutsideConnections.Of(demo.Result.Timeline));
    }
}
