namespace LogAnalyzer.Dfir.Case;

/// <summary>
/// What a case report or export prints about the state of its case (owner decisions 28 and 30): the head hashes of the custody and audit
/// chains, so a copy held outside the case (custody register, paper or electronic) makes truncation or rewriting detectable, and the label
/// "scop provizoriu, neconfirmat" while the case scope has not been confirmed.
/// </summary>
public sealed record ReportSeal(ChainAnchor? Anchor, string? ScopeNote)
{
    public static ReportSeal For(CaseWorkspace ws) => new(ws.Anchor(), ws.ScopeNote);

    /// <summary>Footer lines. Without a case the anchor is said to be unavailable, never left out silently.</summary>
    public IReadOnlyList<string> Lines()
    {
        var l = new List<string>();
        if (Anchor is null) l.Add("Amprenta lanțului de custodie și a jurnalului de audit: indisponibilă (raport generat fără caz)");
        else
        {
            l.Add($"Amprenta lanțului de custodie (ultima înregistrare nr. {Anchor.CustodySeq}): {Anchor.CustodyHead}");
            l.Add($"Amprenta jurnalului de audit (ultima înregistrare nr. {Anchor.AuditSeq}): {Anchor.AuditHead}");
        }
        if (!string.IsNullOrEmpty(ScopeNote)) l.Add(ScopeNote);
        return l;
    }
}

/// <summary>What the operator sees at case close (decision 30): the final chain heads, to record in the custody register with signature and date.</summary>
public sealed record CaseClosure(string CaseId, DateTimeOffset ClosedUtc, ChainAnchor Anchor, string? ScopeNote, string RegisterText)
{
    /// <summary>
    /// Audits <c>case.closed</c>, THEN reads the chain heads, so they include the closing entry and nothing is written after them. The case is not
    /// locked or changed: closing is the moment to copy the heads out of the case.
    /// </summary>
    public static CaseClosure Close(CaseWorkspace ws, string operatorName)
    {
        var closedUtc = DateTimeOffset.UtcNow;
        ws.Audit("case.closed", $"by={operatorName}");
        var anchor = ws.Anchor();
        var note = ws.ScopeNote;
        var text = string.Join(Environment.NewLine,
        [
            $"ÎNCHIDERE CAZ {ws.Info.CaseId} ({ws.Info.Name})",
            $"Data: {When(closedUtc)}   Operator: {operatorName}",
            $"Custodie: înregistrarea nr. {anchor.CustodySeq}  {anchor.CustodyHead}",
            $"Audit:    înregistrarea nr. {anchor.AuditSeq}  {anchor.AuditHead}",
            note is null ? "Scop: confirmat" : note,
            "Se înscriu în registrul de custodie (pe hârtie sau electronic) cu semnătură și dată.",
        ]);
        return new CaseClosure(ws.Info.CaseId, closedUtc, anchor, note, text);
    }

    /// <summary>The register is kept on Romania's clock; the case's own files are in UTC, so both are printed.</summary>
    private static string When(DateTimeOffset t) => $"{Language.StationClock.Romanian(t, "yyyy-MM-dd HH:mm")} (ora României), {t.UtcDateTime:yyyy-MM-dd HH:mm} UTC";

    /// <summary>
    /// The chain heads to copy into the custody register, WITHOUT closing the case: audits <c>case.register_prints</c>, never
    /// <c>case.closed</c> (which makes the case read as sealed). Closing is <see cref="CaseWorkflow.Close"/>.
    /// </summary>
    public static CaseClosure RegisterPrints(CaseWorkspace ws, string operatorName)
    {
        var atUtc = DateTimeOffset.UtcNow;
        bool? closed = null;   // read before the entry: nothing is written after the heads
        try { closed = new CaseWorkflow(ws).Load().Stage == CaseStage.Closed; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { }   // said below, never guessed
        ws.Audit("case.register_prints", $"by={operatorName}");
        var anchor = ws.Anchor();
        var note = ws.ScopeNote;
        var text = string.Join(Environment.NewLine,
        [
            $"AMPRENTE PENTRU REGISTRUL DE CUSTODIE, cazul {ws.Info.CaseId} ({ws.Info.Name})",
            $"Data: {When(atUtc)}   Operator: {operatorName}",
            $"Custodie: înregistrarea nr. {anchor.CustodySeq}  {anchor.CustodyHead}",
            $"Audit:    înregistrarea nr. {anchor.AuditSeq}  {anchor.AuditHead}",
            note is null ? "Scop: confirmat" : note,
            closed == true ? "Cazul este închis în fluxul de lucru."
                   : closed is null ? "Etapa cazului nu a putut fi citită din fluxul de lucru. Această operație nu închide cazul."
                   : "Această operație NU închide cazul. Închiderea se face cu „Închide cazul”, din „Flux de lucru”.",
            "Se înscriu în registrul de custodie (pe hârtie sau electronic) cu semnătură și dată.",
        ]);
        return new CaseClosure(ws.Info.CaseId, atUtc, anchor, note, text);
    }
}
