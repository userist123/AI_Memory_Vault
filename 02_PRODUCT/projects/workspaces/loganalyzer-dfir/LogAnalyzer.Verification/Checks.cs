using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.Model;

namespace LogAnalyzer.Verification;

/// <summary>
/// The per-finding checks. Each is deterministic, has a stable id (<see cref="CheckIds"/>) and a Romanian reason, and reads only
/// <see cref="CaseFacts"/> (files of the case). A check that cannot be completed says UNKNOWN with the reason; it never throws on a missing input.
/// </summary>
public static class Checks
{
    private static string Ids(IEnumerable<string> ids) => string.Join(", ", ids);
    private static string T(DateTimeOffset t) => ContradictionRules.Time(t);

    /// <summary>At most three items are named in a printed reason; the rest are counted (all of them stay in the machine fields).</summary>
    private static string Few(IEnumerable<string> items, string separator = "; ")
    {
        var all = items.Distinct(StringComparer.Ordinal).ToList();
        return string.Join(separator, all.Take(3)) + (all.Count > 3 ? $"{separator}și încă {all.Count - 3}" : "");
    }

    // ---- R10.8 UNSUPPORTED ----
    public static CheckResult Unsupported(Finding f) =>
        f.SupportingEvidence.Count == 0
            ? CheckResult.Fail(CheckIds.Unsupported, StandardState.Rejected, "Constatarea nu are nicio probă de susținere: nu poate fi verificată și este respinsă.")
            : CheckResult.Pass(CheckIds.Unsupported, $"{f.SupportingEvidence.Count} referințe de probă.");

    // ---- R10.2 PROVENANCE ----
    public static CheckResult Provenance(Finding f, IReadOnlyList<ResolvedRef> refs, CaseFacts facts)
    {
        if (refs.Count == 0) return CheckResult.NotApplicable(CheckIds.Provenance, "Nu există probe de verificat.");
        var rejected = new List<string>(); var unknown = new List<string>();
        if (facts.InvalidatedFindings.TryGetValue(f.FindingId, out var inv)) rejected.Add($"constatarea e marcată INVALIDATED de reverificare: {inv}");
        foreach (var id in refs.Select(r => r.Ref.EvidenceId).Distinct(StringComparer.Ordinal))
        {
            if (!facts.Evidence.TryGetValue(id, out var e)) { rejected.Add($"proba {id} nu există în indexul probelor"); continue; }
            if (facts.BrokenEvidence.TryGetValue(id, out var why)) rejected.Add($"proba {id}: {why}");
            foreach (var r in refs.Where(x => x.Ref.EvidenceId == id && x.Ref.Sha256.Length > 0 && e.Sha256.Length > 0).Select(x => x.Ref.Sha256).Distinct())
                if (!string.Equals(r, e.Sha256, StringComparison.OrdinalIgnoreCase)) rejected.Add($"proba {id}: hash-ul din constatare diferă de cel din indexul probelor");
            if (e.Sha256.Length != 64) unknown.Add($"proba {id} nu are SHA-256 de achiziție: integritatea nu poate fi confirmată");
            if (!ParserRecorded(f, e, facts, out var parserNote))
            {
                if (facts.ParsersByEvidence is null) unknown.Add($"proba {id}: {parserNote}");
                else rejected.Add($"proba {id}: {parserNote}");
            }
        }
        if (rejected.Count > 0) return CheckResult.Fail(CheckIds.Provenance, StandardState.Rejected, "Proveniența nu e valabilă: " + Few(rejected) + ".", rejected.Concat(unknown));
        if (unknown.Count > 0) return CheckResult.Unknown(CheckIds.Provenance, "Proveniența nu poate fi confirmată complet: " + Few(unknown) + ".", unknown);
        return CheckResult.Pass(CheckIds.Provenance, $"{LogAnalyzer.Dfir.Language.RoText.Count(refs.Select(r => r.Ref.EvidenceId).Distinct().Count(), "probă", "probe")}: în index, cu hash intact și cu parser înregistrat.");
    }

