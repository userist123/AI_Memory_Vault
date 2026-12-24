using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Parsing;

namespace LogAnalyzer.Dfir.Coverage;

/// <summary>State of one artifact family in a case. NOT_SUPPORTED is a limit of the application; the others are about this case.</summary>
public enum CoverageState { Collected, Partial, Unavailable, NotCollected, NotSupported }

/// <summary>Overall coverage of a case (rule in <see cref="CoverageMatrix.Build"/>).</summary>
public enum OverallCoverage { Full, Partial, Minimal, Unknown }

/// <summary>One collector run as the coverage matrix needs it (the pipeline's collection row, without the dependency on the Windows project).</summary>
public sealed record CollectorRun(string Collector, EvidenceStatus Status, int EvidenceCount, string Errors);

/// <summary>Everything the matrix is computed from. All of it is produced by the pipeline (and read back by the case loader).</summary>
public sealed record CoverageInputs(
    IReadOnlyList<EvidenceItem> Evidence, IReadOnlyList<ParseResult> Parsing, IReadOnlyList<CollectorRun> Collection,
    IReadOnlyList<EvidenceGap> Gaps, IReadOnlyList<ParserDescriptor> Parsers)
{
    /// <summary>The timeline has event log rows (the demonstration case, rows brought in another form), whatever files they came from.</summary>
    public bool LogRowsInTimeline { get; init; }
}

/// <summary>One row of the coverage matrix: the family, its state, why, and how far its parser is validated.</summary>
public sealed record CoverageRow(string FamilyId, string Family, CoverageState State, string Reason, string ParserStatus, IReadOnlyList<string> ParserIds)
{
    public string StateName => CoverageNames.Spec(State);
    public string StateLabel => CoverageNames.Label(State);
    /// <summary>The parser's validation state in words (the report uses the same ones).</summary>
    public string ParserStatusLabel => ParserStatus switch
    {
        "VALIDATED" => "validat pe date reale", "TESTED" => "testat doar pe date sintetice", "EXPERIMENTAL" => "experimental", _ => ParserStatus,
    };
    /// <summary>WP6a (R18): the plain-language phrase of the family when the glossary has one (BAM, Amcache, EVTX, Prefetch); otherwise the label unchanged. <see cref="Family"/> stays the technical label.</summary>
    public string HumanFamily => LogAnalyzer.Dfir.Language.Glossary.Find(FamilyId) is { } t ? t.Romanian : Family;
    /// <summary>Tooltip for <see cref="HumanFamily"/>: the technical name and the explanation; the label alone when there is no glossary entry.</summary>
    public string FamilyTooltip => LogAnalyzer.Dfir.Language.Glossary.Find(FamilyId) is { } ? LogAnalyzer.Dfir.Language.Glossary.Tooltip(FamilyId) : Family;
}

public static class CoverageNames
{
    public static string Spec(CoverageState s) => s switch
    {
        CoverageState.Collected => "COLLECTED", CoverageState.Partial => "PARTIAL", CoverageState.Unavailable => "UNAVAILABLE",
        CoverageState.NotCollected => "NOT_COLLECTED", _ => "NOT_SUPPORTED",
    };

    public static string Label(CoverageState s) => s switch
    {
        CoverageState.Collected => "Colectat", CoverageState.Partial => "Parțial", CoverageState.Unavailable => "Indisponibil",
        CoverageState.NotCollected => "Necolectat", _ => "Nesuportat",
    };

    public static string Spec(OverallCoverage o) => o.ToString().ToUpperInvariant();

    public static string Label(OverallCoverage o) => o switch
    {
        OverallCoverage.Full => "Completă (pentru familiile suportate)", OverallCoverage.Partial => "Parțială",
        OverallCoverage.Minimal => "Minimă", _ => "Nedeterminată",
    };
}

