using Ro = LogAnalyzer.Dfir.Language.RoText;

namespace LogAnalyzer.Dfir.Windows.Audit;

/// <summary>
/// The "Concluzie pe scurt" box on page 1 of the control report, like the investigation report's (review 2026-10-12): the verdict in plain
/// words, the non-compliant checks grouped by area, what it means for the reader, the next steps taken from the recommendations of the
/// non-compliant checks (media and transfers first, then remote access, encryption, accounts) and what could not be checked.
/// Pure function of the report, tested without producing a PDF.
/// </summary>
public sealed record ControlConclusion(string Verdict, IReadOnlyList<string> Serious, string Meaning, IReadOnlyList<string> NextSteps, IReadOnlyList<string> NotChecked)
{
    /// <summary>What the controller's own answers say: each „NU” with its note, then how many questions have no answer and which do not apply.</summary>
    public IReadOnlyList<string> Controller { get; init; } = [];
    /// <summary>For each next step, the codes of the non-compliant checks it comes from („” = not from a check); same order.</summary>
    public IReadOnlyList<string> StepCodes { get; init; } = [];
    /// <summary>How many recommendations are not among the steps and at which checks to read them; empty = all are there.</summary>
    public string MoreSteps { get; init; } = "";

    public const int MaxSeriousLines = 5;
    public const int MaxNextSteps = 3;
    public const int MaxNotCheckedLines = 8;

    /// <summary>0 media and transfers, 1 remote access, 2 encryption, 3 accounts, 4 the rest: the order of the next steps.</summary>
    public static int Priority(ControlCheck c)
    {
        string t = c.Title;
        bool Has(params string[] words) => words.Any(w => t.Contains(w, StringComparison.OrdinalIgnoreCase));
        if (c.Area == "Dispozitive" || c.Id is "P28" or "P29" || Has("suport", "USB", "CD/DVD", "tipări")) return 0;
        if (c.Id is "P06" or "N08" or "N09" or "N10" or "C06" or "U03" || Has("distanță", "Remote Desktop", "WinRM", "portproxy", "Partajarea conexiunii")) return 1;
        if (Has("cripta", "BitLocker", "TPM")) return 2;
        if (c.Area is "Conturi" or "Utilizatori" || c.Id is "P01" or "P02" or "P03" or "P05" || Has("parol", "cont")) return 3;
        return 4;
    }

    /// <summary>What a check found, in its first sentence: a title such as "UAC activ" alone reads as the good state.</summary>
    public static string Finding(ControlCheck c)
    {
        var said = ControlWorkListPdf.FirstSentence(c.Detail);
        if (said.StartsWith("NECONFORM: ", StringComparison.Ordinal)) said = Ro.Capitalize(said["NECONFORM: ".Length..]);
        return said.EndsWith(" (…)", StringComparison.Ordinal) ? said[..^4] : said;
    }

