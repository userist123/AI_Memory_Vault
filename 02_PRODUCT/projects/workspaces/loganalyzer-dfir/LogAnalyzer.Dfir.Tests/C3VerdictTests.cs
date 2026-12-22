using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Verification;
using Xunit;
using static LogAnalyzer.Dfir.Tests.VerificationLab;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>„Coroborată” only when independent sources confirm the same fact.</summary>
public sealed class C3VerdictTests : IDisposable
{
    private readonly VerificationLab _lab = new();
    public void Dispose() => _lab.Dispose();

    [Theory]
    [InlineData("one source twice", StandardState.Supported)]
    [InlineData("two families of one source", StandardState.Supported)]
    [InlineData("two sources, same fact", StandardState.Verified)]
    [InlineData("association", StandardState.Supported)]
    [InlineData("list", StandardState.Supported)]
    [InlineData("correlation of one source", StandardState.Unproven)]
    public void Only_two_independent_sources_on_one_fact_are_corroboration(string scenario, StandardState expected)
    {
        _lab.Evidence("a", "prefetch"); _lab.Evidence("b", "evtx");
        _lab.Event("Prefetch", "a", "a1", T0, path: @"C:\x\tool.exe");
        _lab.Event("Prefetch", "a", "a2", T0, path: @"C:\x\tool.exe");
        _lab.Event("BAM", "a", "a3", T0, path: @"C:\x\tool.exe");
        _lab.Event("EventLog:Security", "b", "b1", T0, eventId: "4688", path: @"\Device\Disk1\x\TOOL.EXE");
        _lab.Event("EventLog:Security", "b", "b2", T0, eventId: "4688", path: @"C:\y\other.exe");
        var (second, type) = scenario switch
        {
            "one source twice" => ("a2", SemanticType.Execution),
            "two families of one source" => ("a3", SemanticType.Execution),
            "list" => ("b2", SemanticType.Execution),
            "correlation of one source" => ("a3", SemanticType.Correlation),
            _ => ("b1", SemanticType.Execution),
        };
        var f = _lab.Add("F-1", "X-RULE", type, T0, T0, _lab.Ref("a", "a1"), _lab.Ref(second[..1], second));
        if (scenario == "association")
        {
            _lab.Findings[0] = new Finding
            {
                FindingId = f.FindingId, RuleId = f.RuleId, Title = f.Title, Description = f.Description, Classification = Classification.Correlated,
                Confidence = f.Confidence, FirstSeenUtc = T0, LastSeenUtc = T0, SemanticType = SemanticType.Observation, SupportingEvidence = f.SupportingEvidence,
            };
        }
        _lab.WriteAll();
        var v = Assert.Single(_lab.Verify().Findings);
        Assert.True(v.Verdict == expected, v.Verdict + " " + v.Reason);
    }
}
