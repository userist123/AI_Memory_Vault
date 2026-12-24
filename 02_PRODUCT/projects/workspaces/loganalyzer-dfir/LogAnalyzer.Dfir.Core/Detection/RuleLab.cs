using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.IO;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Language;

namespace LogAnalyzer.Dfir.Detection;

public enum RuleLabKind { Sigma, Yara, Ioc }

public sealed record RuleLabMatch(string RuleId, string EvidenceId, string Locator, DateTimeOffset? TimeUtc, string Match)
{
    public string Key => $"{RuleId}|{EvidenceId}|{Locator}";
}

/// <summary>One test of a rule on a case: whether it loaded, why not, and what it matched (with the counts per evidence item).</summary>
public sealed class RuleLabRun
{
    public bool Valid => Errors.Count == 0;
    public List<string> Errors { get; } = [];
    public List<RuleLabMatch> Matches { get; } = [];
    /// <summary>What the result cannot show, said next to it (for example rule fields the corpus does not carry).</summary>
    public List<string> Notes { get; } = [];
    public int CorpusEvents { get; init; }
    /// <summary>The evidence files the YARA rule was really run on.</summary>
    public int CorpusFiles { get; set; }
    public RuleLabKind Kind { get; init; }
    /// <summary>Not empty: no rule of the text had anything to check, and what was missing. "0 matches" is then not a result.</summary>
    public string NothingToCheck { get; set; } = "";
    public string Summary => !Valid ? "regula NU s-a încărcat: " + string.Join("; ", Errors)
        : $"{LogAnalyzer.Dfir.Language.RoText.Count(Matches.Count, "potrivire", "potriviri")} în "
          + (Kind == RuleLabKind.Yara ? LogAnalyzer.Dfir.Language.RoText.Count(CorpusFiles, "fișier scanat", "fișiere scanate") : $"{LogAnalyzer.Dfir.Language.RoText.Count(CorpusEvents, "eveniment", "evenimente")} și {LogAnalyzer.Dfir.Language.RoText.Count(CorpusFiles, "fișier", "fișiere")}")
          + (NothingToCheck.Length > 0 && Matches.Count == 0 ? ", dar regula nu a avut ce verifica: " + NothingToCheck : "")
          + (Notes.Count > 0 ? ". ATENȚIE: " + string.Join(" ", Notes) : "");
}

public sealed record RuleLabDiff(IReadOnlyList<RuleLabMatch> Added, IReadOnlyList<RuleLabMatch> Removed, int Kept)
{
    public string Summary => $"față de versiunea anterioară: {LogAnalyzer.Dfir.Language.RoText.Count(Added.Count, "potrivire nouă", "potriviri noi")}, {LogAnalyzer.Dfir.Language.RoText.Count(Removed.Count, "pierdută", "pierdute")}, {LogAnalyzer.Dfir.Language.RoText.Count(Kept, "păstrată", "păstrate")}";
}

/// <summary>
/// Master plan 6.8, the rule lab: a Sigma, YARA or IOC rule is loaded exactly as the detection engine loads it (same parser, same errors), run
/// on the timeline and files of a case, compared with an earlier version of itself (matches added and lost) and, once it loads, added to the
/// case's own Rules folder (audited, hashed into custody) so the next analysis of the case uses it. A Sigma correlation (correlation:) is tested like a base rule, together with the base rules of the same text (multi-document, separated by ---; the lab has no other files). A rule is never changed or "fixed" here:
/// what does not load is refused with the parser's reason.
/// </summary>
public static class RuleLab
{
    /// <summary>Larger evidence files are not run through a rule under test; they are named in the result.</summary>
    public const long MaxFileBytes = 64L * 1024 * 1024;

    public static string Folder(RuleLabKind k) => k switch { RuleLabKind.Sigma => "sigma", RuleLabKind.Yara => "yara", _ => "ioc" };
    public static string Extension(RuleLabKind k) => k switch { RuleLabKind.Sigma => ".yml", RuleLabKind.Yara => ".yar", _ => ".csv" };