    private static bool ParserRecorded(Finding f, EvidenceItem e, CaseFacts facts, out string note)
    {
        note = "";
        if (e.Parser.Length > 0) return true;
        if (facts.ParsersByEvidence?.ContainsKey(e.EvidenceId) == true) return true;
        // The live snapshot is read by the pipeline's own analyzer, not by a registered parser; the finding's provenance names that producer.
        // The same holds for the small state files the configuration audit reads itself (Quick profile subkey hives and JSON files).
        if (e.SourceType is "live_snapshot" or "airgap_facts" or "software_subkey_hive" or "software_subkey_absent" or "winlogon_autologon_json" or "windows_version_json"
            && f.Provenance is { Producer.Length: > 0 }) return true;
        if (facts.ParsersByEvidence is null)
        {
            if (f.Provenance is { Parsers.Count: > 0 }) return true;   // parsing.json is absent (old case); the finding's own provenance names a parser
            note = "Analysis/parsing.json lipsește și constatarea nu numește un parser: parserul nu poate fi confirmat";
            return false;
        }
        note = "nicio înregistrare a unui parser care să fi produs rânduri din această probă (Analysis/parsing.json)";
        return false;
    }

    // ---- dependency ledger ----
    public static CheckResult Dependencies(Finding f, CaseFacts facts)
    {
        if (facts.Dependencies is null)
            return CheckResult.Unknown(CheckIds.Dependencies, "Analysis/dependencies.json lipsește sau nu a putut fi citit: dependența constatare → probe nu poate fi confirmată pe o a doua cale (caz vechi).");
        if (!facts.Dependencies.Findings.TryGetValue(f.FindingId, out var deps))
            return CheckResult.Unknown(CheckIds.Dependencies, "Constatarea nu apare în Analysis/dependencies.json.");
        var missing = f.SupportingEvidence.Select(r => r.EvidenceId).Distinct(StringComparer.Ordinal).Where(id => !deps.Contains(id)).ToList();
        return missing.Count > 0
            ? CheckResult.Unknown(CheckIds.Dependencies, $"Lista de dependențe a cazului nu conține {(missing.Count == 1 ? "proba" : "probele")} {Few(missing, ", ")} pe care se sprijină constatarea; refaceți analiza cazului.", missing)
            : CheckResult.Pass(CheckIds.Dependencies, $"Lista de dependențe a cazului conține {(deps.Count == 1 ? "proba de care depinde" : "probele de care depinde")} constatarea.");
    }