/// <summary>
/// U21: one row per artifact family with COLLECTED / PARTIAL / UNAVAILABLE / NOT_COLLECTED / NOT_SUPPORTED, the reason and the parser status, and an
/// overall coverage. A partial or empty result is never a clean system: the matrix says what was NOT looked at, and nothing here reads "no problem".
/// </summary>
public sealed class CoverageMatrix
{
    /// <summary>Overall coverage is MINIMAL when fewer than this share of the supported families is covered (COLLECTED counts 1, PARTIAL counts 0.5).</summary>
    public const double MinimalBelow = 1.0 / 3.0;

    public IReadOnlyList<CoverageRow> Rows { get; }
    public OverallCoverage Overall { get; }
    public string OverallReason { get; }

    private CoverageMatrix(IReadOnlyList<CoverageRow> rows, OverallCoverage overall, string reason) { Rows = rows; Overall = overall; OverallReason = reason; }

    public string OverallName => CoverageNames.Spec(Overall);
    public string OverallLabel => CoverageNames.Label(Overall);

    /// <summary>Families the application cannot read at all (listed so they are never taken for "looked at, nothing found").</summary>
    public IReadOnlyList<CoverageRow> NotSupported => Rows.Where(r => r.State == CoverageState.NotSupported).ToList();

    /// <summary>Families of this case that are not fully covered (PARTIAL, UNAVAILABLE, NOT_COLLECTED).</summary>
    public IReadOnlyList<CoverageRow> Gaps => Rows.Where(r => r.State is CoverageState.Partial or CoverageState.Unavailable or CoverageState.NotCollected).ToList();

    /// <summary>The matrix of a case that is not known (no case, or nothing read): every family is NOT_COLLECTED and the overall coverage is UNKNOWN.</summary>
    public static CoverageMatrix Unknown(IReadOnlyList<ParserDescriptor> parsers) =>
        Build(new CoverageInputs([], [], [], [], parsers));

    private sealed record Family(string Id, string Label, string[] ParserIds, string[] Collectors, string[] ExtraSourceTypes, string[] GapPrefixes, string Note = "");

