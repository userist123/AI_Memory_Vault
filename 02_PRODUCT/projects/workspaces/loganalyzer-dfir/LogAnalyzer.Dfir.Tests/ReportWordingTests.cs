using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Presentation;
using LogAnalyzer.Verification;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>Sentences of the report a reader found broken: codes, a doubled label, a lower-cased name, limits of another parser.</summary>
public sealed class ReportWordingTests
{
    [Fact]
    public void A_check_is_named_in_Romanian()
    {
        var v = new FindingVerdict { Checks = [CheckResult.Pass(CheckIds.Sufficiency, "ok")] };
        Assert.StartsWith("Suficiența probelor: ", Assert.Single(v.CheckLines()));
    }

    [Fact]
    public void The_specialist_step_says_its_label_once()
    {
        var step = Assert.Single(ManualVerification.For(new EvidenceRef("EV", "nimic cunoscut", "d"), null), s => s.Tool == ManualVerification.SpecialistTool);
        Assert.StartsWith("Verificare de specialist: ", step.ToLine());
        Assert.DoesNotContain("Verificare de specialist: Verificare de specialist", step.ToLine());
    }

    [Fact]
    public void A_usb_finding_carries_the_limits_of_the_usb_parser_only()
    {
        var f = new Finding
        {
            FindingId = "F-1", RuleId = "ANY", Title = "t", Description = "x", Severity = Severity.Low,
            SupportingEvidence = [new EvidenceRef("EV", "l", "d", Channel: "USB")],
        };
        var done = Assert.Single(FindingContract.Enrich([f], new FindingContractContext { ParsersOf = _ => ["SystemHiveExecutionParser", "ServicesParser", "UsbDevicesParser"] }));
        var text = string.Join("\n", done.Limitations);
        Assert.Contains("Dispozitivele USB din Registrul Windows", text);
        Assert.DoesNotContain("ShimCache", text);
        Assert.DoesNotContain("Instantaneul serviciilor", text);

        var shim = new Finding
        {
            FindingId = "F-2", RuleId = "ANY", Title = "t", Description = "x", Severity = Severity.Low,
            SupportingEvidence = [new EvidenceRef("EV", "l", "d", Channel: "ShimCache")],
        };
        var limits = Assert.Single(FindingContract.Enrich([shim], new FindingContractContext { ParsersOf = _ => ["SystemHiveExecutionParser"] })).Limitations;
        Assert.Contains(limits, l => l.Contains("dovedi ShimCache:"));
    }

    [Fact]
    public void A_session_open_at_the_connection_does_not_say_the_account_used_the_stick()
    {
        var inferred = Wp14Rules.UsageStory("X", ["ion"], ambiguous: false, direct: false, openedFromStick: 0);
        Assert.DoesNotContain("a folosit stick-ul", inferred);
        Assert.Contains("probele nu arată sigur că el l-a folosit", inferred);
        Assert.StartsWith("a folosit stick-ul", Wp14Rules.UsageStory("X", ["ion"], ambiguous: false, direct: true, openedFromStick: 0));
    }

    [Theory]
    [InlineData("BrowserHistoryParser")]
    [InlineData("JumpListParser")]
    public void A_parser_is_named_for_the_reader(string parser) => Assert.Contains(' ', FindingContract.ParserLabel(parser));
}