    // ---- R10.1 SUFFICIENCY ----
    public static CheckResult Sufficiency(Finding f, IReadOnlyList<ResolvedRef> refs)
    {
        if (!f.HasSemanticType)
            return CheckResult.NotApplicable(CheckIds.Sufficiency, "Constatarea nu declară un tip semantic (caz vechi, fără contract): suficiența probelor nu poate fi evaluată.");
        if (refs.Count == 0) return CheckResult.NotApplicable(CheckIds.Sufficiency, "Nu există probe.");
        var resolved = refs.Where(r => r.IsResolved).ToList();
        var families = resolved.Select(r => r.Family).Distinct(StringComparer.Ordinal).ToList();
        switch (f.SemanticType)
        {
            case SemanticType.Execution:
                if (resolved.Any(ArtifactKinds.IsExecution)) return CheckResult.Pass(CheckIds.Sufficiency, "Există cel puțin un artefact de execuție: " + Ids(resolved.Where(ArtifactKinds.IsExecution).Select(r => r.Kind).Distinct()) + ".");
                if (resolved.Any(r => r.Family == "EventLog"))
                    return CheckResult.Unknown(CheckIds.Sufficiency, "Probele sunt jurnale de evenimente, dar evenimentul exact nu poate fi stabilit (timeline.csv lipsește sau nu conține rândul): nu se poate spune dacă e 4688 sau Sysmon 1.");
                return CheckResult.Fail(CheckIds.Sufficiency, StandardState.Unproven,
                    "Prezența unui fișier nu dovedește execuția: probele citate sunt doar " + Labels(families) +
                    "; ar lămuri un artefact de execuție (Prefetch, BAM, UserAssist, evenimentul 4688 sau Sysmon 1, lista proceselor).", ArtifactKinds.ExecutionKinds.Select(k => "lipsește: " + k));
            case SemanticType.Configuration:
                if (resolved.Any(ArtifactKinds.IsConfiguration)) return CheckResult.Pass(CheckIds.Sufficiency, "Există un artefact de configurație: " + Ids(resolved.Where(ArtifactKinds.IsConfiguration).Select(r => r.Kind).Distinct()) + ".");
                return CheckResult.Fail(CheckIds.Sufficiency, StandardState.Unproven,
                    $"Nicio probă citată nu arată setarea însăși (probele sunt doar {Labels(families)}); ar lămuri-o valoarea citită din registru, un instantaneu al stării sau o înregistrare de jurnal despre ea.",
                    ["lipsește: citirea directă a setării", .. families.Select(x => "sursă citată: " + x)]);
            case SemanticType.Correlation:
                var independent = ArtifactKinds.Sources(resolved);
                if (independent.Count >= 2) return CheckResult.Pass(CheckIds.Sufficiency, $"Corelația are {independent.Count} surse independente: {Labels(families)}.");
                return CheckResult.Fail(CheckIds.Sufficiency, StandardState.Unproven,
                    $"O corelație cere cel puțin două surse independente; există {(independent.Count == 1 ? "una singură (" + Labels(families) + ")" : "nici una identificabilă")}; ar lămuri o a doua sursă.", ["lipsește: a doua sursă independentă"]);
            case SemanticType.Inference:
                return CheckResult.Fail(CheckIds.Sufficiency, StandardState.Unproven, "Este o deducție: probele pot susține premisele, dar nu demonstrează concluzia (nicio observație directă).", ["lipsește: observația directă care ar demonstra concluzia"]);
            case SemanticType.Attribution:
                return CheckResult.Fail(CheckIds.Sufficiency, StandardState.Unproven, "Atribuirea (cine/de ce) cere dovezi separate, care nu există în caz: artefactele singure nu o pot demonstra.", ["lipsește: dovezi separate de atribuire"]);
            default: // Observation, Presence: the record exists
                return resolved.Count > 0
                    ? CheckResult.Pass(CheckIds.Sufficiency, $"{(f.SemanticType == SemanticType.Presence ? "Prezența" : "Observația")} e înregistrată în: {Labels(families)}.")
                    : CheckResult.Unknown(CheckIds.Sufficiency, "Tipul artefactului nu a putut fi stabilit din probe (lipsește din indexul probelor).");
        }
    }

    private static string Labels(IReadOnlyList<string> families) =>
        families.Count == 0 ? "neidentificate" : Few(families.Select(ArtifactKinds.FamilyLabel), ", ");

    /// <summary>
    /// NTFS-TIMESTOMP disputes the $STANDARD_INFORMATION creation time itself, so that time cannot be held against the claimed interval. The journal operations of the
    /// same finding follow the creation, so only the lower bound applies to them.
    /// </summary>
    private static bool IsDisputedTime(Finding f, TimelineRow row) =>
        f.RuleId == "NTFS-TIMESTOMP" && row.Source is "MFT" or "I30" && row.TimeSemantics.Contains("$STANDARD_INFORMATION", StringComparison.Ordinal);