    private static readonly Family[] Families =
    [
        new("evtx", "Jurnale de evenimente Windows (canale EVTX)", ["EvtxParser"], ["EventLogCollector"], [], ["Security "]),
        new("prefetch", "Prefetch", ["PrefetchParser"], ["PrefetchCollector"], [], []),
        new("amcache", "Amcache", ["AmcacheParser"], ["ExecutionArtifactsCollector"], [], [], "prezență în Amcache nu înseamnă execuție"),
        new("shimcache", "ShimCache (AppCompatCache)", ["SystemHiveExecutionParser"], ["ExecutionArtifactsCollector"], [], [], "citit de același parser ca BAM"),
        new("bam", "BAM", ["SystemHiveExecutionParser"], ["ExecutionArtifactsCollector"], [], [], "citit de același parser ca ShimCache"),
        new(PcaFamily, "Programele pornite din interfața Windows (PCA)", ["PcaLaunchParser"], ["ExecutionArtifactsCollector"], [], [], "există doar pe Windows 11 22H2 și mai nou"),
        new("srum", "SRUM", ["SrumNetworkParser"], ["SrumCollector"], [], [], "se citesc utilizarea rețelei per aplicație și durata conectării per interfață"),
        new("registry", "Hive-uri de registru (NTUSER, SOFTWARE)", ["UserHiveParser", "SoftwareHiveParser"], ["UserArtifactsCollector", "SoftwareHiveCollector"], [], []),   // not ExecutionArtifactsCollector: it saves only SYSTEM + Amcache (lab WS02 2026-11-17: Standard showed a false "ran but produced no source"); the live SOFTWARE hive comes from SoftwareHiveCollector (Standard / Full)
        new("services", "Servicii și drivere (hive SYSTEM)", ["ServicesParser"], [], [], []),
        new("local_security", "Politica de audit, conturi locale și administratori locali (instantaneu)", ["AuditPolicyCsvParser", "LocalAccountsParser"], ["LocalSecurityStateCollector"], [], [], "auditpol cere drepturi de administrator; profilurile Rapid, Standard și Complet; starea la colectare, fără istoric"),
        new("bitlocker", "Criptarea discului (BitLocker, instantaneu)", ["BitLockerVolumesParser"], ["BitLockerCollector"], [], [], "cere drepturi de administrator; lipsește pe ediția Home fără criptarea dispozitivului (atunci apare o lacună cu motivul); starea la colectare, fără istoric"),
        new("usn", "Jurnal USN", ["UsnJournalParser"], [], [], []),
        new("lnk_jumplist", "LNK și Jump Lists", ["LnkParser", "JumpListParser"], [], [], []),
        new("usb", "Istoric dispozitive USB", ["UsbDevicesParser"], [], [], []),
        new("network_profiles", "Profiluri de rețea", [], [], [], [], "aplicația nu citește această sursă ca familie separată; rețelele salvate de Windows sunt citite odată cu starea stației și folosite la constatările despre conectare"),
        new("firewall_log", "Jurnalul firewall-ului (pfirewall.log)", ["FirewallLogParser"], ["FirewallLogCollector"], [], [], "există doar dacă jurnalizarea firewall-ului este pornită"),
        new("network_capture", "Captură de rețea (pcapng)", ["PcapngParser"], [], [], []),
        new("browser", "Istoric browser (Chromium, Firefox)", ["BrowserHistoryParser", "FirefoxHistoryParser"], ["UserHistoryCollector"], [], [], "colectat live pentru Chrome, Edge, Brave și Firefox din fiecare profil; descărcările alimentează regulile existente (descărcare urmată de rulare), vizitele apar doar în cronologie"),
        new("ps_history", "Istoric PowerShell (PSReadLine)", ["PsReadLineHistoryParser"], ["UserHistoryCollector"], [], [], "fișierul nu are ore; există doar pentru consolele cu PSReadLine"),
        new("hosts_file", "Fișierul hosts", ["HostsFileParser"], ["UserHistoryCollector"], [], []),
        new("tasks", "Activități planificate", ["ScheduledTaskParser"], [], [], []),
        new("ps_transcripts", "Transcrieri PowerShell", ["PowerShellTranscriptParser"], ["UserArtifactsCollector"], [], [], "există doar dacă transcrierea este pornită (politică sau Start-Transcript); colectată cu profilul complet"),
        new("live_state", "Starea live (procese, conexiuni, rulare automată, abonamente WMI permanente, foldere Startup)", [], ["LiveStateCollector"], ["live_snapshot"], [], "analizor propriu, fără parser; abonamentele WMI și folderele Startup se citesc doar în starea curentă (nu istoricul: pentru istoric există evenimentele WMI-Activity 5861 și Sysmon 19-21)"),
    ];

    public static CoverageMatrix Build(CoverageInputs inp)
    {
        // PCA exists only on Windows 11: without its lists and without a word of the collector about them, nothing is asked
        bool pca = inp.Collection.Any(c => c.Errors.Split("; ").Any(IsPcaError))
                   || inp.Evidence.Any(e => inp.Parsers.Any(d => d.ParserId == "PcaLaunchParser" && d.Accepts(e)));
        var rows = Families.Where(f => f.Id != PcaFamily || pca).Select(f => Row(f, inp)).ToList();

        bool anything = inp.Evidence.Count > 0 || inp.Collection.Count > 0 || inp.Parsing.Count > 0;
        var supported = rows.Where(r => r.State != CoverageState.NotSupported).ToList();
        if (!anything || supported.Count == 0)
            return new CoverageMatrix(rows, OverallCoverage.Unknown, "nicio sursă cunoscută în caz (nici probe, nici colectări, nici parsări): acoperirea nu poate fi evaluată");

        int collected = supported.Count(r => r.State == CoverageState.Collected);
        int partial = supported.Count(r => r.State == CoverageState.Partial);
        double score = (collected + 0.5 * partial) / supported.Count;
        static string N(int n, string one, string many) => LogAnalyzer.Dfir.Language.RoText.Count(n, one, many);
        string counts = $"din {N(supported.Count, "familie de surse pe care aplicația o citește", "familii de surse pe care aplicația le citește")}: " +
                        $"{N(collected, "colectată", "colectate")}, {N(partial, "parțială", "parțiale")}, {N(supported.Count(r => r.State == CoverageState.Unavailable), "indisponibilă", "indisponibile")}, " +
                        $"{N(supported.Count(r => r.State == CoverageState.NotCollected), "necolectată", "necolectate")}";
        int unsupported = rows.Count - supported.Count;
        string tail = unsupported > 0 ? $"; {N(unsupported, "familie pe care aplicația nu o citește", "familii pe care aplicația nu le citește")}" : "";
        if (collected == supported.Count) return new CoverageMatrix(rows, OverallCoverage.Full, "toate familiile suportate sunt colectate (" + counts + ")" + tail);
        if (score < MinimalBelow) return new CoverageMatrix(rows, OverallCoverage.Minimal, counts + tail);
        return new CoverageMatrix(rows, OverallCoverage.Partial, counts + tail);
    }

