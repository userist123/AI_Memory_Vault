using LogAnalyzer.Dfir.HashSets;
using LogAnalyzer.Dfir.IO;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;

namespace LogAnalyzer.Dfir.Detection;

/// <summary>
/// Loads detection rules from one or more folders (ioc/*.csv, yara/*.yar, sigma/*.yml) and runs them over a case:
/// Sigma and IOC on the timeline, hash IOC on the evidence files, YARA on evidence of type "file". A rule file that does
/// not load is reported as a gap with its error; it never stops the analysis and is never silently skipped.
/// </summary>
public sealed class DetectionEngine
{
    public const long MaxYaraFileBytes = 256L * 1024 * 1024;
    /// <summary>Rule files loaded per kind and folder; thousands of small files must not exhaust the memory or the time of the analysis.</summary>
    public const int MaxRuleFiles = 5_000;

    private readonly List<IocMatcher> _iocs = [];
    private readonly List<YaraLite> _yara = [];
    private readonly List<SigmaLite> _sigma = [];
    private readonly List<SigmaCorrelation> _correlations = [];
    /// <summary>Fingerprint sets imported by the operator (HashSetLibrary). Known-bad matches become hash detections in <see cref="Run"/>; known-good ones are labels, kept out of the detections.</summary>
    public IReadOnlyList<KnownHashSet> KnownHashSets { get; set; } = [];
    public List<EvidenceGap> LoadErrors { get; } = [];

    /// <summary>
    /// The rule folders that were named but do not exist at the time of the load, as given. Some are optional (a case without its own rules); the caller that
    /// NEEDS one (the folder of the approved package) says in its report that those rules were not applied.
    /// </summary>
    public List<string> MissingRuleRoots { get; } = [];
    /// <summary>Rule evaluations that hit a regex match timeout in <see cref="Run"/>. Each is also in <see cref="LoadErrors"/> as a FAILED gap.</summary>
    public List<RuleTimeout> Timeouts { get; } = [];
    /// <summary>Rules of the last <see cref="Run"/> that had nothing to check: the case has no event of their log (or event ids), or no file to scan.
    /// Their silence is not a result.</summary>
    public List<UncheckedRule> NotCheckable { get; } = [];
    private readonly Dictionary<string, (string Sha, string File)> _ids = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<DetectionRule> Rules =>
        _iocs.Select(i => i.RuleSet)
            .Concat(KnownHashSets.Where(h => h.Info.Category == HashSetCategory.KnownBad).Select(h => new DetectionRule($"HASHSET:{h.Info.Id}", h.Info.Version, DetectionKind.Hash,
                $"Set de amprente {h.Info.Name} ({h.Info.EntryCount} intrări)", h.Info.SourceSha256, h.Info.SourceFileName)))
            .Concat(_yara.SelectMany(y => y.Rules.Select(r => r.Identity)))
            .Concat(_sigma.SelectMany(s => s.Rules.Select(r => r.Identity)))
            .Concat(_correlations.Select(c => c.Identity)).ToList();

    internal IEnumerable<SigmaLite.CompiledRule> SigmaRules => _sigma.SelectMany(s => s.Compiled);

    public static DetectionEngine Load(params string[] ruleRoots) => Load(null, ruleRoots);