    /// <summary>A file name the rule can be stored under: letters, digits, - and _, with the kind's extension.</summary>
    public static string? SafeName(string name, RuleLabKind kind)
    {
        name = (name ?? "").Trim();
        if (name.IndexOfAny(['/', '\\', ':']) >= 0) return null;   // a path is refused, never silently cut to its last part
        var stem = name.EndsWith(Extension(kind), StringComparison.OrdinalIgnoreCase) ? name[..^Extension(kind).Length] : name;
        if (!System.Text.RegularExpressions.Regex.IsMatch(stem, "^[A-Za-z0-9][A-Za-z0-9_-]{0,63}$")) return null;
        return stem + Extension(kind);
    }

    /// <exception cref="OperationCanceledException">The test was stopped: there is no result.</exception>
    public static RuleLabRun Test(RuleLabKind kind, string name, string ruleText, IReadOnlyList<TimelineEvent> timeline, IReadOnlyList<EvidenceItem> files, Func<EvidenceItem, byte[]> read,
        CancellationToken ct = default)
    {
        var file = SafeName(name, kind);
        var run = new RuleLabRun { CorpusEvents = timeline.Count, Kind = kind };
        if (file is null) { run.Errors.Add("numele regulii: litere, cifre, - și _, cel mult 64 de caractere"); return run; }
        if (string.IsNullOrWhiteSpace(ruleText)) { run.Errors.Add("regula este goală"); return run; }

        var root = Path.Combine(Path.GetTempPath(), "LogAnalyzer-rulelab", Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(Path.Combine(root, Folder(kind)));
            File.WriteAllText(Path.Combine(root, Folder(kind), file), ruleText);
            var engine = DetectionEngine.Load(root);
            foreach (var g in engine.LoadErrors) (g.Status == EvidenceStatus.Partial ? run.Notes : run.Errors).Add(g.Reason);
            if (!run.Valid) return run;
            if (engine.Rules.Count == 0) { run.Errors.Add("fișierul nu conține nicio regulă"); return run; }
            int loadErrorsBefore = engine.LoadErrors.Count;
            void Keep(IEnumerable<DetectionResult> found)
            {
                foreach (var d in found) run.Matches.Add(new RuleLabMatch(d.RuleId, d.EvidenceId, d.Locator, d.TimeUtc, d.Match));
            }
            if (kind == RuleLabKind.Yara) ScanFiles(engine, run, files, read, Keep, ct);
            else Keep(engine.Run(timeline, [], read, ct: ct));
            // a regex timeout or a failure during the run is an error of the rule; a partial note (events without a field, a cap) is said, not a refusal
            foreach (var g in engine.LoadErrors.Skip(loadErrorsBefore)) (g.Status == EvidenceStatus.Partial ? run.Notes : run.Errors).Add(g.Reason);
            if (kind == RuleLabKind.Sigma) SayWhatWasMissing(engine, run, timeline);
            return run;
        }
        finally
        {
            try { Directory.Delete(root, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    private static void ScanFiles(DetectionEngine engine, RuleLabRun run, IReadOnlyList<EvidenceItem> evidence, Func<EvidenceItem, byte[]> read,
        Action<IEnumerable<DetectionResult>> keep, CancellationToken ct)
    {
        var skipped = new List<string>();
        foreach (var e in evidence.Where(e => e.SourceType == "file"))
        {
            ct.ThrowIfCancellationRequested();
            var name = e.OriginalName.Length > 0 ? e.OriginalName : e.EvidenceId;
            var tooLarge = $"{name} (peste {MaxFileBytes / (1024 * 1024)} MB)";
            if (e.Size > MaxFileBytes) { skipped.Add(tooLarge); continue; }
            byte[] data;
            try { data = read(e); }
            catch (Exception ex) when (ex is not (OutOfMemoryException or OperationCanceledException)) { skipped.Add($"{name} (nu a putut fi citit: {ErrorText.Of(ex).TrimEnd('.')})"); continue; }
            if (data.LongLength > MaxFileBytes) { skipped.Add(tooLarge); continue; }
            run.CorpusFiles++;
            keep(engine.Run([], [e], _ => data, ct: ct));
        }
        if (run.CorpusFiles == 0) run.NothingToCheck = "niciun fișier probă nu a fost scanat";
        if (skipped.Count > 0)
            run.Notes.Add($"{LogAnalyzer.Dfir.Language.RoText.Count(skipped.Count, "fișier nescanat", "fișiere nescanate")}: {string.Join("; ", skipped.Take(20))}"
                + (skipped.Count > 20 ? $"; … încă {skipped.Count - 20}" : "") + ".");
        var other = evidence.Count(e => e.SourceType != "file");
        if (other > 0) run.Notes.Add($"YARA scanează numai probele de tip fișier; celelalte ({other}: jurnale, registre și altele) nu au fost scanate.");
    }

    /// <summary>Per rule: did the case hold any event of its log and event ids, and do those events carry the fields it reads?</summary>
    private static void SayWhatWasMissing(DetectionEngine engine, RuleLabRun run, IReadOnlyList<TimelineEvent> timeline)
    {
        var rules = engine.SigmaRules.ToList();
        var blind = engine.NotCheckable.Where(u => u.RuleId.StartsWith("SIGMA:", StringComparison.Ordinal)).ToList();
        if (blind.Count > 0 && blind.Count >= rules.Count) run.NothingToCheck = UncheckedRules.Describe(blind);
        else if (engine.NotCheckable.Count > 0)
            run.Notes.Add($"Din regulile textului, {engine.NotCheckable.Count} nu au avut ce verifica: {UncheckedRules.Describe(engine.NotCheckable)}.");

        // lab 2026-11-08: a reopened case reads its timeline from timeline.csv, which keeps no parser fields, so a rule on TargetUserName
        // matched nothing and only "0" was shown. Fields no event of the rule's own log carries are named.
        var byChannel = SigmaLite.ByChannel(timeline);
        var missing = new List<string>();
        foreach (var rule in rules)
        {
            var events = SigmaLite.Of(byChannel, rule);
            if (events.Count > 0) missing.AddRange(rule.Rule.Fields.Where(f => !events.Any(e => SigmaLite.HasField(e, f))));
        }
        if (missing.Count > 0)
            run.Notes.Add($"niciun eveniment al cazului nu are câmpurile {string.Join(", ", missing.Distinct(StringComparer.OrdinalIgnoreCase))} în jurnalul pe care îl verifică regula, deci condițiile pe ele nu pot fi îndeplinite; un caz redeschis are cronologia din timeline.csv, fără câmpurile parserelor: reanalizați cazul (tab „Rulări și diferențe”) și testați din nou.");
    }

    public static RuleLabDiff Diff(RuleLabRun before, RuleLabRun after)
    {
        var b = before.Matches.Select(m => m.Key).ToHashSet(StringComparer.Ordinal);
        var a = after.Matches.Select(m => m.Key).ToHashSet(StringComparer.Ordinal);
        return new RuleLabDiff(after.Matches.Where(m => !b.Contains(m.Key)).ToList(), before.Matches.Where(m => !a.Contains(m.Key)).ToList(), a.Count(b.Contains));
    }

    /// <summary>
    /// Adds a rule that loads to the case's Rules folder (case-specific rules, used by the next analysis). Refused on a read-only case, for a rule
    /// that does not load, or over an existing file (a new version gets a new name, so earlier analyses stay explainable).
    /// </summary>
    public static StateResult AddToCase(CaseWorkspace ws, RuleLabKind kind, string name, string ruleText, RuleLabRun tested)
    {
        if (ws.IsReadOnly) return StateResult.Refuse("caz doar pentru citire: " + ws.ReadOnlyReason);
        if (!tested.Valid) return StateResult.Refuse("regula nu s-a încărcat la test; nu se adaugă");
        if (tested.Kind != kind) return StateResult.Refuse("tipul ales nu este cel cu care a fost testată regula; testați din nou");
        var file = SafeName(name, kind);
        if (file is null) return StateResult.Refuse("numele regulii nu este valid");
        var rel = $"Rules/{Folder(kind)}/{file}";
        var full = Path.Combine(ws.Root, "Rules", Folder(kind), file);
        if (File.Exists(full)) return StateResult.Refuse($"există deja {rel}; o versiune nouă primește alt nume, ca analizele anterioare să rămână explicabile");
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        using (var fs = new FileStream(full, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        using (var w = new StreamWriter(fs, new System.Text.UTF8Encoding(false))) w.Write(ruleText);
        ws.RecordOutput(rel, "RuleLab", "1");
        ws.Audit("rule.added_to_case", $"{rel} {tested.Summary}");
        return StateResult.Success;
    }
}