    private const string PcaFamily = "pca";
    internal const string LogRowsElsewhere = "Rândurile de jurnal din cronologie nu provin din fișiere .evtx.";

    /// <summary>One sentence of the execution artifacts collector about the PCA lists (its sentences are joined with „; ” and have none inside).</summary>
    private static bool IsPcaError(string s) => s.StartsWith("Pca", StringComparison.Ordinal) || s.StartsWith("lista programelor pornite (PCA)", StringComparison.Ordinal);

    /// <summary>One collector brings several families: what it says about the PCA lists counts for them only, and the rest does not count for them.</summary>
    private static CollectorRun For(Family f, CollectorRun c)
    {
        if (c.Collector != "ExecutionArtifactsCollector" || c.Status != EvidenceStatus.Partial) return c;
        var all = c.Errors.Split("; ");
        var mine = all.Where(s => IsPcaError(s) == (f.Id == PcaFamily)).ToList();
        if (mine.Count == all.Length) return c;
        return c with { Errors = string.Join("; ", mine), Status = mine.Count == 0 ? EvidenceStatus.Success : c.Status };
    }

    private static CoverageRow Row(Family f, CoverageInputs inp)
    {
        var registered = f.ParserIds.Where(id => inp.Parsers.Any(d => d.ParserId == id)).ToList();
        string status = ParserStatusOf(f, inp.Parsers, registered);
        CoverageRow R(CoverageState s, string reason) => new(f.Id, f.Label, s, reason, status, f.ParserIds);

        bool ownAnalyzer = f.ExtraSourceTypes.Length > 0;
        if (registered.Count == 0 && !ownAnalyzer) return R(CoverageState.NotSupported, f.Note.Length > 0 ? f.Note : "aplicația nu are parser pentru această familie");

        var descriptors = inp.Parsers.Where(d => registered.Contains(d.ParserId)).ToList();
        var ev = inp.Evidence.Where(e => descriptors.Any(d => d.Accepts(e)) || f.ExtraSourceTypes.Contains(e.SourceType)).ToList();
        var runs = inp.Collection.Where(c => f.Collectors.Contains(c.Collector)).Select(c => For(f, c)).ToList();
        var prs = inp.Parsing.Where(p => registered.Contains(p.Parser) && p.Status != EvidenceStatus.SkippedByDesign).ToList();
        // evidence that was left unread on purpose (the pipeline or a parser of the family says why): it is not „not parsed”
        var read = prs.Select(p => p.EvidenceId).ToHashSet(StringComparer.Ordinal);
        var skipped = inp.Parsing.Where(p => p.Status == EvidenceStatus.SkippedByDesign && (p.Parser == PipelineItself || registered.Contains(p.Parser)) && !read.Contains(p.EvidenceId) && ev.Any(e => e.EvidenceId == p.EvidenceId)).DistinctBy(p => p.EvidenceId).ToList();
        var famGaps = inp.Gaps.Where(g => f.GapPrefixes.Any(p => g.Artifact.StartsWith(p, StringComparison.OrdinalIgnoreCase))
                                         && g.Status is EvidenceStatus.Partial or EvidenceStatus.NotAvailable or EvidenceStatus.Failed).ToList();

        if (ev.Count == 0)
        {
            var bad = runs.Where(c => c.Status is EvidenceStatus.Failed or EvidenceStatus.NotAvailable).ToList();
            if (bad.Count > 0)
                return R(CoverageState.Unavailable, "colectarea nu a reușit: " + string.Join("; ", bad.Select(Said)));
            var omitted = runs.Where(c => c.Status == EvidenceStatus.SkippedByDesign).ToList();
            var ran = runs.FirstOrDefault(c => c.Status != EvidenceStatus.SkippedByDesign);
            if (ran is not null)
                return R(CoverageState.Unavailable, $"colectarea ({LogAnalyzer.Dfir.Language.SourceNames.Of(ran.Collector)}) a rulat, dar nu a produs această sursă (lipsa sursei nu înseamnă că activitatea nu a avut loc)"
                    + (omitted.Count > 0 ? "; omisă intenționat: " + Omitted(omitted) : ""));
            if (omitted.Count > 0)
            {
                bool same = omitted.Select(c => c.Errors.Trim()).Distinct(StringComparer.Ordinal).Count() == 1;
                string why = same ? Trim(omitted[0].Errors.Trim()) : Omitted(omitted);
                return R(CoverageState.NotCollected, "colectarea a fost omisă intenționat" + (why.Length > 0 ? ": " + why : ""));
            }
            return R(CoverageState.NotCollected, f.Id == "evtx" && inp.LogRowsInTimeline
                ? LogRowsElsewhere
                : "sursa nu a fost colectată sau importată în acest caz");
        }

        string reasons = Reasons(skipped);
        string left = $"{skipped.Count} {(skipped.Count == 1 ? "necitită" : "necitite")} intenționat" + (reasons.Length > 0 ? $" ({reasons})" : "");
        CoverageRow Result;
        if (ownAnalyzer && registered.Count == 0)
            Result = R(CoverageState.Collected, $"{LogAnalyzer.Dfir.Language.RoText.Count(ev.Count, "fotografie", "fotografii")} ale stării de acum a stației, {(ev.Count == 1 ? "citită" : "citite")} de analizorul propriu");
        else if (prs.Count == 0 && skipped.Count == ev.Count)
            Result = R(CoverageState.Partial, $"{LogAnalyzer.Dfir.Language.RoText.Count(ev.Count, "probă lăsată necitită", "probe lăsate necitite")} intenționat" + (reasons.Length > 0 ? ": " + reasons : ""));
        else if (prs.Count == 0 && skipped.Count > 0)
            Result = R(CoverageState.Partial, $"{LogAnalyzer.Dfir.Language.RoText.Count(ev.Count, "probă prezentă", "probe prezente")}: {left}, {ev.Count - skipped.Count} {(ev.Count - skipped.Count == 1 ? "neparsată" : "neparsate")}");
        else if (prs.Count == 0)
            Result = R(CoverageState.Partial, $"{LogAnalyzer.Dfir.Language.RoText.Count(ev.Count, "probă prezentă", "probe prezente")}, dar fără niciun rezultat de parser (neparsate)");
        else
        {
            int ok = prs.Count(p => p.Status == EvidenceStatus.Success);
            int part = prs.Count(p => p.Status == EvidenceStatus.Partial);
            int empty = prs.Count(p => p.Status == EvidenceStatus.Empty);
            int failed = prs.Count(p => p.Status is EvidenceStatus.Failed or EvidenceStatus.NotAvailable);
            int parsedEvidence = prs.Select(p => p.EvidenceId).Distinct(StringComparer.Ordinal).Count(id => ev.Any(e => e.EvidenceId == id));
            int unparsed = Math.Max(0, ev.Count - parsedEvidence - skipped.Count);
            bool every = unparsed == 0 && skipped.Count == 0;   // every evidence of the family has a result: only then can one sentence speak for all of them
            string error = Trim(prs.Select(p => p.Error).FirstOrDefault(e => e.Length > 0) ?? "");
            if (failed == prs.Count && every)
                Result = R(CoverageState.Unavailable, $"toate parsările au eșuat ({failed}): {(error.Length > 0 ? error : "fără detaliu")}");
            else if (empty == prs.Count && every)
                Result = R(CoverageState.Partial, "sursa a fost citită, dar nu conține înregistrări: asta nu dovedește absența activității");
            else if (part == 0 && empty == 0 && failed == 0 && every)
                Result = R(CoverageState.Collected, $"{LogAnalyzer.Dfir.Language.RoText.Count(ok, "probă parsată", "probe parsate")}");
            else
            {
                var bits = new List<string>();
                if (ok > 0) bits.Add($"{ok} parsate");
                if (part > 0) bits.Add($"{part} parțiale");
                if (empty > 0) bits.Add($"{empty} fără înregistrări");
                if (failed > 0) bits.Add($"{failed} eșuate" + (failed == prs.Count && error.Length > 0 ? $" ({error})" : ""));
                if (unparsed > 0) bits.Add($"{unparsed} neparsate");
                if (skipped.Count > 0) bits.Add(left);
                Result = R(failed == prs.Count ? CoverageState.Unavailable : CoverageState.Partial, string.Join(", ", bits));   // nothing read: no better than „all failed”
            }
        }

        if (Result.State == CoverageState.Collected)
        {
            if (famGaps.Count > 0)
                return R(CoverageState.Partial, "sursa este colectată, dar auditul a fost incomplet: " + string.Join("; ", famGaps.Take(3).Select(g => g.Artifact)));
            var badRun = runs.FirstOrDefault(c => c.Status is EvidenceStatus.Partial or EvidenceStatus.Failed or EvidenceStatus.NotAvailable);
            if (badRun is not null)
                return R(CoverageState.Partial, "colectare incompletă: " + Said(badRun));
        }
        return Result;
    }