    /// <param name="matchTimeout">Regex match timeout for every Sigma and YARA pattern; null keeps each engine's default.</param>
    /// <param name="ruleRoots">Folders holding ioc/, yara/ and sigma/ subfolders.</param>
    public static DetectionEngine Load(TimeSpan? matchTimeout, params string[] ruleRoots)
    {
        var e = new DetectionEngine();
        e.MissingRuleRoots.AddRange(ruleRoots.Where(r => r.Length > 0 && !Directory.Exists(r)));
        foreach (var root in ruleRoots.Where(Directory.Exists))
        {
            foreach (var f in e.Capped(Files(root, "ioc", "*.csv"))) e.Try(f, () =>
            {
                var ioc = IocMatcher.LoadCsv(f);
                e._iocs.Add(ioc);
                if (ioc.Refused.Count > 0)
                    e.LoadErrors.Add(new EvidenceGap($"Regulă {Path.GetFileName(f)}", EvidenceStatus.Partial,
                        $"{RoText.Count(ioc.Refused.Values.Sum(), "indicator nu este folosit", "indicatori nu sunt folosiți")} din listă: {ioc.RefusedText}",
                        "Acești indicatori nu au fost căutați în probe", "Folosiți un tip de indicator acceptat de aplicație și o valoare validă", "Da"));
            });
            foreach (var f in e.Capped(Files(root, "yara", "*.yar"))) e.Try(f, () =>
            {
                var yara = YaraLite.Parse(SafeYaml.ReadFile(f, SafeYamlLimits.Rule), Path.GetFileName(f), matchTimeout);   // the name, never the folder: rules.json leaves the computer with the case
                e._yara.Add(yara);
                foreach (var r in yara.Rules) e.CheckId(r.Identity, f);
            });
            foreach (var f in e.Capped(Files(root, "sigma", "*.yml").Concat(Files(root, "sigma", "*.yaml")).Distinct()))
                e.Try(f, () =>
                {
                    var sigma = SigmaLite.Load(matchTimeout ?? SigmaLite.DefaultMatchTimeout, (Path.GetFileName(f), SafeYaml.ReadFile(f, SafeYamlLimits.Rule)));
                    e._sigma.Add(sigma);
                    foreach (var r in sigma.Rules) e.CheckId(r.Identity, f);
                    foreach (var bad in sigma.Refused)
                        e.LoadErrors.Add(new EvidenceGap($"Regulă {Path.GetFileName(f)}", EvidenceStatus.Failed, $"regulă refuzată, {bad.Document}: {bad.Reason} (celelalte documente din fișier sunt aplicate)",
                            "Regula nu a fost aplicată", "Corectați fișierul regulii", "Da"));
                    foreach (var note in sigma.Notes)
                        e.LoadErrors.Add(new EvidenceGap($"Regulă {Path.GetFileName(f)}", EvidenceStatus.Partial, note, "O parte din condițiile regulii nu poate fi îndeplinită", "Corectați fișierul regulii", "Da"));
                });
        }
        e.ResolveCorrelations();
        return e;
    }

    /// <summary>Correlation documents refer to base rules of any loaded file, so they are resolved once every file is loaded. A document that does not resolve is a load error (gap), never skipped.</summary>
    private void ResolveCorrelations()
    {
        var baseRules = _sigma.SelectMany(s => s.Rules).ToList();
        var pending = _sigma.SelectMany(s => s.Correlations).ToList();
        var corrRefs = pending.SelectMany(p => new[] { p.Id, p.Name }).Where(x => x.Length > 0).ToList();
        foreach (var p in pending) Try(p.File, () => _correlations.Add(SigmaCorrelation.Parse(p.File, p.Yaml, baseRules, corrRefs)));
    }

    private static IEnumerable<string> Files(string root, string sub, string pattern) =>
        Directory.Exists(Path.Combine(root, sub)) ? Directory.GetFiles(Path.Combine(root, sub), pattern).Order(StringComparer.Ordinal) : [];

    private IEnumerable<string> Capped(IEnumerable<string> files)
    {
        var all = files.ToList();
        if (all.Count > MaxRuleFiles)
            LoadErrors.Add(new EvidenceGap("Reguli de detecție", EvidenceStatus.Failed,
                $"{RoText.Count(all.Count, "fișier de reguli", "fișiere de reguli")} într-un folder; se încarcă primele {RoText.Number(MaxRuleFiles)} în ordinea numelui. Neîncărcate, de la „{Path.GetFileName(all[MaxRuleFiles])}” până la „{Path.GetFileName(all[^1])}”",
                "Regulile din fișierele neîncărcate nu au fost aplicate", "Împărțiți sau reduceți setul de reguli", "Da"));
        return all.Take(MaxRuleFiles);
    }