    // ---- R10.4 TEMPORAL ----
    public static CheckResult Temporal(Finding f, IReadOnlyList<ResolvedRef> refs, CaseFacts facts, VerificationOptions o)
    {
        if (refs.Count == 0) return CheckResult.NotApplicable(CheckIds.Temporal, "Nu există probe.");
        var bad = new List<string>(); var unknown = new List<string>();
        DateTimeOffset? first = f.FirstSeenUtc, last = f.LastSeenUtc;
        if (first is { } a && last is { } b && a > b) bad.Add($"prima apariție ({T(a)}) e după ultima ({T(b)})");
        if (facts.LatestAcquisitionUtc is { } acq)
            foreach (var (label, t) in new[] { ("prima apariție", first), ("ultima apariție", last) })
                if (t is { } tv && tv > acq + o.ClockSkewTolerance) bad.Add($"{label} ({T(tv)}) e după momentul achiziției cazului ({T(acq)})");

        bool anyEventTime = false, ownTime = false; int disputed = 0;
        var timeless = new List<string>();
        foreach (var r in refs)
        {
            if (r.Rows.Count == 0)
            {
                if (r.Item?.SourceType is "live_snapshot" or "airgap_facts") { ownTime = true; continue; }   // the snapshot time is the finding's own time; checked against the acquisition above
                if (ArtifactKinds.IsDirectSetting(r)) { ownTime = true; continue; }   // a setting read from its stored copy has no timeline row; its key time is checked against the acquisition above
                if (facts.Timeline is null) unknown.Add($"timeline.csv lipsește: ora din proba {r.Ref.EvidenceId} ({r.Ref.Locator}) nu poate fi verificată");
                else if (r.Item is not null) unknown.Add($"rândul {r.Ref.EvidenceId} {r.Ref.Locator} nu e în timeline.csv");
                continue;
            }
            // a source that never writes a time supports the fact and says nothing about its moment; a time missing or doubtful in a source that writes it is unknown. The same rows
            // lower the confidence (TimeReliability.Apply), so the state and the limit of a finding never disagree
            var judged = r.Rows.Where(x => x.Time is not null || !TimeReliability.WritesNoTime(x.Source, x.TimeSemantics, x.TimeRaw)).ToList();
            if (judged.Count == 0) { timeless.Add(ArtifactKinds.FamilyLabel(r.Family)); continue; }
            if (judged.Find(x => x.Time is null || TimeReliability.IsAmbiguous(x.TimeUncertainty)) is { } doubtful)
                unknown.Add($"evenimentul {r.Ref.EvidenceId} {r.Ref.Locator} are oră {(doubtful.Time is null ? "necunoscută" : "ambiguă (schimbarea orei de vară sau de iarnă)")}" +
                            (doubtful.TimeRaw.Length > 0 ? $" (brut: „{doubtful.TimeRaw}”)" : ""));
            var known = judged.Where(x => x.Time is not null).ToList();
            if (known.Count == 0) continue;
            if (known.RemoveAll(x => IsDisputedTime(f, x)) is var removed and > 0)
            {
                disputed += removed;
                if (known.Count == 0) continue;
            }
            anyEventTime = true;
            if (r.Item is not null)
                foreach (var row in known.Where(x => x.Time > r.Item.AcquiredAtUtc + o.ClockSkewTolerance))
                    bad.Add($"evenimentul {r.Ref.EvidenceId} {r.Ref.Locator} are ora {T(row.Time!.Value)}, după achiziția probei ({T(r.Item.AcquiredAtUtc)})");
            if (first is not null || last is not null)
            {
                var lo = first - o.WindowTolerance; var hi = last + o.WindowTolerance;
                if (f.RuleId == "NTFS-TIMESTOMP") hi = null;
                if (!known.Any(x => (lo is null || x.Time >= lo) && (hi is null || x.Time <= hi)))
                    bad.Add($"evenimentul {r.Ref.EvidenceId} {r.Ref.Locator} ({Ids(known.Select(x => T(x.Time!.Value)).Distinct())}) iese din intervalul declarat [{(first is { } fv ? T(fv) : "…")} – {(last is { } lv ? T(lv) : "…")}]");
            }
        }
        if (bad.Count > 0 && facts.ManipulatedWindows.Count > 0)
        {
            // WP15b: where the system clock was moved the timestamps cannot order events, so an ordering violation is not a contradiction there: UNKNOWN, with the window named.
            var times = new List<DateTimeOffset>();
            if (first is { } f0) times.Add(f0);
            if (last is { } l0) times.Add(last.Value);
            times.AddRange(refs.SelectMany(r => r.Rows).Where(x => x.Time is not null).Select(x => x.Time!.Value));
            var lo = times.Count > 0 ? times.Min() : (DateTimeOffset?)null; var hi = times.Count > 0 ? times.Max() : (DateTimeOffset?)null;
            var hit = lo is { } a0 && hi is { } b0 ? facts.ManipulatedWindows.Where(w => a0 <= w.End && b0 >= w.Start).ToList() : [];
            if (hit.Count > 0)
                return CheckResult.Unknown(CheckIds.Temporal,
                    "Ceasul sistemului nu este de încredere în intervalul acestei constatări (" + string.Join("; ", hit.Take(3).Select(w => $"{w.Kind} {T(w.Start)} – {T(w.End)}: {w.Description}")) +
                    "): ordinea în timp nu se poate judeca; ar fi fost semnalat: " + Few(bad) + ".", bad.Concat(unknown));
        }
        if (bad.Count > 0) return CheckResult.Fail(CheckIds.Temporal, StandardState.Contradicted, "Încălcări de ordine în timp: " + Few(bad) + ".", bad.Concat(unknown));
        if (first is null && last is null && !anyEventTime && f.SemanticType == SemanticType.Execution)
            return CheckResult.Unknown(CheckIds.Temporal, "O afirmație de execuție fără nicio oră (nici a constatării, nici a evenimentelor): momentul execuției nu e cunoscut.", unknown);
        if (timeless.Count > 0 && unknown.Count == 0 && disputed == 0 && !anyEventTime && !ownTime && (first is not null || last is not null))
            return CheckResult.Unknown(CheckIds.Temporal, $"Ora revendicată nu poate fi confirmată: nicio probă citată nu scrie ora ({Few(timeless, ", ")}).", timeless);
        if (unknown.Count > 0 && (first is not null || last is not null))
            return CheckResult.Unknown(CheckIds.Temporal, "Ora revendicată nu poate fi confirmată din toate probele: " + Few(unknown) + ".", unknown);
        if (disputed > 0 && !anyEventTime)
            return CheckResult.NotApplicable(CheckIds.Temporal, "Orele de creare din $STANDARD_INFORMATION sunt chiar cele contestate de constatare, deci ordinea în timp nu se judecă după ele.");
        if (first is null && last is null && !anyEventTime)
            return CheckResult.NotApplicable(CheckIds.Temporal, "Constatarea nu revendică o oră.");
        return CheckResult.Pass(CheckIds.Temporal, "Ordinea în timp e consecventă: prima ≤ ultima, nicio oră după achiziție, evenimentele sunt în fereastră." +
            (timeless.Count > 0 ? $" O sursă care nu scrie ora susține faptul, nu momentul lui: {Few(timeless, ", ")}." : "") +
            (unknown.Count > 0 ? " Ore necunoscute notate: " + Few(unknown) + "." : ""));
    }

