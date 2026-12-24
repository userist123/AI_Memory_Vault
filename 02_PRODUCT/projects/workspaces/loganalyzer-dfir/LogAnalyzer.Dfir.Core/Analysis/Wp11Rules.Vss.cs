using LogAnalyzer.Dfir.Model;

namespace LogAnalyzer.Dfir.Analysis;

public static partial class Wp11Rules
{
    private sealed record VssHit(TimelineEvent Event, VssCommandPattern Pattern, string Command, bool ProcessStart);

    /// <summary>
    /// VSS-SNAPSHOT-DELETED. A command that deletes shadow copies (vssadmin / wmic / WMI-CIM / diskshadow in 4688, Sysmon 1 or a PowerShell
    /// script block) is Medium on its own: it shows the command was started, not that it succeeded. It is High only when the case already
    /// holds mass-modification / encryption evidence (an Impact finding, T1486/T1485, or a Defender ransomware detection) within the impact
    /// window; no new detector is built here. Resizing the shadow storage is only Low. volsnap 25/33 are listed when they stand alone
    /// (Info/Low: a size limit is a common benign cause) and attach to a command finding when one exists; VSS 8193/8194 are errors and are
    /// only supporting evidence, never a finding by themselves.
    /// </summary>
    private static void Vss(Ctx c, List<Finding> o)
    {
        var lists = c.Data.Lists.Vss;
        var patterns = lists.CommandPatterns.Select(p => (P: p, Rx: RulePatterns.Compile(p.Regex))).ToList();
        var hits = new List<VssHit>();
        var notEvaluated = new List<TimelineEvent>();
        foreach (var e in c.Events)
        {
            string cmd; bool start;
            if (Ev(e, "Security", 4688)) { cmd = F(e, "CommandLine"); start = true; }
            else if (Ev(e, Sysmon, 1)) { cmd = F(e, "CommandLine"); start = true; }
            else if (Ev(e, "Microsoft-Windows-PowerShell/Operational", 4104)) { cmd = F(e, "ScriptBlockText"); start = false; }
            else continue;
            if (cmd.Length == 0) continue;
            bool timedOut = false, matched = false;
            foreach (var (p, rx) in patterns)
            {
                var m = RulePatterns.Match(rx, cmd);
                if (m is null) { timedOut = true; continue; }   // "neevaluat" for this pattern, never "no match"
                if (m.Value) { hits.Add(new(e, p, cmd, start)); matched = true; break; }
            }
            if (timedOut && !matched) notEvaluated.Add(e);
        }
        if (notEvaluated.Count > 0) o.Add(RulePatterns.NotEvaluated(c.NextId(), "VSS-SNAPSHOT-DELETED", "Impact", notEvaluated));
        var sysEvents = c.Events.Where(e => (Ev(e, "System", 25, 33) && e.Provider.Equals("volsnap", StringComparison.OrdinalIgnoreCase)) ||
                                            (Ev(e, "Application", 8193, 8194) && e.Provider.Equals("VSS", StringComparison.OrdinalIgnoreCase))).ToList();

        if (hits.Count > 0)
        {
            var ordered = hits.OrderBy(h => T(h.Event)).ToList();
            var first = T(ordered[0].Event); var last = T(ordered[^1].Event);
            bool anyDelete = hits.Any(h => h.Pattern.Kind != "resize");   // "inhibit" (wbadmin/bcdedit, T1490) weighs like a delete
            bool vssOnly = hits.All(h => h.Pattern.Tool is "vssadmin" or "wmic" or "diskshadow" or "wmi-cim");
            var near = sysEvents.Where(e => first is { } f && T(e) is { } t && t >= f - c.Options.ImpactWindow && t <= (last ?? f) + c.Options.ImpactWindow).ToList();
            // the effects of a command follow it at once; the records of other hours are told in the text, they are not of this finding
            var effects = near.Where(e => T(e) >= first && T(e) <= last + TimeSpan.FromMinutes(10)).OrderBy(T).Take(8).ToList();
            var impact = (first is null ? [] : c.Existing.Concat(o).Where(f => IsImpactFinding(f, lists) && (f.FirstSeenUtc ?? f.LastSeenUtc) is { } ft && (ft - first.Value).Duration() <= c.Options.ImpactWindow)).ToList();
            var sev = !anyDelete ? Severity.Low : impact.Count > 0 ? Severity.High : Severity.Medium;
            bool processStart = hits.Any(h => h.ProcessStart);
            // Team A G4: a 4104 script block is TEXT Windows saw, not proof that the action ran; say so, and name the dev-script alternative when the script sits in a dev/build folder.
            var scriptHits = hits.Where(h => !h.ProcessStart).ToList();
            bool devScript = scriptHits.Any(h => Correlation.IsDevOrBuildScriptPath(F(h.Event, "Path")));
            var scriptNote = scriptHits.Count == 0 ? "" : scriptHits.Count == hits.Count
                ? " Windows a văzut acest text într-un bloc de script PowerShell; nu dovedește că acțiunea s-a executat."
                : $" {scriptHits.Count} din {LogAnalyzer.Dfir.Language.RoText.Count(hits.Count, "înregistrare", "înregistrări")} sunt text văzut de Windows într-un bloc de script PowerShell; textul nu dovedește că acțiunea s-a executat.";
            var vssUser = F(ordered[0].Event, "SubjectUserName", "User");
            var vssAct = anyDelete ? vssOnly ? "o comandă care șterge copiile de rezervă ale discului (copiile de umbră, din care se pot recupera fișierele)" : "o comandă care șterge copiile de rezervă sau dezactivează recuperarea sistemului"
                                   : "o comandă care reduce spațiul copiilor de rezervă ale discului (copiile de umbră)";
            var vssPlain = (PlainPhrases.KnownActor(vssUser) ? "a lansat " : "S-a lansat ") + vssAct + (hits.Count > 1 ? $" ({LogAnalyzer.Dfir.Language.RoText.Count(hits.Count, "comandă", "comenzi")} de acest fel)" : "") +
                           "; jurnalul arată că a fost lansată, nu că ștergerea a reușit" + (impact.Count > 0 ? "; în aceeași perioadă probele arată și alte semne de distrugere sau de criptare a datelor" : "");
            o.Add(new Finding
            {
                PlainWhat = vssPlain,
                FindingId = c.NextId(), RuleId = "VSS-SNAPSHOT-DELETED",
                Title = anyDelete ? vssOnly ? "Comandă de ștergere a copiilor de umbră (VSS) înregistrată" : "Comandă de ștergere a copiilor de rezervă sau de dezactivare a recuperării sistemului înregistrată" : "Comandă de reducere a spațiului copiilor de umbră (VSS) înregistrată",
                Severity = sev, Category = "Impact", Classification = impact.Count > 0 ? Classification.Correlated : Classification.Direct,
                Confidence = impact.Count > 0 ? Confidence.High : Confidence.Medium, MitreTechniqueId = "T1490",
                FirstSeenUtc = first, LastSeenUtc = effects.Count > 0 && T(effects[^1]) > last ? T(effects[^1]) : last, User = F(ordered[0].Event, "SubjectUserName", "User"), Process = ordered[0].Event.Process,
                Description = $"{LogAnalyzer.Dfir.Language.RoText.Count(hits.Count, "comandă", "comenzi")} ({string.Join(", ", hits.Select(h => $"{h.Pattern.Tool} {h.Pattern.Kind}").Distinct())}): {Join(hits.Select(h => h.Command.ReplaceLineEndings(" ").Length > 160 ? h.Command.ReplaceLineEndings(" ")[..160] + "…" : h.Command.ReplaceLineEndings(" ")), 3)}. " +
                              "Înregistrarea arată că a fost lansată comanda; nu arată că ștergerea a reușit sau ce copii existau." + scriptNote +
                              (near.Count > 0 ? $" Evenimente de sistem VSS/volsnap în ±{c.Options.ImpactWindow.TotalHours:0} h: {Join(near.Select(e => $"{e.Provider} {e.EventId}"), 6)} (volsnap 33 = cea mai veche copie ștearsă pentru limita de spațiu; 8193/8194 = erori VSS)." : "") +
                              (impact.Count > 0 ? $" Dovezi de impact deja în caz: {Join(impact.Select(f => f.Title), 3)}." : ""),
                ClassificationReason = impact.Count > 0 ? "Comandă de ștergere a copiilor de umbră și, în ±24 h, o constatare de impact existentă (nu un detector nou)." : "Linie de comandă de ștergere a copiilor de umbră în 4688 / Sysmon 1 / PowerShell 4104.",
                SemanticType = processStart ? SemanticType.Execution : SemanticType.Observation,
                SupportingEvidence = ordered.Take(12).Select(h => Ref(h.Event, $"{h.Event.EventId} {h.Pattern.Tool} {h.Pattern.Kind}")).Concat(effects.Select(e => Ref(e, $"{e.Provider} {e.EventId}"))).ToList(),
                RelatedFindingIds = impact.Select(f => f.FindingId).ToList(),
                AlternativeExplanations = ["Administratorii șterg sau redimensionează copiile de umbră pentru a elibera spațiu sau înainte de o reconfigurare.", "Software de backup poate folosi aceste comenzi.",
                    .. (devScript ? new[] { "Script de dezvoltare/compilare sau de test (calea scriptului este într-un folder de dezvoltare), care conține doar textul comenzii." } : [])],
            });
            return;
        }

        var vol = sysEvents.Where(e => e.Provider.Equals("volsnap", StringComparison.OrdinalIgnoreCase)).OrderBy(T).ToList();
        if (vol.Count == 0) return;
        bool aborted = vol.Any(e => e.EventId == "25");
        o.Add(new Finding
        {
            PlainWhat = (aborted ? "Windows a abandonat copiile de rezervă ale discului (copiile de umbră) pentru că spațiul rezervat lor nu a putut crește"
                                 : "Windows a șters cea mai veche copie de rezervă a discului (copie de umbră) ca să respecte limita de spațiu") +
                        "; sunt efecte ale limitei de spațiu, iar în probe nu apare nicio comandă de ștergere dată de cineva",
            FindingId = c.NextId(), RuleId = "VSS-SNAPSHOT-DELETED",
            Title = aborted ? "Copii umbră (VSS) abandonate de sistem: spațiul de stocare nu a putut crește" : "Cea mai veche copie umbră (VSS) ștearsă de sistem pentru limita de spațiu",
            Severity = aborted ? Severity.Low : Severity.Info, Category = "Impact", Classification = Classification.Direct, Confidence = Confidence.Medium, MitreTechniqueId = "T1490",
            FirstSeenUtc = T(vol[0]), LastSeenUtc = T(vol[^1]),
            Description = $"volsnap: {Join(vol.Select(e => e.EventId))} ({LogAnalyzer.Dfir.Language.RoText.Count(vol.Count, "eveniment", "evenimente")}). 33 = cea mai veche copie a fost ștearsă pentru a respecta limita de spațiu setată; 25 = copii abandonate pentru că spațiul nu a putut crește peste limită. " +
                          "Sunt efecte ale limitei de spațiu, nu dovada unei ștergeri făcute de un utilizator; nu există în caz o comandă de ștergere.",
            ClassificationReason = "Evenimente volsnap 25/33 în jurnalul System; nicio linie de comandă de ștergere a copiilor de umbră în caz.",
            SemanticType = SemanticType.Observation,
            SupportingEvidence = vol.Take(12).Select(e => Ref(e, $"volsnap {e.EventId}")).ToList(),
            AlternativeExplanations = ["Limita de spațiu pentru copiile de umbră a fost atinsă (cauza obișnuită).", "O eroare de I/O pe volum."],
        });
    }

    private static bool IsImpactFinding(Finding f, VssLists lists) =>
        f.RuleId != RulePatterns.NotEvaluatedRuleId &&   // a "neevaluat" gap shares the category but is never impact evidence
        (lists.ImpactMitreIds.Contains(f.MitreTechniqueId, StringComparer.OrdinalIgnoreCase) ||
        lists.ImpactCategories.Contains(f.Category, StringComparer.OrdinalIgnoreCase) && f.RuleId != "VSS-SNAPSHOT-DELETED" ||
        f.RuleId == "DEF-DETECTION" && lists.ImpactDetectionKeywords.Any(k => (f.Title + " " + f.Description).Contains(k, StringComparison.OrdinalIgnoreCase)));
}