    /// <summary>Two different rules under one identifier (for example a case rule that imitates a shipped one) are said, naming both files.</summary>
    private void CheckId(DetectionRule rule, string file)
    {
        if (_ids.TryAdd(rule.RuleId, (rule.Sha256, file))) return;
        var first = _ids[rule.RuleId];
        if (first.Sha == rule.Sha256 || first.File == file) return;
        LoadErrors.Add(new EvidenceGap($"Regulă {Path.GetFileName(file)}", EvidenceStatus.Partial,
            $"identificatorul {rule.RuleId} este folosit de două reguli diferite ({Path.GetFileName(first.File)} și {Path.GetFileName(file)}); potrivirile lor se deosebesc numai prin SHA-256",
            "Un rezultat cu acest identificator poate veni de la oricare dintre ele", "Verificați care regulă este cea așteptată", "Da"));
    }

    private void Try(string file, Action load)
    {
        try { load(); }
        // one bad rule file never stops the analysis, whatever it throws, and is always listed as refused
        catch (Exception ex) when (ex is not OutOfMemoryException and not OperationCanceledException)
        {
            var reason = ex is FormatException or InvalidDataException ? ErrorText.Of(ex) : $"fișierul regulii nu a putut fi citit sau prelucrat ({ex.GetType().Name})";
            LoadErrors.Add(new EvidenceGap($"Regulă {Path.GetFileName(file)}", EvidenceStatus.Failed, $"regulă refuzată: {reason}",
                "Regula nu a fost aplicată", "Corectați fișierul regulii", "Da"));
        }
    }

