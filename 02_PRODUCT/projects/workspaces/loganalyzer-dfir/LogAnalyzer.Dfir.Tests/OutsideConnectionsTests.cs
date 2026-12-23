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

    // ---- a case written to disk and read back (review R16B-3) ----

    private static TimelineEvent[] Reopened(params TimelineEvent[] live)
    {
        var file = Path.Combine(Path.GetTempPath(), "ladfir_v4_" + Guid.NewGuid().ToString("N") + ".csv");
        try { LogAnalyzer.Dfir.IO.TimelineCsv.Write(file, live); return [.. LogAnalyzer.Dfir.IO.TimelineCsv.Read(file)]; }
        finally { File.Delete(file); }
    }

    /// <summary>A row with the columns that timeline.csv keeps, as <see cref="OutsideConnections.Kept"/> gives them.</summary>
    private static TimelineEvent WithColumns(TimelineEvent e)
    {
        var (ip, port) = OutsideConnections.Kept(e);
        return new() { Time = e.Time, Source = e.Source, EventId = e.EventId, EvidenceId = e.EvidenceId, Locator = e.Locator, Summary = e.Summary, Process = e.Process, RemoteIp = ip, RemotePort = port, Fields = e.Fields };
    }

    private static CaseInfo Isolated => new() { CaseId = "C", Name = "N", Host = "LAB-PC", Scope = new CaseScope { Network = NetworkCategory.AirGappedNetwork, SystemsInScope = ["LAB-PC"] } };

    private static TimelineEvent[] ThreeOut() =>
    [
        .. Enumerable.Range(1, 3).Select(n => Sysmon(3, n, ("Initiated", "true"), ("SourceIp", Station), ("DestinationIp", Outside), ("DestinationPort", "443"), ("Image", @"C:\Demo\sinc.exe"))),
        // came in from outside, a neighbour with a public address, and the inside: none of them left
        Sysmon(3, 5, ("Initiated", "false"), ("SourceIp", "198.51.100.7"), ("DestinationIp", Station), ("DestinationPort", "3389")),
        Sec(5156, 6, ("Direction", "%%14593"), ("SourceAddress", "198.51.100.10"), ("DestAddress", "198.51.100.20"), ("DestPort", "445")),
        Sec(5156, 7, ("Direction", "%%14593"), ("SourceAddress", Station), ("DestAddress", "10.0.0.9"), ("DestPort", "445")),
    ];

    [Fact]
    public void A_case_that_keeps_the_addresses_says_the_same_when_it_is_reopened()
    {
        var live = ThreeOut().Select(WithColumns).ToArray();
        var reopened = Reopened(live);
        Assert.All(reopened, e => Assert.Empty(e.Fields));
        var line = InvestigationReportText.DataLeftLine([], live);
        Assert.Contains($"3 conexiuni permise către o adresă din afara rețelei, {Outside}", line);
        Assert.Equal(line, InvestigationReportText.DataLeftLine([], reopened));
        var doubt = DeclaredIsolation.Doubt(Isolated, live);
        Assert.Contains($"3 conexiuni permise către adresa {Outside}", doubt);
        Assert.Equal(doubt, DeclaredIsolation.Doubt(Isolated, reopened));
        Assert.Equal("", DeclaredIsolation.NotKnown(Isolated, reopened));
        Assert.Equal((Outside, (int?)443), OutsideConnections.Kept(live[0]));
        Assert.Equal(("198.51.100.7", (int?)0), OutsideConnections.Kept(live[3]));
    }

    /// <summary>The rows as the event log reader writes them: the address is only in the fields, which timeline.csv does not hold. The reopened case never says that there was no connection.</summary>
    [Fact]
    public void A_case_that_lost_the_addresses_says_that_it_cannot_know()
    {
        TimelineEvent Lost(int id) => new() { Time = Timestamp.FromUtc(T0, "", "test"), Source = id == 3 ? "EventLog:Microsoft-Windows-Sysmon/Operational" : "EventLog:Security", EventId = id.ToString(), EvidenceId = "EV-1", Locator = "r=" + id, Summary = "s" };
        var line = InvestigationReportText.DataLeftLine([], Reopened(Lost(3), Lost(5156)));
        Assert.DoesNotContain("nicio conexiune", line);
        Assert.Contains("Nu se poate spune din ce păstrează cazul. Cazul păstrează 2 înregistrări de conexiuni fără adresă (Sysmon 3, Security 5156)", line);
        Assert.Contains("analizând din nou cazul", line);
        Assert.Equal("", DeclaredIsolation.Doubt(Isolated, [Lost(3)]));
        Assert.StartsWith("Stația este declarată izolată, iar cazul păstrează o înregistrare de conexiune fără adresă", DeclaredIsolation.NotKnown(Isolated, [Lost(3)]));
        Assert.Equal("", DeclaredIsolation.NotKnown(new() { CaseId = "C", Name = "N", Host = "LAB-PC" }, [Lost(3)]));
        // an outside address that does not say who opened the connection is neither denied nor told as outgoing
        var half = new TimelineEvent { Time = Timestamp.FromUtc(T0, "", "test"), Source = "EventLog:Security", EventId = "5156", EvidenceId = "EV-1", Locator = "r=1", Summary = "s", RemoteIp = Outside };
        Assert.Contains("Nu se poate spune", InvestigationReportText.DataLeftLine([], [half]));
        // without any connection in the case the old sentence stays
        Assert.Contains("nicio conexiune permisă cu o adresă din afara rețelei", InvestigationReportText.DataLeftLine([], []));
    }

    /// <summary>Review R16B-6: a download that brought nothing is not „o descărcare”; that the server answered is still said.</summary>
    [Fact]
    public void A_cancelled_or_empty_download_is_not_told_as_a_download()
    {
        TimelineEvent Download(string state, string bytes, bool fields = true, string browser = "") => new()
        {
            Time = Timestamp.FromUtc(T0, "", "test"), Source = "BrowserDownload", EvidenceId = "EV-000011", Locator = "d=1", Dns = "server.example", Summary = $"Descărcare: a.zip de pe https://server.example/a.zip ({bytes} octeți, {state})",
            Fields = fields ? new() { ["State"] = state, ["ReceivedBytes"] = bytes, ["Browser"] = browser } : [],
        };
        string Doubt(params TimelineEvent[] rows) => DeclaredIsolation.Doubt(Isolated, rows);
        Assert.Contains("arată o descărcare de pe „server.example” (EV-000011)", Doubt(Download("complete", "120")));
        Assert.Contains("arată o descărcare de pe", Doubt(Download("1", "", browser: "Firefox")));
        foreach (var nothing in new[] { Download("cancelled", "0"), Download("interrupted", "10"), Download("complete", "0"), Download("cancelled", "0", fields: false), Download("3", "", browser: "Firefox") })
        {
            Assert.DoesNotContain("o descărcare de pe", Doubt(nothing));
            Assert.Contains("o descărcare anulată, întreruptă sau goală de pe „server.example”", Doubt(nothing));
        }
        Assert.Contains("arată o descărcare de pe „server.example” (EV-000011) și 2 descărcări anulate, întrerupte sau goale de pe", Doubt(Download("cancelled", "0"), Download("complete", "7"), Download("cancelled", "0")));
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
