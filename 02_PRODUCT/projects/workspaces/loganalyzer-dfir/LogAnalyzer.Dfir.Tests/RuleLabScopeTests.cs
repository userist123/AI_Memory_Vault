using LogAnalyzer.Dfir.Detection;
using LogAnalyzer.Dfir.Model;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>The lab says what it really looked at: the files scanned, the rule's own log and fields.</summary>
public sealed class RuleLabScopeTests
{
    private static EvidenceItem File(string name, string type, long size) => new()
    {
        EvidenceId = "EV-" + name, CaseId = "C", Source = "s", SourceType = type, OriginalName = name, Sha256 = "AA", Size = size,
    };

    private static TimelineEvent E(string channel, string id, params (string K, string V)[] fields) => new()
    {
        Time = Timestamp.Unknown(), Source = "EventLog:" + channel, EventId = id, EvidenceId = "EV-1", Locator = "EventRecordID=1", Summary = "s",
        Fields = fields.ToDictionary(x => x.K, x => x.V, StringComparer.OrdinalIgnoreCase),
    };

    private const string Yara = "rule all { condition: true }";
    private static string Sigma(string service, string selection) =>
        $"title: t\nlogsource: {{ product: windows, service: {service} }}\ndetection:\n  sel:\n    {selection}\n  condition: sel\n";

    [Fact]
    public void Only_scanned_files_are_counted_and_skipped_ones_are_named()
    {
        var run = RuleLab.Test(RuleLabKind.Yara, "r", Yara, [],
            [File("ok.bin", "file", 2), File("big.bin", "file", RuleLab.MaxFileBytes + 1), File("gone.bin", "file", 2), File("x.evtx", "evtx", 2)],
            e => e.OriginalName == "gone.bin" ? throw new FileNotFoundException("lipsește") : [1, 2]);
        Assert.Equal(1, run.CorpusFiles);
        Assert.Single(run.Matches);
        Assert.Contains("1 fișier scanat", run.Summary);
        Assert.Contains("big.bin (peste 64 MB)", run.Summary);
        Assert.Contains("gone.bin (nu a putut fi citit", run.Summary);
    }

    [Theory]
    [InlineData("security", "EventID: 4688", "jurnalul Security (lipsește din caz)")]
    [InlineData("system", "EventID: 7045", "evenimentele 7045 din jurnalul System")]
    public void A_rule_with_no_event_to_look_at_is_not_reported_as_no_match(string service, string selection, string missing)
    {
        var run = RuleLab.Test(RuleLabKind.Sigma, "r", Sigma(service, selection), [E("System", "1")], [], _ => []);
        Assert.Contains("nu a avut ce verifica", run.Summary);
        Assert.Contains(missing, run.Summary);
        Assert.Contains("0 potriviri în 1 evenimente și 0 fișiere, dar regula nu a avut ce verifica", run.Summary);
    }

    [Fact]
    public void Fields_are_looked_for_in_the_rules_own_log()
    {
        var run = RuleLab.Test(RuleLabKind.Sigma, "r", Sigma("system", "Image: x"), [E("System", "1"), E("Security", "4688", ("Image", "x"))], [], _ => []);
        Assert.Contains(run.Notes, n => n.Contains("nu are câmpurile Image"));
    }
}