    // ---- R10.5 GRAPH ----
    public static CheckResult Graph(Finding f, IReadOnlyList<ResolvedRef> refs, CaseFacts facts)
    {
        if (facts.Graph is null) return CheckResult.Unknown(CheckIds.Graph, "Analysis/graph.json lipsește sau nu a putut fi citit: legăturile din graf nu pot fi verificate (caz vechi).");
        var node = "Finding:" + f.FindingId.Trim().ToLowerInvariant();
        if (!facts.Graph.EntityIds.Contains(node)) return CheckResult.Unknown(CheckIds.Graph, $"Nodul {node} lipsește din graf; refaceți analiza cazului.");
        var edges = facts.Graph.Edges.Where(e => e.Source.Equals(node, StringComparison.OrdinalIgnoreCase) || e.Target.Equals(node, StringComparison.OrdinalIgnoreCase)).ToList();
        var own = f.SupportingEvidence.Select(r => r.EvidenceId).ToHashSet(StringComparer.Ordinal);
        var bad = new List<string>();
        foreach (var e in edges)
        {
            foreach (var end in new[] { e.Source, e.Target })
                if (!facts.Graph.EntityIds.Contains(end)) bad.Add($"muchia {e.Id} indică spre nodul inexistent {end}");
            if (e.EvidenceId.Length > 0)
            {
                if (!facts.Evidence.ContainsKey(e.EvidenceId)) bad.Add($"muchia {e.Id} indică spre proba inexistentă {e.EvidenceId}");
                else if (e.Type == "SUPPORTS" && !own.Contains(e.EvidenceId)) bad.Add($"muchia {e.Id} (SUPPORTS) aduce proba {e.EvidenceId}, care nu e printre probele constatării");
            }
        }
        if (bad.Count > 0) return CheckResult.Unknown(CheckIds.Graph, "Graful nu corespunde constatării: " + Few(bad) + ".", bad);
        return CheckResult.Pass(CheckIds.Graph, edges.Count == 0
            ? "Nodul constatării există în graf; nicio muchie (probele nu au produs entități de cronologie)."
            : $"Nodul constatării există; cele {edges.Count} muchii indică spre noduri și probe existente.");
    }

