using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.Model;

namespace LogAnalyzer.Dfir.Detection;

/// <summary>
/// The Sigma <c>status</c> of a rule (also read from a YARA rule's meta), and what it means for a match. Only a rule declared
/// <c>stable</c> or <c>test</c> may give high confidence; every other one, a missing status included, gives at most medium and says why.
/// </summary>
public static class RuleStatus
{
    public const string Experimental = "experimental";

    /// <summary>The declared status, lower case; empty = the rule declares none.</summary>
    public static string Normalize(string? status) => (status ?? "").Trim().ToLowerInvariant();

    public static bool IsMature(string status) => Normalize(status) is "stable" or "test";

    /// <summary>The sentence that goes with a match of a rule that is not mature; empty for a mature rule.</summary>
    public static string Caveat(string status) => Normalize(status) switch
    {
        "stable" or "test" => "",
        Experimental => "regulă experimentală, încercată numai pe date de probă",
        "" => "regulă fără stare declarată, tratată ca experimentală",
        "deprecated" => "regulă declarată depășită (deprecated) de autorul ei",
        var other => $"regulă cu starea „{other}”, tratată ca experimentală",
    };

    public static Confidence Of(string level, bool mature) =>
        mature && level.ToLowerInvariant() is "high" or "critical" ? Confidence.High : Confidence.Medium;

    /// <summary>The false-positive text of a rule's identity, which the report prints: the rule's own list, then the caveat.</summary>
    public static string Limits(string falsePositives, string status) =>
        Caveat(status) is not { Length: > 0 } caveat ? falsePositives
        : falsePositives.Length == 0 ? "Despre regulă: " + caveat + "."
        : falsePositives.TrimEnd('.', ' ') + ". Despre regulă: " + caveat + ".";

    /// <summary>The reason of a match, with the caveat as its last sentence.</summary>
    public static string Reason(string reason, string caveat) =>
        caveat.Length == 0 ? reason : reason.TrimEnd() + " Atenție: " + caveat + ".";
}