    /// <param name="readEvidence">Returns the bytes of a stored evidence file (the caller controls access and size).</param>
    /// <param name="budget">Time and result limits; null = <see cref="DetectionBudget.Default"/>. A limit that is reached is stated in <see cref="LoadErrors"/>.</param>
    /// <exception cref="OperationCanceledException">The token was cancelled: no results are returned.</exception>
    public List<DetectionResult> Run(IReadOnlyList<TimelineEvent> timeline, IReadOnlyList<EvidenceItem> evidence, Func<EvidenceItem, byte[]> readEvidence,
        DetectionBudget? budget = null, CancellationToken ct = default)
    {
        budget ??= DetectionBudget.Default;
        long start = budget.Clock.GetTimestamp();
        var results = new List<DetectionResult>();
        var timedOut = new List<RuleTimeout>();
        var baseMatches = new List<(DetectionRule Rule, TimelineEvent Event)>();
        var referenced = _correlations.SelectMany(c => c.Referenced).Select(r => r.RuleId + "|" + r.Sha256).ToHashSet(StringComparer.Ordinal);
        var incomplete = new HashSet<string>(StringComparer.Ordinal);      // referenced rules whose matches did not all reach the correlations
        int capped = 0;                                                    // Sigma and IOC matches in the result

        NotCheckable.Clear();
        var byChannel = SigmaLite.ByChannel(timeline);
        var unchecked_ = new HashSet<string>(StringComparer.Ordinal);
        foreach (var s in _sigma)
            foreach (var rule in s.Compiled)
            {
                var identity = rule.Rule.Identity;
                var key = identity.RuleId + "|" + identity.Sha256;
                var events = SigmaLite.Of(byChannel, rule);
                if (!SigmaLite.Checkable(events, rule).Any())
                {
                    unchecked_.Add(key);
                    NotCheckable.Add(new UncheckedRule(identity.RuleId, rule.Rule.Title,
                        events.Count == 0 ? $"jurnalul {rule.Rule.Channel} (lipsește din caz)"
                                          : $"evenimentele {string.Join(", ", rule.EventIds!.Order(StringComparer.Ordinal))} din jurnalul {rule.Rule.Channel}"));
                }
                var meter = new RuleMeter(budget, start, ct);
                int hits = 0, kept = 0;
                foreach (var e in s.Matches(rule, events, timedOut, meter))
                {
                    hits++;
                    if (kept < budget.MaxResultsPerRule && capped < budget.MaxResults)
                    {
                        results.Add(SigmaLite.ToResult(rule.Rule, e));      // base rules always report their own matches (generate has no effect)
                        kept++; capped++;
                    }
                    if (!referenced.Contains(key)) continue;
                    if (baseMatches.Count < budget.MaxCorrelationMatches) baseMatches.Add((identity, e));
                    else incomplete.Add(key);
                }
                if (meter.Stopped is { } why)
                {
                    incomplete.Add(key);
                    Stopped(rule.Rule.Title, identity.RuleId, why, meter.Evaluated, events.Count, "eveniment", "evenimente");
                }
                if (hits > kept) Cut(rule.Rule.Title, identity.RuleId, hits, kept);
            }

        foreach (var c in _correlations)
        {
            var blind = c.Referenced.Count(r => unchecked_.Contains(r.RuleId + "|" + r.Sha256));
            // a temporal correlation needs every referenced rule; a counting one only needs some event of any of them
            if (blind > 0 && (blind == c.Referenced.Count || c.Type is SigmaCorrelationType.Temporal or SigmaCorrelationType.TemporalOrdered))
                NotCheckable.Add(new UncheckedRule(c.Identity.RuleId, c.Title, "evenimentele regulilor referite"));
            var meter = new RuleMeter(budget, start, ct);
            if (meter.Expired())
            {
                LoadErrors.Add(new EvidenceGap($"Corelare {c.Title}", EvidenceStatus.Partial, $"neevaluată: {meter.Stopped}",
                    "Lipsa unei corelări nu înseamnă că activitatea nu a existat", "Reduceți setul de reguli sau cronologia și reluați", "Da"));
                continue;
            }
            var cr = c.Evaluate(baseMatches);
            results.AddRange(cr.Hits.Select(SigmaCorrelation.ToResult));
            foreach (var gap in cr.Gaps)
                LoadErrors.Add(new EvidenceGap($"Corelare {c.Title}", EvidenceStatus.Partial, gap, "Corelarea s-a calculat fără aceste evenimente: lipsa unei corelări nu înseamnă că activitatea nu a existat",
                    "Completați ora sau câmpul în sursă ori reanalizați cu parserul potrivit", "Parțial"));
            foreach (var t in timedOut.Where(t => c.Referenced.Any(r => r.RuleId == t.RuleId)))
                LoadErrors.Add(new EvidenceGap($"Corelare {c.Title}", EvidenceStatus.Partial, $"regula referită {t.RuleId} a depășit timpul la evaluare; corelarea poate fi incompletă",
                    "Corelarea nu a văzut toate potrivirile regulii", "Simplificați expresia regulată a regulii", "Da"));
            foreach (var r in c.Referenced.Where(r => incomplete.Contains(r.RuleId + "|" + r.Sha256)))
                LoadErrors.Add(new EvidenceGap($"Corelare {c.Title}", EvidenceStatus.Partial, $"regula referită {r.RuleId} a fost oprită de o limită; corelarea poate fi incompletă",
                    "Corelarea nu a văzut toate potrivirile regulii", "Reduceți setul de reguli sau cronologia și reluați", "Da"));
        }

        foreach (var i in _iocs)
        {
            var meter = new RuleMeter(budget, start, ct);
            int hits = 0, kept = 0;
            void Keep(DetectionResult r)
            {
                hits++;
                if (capped >= budget.MaxResults) return;
                results.Add(r); kept++; capped++;
            }
            foreach (var r in i.MatchEvents(Metered(timeline, meter))) Keep(r);
            if (meter.Stopped is { } why) Stopped(i.RuleSet.Title, i.RuleSet.RuleId, why, meter.Evaluated, timeline.Count, "eveniment", "evenimente");
            foreach (var r in i.MatchEvidence(evidence)) Keep(r);
            if (hits > kept) Cut(i.RuleSet.Title, i.RuleSet.RuleId, hits, kept);
        }
        ct.ThrowIfCancellationRequested();
        if (KnownHashSets.Count > 0) results.AddRange(HashSetMatcher.ToDetections(HashSetMatcher.Match(KnownHashSets, evidence, timeline)));
        if (_yara.Count > 0) RunYara(evidence, readEvidence, budget, start, ct, results, timedOut);
        foreach (var t in timedOut)
        {
            Timeouts.Add(t);
            LoadErrors.Add(new EvidenceGap($"Regulă {t.Title}", EvidenceStatus.Failed, $"Timeout la evaluarea regulii {t.RuleId}: {t.Detail}",
                "Regula nu a fost evaluată pe intrarea afectată: lipsa unei potriviri nu înseamnă că intrarea e curată", "Simplificați expresia regulată a regulii sau evaluați regula cu alt instrument", "Da"));
        }
        ct.ThrowIfCancellationRequested();
        return results;
    }