    // ---- R10.6 CONTRADICTIONS ----
    public static (CheckResult Result, List<string> Found) Contradictions(Finding f, IReadOnlyList<ResolvedRef> refs, CaseFacts facts, VerificationOptions o)
    {
        var ctx = new RuleContext { Finding = f, Refs = refs, Facts = facts, Options = o };
        var found = new List<string>();
        var ran = new List<string>();
        foreach (var rule in ContradictionRules.Default.Concat(o.ExtraContradictionRules))
        {
            ran.Add(rule.RuleId);
            found.AddRange(rule.Evaluate(ctx));
        }
        found = found.Distinct(StringComparer.Ordinal).ToList();
        if (found.Count > 0)
            return (CheckResult.Fail(CheckIds.Contradictions, StandardState.Contradicted, $"{(found.Count == 1 ? "O contradicție găsită" : $"{found.Count} contradicții găsite")}: {Few(found.Select(x => x.StartsWith("CONTRA-", StringComparison.Ordinal) && x.IndexOf(": ", StringComparison.Ordinal) is var at and > 0 ? x[(at + 2)..] : x), " | ")}", found), found);
        var note = facts.Timeline is null ? " (timeline.csv lipsește: regulile bazate pe cronologie nu au avut ce citi)" : "";
        // Caveats the producing rule itself recorded (e.g. "taskul este dezactivat") are shown, not scored: they qualify the claim, they do not refute it.
        var declared = f.ContradictingEvidence.Count == 0 ? "" : $" Rezerve declarate de regula producătoare ({f.ContradictingEvidence.Count}), păstrate ca atare și nepunctate: {string.Join(" | ", f.ContradictingEvidence)}.";
        return (new CheckResult(CheckIds.Contradictions, CheckOutcome.Pass, null,
            $"Nicio contradicție găsită de {LogAnalyzer.Dfir.Language.RoText.Count(ran.Count, "regulă automată", "reguli automate")}; lipsa unei contradicții nu dovedește că nu există.{note}{declared}", f.ContradictingEvidence.ToList()), found);
    }

    // ---- R10.7 MISSING EVIDENCE ----
    public static (CheckResult Result, List<string> Missing) MissingEvidence(Finding f, CaseFacts facts)
    {
        var missing = new List<string>(f.MissingEvidence);
        var absent = f.HasSemanticType ? ArtifactKinds.Expected(f.SemanticType, facts).Where(x => !x.Present).Select(x => x.Label).ToList() : [];
        if (facts.Timeline is not null && f.HasSemanticType && absent.Count > 0)
            missing.Add($"Artefacte așteptate pentru o afirmație de tip {f.SemanticType.ToSpec()}, absente din caz: {Ids(absent)}.");
        missing = missing.Distinct(StringComparer.Ordinal).ToList();
        return (CheckResult.Info(CheckIds.MissingEvidence, missing.Count == 0 ? "Nicio probă lipsă cunoscută; asta nu înseamnă că nu mai există probe relevante." : $"{LogAnalyzer.Dfir.Language.RoText.Count(missing.Count, "element de probă lipsă", "elemente de probă lipsă")} (nu schimbă singure verdictul).", missing), missing);
    }
}
