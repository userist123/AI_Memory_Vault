using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Privacy;

namespace LogAnalyzer.Dfir.Windows.Investigation;

/// <summary>
/// „Închiderea cazului” in the report (T10-2), read from the log of the case's stages (<see cref="CaseWorkflow"/>): the stage, who closed the case and when, whether a second person approved it,
/// the decisions on findings with who gave them and why, and each reopening with its reason. A case whose stages were never started has no such section. Pure functions over the state, so the
/// tests read them without the PDF.
/// </summary>
public static class ClosureSection
{
    public const string Heading = "Închiderea cazului";
    public const string NotClosed = "Cazul nu este închis: document în lucru.";

    /// <param name="State">What the log of the stages says; null when it could not be read.</param>
    /// <param name="Problem">Why the log cannot be relied on; empty when it can.</param>
    /// <param name="Closed">The case is closed for the rest of the report too (the audit log has the closing).</param>
    /// <param name="Findings">The findings kept with the case, which are those of the report: with them page 1 says how many decisions still count. Null when there are none to read.</param>
    public sealed record Closure(CaseWorkflowState? State, string Problem, bool Closed, IReadOnlyCollection<Finding>? Findings = null);

    /// <summary>Null when no stage of the case was ever started.</summary>
    public static Closure? Of(CaseWorkspace ws, bool closed)
    {
        CaseWorkflowState s;
        try { s = new CaseWorkflow(ws).Load(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new(null, $"Jurnalul etapelor cazului nu a putut fi citit ({ErrorText.Of(ex).TrimEnd('.')}): nu se știe cine l-a închis și ce s-a hotărât despre constatări.", closed);
        }
        bool broken = s.Chain is { Status: ChainStatus.Broken };
        return s.History.Count == 0 && !broken ? null
            : new(s, broken ? $"Jurnalul etapelor cazului este compromis ({s.Chain!.Reason}): ce scrie aici despre închidere și decizii nu este sigur." : "", closed, s.Reviews.Count == 0 ? null : Kept(ws));
    }

    private static IReadOnlyCollection<Finding>? Kept(CaseWorkspace ws)
    {
        var path = Path.Combine(ws.Root, "Analysis", "findings.json");
        try { return File.Exists(path) ? [.. LogAnalyzer.Dfir.IO.FindingsFile.Read(path).Findings.Select(SecretMask.Of)] : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException) { return null; }   // the section says it finding by finding
    }

    /// <summary>
    /// The findings that the reviewer decided are „fals pozitiv”, with the decision, by their number (tester T17-2: they were still told as grave). They stay in the case and in the report, told with the
    /// decision and never as grave. None without a log of the stages or with one that cannot be relied on: an unsure decision takes nothing off the first page.
    /// </summary>
    public static IReadOnlyDictionary<string, FindingReview> Rejected(CaseWorkspace ws, IEnumerable<Finding> findings)
    {
        var rejected = new Dictionary<string, FindingReview>(StringComparer.Ordinal);
        try
        {
            var flow = new CaseWorkflow(ws);
            if (!File.Exists(flow.LogPath) || flow.Load() is not { Chain.Status: not ChainStatus.Broken } s) return rejected;
            foreach (var same in findings.GroupBy(f => f.FindingId, StringComparer.Ordinal))   // with two findings under one number, only a decision that counts for both
                if (same.Select(s.ReviewOf).Distinct().ToList() is [{ Decision: FindingDecision.FalsePositive } decision]) rejected[same.Key] = decision;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { rejected.Clear(); }
        return rejected;
    }

    /// <summary>The words of the decision at a finding, with who gave it.</summary>
    public static string RejectedWords(FindingReview review) => $"respinsă de revizor ca {CaseWorkflow.Label(review.Decision)}: {review.Reviewer}";

    /// <summary>„una respinsă de revizor ca fals pozitiv”, „2 respinse de revizor ca fals pozitive”.</summary>
    public static string RejectedCount(int n) => RoText.Pronoun(n, "respinsă de revizor ca fals pozitiv", "respinse de revizor ca fals pozitive");

    /// <summary>„una este respinsă de revizor ca fals pozitiv”, „2 sunt respinse de revizor ca fals pozitive”.</summary>
    public static string RejectedAre(int n) => RoText.Pronoun(n, "este respinsă de revizor ca fals pozitiv", "sunt respinse de revizor ca fals pozitive");

    /// <summary>The accounts and persons that the section names: a masked report learns them first.</summary>
    public static IEnumerable<string> Accounts(Closure c) =>
        (c.State?.History ?? []).SelectMany(e => e.Kind.StartsWith("participant.", StringComparison.Ordinal) ? new[] { e.Actor, e.Subject } : [e.Actor])
            .Where(a => a.Trim().Length > 0).Distinct(StringComparer.OrdinalIgnoreCase);

    /// <summary>The section of the full report, one paragraph per entry.</summary>
    public static IReadOnlyList<string> Lines(Closure c, IReadOnlyCollection<Finding> findings, TimeZoneInfo zone)
    {
        var l = new List<string>();
        if (c.Problem.Length > 0) l.Add(c.Problem);
        if (c.State is not { } s) return l;
        l.Add(End(c, s, zone));
        l.AddRange(Reopenings(s).Select(x => $"Redeschis de {x.Event.Actor}, {When(x.Event, zone)}{(x.Closed is { } was ? $", după închiderea făcută de {was.Actor}, {When(was, zone)}" : "")}. Motivul: {Said(x.Event.Reason)}"));

        var reviews = Decisions(s, findings);
        if (reviews.Count == 0) l.Add("Nicio decizie asupra constatărilor nu este înregistrată.");
        else
        {
            l.Add($"{Total(reviews)}:");
            var here = ByNumber(findings);
            foreach (var (d, of) in reviews)
                l.Add($"• {Numbers(d, of)}: {CaseWorkflow.Label(d.Decision)}, {d.Reviewer}, {CaseClock.At(d.AtUtc, zone)}. Motivul: {Said(d.Reason)}"
                    + ((of.FirstOrDefault() ?? here.GetValueOrDefault(d.FindingId)) is not { } f ? " Constatarea cu acest număr nu mai este în raport."
                        : s.NotCounted(d, f) is { } other ? $" Nu se numără la constatarea din acest raport: {other}." : ""));
        }
        return l;
    }

    /// <summary>The same in one line, for page 1 and for the report of the management.</summary>
    public static string Line(Closure c, TimeZoneInfo zone)
    {
        if (c.State is not { } s) return $"{Heading}: {c.Problem}";
        int back = Reopenings(s).Count();
        var reviews = Decisions(s, c.Findings ?? []);
        return $"{Heading}: {(c.Problem.Length > 0 ? c.Problem + " " : "")}{End(c, s, zone)}"
             + (back == 0 ? "" : $" A fost redeschis {RoText.Times(back)}.")
             + (reviews.Count == 0 ? "" : $" {Total(reviews)}.{(c.Findings is null ? "" : StillCount(s, reviews))}");
    }

    /// <summary>
    /// The decisions that the report tells, each with the findings of the report that it was given for, whatever number they have now (R22B-1): the latest under each number and the latest for each
    /// finding, in the order of the numbers under which they were given.
    /// </summary>
    private static List<(FindingReview Given, List<Finding> Of)> Decisions(CaseWorkflowState s, IEnumerable<Finding> findings)
    {
        var of = findings.ToLookup(s.GivenFor);
        return [.. s.InForce.Union(of.Select(g => g.Key).OfType<FindingReview>()).OrderBy(d => d.FindingId, StringComparer.Ordinal).ThenBy(d => d.AtUtc).Select(d => (d, of[d].ToList()))];
    }

    /// <summary>„F-0004”, or „F-0004 (acum F-0005)” when its finding has another number in this report.</summary>
    private static string Numbers(FindingReview d, List<Finding> of)
    {
        var others = of.Select(f => f.FindingId).Where(id => id != d.FindingId).Distinct(StringComparer.Ordinal).ToList();
        return others.Count == 0 ? d.FindingId : $"{d.FindingId} ({(of.Any(f => f.FindingId == d.FindingId) ? "și" : "acum")} {string.Join(", ", others)})";
    }

    private static Dictionary<string, Finding> ByNumber(IEnumerable<Finding> findings) => findings.GroupBy(f => f.FindingId, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

    /// <summary>How many of the decisions count for a finding of this report, by the rule that the section applies to each of them (R19B-7); empty when all are.</summary>
    private static string StillCount(CaseWorkflowState s, List<(FindingReview Given, List<Finding> Of)> reviews)
    {
        int count = reviews.Count(d => d.Of.Any(f => s.NotCounted(d.Given, f) is null));
        return count == reviews.Count ? ""
            : (count == 0 ? reviews.Count == 1 ? " Nu" : " Niciuna nu" : count == 1 ? " Numai una" : $" Numai {RoText.Number(count)}") + " se mai numără la constatările din acest raport.";
    }

    private static string End(Closure c, CaseWorkflowState s, TimeZoneInfo zone)
    {
        var last = s.History.LastOrDefault(e => e.Kind == "stage");
        if (s.Stage != CaseStage.Closed)
            return c.Closed ? $"Cazul este închis, dar nu prin etapele lui (ultima etapă înregistrată: {CaseWorkflow.Label(s.Stage)}): nu este scris cine l-a verificat."
                : $"{NotClosed} Etapa: {CaseWorkflow.Label(s.Stage)}{(last is null ? "" : $" (trecut aici de {last.Actor}, {When(last, zone)})")}.";
        var closed = $"închis de {last!.Actor}, {When(last, zone)}";
        if (!c.Closed) return $"{NotClosed} Etapa este „{CaseWorkflow.Label(CaseStage.Closed)}” ({closed}), dar jurnalul de audit nu are închiderea.";
        return $"Cazul este {closed}, " + (SecondPerson(s, last)
            ? $"cu aprobarea unei a doua persoane (la revizuire l-a trimis {SentBy(s, last) ?? "cineva care nu este înregistrat"})."
            : "fără a doua persoană: cine l-a investigat l-a și închis.");
    }

    /// <summary>The one who closed the case is not on the side of the investigation: did not send it to review and had not been its investigator (the rule of <see cref="CaseWorkflow"/>).</summary>
    private static bool SecondPerson(CaseWorkflowState s, WorkflowEvent closing) =>
        !Same(SentBy(s, closing), closing.Actor)
        && !Before(s, closing).Any(e => e is { Kind: "participant.add", Value: nameof(CaseRole.Investigator) } && Same(e.Subject, closing.Actor));

    private static string? SentBy(CaseWorkflowState s, WorkflowEvent closing) =>
        Before(s, closing).LastOrDefault(e => e is { Kind: "stage", Value: nameof(CaseStage.Review) })?.Actor;

    private static IEnumerable<WorkflowEvent> Before(CaseWorkflowState s, WorkflowEvent e) => s.History.TakeWhile(x => !ReferenceEquals(x, e));

    private static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static IEnumerable<(WorkflowEvent Event, WorkflowEvent? Closed)> Reopenings(CaseWorkflowState s)
    {
        WorkflowEvent? closed = null;
        foreach (var e in s.History.Where(e => e.Kind == "stage"))
            if (e.Value == nameof(CaseStage.Closed)) closed = e;
            else if (closed is not null) { yield return (e, closed); closed = null; }
    }

    private static string Total(List<(FindingReview Given, List<Finding> Of)> reviews) =>
        $"{RoText.Capitalize(RoText.CountFem(reviews.Count, "decizie", "decizii"))} asupra constatărilor ("
        + string.Join(", ", reviews.GroupBy(x => x.Given.Decision).OrderBy(g => g.Key).Select(g => $"{g.Count()} {(g.Count() == 1 ? CaseWorkflow.Label(g.Key) : Many(g.Key))}")) + ")";

    private static string Many(FindingDecision d) => d switch
    {
        FindingDecision.Confirmed => "confirmate", FindingDecision.FalsePositive => "fals pozitive", FindingDecision.Waived => "exceptate cu aprobare", _ => CaseWorkflow.Label(d),
    };

    private static string When(WorkflowEvent e, TimeZoneInfo zone) => "la " + CaseClock.At(e.TimestampUtc, zone);

    private static string Said(string reason) => reason.Trim().Length == 0 ? "nu este scris." : SecretMask.Apply(reason).Trim().TrimEnd('.') + ".";
}