    private static string Said(CollectorRun c) =>
        $"{LogAnalyzer.Dfir.Language.SourceNames.Of(c.Collector)}: {c.Status switch { EvidenceStatus.Failed => "a eșuat", EvidenceStatus.Partial => "doar în parte", _ => "indisponibilă" }}"
        + (c.Errors.Length > 0 ? $" ({Trim(c.Errors)})" : "");

    /// <summary>The Parser that InvestigationPipeline writes for an evidence it left unread itself, before any parser was chosen.</summary>
    private const string PipelineItself = "-";

    /// <summary>Every distinct reason of the skipped evidence; with more than one, for how many each stands, so that no reason is lent to an evidence that does not have it.</summary>
    private static string Reasons(List<ParseResult> skipped)
    {
        var by = skipped.GroupBy(p => Trim(p.Error.Trim()), StringComparer.Ordinal).OrderBy(g => g.Key.Length == 0).ToList();
        if (by.Count <= 1) return by.Count == 0 ? "" : by[0].Key;
        return string.Join("; ", by.Select(g => g.Key.Length > 0 ? $"pentru {g.Count()}: {g.Key}" : $"pentru {g.Count()} nu este scris motivul"));
    }

    private static string Omitted(List<CollectorRun> omitted) =>
        string.Join("; ", omitted.Select(c => LogAnalyzer.Dfir.Language.SourceNames.Of(c.Collector) + (c.Errors.Trim().Length > 0 ? $" ({Trim(c.Errors.Trim())})" : "")));

    private static string Trim(string s) => s.Length <= 140 ? s : s[..140] + "…";

    private static string ParserStatusOf(Family f, IReadOnlyList<ParserDescriptor> parsers, List<string> registered)
    {
        if (registered.Count == 0) return f.ExtraSourceTypes.Length > 0 ? "analizor propriu" : "fără parser";
        var worst = parsers.Where(d => registered.Contains(d.ParserId)).Select(d => d.Status).DefaultIfEmpty(ParserMaturity.Validated).Max();
        return worst.ToString().ToUpperInvariant();
    }
}
