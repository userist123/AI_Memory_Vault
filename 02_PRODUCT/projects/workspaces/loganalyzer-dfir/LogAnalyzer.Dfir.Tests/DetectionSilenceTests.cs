using LogAnalyzer.Dfir.Detection;
using LogAnalyzer.Dfir.Model;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>A rule or an indicator that can see nothing says so; it never reads as "no match".</summary>
public sealed class DetectionSilenceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"ladfir_sil_{Guid.NewGuid():N}");
    public void Dispose() { if (Directory.Exists(_root)) Directory.Delete(_root, true); }

    private string Write(string folder, string name, string text)
    {
        Directory.CreateDirectory(Path.Combine(_root, folder));
        var path = Path.Combine(_root, folder, name);
        File.WriteAllText(path, text);
        return path;
    }

    private static TimelineEvent E(string id, string channel = "System", int record = 1, string evidence = "EV-1", params (string K, string V)[] fields) => new()
    {
        Time = Timestamp.FromUtc(new DateTime(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc).AddSeconds(record), "", "t"), Source = "EventLog:" + channel, EventId = id,
        EvidenceId = evidence, Locator = "EventRecordID=" + record, Host = "LAB-PC", Summary = "s",
        Fields = fields.ToDictionary(x => x.K, x => x.V, StringComparer.OrdinalIgnoreCase),
    };

    private static string Rule(string title, string detection, string service = "system") =>
        $"title: {title}\nid: {title}\nlogsource: {{ product: windows, service: {service} }}\ndetection:\n{detection}\n";

    [Fact]
    public void Data_in_a_rule_means_every_unnamed_value()
    {
        var s = SigmaLite.Load(("d.yml", Rule("d", "  sel:\n    Data|contains: 'evil'\n  condition: sel")));
        Assert.Single(s.Match([E("1", fields: [("Data0", "a"), ("Data1", "x evil x")])]));
        Assert.Empty(s.Match([E("1", fields: [("Data0", "a")])]));
        Assert.Empty(s.Match([E("1", fields: [("DataPath", "evil")])]));
    }

    [Fact]
    public void A_trailing_document_marker_does_not_refuse_the_file() =>
        Assert.Single(SigmaLite.Load(("t.yml", Rule("t", "  sel: { EventID: 1 }\n  condition: sel") + "---\n")).Rules);

    [Fact]
    public void One_bad_document_is_named_and_the_others_still_apply()
    {
        Write("sigma", "m.yml", Rule("good", "  sel: { EventID: 1 }\n  condition: sel") + "---\n" + Rule("bad", "  sel: { X|base64: a }\n  condition: sel"));
        var engine = DetectionEngine.Load(_root);
        Assert.Single(engine.Rules);
        var gap = Assert.Single(engine.LoadErrors);
        Assert.Contains("„bad”", gap.Reason);
        Assert.Single(engine.Run([E("1")], [], _ => []));
    }

    [Fact]
    public void A_rule_whose_log_or_event_id_is_not_in_the_case_has_nothing_to_check()
    {
        Write("sigma", "a.yml", Rule("sec", "  sel: { EventID: 4688 }\n  condition: sel", "security"));
        Write("sigma", "b.yml", Rule("other", "  sel: { EventID: 7045 }\n  filter: { X: y }\n  condition: sel and not filter"));
        Write("sigma", "c.yml", Rule("there", "  sel: { EventID: 1, X: nothing }\n  condition: sel"));
        Write("yara", "y.yar", "rule y { condition: true }");
        var engine = DetectionEngine.Load(_root);
        Assert.Empty(engine.Run([E("1")], [], _ => []));
        Assert.Equal(["SIGMA:other", "SIGMA:sec", "YARA:y"], engine.NotCheckable.Select(r => r.RuleId).Order(StringComparer.Ordinal));
        var text = UncheckedRules.Describe(engine.NotCheckable);
        Assert.Contains("jurnalul Security (lipsește din caz): 1 regulă", text);
        Assert.Contains("evenimentele 7045 din jurnalul System", text);
    }

    [Fact]
    public void The_same_record_in_two_copies_of_a_log_is_counted_once_by_a_correlation()
    {
        Write("sigma", "c.yml", Rule("base", "  sel: { EventID: 1 }\n  condition: sel") + "name: base\n---\ntitle: twice\ncorrelation:\n  type: event_count\n  rules: [base]\n  timespan: 5m\n  condition: { gte: 2 }\n");
        var engine = DetectionEngine.Load(_root);
        Assert.DoesNotContain(engine.Run([E("1"), E("1", evidence: "EV-2")], [], _ => []), r => r.Kind == DetectionKind.Correlation);
        Assert.Single(engine.Run([E("1"), E("1", record: 2)], [], _ => []), r => r.Kind == DetectionKind.Correlation);
    }

    [Fact]
    public void Indicator_types_have_their_usual_names_and_unknown_ones_are_listed()
    {
        var m = IocMatcher.LoadCsv(Write("ioc", "l.csv",
            "type,value\nipv4,192.0.2.7\nhostname,evil.example\nSHA-256," + new string('a', 64) + "\nurl,http://evil.example/x\nurl,http://b\nhash,xyz\nip,10.0.0.0/8\n"));
        Assert.Equal(["ip", "domain", "sha256"], m.Indicators.Select(i => i.Type));
        Assert.Equal(2, m.Refused["tip necunoscut „url”"]);
        Assert.Equal(4, m.Refused.Values.Sum());
        var hits = m.MatchEvents([
            E("3", record: 1, fields: [("DestinationIp", "192.0.2.7")]),
            E("22", record: 2, fields: [("QueryName", "a.evil.example")]),
            E("1", record: 3, fields: [("Hashes", "MD5=" + new string('b', 32) + ",SHA256=" + new string('A', 64))]),
            E("3", record: 4, fields: [("DestinationIp", "192.0.2.70"), ("QueryName", "notevil.example")]),
        ]).Select(r => r.Locator).ToList();
        Assert.Equal(["EventRecordID=1", "EventRecordID=2", "EventRecordID=3"], hits);
        Write("ioc", "l.csv", "type,value\nurl,http://x\n");
        var engine = DetectionEngine.Load(_root);
        Assert.Empty(engine.Rules);
        Assert.Contains("url", Assert.Single(engine.LoadErrors).Reason);
    }
}
