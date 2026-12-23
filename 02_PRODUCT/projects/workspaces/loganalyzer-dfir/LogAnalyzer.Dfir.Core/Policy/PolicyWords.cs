using LogAnalyzer.Dfir.Compliance;

namespace LogAnalyzer.Dfir.Policy;

/// <summary>The codes of the policy engine in Romanian, for what a person reads. Stored files keep the codes.</summary>
public static class PolicyWords
{
    public static string State(PolicyStatus s) => s switch
    {
        PolicyStatus.Draft => "Ciornă",
        PolicyStatus.Validated => "Validată",
        PolicyStatus.Tested => "Testată",
        PolicyStatus.Approved => "Aprobată",
        PolicyStatus.Deployed => "Aplicată",
        PolicyStatus.Verified => "Verificată",
        PolicyStatus.Retired => "Retrasă",
        PolicyStatus.RolledBack => "Anulată pe această stație",
        PolicyStatus.PartlyRolledBack => "Anulată numai în parte",
        _ => s.ToString(),
    };

    public static string Control(ControlState s) => s switch
    {
        ControlState.Compliant => "Conform",
        ControlState.NonCompliant => "Neconform",
        ControlState.Unreadable => "Necitită",
        _ => s.ToString(),
    };

    public static string Planned(PlannedAction a) => a switch
    {
        PlannedAction.None => "niciuna",
        PlannedAction.Set => "de scris",
        PlannedAction.Manual => "manual",
        _ => a.ToString(),
    };

    public static string Outcome(ControlOutcome o) => o switch
    {
        ControlOutcome.Compliant => "Conform",
        ControlOutcome.Verified => "Scrisă și confirmată",
        ControlOutcome.NotVerified => "Scrisă, neconfirmată",
        ControlOutcome.Failed => "Eșuată",
        ControlOutcome.Stale => "Schimbată între timp",
        ControlOutcome.ManualRequired => "De făcut manual",
        ControlOutcome.Unreadable => "Necitită",
        ControlOutcome.NotSelected => "Nealeasă",
        ControlOutcome.RolledBack => "Readusă",
        ControlOutcome.RollbackFailed => "Anulare eșuată",
        ControlOutcome.RollbackNotVerified => "Anulare neconfirmată",
        _ => o.ToString(),
    };

    public static string Execution(ExecutionStatus s) => s switch
    {
        ExecutionStatus.Verified => "confirmată prin re-citire",
        ExecutionStatus.NotVerified => "scrisă, dar neconfirmată",
        ExecutionStatus.Failed => "eșuată",
        _ => "nu s-a scris nimic",
    };

    /// <summary>The action of an execution record ("niciuna", "set 1", "delete", "rollback").</summary>
    public static string Action(string action) =>
        action.StartsWith("set ", StringComparison.Ordinal) ? "scrie " + action[4..]
        : action == "delete" ? "șterge valoarea"
        : action == "rollback" ? "anulare"
        : action;

    public static string Assessed(ComplianceResult r) => r switch
    {
        ComplianceResult.Satisfied => "Satisfăcut",
        ComplianceResult.NotSatisfied => "Nesatisfăcut",
        ComplianceResult.NotAssessed => "Neevaluat",
        _ => r.ToString(),
    };
}