    /// <param name="manual">The controller's answers; null = they are not part of this conclusion.</param>
    public static ControlConclusion Build(ControlReport r, IReadOnlyList<LogAnalyzer.Dfir.Flow.ManualCheckResult>? manual = null)
    {
        var f = r.Facts;
        var bad = r.Checks.Select((c, i) => (c, i)).Where(x => x.c.Status == ControlStatus.Neconform)
                           .OrderBy(x => Priority(x.c)).ThenBy(x => x.i).Select(x => x.c).ToList();
        int nc = bad.Count, dv = r.Count(ControlStatus.DeVerificat), nd = r.Count(ControlStatus.Nedeterminat);

        string others = (dv > 0 ? $" {Ro.Capitalize(Ro.CountFem(dv, "altă verificare cere", "alte verificări cer"))} confirmarea organizației (DE VERIFICAT)." : "")
                      + (nd > 0 ? $" {Ro.Capitalize(Ro.CountFem(nd, "verificare nu a putut fi făcută", "verificări nu au putut fi făcute"))} (NEDETERMINAT)." : "");
        string verdict = nc > 0
            ? $"{Ro.Capitalize(Ro.CountFem(nc, "verificare este NECONFORMĂ", "verificări sunt NECONFORME"))}: stația nu respectă toate regulile verificate." + others
            : r.Applicable == 0 ? "Nu există verificări evaluate."   // NU SE APLICĂ rows are not evaluated checks
            : nd == r.Applicable ? $"{Ro.Capitalize(Ro.CountFem(nd, "verificare aplicabilă nu a putut fi făcută", "verificări aplicabile nu au putut fi făcute"))} (NEDETERMINAT): nu se poate spune nici că stația respectă regulile, nici că nu le respectă."
            : "Nicio verificare neconformă în sursele citite." + others;

        var day = LogAnalyzer.Dfir.Flow.AccreditationDate.DayOf(f.CollectedUtc);
        var said = manual is null ? [] : LogAnalyzer.Dfir.Flow.ManualChecks.Deviations(manual, day);
        var expired = LogAnalyzer.Dfir.Flow.AccreditationDate.ExpiredIn(manual, day);
        var controller = said.Select(d => $"{d.Check.Id} · {d.Check.Question} — {LogAnalyzer.Dfir.Flow.AccreditationDate.DeviationWords(d.Check.Id, expired)}." + (d.Note.Length > 0 ? $" Observație: {d.Note}" : "")).ToList();
        if (said.Count > 0)
            verdict += $" {Ro.Capitalize(Ro.CountFem(said.Count, "abatere constatată", "abateri constatate"))} de controlor: {string.Join(", ", said.Select(d => d.Check.Id))}.";
        if (manual is not null)
        {
            int answered(LogAnalyzer.Dfir.Flow.ManualAnswer a) => LogAnalyzer.Dfir.Flow.ManualChecks.All.Count(q => manual.Any(m => m.Id == q.Id && m.Answer == a && LogAnalyzer.Dfir.Flow.ManualChecks.Counted(m, day) == a));
            int cannot = answered(LogAnalyzer.Dfir.Flow.ManualAnswer.CannotCheck);
            var apart = LogAnalyzer.Dfir.Flow.ManualChecks.NotApplicable(manual);
            int open = LogAnalyzer.Dfir.Flow.ManualChecks.All.Count - answered(LogAnalyzer.Dfir.Flow.ManualAnswer.Yes) - said.Count - cannot - apart.Count;
            if (manual.FirstOrDefault(m => LogAnalyzer.Dfir.Flow.AccreditationDate.RenewalDue(m, day)) is { } due)
                controller.Add($"{due.Id} · {LogAnalyzer.Dfir.Flow.AccreditationDate.Sentence(due.ValidUntil!.Value, day)}.");
            if (open > 0) controller.Add($"Întrebări pentru controlor fără răspuns: {open} din {LogAnalyzer.Dfir.Flow.ManualChecks.All.Count} (secțiunea 1b).");
            if (cannot > 0) controller.Add($"Întrebări pe care controlorul nu le-a putut verifica: {cannot} (secțiunea 1b).");
            if (apart.Count > 0) controller.Add($"Întrebări care nu se aplică în această unitate, după răspunsul controlorului: {apart.Count} din {LogAnalyzer.Dfir.Flow.ManualChecks.All.Count} ({string.Join(", ", apart.Select(q => q.Id))}). Motivele sunt în secțiunea 1b.");
        }

        // the non-compliant checks grouped by area, the most important area first, at most five lines
        var groups = bad.GroupBy(c => c.Area).ToList();
        var serious = groups.Take(MaxSeriousLines).Select(g => $"{g.Key}:\n{string.Join("\n", g.Select(c => $"– {Finding(c)} ({c.Id} · {c.Title})"))}").ToList();
        if (groups.Count > MaxSeriousLines)
        {
            int rest = groups.Skip(MaxSeriousLines - 1).Sum(g => g.Count());
            serious[MaxSeriousLines - 1] = $"încă {Ro.CountFem(rest, "verificare neconformă", "verificări neconforme")} în alte domenii (vezi secțiunea 1)";
        }

        string meaning = nc > 0
            ? "Până la remediere, stația nu respectă regulile de mai sus. "
              + "Raportul nu spune că s-a produs un incident; spune că regulile de protecție nu sunt toate aplicate, iar fiecare neconformitate trebuie remediată sau justificată în scris."
            : nd > 0
                ? "Nu s-a găsit nimic neconform, dar o parte din verificări nu au putut fi făcute, deci rezultatul nu dovedește că stația respectă toate regulile."
                : "Nu s-a găsit nimic neconform în sursele citite. Faptele DE VERIFICAT trebuie totuși confirmate de organizație înainte de a încheia controlul.";

        if (said.Count > 0)
            meaning = nc > 0 ? meaning + " La fel abaterile constatate de controlor."
                : "Controlorul a constatat abateri de la reguli: fiecare trebuie remediată sau justificată în scris.";

        var steps = bad.Select(c => c.Recommendation.Trim()).Where(s => s.Length > 0).Distinct(StringComparer.Ordinal).Take(MaxNextSteps).ToList();
        if (steps.Count < MaxNextSteps && nc > 0) steps.Add("Deschideți fiecare verificare NECONFORMĂ și citiți dovezile ei înainte de a o trece în procesul-verbal.");
        if (steps.Count < MaxNextSteps && !f.IsAdministrator) steps.Add("Reporniți aplicația ca administrator și repetați controlul, ca jurnalul de securitate și setările protejate să poată fi citite.");
        if (steps.Count < MaxNextSteps && dv > 0) steps.Add("Confirmați cu organizația faptele DE VERIFICAT (cine le-a autorizat, pe ce bază).");

        var codes = steps.Take(MaxNextSteps).Select(s => string.Join(", ", bad.Where(c => c.Recommendation.Trim() == s).Select(c => c.Id))).ToList();
        var left = bad.Where(c => c.Recommendation.Trim().Length > 0 && !steps.Take(MaxNextSteps).Contains(c.Recommendation.Trim())).ToList();
        int leftSteps = left.Select(c => c.Recommendation.Trim()).Distinct(StringComparer.Ordinal).Count();
        string more = leftSteps == 0 ? "" : $"Mai {(leftSteps == 1 ? "este o recomandare" : $"sunt {Ro.CountFem(leftSteps, "recomandare", "recomandări")}")} în secțiunea 1, la {(left.Count == 1 ? "verificarea" : "verificările")}: {string.Join(", ", left.Select(c => c.Id))}.";

        // Elevation is a positive fact (the report header already shows it): it is a limitation only when missing.
        var notChecked = new List<string>();
        if (!f.IsAdministrator)
        {
            // only the checks left undetermined BECAUSE of missing rights (review 2026-10-15), not every undetermined check
            var needAdmin = r.Checks.Where(UndeterminedForLackOfRights).Select(c => c.Id).ToList();
            notChecked.Add("Controlul a rulat FĂRĂ drepturi de administrator: jurnalul de securitate și o parte din setări nu au putut fi citite"
                + (needAdmin.Count > 0 ? $"; verificări rămase nedeterminate: {string.Join(", ", needAdmin)}." : "."));
        }
        notChecked.AddRange(ControlTrust.LogCoverage(f).Select(l => Ro.Capitalize(l) + "; activitatea mai veche nu a putut fi verificată din el."));
        if (ControlTrust.Clears(f) is { } clears) notChecked.Add(Ro.Capitalize(clears) + " în perioada controlată; ce conțineau nu a putut fi verificat.");
        var unreadable = f.Coverage.Where(c => !c.Readable).Select(c => c.Channel).ToList();
        if (unreadable.Count > 0) notChecked.Add($"Surse necitite: {string.Join(", ", unreadable)}.");
        notChecked.AddRange(UnreadControlInputs.Sentences(f));   // an unread profile or register is said on page 1
        var undetermined = r.Checks.Where(c => c.Status == ControlStatus.Nedeterminat).ToList();
        notChecked.AddRange(undetermined.Take(MaxNotCheckedLines).Select(c => $"{c.Id} {c.Title}: {c.Detail}"));
        if (undetermined.Count > MaxNotCheckedLines)
            notChecked.Add($"încă {Ro.CountFem(undetermined.Count - MaxNotCheckedLines, "verificare nedeterminată", "verificări nedeterminate")} (vezi secțiunea 1).");
        if (undetermined.Count == 0 && unreadable.Count == 0 && notChecked.Count == 0) notChecked.Add("Toate verificările automate au putut fi făcute.");

        return new ControlConclusion(verdict, serious, meaning, steps.Take(MaxNextSteps).ToList(), notChecked) { Controller = controller, StepCodes = codes, MoreSteps = more };
    }

    // What the evaluator and the collector write when a source could not be read for lack of rights: the evaluator's "requires administrator"
    // texts and the access-denied messages of Windows (English and Romanian), which become the detail of the log-coverage checks.
    private static readonly string[] RightsMarkers =
        ["administrator", "necesită drepturi de administrator", "acces refuzat", "accesul este interzis", "access is denied", "accesul este refuzat", "contul nu are drepturi", "unauthorized operation", "operațiune neautorizată"];

    /// <summary>A check that is NEDETERMINAT because a source could not be read without administrator rights (not cancelled, absent or unsupported).</summary>
    public static bool UndeterminedForLackOfRights(ControlCheck c) =>
        c.Status == ControlStatus.Nedeterminat && RightsMarkers.Any(m => c.Detail.Contains(m, StringComparison.OrdinalIgnoreCase));
}