    private void RunYara(IReadOnlyList<EvidenceItem> evidence, Func<EvidenceItem, byte[]> readEvidence, DetectionBudget budget, long start, CancellationToken ct,
        List<DetectionResult> results, List<RuleTimeout> timedOut)
    {
        var meters = new Dictionary<YaraLite.YaraRule, RuleMeter>(ReferenceEqualityComparer.Instance);
        foreach (var y in _yara)
            foreach (var r in y.Rules) meters[r] = new RuleMeter(budget, start, ct);
        int files = 0;
        foreach (var e in evidence.Where(e => e.SourceType == "file"))
        {
            ct.ThrowIfCancellationRequested();
            if (e.Size > MaxYaraFileBytes)
            {
                LoadErrors.Add(new EvidenceGap(e.OriginalName, EvidenceStatus.SkippedByDesign, $"fișier de {RoText.Count(e.Size, "octet", "octeți")}, peste limita YARA de {RoText.Number(MaxYaraFileBytes)}",
                    "Fișierul nu a fost scanat cu YARA", "Scanare separată", "Da"));
                continue;
            }
            files++;
            // a file no rule may still be run on is not even read
            if (meters.Values.All(m => m.Stopped is not null)) continue;
            var data = readEvidence(e);
            foreach (var y in _yara)
                foreach (var m in y.Scan(data, timedOut, e.EvidenceId, r => meters[r]))
                    results.Add(new DetectionResult(m.Rule.Identity.RuleId, m.Rule.Identity.Version, m.Rule.Identity.Sha256, DetectionKind.Yara,
                        m.Rule.Identity.Title, e.EvidenceId, "file", e.Sha256,
                        $"{e.OriginalName}: " + string.Join(", ", m.Counts.Where(c => c.Value > 0).Select(c => $"{c.Key}×{c.Value} (prima la 0x{m.FirstOffsets[c.Key]:X})")),
                        Classification.Direct, RuleStatus.Of(m.Rule.Meta.GetValueOrDefault("severity", ""), RuleStatus.IsMature(m.Rule.Meta.GetValueOrDefault("status", ""))),
                        RuleStatus.Reason($"Fișierul îndeplinește regula YARA {m.Rule.Name}: {m.Rule.Identity.Title}.", RuleStatus.Caveat(m.Rule.Meta.GetValueOrDefault("status", "")))));
        }
        if (files == 0)
            NotCheckable.AddRange(meters.Keys.Select(r => new UncheckedRule(r.Identity.RuleId, r.Identity.Title, "fișiere probă de scanat cu YARA (niciunul)")));
        foreach (var (rule, meter) in meters)
            if (meter.Stopped is { } why) Stopped(rule.Identity.Title, rule.Identity.RuleId, why, meter.Evaluated, files, "fișier", "fișiere");
    }

    private static IEnumerable<TimelineEvent> Metered(IReadOnlyList<TimelineEvent> events, RuleMeter meter)
    {
        for (int i = 0; i < events.Count; i++)
        {
            if (i % 256 == 0 && meter.Expired()) { meter.Evaluated = i; yield break; }
            yield return events[i];
        }
        meter.Evaluated = events.Count;
    }

    private void Stopped(string title, string ruleId, string why, int evaluated, int total, string one, string many) =>
        LoadErrors.Add(new EvidenceGap($"Regulă {title}", EvidenceStatus.Partial,
            $"regula {ruleId} {(evaluated == 0 ? "nu a fost pornită sau nu a terminat niciun pas" : "a fost oprită")}: {why}; evaluată pe {RoText.Number(evaluated)} din {RoText.Count(total, one, many)}",
            "Lipsa unei potriviri în restul nu înseamnă că este curat", "Reduceți setul de reguli sau cronologia și reluați analiza", "Da"));

    private void Cut(string title, string ruleId, int hits, int kept) =>
        LoadErrors.Add(new EvidenceGap($"Regulă {title}", EvidenceStatus.Partial,
            $"regula {ruleId} s-a potrivit de {RoText.Times(hits)}; în rezultat sunt păstrate numai primele {RoText.Number(kept)} (limită de rezultate)",
            "Lista potrivirilor acestei reguli este incompletă", "Restrângeți condiția regulii", "Da"));
}
