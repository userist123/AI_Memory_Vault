using System.Text.RegularExpressions;
using System.Globalization;
using LogAnalyzer.Dfir.FileSystem;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Policy;

namespace LogAnalyzer.Dfir.Analysis;

/// <summary>DETECTED: a trace was observed. NOT_DETECTED: the source that would show it was read, covers the period and shows none. UNDETERMINED: it was not read, or it does not cover it.</summary>
public enum AntiForensicResult { Detected, NotDetected, Undetermined }

public sealed record AntiForensicCheck(string Id, string Technique, string Attack, AntiForensicResult Result, string Reason, IReadOnlyList<EvidenceRef> Evidence, string Detail = "")
{
    /// <summary>What happened, in plain Romanian without codes (owner 2026-11-06); empty when the check has no sentence of its own yet.</summary>
    public string Plain { get; init; } = "";

    /// <summary>Reader-facing result (DETECTAT / NEDETECTAT / NEDETERMINAT); <see cref="ResultText"/> keeps the spec code for data and the legend.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public string ResultRomanian => LogAnalyzer.Dfir.Language.RoLabels.AntiForensic(Result);
    public string ResultText => Result switch { AntiForensicResult.Detected => "DETECTED", AntiForensicResult.NotDetected => "NOT_DETECTED", _ => "UNDETERMINED" };
}

/// <summary>
/// Anti-forensics lab (master spec §23). Each technique is checked only against what the parsed evidence can show. A trace is
/// reported as observed, not as malicious intent: deleting a service or a task, changing the clock or an audit setting can be
/// legitimate; the evidence says what happened, the analyst decides why. Nothing here ever says "clean".
/// Event semantics used below were checked against the providers' own message texts on Windows 11:
/// Kernel-General 1 "Change Reason" 1 = an application or system component changed the time, 2 = synchronized with the
/// hardware clock, 3 = adjusted to a new time zone; Security 4719 AuditPolicyChanges %%8448 = Success removed,
/// %%8449 = Success added, %%8450 = Failure removed, %%8451 = Failure added; Firewall 2059 = all rules deleted,
/// 2097/2099 = rule added/modified.
/// </summary>
public static class AntiForensics
{
    /// <summary>Text the EVTX parser puts in the gap of a file whose chunks failed their checksums.</summary>
    public const string CorruptChunksMarker = "chunk-uri corupte eliminate";
    /// <summary>Text the EVTX parser puts in the gap of a file with a chunk whose header counts other records than the chunk has, although its checksums are good.</summary>
    public const string MiscountedChunksMarker = "antet de chunk care numără alte înregistrări decât are chunk-ul";
    /// <summary>Text the EVTX parser puts in the gap of a file whose chunks say that they keep no checksums: it was read, not verified.</summary>
    public const string NoChecksumsMarker = "jurnal fără sume de control (CRC)";
    /// <summary>Text the EVTX parser puts in the gap of a file with a chunk that calls itself empty and has records behind its header.</summary>
    public const string HiddenRecordsMarker = "chunk marcat gol, cu înregistrări după antet";
    /// <summary>Text the EVTX parser puts in the gap of a file shorter than its header says.</summary>
    public const string TruncatedMarker = "EVTX trunchiat";
    /// <summary>Text the EVTX parser puts in the gap of a file whose RecordID sequence goes back (IDs used twice).</summary>
    public const string RecordIdReuseMarker = "RecordID reutilizat";

    private const string Security = "EventLog:Security", System = "EventLog:System";
    private const string Firewall = "EventLog:Microsoft-Windows-Windows Firewall With Advanced Security/Firewall";
    private const string TaskOps = "EventLog:Microsoft-Windows-TaskScheduler/Operational";

    /// <summary>Utilities whose renaming ATT&amp;CK lists under T1036.003 (Rename System Utilities), by their PE OriginalFileName.</summary>
    /// <summary>
    /// The USN sentence of an AF08 "undetermined" text: its own sentence, capital letter, full stop. When there is no journal and the reason already says so
    /// (<paramref name="why"/> names the journal), nothing is added, so the same cause is never stated twice.
    /// </summary>
    internal static string UsnSentence(int usnCount, string why)
    {
        if (usnCount > 0) return $"Jurnalul USN a fost analizat ({LogAnalyzer.Dfir.Language.RoText.Count(usnCount, "înregistrare", "înregistrări")}).";
        if (why.Contains("jurnalul USN", StringComparison.OrdinalIgnoreCase)) return "";
        return "Jurnalul USN nu a fost analizat: lipsește din caz (nu a fost colectat sau importat), deci o modificare urmată de redenumire sau mutare nu se poate verifica.";
    }

    private static readonly HashSet<string> SystemUtilities = new(StringComparer.OrdinalIgnoreCase)
    {
        "cmd.exe", "powershell.exe", "pwsh.dll", "rundll32.exe", "regsvr32.exe", "mshta.exe", "wscript.exe", "cscript.exe", "certutil.exe",
        "bitsadmin.exe", "msbuild.exe", "installutil.exe", "regasm.exe", "regsvcs.exe", "schtasks.exe", "wmic.exe", "net.exe", "net1.exe",
        "sc.exe", "reg.exe", "vssadmin.exe", "wevtutil.exe", "nltest.exe", "whoami.exe", "msiexec.exe", "bcdedit.exe", "psexec.c",
    };

    /// <summary>
    /// True when a system utility carries another name. Not a rename: the case of the letters; the ".mui" of a language resource; a .NET program,
    /// whose OriginalFileName is its own dll (pwsh.dll in pwsh.exe); PsExec, whose OriginalFileName is the source file psexec.c, under its own names.
    /// </summary>
    internal static bool IsRenamedUtility(string originalFileName, string fileName)
    {
        var original = originalFileName.Trim();
        if (original.EndsWith(".mui", StringComparison.OrdinalIgnoreCase)) original = original[..^4];
        if (!SystemUtilities.Contains(original)) return false;
        if (original.Equals(fileName, StringComparison.OrdinalIgnoreCase)) return false;
        int dot = original.LastIndexOf('.');
        var (name, kind) = dot < 0 ? (original, "") : (original[..dot], original[dot..].ToLowerInvariant());
        bool builtAsExe = kind is ".dll" or ".c" && (fileName.Equals(name + ".exe", StringComparison.OrdinalIgnoreCase)
                                                     || kind == ".c" && fileName.Equals(name + "64.exe", StringComparison.OrdinalIgnoreCase));
        return !builtAsExe;
    }

    /// <summary>
    /// Where Windows keeps its own core processes (the "Hunt Evil" locations). A process with one of these names elsewhere
    /// matches T1036.005. Paths are compared after removing the volume and drive.
    /// </summary>
    private static readonly Dictionary<string, string[]> ExpectedDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        ["svchost.exe"] = [@"\WINDOWS\SYSTEM32", @"\WINDOWS\SYSWOW64"],
        ["lsass.exe"] = [@"\WINDOWS\SYSTEM32"], ["csrss.exe"] = [@"\WINDOWS\SYSTEM32"], ["smss.exe"] = [@"\WINDOWS\SYSTEM32"],
        ["wininit.exe"] = [@"\WINDOWS\SYSTEM32"], ["services.exe"] = [@"\WINDOWS\SYSTEM32"], ["winlogon.exe"] = [@"\WINDOWS\SYSTEM32"],
        ["lsaiso.exe"] = [@"\WINDOWS\SYSTEM32"], ["spoolsv.exe"] = [@"\WINDOWS\SYSTEM32"],
        ["taskhostw.exe"] = [@"\WINDOWS\SYSTEM32"], ["conhost.exe"] = [@"\WINDOWS\SYSTEM32"],
        ["dllhost.exe"] = [@"\WINDOWS\SYSTEM32", @"\WINDOWS\SYSWOW64"], ["rundll32.exe"] = [@"\WINDOWS\SYSTEM32", @"\WINDOWS\SYSWOW64"],
        ["cmd.exe"] = [@"\WINDOWS\SYSTEM32", @"\WINDOWS\SYSWOW64"],
        ["powershell.exe"] = [@"\WINDOWS\SYSTEM32\WINDOWSPOWERSHELL\V1.0", @"\WINDOWS\SYSWOW64\WINDOWSPOWERSHELL\V1.0"],
        ["explorer.exe"] = [@"\WINDOWS", @"\WINDOWS\SYSWOW64"],
    };

    /// <summary>Component-store copies of the same binaries are not masquerading.</summary>
    private static readonly string[] ComponentStores = [@"\WINDOWS\WINSXS\", @"\WINDOWS\SERVICING\", @"\WINDOWS\SOFTWAREDISTRIBUTION\"];

    /// <param name="maintenancePolicy">Approved log-clearing accounts and windows (procedure profile); <c>null</c> = not defined yet.</param>
    /// <param name="evtxFiles">EVTX files of the case that were read; with none, nothing is said about "each file". <c>null</c> = not known (events are the only sign).</param>
    /// <param name="otherHighFindingTimesUtc">Times of other High/Critical findings in the case, used to corroborate a log clear.</param>
    public static List<AntiForensicCheck> Evaluate(IReadOnlyList<TimelineEvent> events, IReadOnlyList<EvidenceGap> gaps,
        LogMaintenancePolicy? maintenancePolicy = null, IReadOnlyList<DateTimeOffset>? otherHighFindingTimesUtc = null, int? evtxFiles = null, WindowsRefresh? windows = null)
    {
        var sources = events.Select(e => e.Source).ToHashSet(StringComparer.OrdinalIgnoreCase);
        bool Has(string s) => sources.Contains(s);
        bool Ev(TimelineEvent e, string source, params string[] ids) => e.Source.Equals(source, StringComparison.OrdinalIgnoreCase) && ids.Contains(e.EventId);
        string F(TimelineEvent e, string k) => e.Fields.TryGetValue(k, out var v) ? v : "";
        EvidenceRef Ref(TimelineEvent e, string d) => new(e.EvidenceId, e.Locator, d, e.SourceSha256);
        var evtxSources = events.Where(e => e.Source.StartsWith("EventLog:", StringComparison.OrdinalIgnoreCase)).ToList();
        var checks = new List<AntiForensicCheck>();
        bool anyEvtx = evtxFiles is { } files ? files > 0 : evtxSources.Count > 0;
        const string NoEvtx = "Niciun fișier EVTX în caz.";   // printed after the result, which is the word „nedeterminat”
        void Add(string id, string technique, string attack, AntiForensicResult r, string reason, IEnumerable<EvidenceRef>? ev = null, string detail = "") =>
            checks.Add(new AntiForensicCheck(id, technique, attack, r, reason, (ev ?? []).Take(200).ToList(), detail));
        string Missing(params string[] s) => "lipsește " + string.Join(" și ", s.Where(x => !Has(x)).Select(x => x["EventLog:".Length..]));

        // „NEDETECTAT” is said only over records that cover the period (tester P3-4, P3-6): the log was read whole, no number is missing, it reaches the serious findings
        // and it does not stop long before the others. Over anything else the result is „NEDETERMINAT”, with how many records there are, from when to when and how many are missing.
        var usn = events.Where(e => e.Source == "USN").ToList();
        (DateTimeOffset? From, DateTimeOffset? To) journal = (usn.Min(e => e.Time.Utc), usn.Max(e => e.Time.Utc));
        var logFiles = LogCover.Files(evtxSources);
        var serious = otherHighFindingTimesUtc ?? [];
        LogCover Cover(string source) => LogCover.Of(source, logFiles, gaps, journal, serious, windows);
        string? NotReached(DateTimeOffset? from) => LogCover.Older(serious, logFiles, journal, from) is { } t ? LogAnalyzer.Dfir.Language.CaseClock.At(t) : null;
        var notReadWhole = LogCover.NotReadWhole(gaps);

        // AF01 — EVTX cleared: Security 1102 / System 104, written by the Eventlog service itself.
        {
            var hits = events.Where(e => e.Provider.Equals("Microsoft-Windows-Eventlog", StringComparison.OrdinalIgnoreCase)
                                         && (Ev(e, Security, "1102") || Ev(e, System, "104"))).ToList();
            if (hits.Count > 0)
            {
                // Detected stays: the clear was observed. Whether it was planned is the lifecycle, reported next to it, never assumed.
                var assessed = LogClearAssessment.Assess(
                    hits.Where(e => e.Time.Utc is not null).Select(e => new LogClearEvent(e.EventId == "1102" ? "Security" : F(e, "Channel"), e.Time.Utc!.Value, F(e, "SubjectUserName"), F(e, "SubjectDomainName"))).ToList(),
                    maintenancePolicy, otherHighFindingTimesUtc ?? []);
                string lifecycle = assessed.Count == 0 ? "" : " Ciclu de viață: " + string.Join(" ", assessed.Select(a => a.Reason).Distinct().Take(5));
                Add("AF01", "Jurnal EVTX golit", "T1070.001", AntiForensicResult.Detected,
                    $"{LogAnalyzer.Dfir.Language.RoText.CountFem(hits.Count, "golire", "goliri")}: " + string.Join("; ", hits.Take(10).Select(e => $"{LogAnalyzer.Dfir.Language.CaseClock.At(e.Time.Utc)} {(e.EventId == "1102" ? "Security" : F(e, "Channel"))} de {F(e, "SubjectDomainName")}\\{F(e, "SubjectUserName")}")) + "." + lifecycle + LogClearAssessment.NamesSentence(hits, events),
                    hits.Select(e => Ref(e, "eveniment de golire a jurnalului")));
            }
            else if (Has(Security) && Has(System))
            {
                LogCover security = Cover(Security), system = Cover(System);
                if (security.Whole && system.Whole)
                    Add("AF01", "Jurnal EVTX golit", "T1070.001", AntiForensicResult.NotDetected, $"Niciun 1102 / 104: {security.Said}; {system.Said}. O golire mai veche decât prima înregistrare nu se vede.");
                else
                    Add("AF01", "Jurnal EVTX golit", "T1070.001", AntiForensicResult.Undetermined,
                        $"În înregistrările aduse nu este niciun 1102 / 104, dar ele nu acoperă toată perioada, deci nu se poate spune că nu a fost golit niciun jurnal. {security.Said}. {system.Said}.");
            }
            else Add("AF01", "Jurnal EVTX golit", "T1070.001", AntiForensicResult.Undetermined, Missing(Security, System) + ": golirea nu poate fi verificată.");
        }

        // AF02 / AF03 — EVTX corrupted / truncated, as found by the EVTX parser's checks.
        // A log that could not be verified (no checksums, records its chunk does not count) is neither whole nor corrupted. Each check says only what it looked at.
        foreach (var (id, technique, markers, undecided, whole) in new (string, string, string[], string[], string)[]
        {
            ("AF02", "Jurnal EVTX corupt", [CorruptChunksMarker, MiscountedChunksMarker], [NoChecksumsMarker, HiddenRecordsMarker], "Toate fișierele EVTX parsate au trecut verificarea structurii (antet, chunk-uri, CRC)."),
            ("AF03", "Jurnal EVTX trunchiat", [TruncatedMarker], [], "Niciun fișier EVTX parsat nu este mai scurt decât spune antetul lui."),
        })
        {
            List<EvidenceGap> With(string[] any) => gaps.Where(g => any.Any(m => g.Reason.Contains(m, StringComparison.Ordinal) || g.Artifact.Contains(m, StringComparison.Ordinal))).ToList();
            string Said(List<EvidenceGap> of) => string.Join("; ", of.Select(g => $"{g.Artifact}: {g.Reason}"));
            if (With(markers) is { Count: > 0 } hits) Add(id, technique, "T1070.001", AntiForensicResult.Detected, Said(hits));
            else if (With(undecided) is { Count: > 0 } unverified) Add(id, technique, "T1070.001", AntiForensicResult.Undetermined, "Nedeterminat: " + Said(unverified));
            else if (gaps.Where(g => g.Status == EvidenceStatus.Failed && notReadWhole.Contains(g.Artifact, StringComparer.OrdinalIgnoreCase)).ToList() is { Count: > 0 } unread)
                Add(id, technique, "T1070.001", AntiForensicResult.Undetermined, $"Nu se poate spune despre {(unread.Count == 1 ? "fișierul care nu a putut fi citit" : "fișierele care nu au putut fi citite")}: {Said(unread)}");
            else if (anyEvtx) Add(id, technique, "T1070.001", AntiForensicResult.NotDetected, whole);
            else Add(id, technique, "T1070.001", AntiForensicResult.Undetermined, NoEvtx);
        }

        // AF04 — RecordID gaps inside one EVTX file (records removed from the middle of a log) and RecordIDs used twice.
        {
            var holes = new List<string>();
            var refs = new List<EvidenceRef>();
            var unclean = events.Where(e => Ev(e, System, "6008") || e.Source.Equals(System, StringComparison.OrdinalIgnoreCase) && e.EventId == "41"
                                            && e.Provider.Equals("Microsoft-Windows-Kernel-Power", StringComparison.OrdinalIgnoreCase)).ToList();
            static long RecordId(TimelineEvent e) =>
                long.TryParse(e.Locator.Replace("EventRecordID=", "").Split(';')[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : -1;
            foreach (var g in evtxSources.GroupBy(e => (e.EvidenceId, e.Source)))
            {
                // In file order: a step back means IDs were issued twice.
                var inOrder = g.Where(e => RecordId(e) >= 0).ToList();
                for (int i = 1; i < inOrder.Count; i++)
                    if (RecordId(inOrder[i]) <= RecordId(inOrder[i - 1]))
                    {
                        var at = inOrder[i].Time.Utc;
                        var crash = unclean.Where(u => u.Time.Utc is { } t && at is { } a && t >= a.AddMinutes(-10) && t <= a.AddMinutes(2)).ToList();
                        holes.Add($"{g.Key.Source["EventLog:".Length..]}: RecordID reutilizat — după {RecordId(inOrder[i - 1])} ({LogAnalyzer.Dfir.Language.CaseClock.At(inOrder[i - 1].Time.Utc)}) urmează {RecordId(inOrder[i])} ({LogAnalyzer.Dfir.Language.CaseClock.At(inOrder[i].Time.Utc)})" +
                                  (crash.Count > 0 ? $"; coincide cu o oprire necurată ({string.Join(", ", crash.Select(c => $"System {c.EventId} {LogAnalyzer.Dfir.Language.CaseClock.At(c.Time.Utc)}"))})" : "; nicio oprire necurată înregistrată în System în jurul acestei ore"));
                        refs.Add(Ref(inOrder[i - 1], "ultima înregistrare înainte de reluarea numerotării"));
                        refs.Add(Ref(inOrder[i], "prima înregistrare cu un ID deja folosit"));
                        refs.AddRange(crash.Select(c => Ref(c, "oprire necurată")));
                    }
                var ids = inOrder.Select(e => (Id: RecordId(e), Event: e)).DistinctBy(x => x.Id).OrderBy(x => x.Id).ToList();
                for (int i = 1; i < ids.Count; i++)
                    if (ids[i].Id > ids[i - 1].Id + 1)
                    {
                        holes.Add($"{g.Key.Source["EventLog:".Length..]}: lipsesc RecordID {ids[i - 1].Id + 1}–{ids[i].Id - 1} ({LogAnalyzer.Dfir.Language.CaseClock.At(ids[i - 1].Event.Time.Utc)} → {LogAnalyzer.Dfir.Language.CaseClock.At(ids[i].Event.Time.Utc)})");
                        refs.Add(Ref(ids[i - 1].Event, "ultima înregistrare înainte de gol"));
                        refs.Add(Ref(ids[i].Event, "prima înregistrare după gol"));
                    }
            }
            if (holes.Count > 0)
                Add("AF04", "Goluri în RecordID", "T1070.001", AntiForensicResult.Detected,
                    $"{LogAnalyzer.Dfir.Language.RoText.Count(holes.Count, "anomalie", "anomalii")}" + (holes.Count > 3 ? $"; primele 3: " : ": ") + string.Join("; ", holes.Take(3)) +
                    (holes.Count > 3 ? $"; lista completă ({holes.Count}) este în Analysis/anti_forensics.json, câmpul Detail" : "") +
                    (gaps.Any(x => x.Reason.Contains(CorruptChunksMarker, StringComparison.Ordinal)) ? ". Unele pot proveni din chunk-urile corupte eliminate (AF02)." : ""), refs, string.Join("\n", holes));
            else if (anyEvtx && logFiles.All(f => f.FirstId == 0))
                Add("AF04", "Goluri în RecordID", "T1070.001", AntiForensicResult.Undetermined, "Din fișierele EVTX nu s-a citit nicio înregistrare cu număr.");
            else if (anyEvtx && notReadWhole.Count > 0)
                Add("AF04", "Goluri în RecordID", "T1070.001", AntiForensicResult.Undetermined,
                    $"RecordID este continuu în ce s-a citit, dar nu s-a citit tot: {string.Join(", ", notReadWhole.Take(5))}{(notReadWhole.Count > 5 ? $" și încă {notReadWhole.Count - 5}" : "")}. Un gol din partea necitită nu se vede.");
            else if (anyEvtx) Add("AF04", "Goluri în RecordID", "T1070.001", AntiForensicResult.NotDetected, "RecordID continuu și fără repetări în fiecare fișier EVTX analizat, de la prima la ultima lui înregistrare.");
            else Add("AF04", "Goluri în RecordID", "T1070.001", AntiForensicResult.Undetermined, NoEvtx);
        }

        // AF05 — system clock changed by something other than time synchronization (W32Time runs in svchost.exe). WP15b: magnitude and direction of every
        // jump, time-zone changes and record-order inversions (RecordID grows while the time goes back) come from TimeManipulation, the same source the
        // TEMPORAL check of the verification layer uses for its unreliable-time windows.
        {
            var tm = TimeManipulation.Analyze(events);
            // One filter for AF05 and for TimeReliability, so the report never says the clock was changed while AF05 says it was not.
            var manual = events.Where(TimeReliability.IsClockChange).ToList();
            string Mag(TimelineEvent e) => tm.Jumps.FirstOrDefault(j => j.Evidence.EvidenceId == e.EvidenceId && j.Evidence.Locator == e.Locator && j.EventId == e.EventId) is { Magnitude.Length: > 0 } j ? $" [{j.Magnitude}]" : "";
            string zones = tm.ZoneChanges.Count == 0 ? "" : $" Schimbări de fus orar: {tm.ZoneChanges.Count} ({string.Join("; ", tm.ZoneChanges.Take(5).Select(z => $"{LogAnalyzer.Dfir.Language.CaseClock.At(z.TimeUtc)} {z.Detail}"))}); nu sunt, singure, manipulare.";
            string inversions = tm.Inversions.Count == 0 ? "" : $" Ordinea înregistrărilor contrazice ora: {tm.Inversions.Count} ({string.Join("; ", tm.Inversions.Take(5).Select(v => $"{v.Source["EventLog:".Length..]} RecordID {v.PreviousRecordId} → {v.RecordId}, ora înapoi cu {TimeManipulation.Human(v.Back)}"))}).";
            var refs = manual.Select(e => Ref(e, "schimbare a orei sistemului")).Concat(tm.Inversions.Select(v => v.Evidence)).ToList();
            if (manual.Count > 0 || tm.Inversions.Count > 0)
            {
                Add("AF05", "Manipularea orei sistemului", "", AntiForensicResult.Detected,
                    (manual.Count > 0
                        ? $"{manual.Count(e => e.EventId == "4616")} în Security 4616 și {manual.Count(e => e.EventId == "1")} în Kernel-General 1 (aceeași schimbare apare în ambele jurnale), făcute de alt proces decât sincronizarea (svchost): " +
                          string.Join("; ", manual.Take(10).Select(e => e.EventId == "4616"
                              ? $"4616 {LogAnalyzer.Dfir.Language.CaseClock.AtText(F(e, "PreviousTime"))} → {LogAnalyzer.Dfir.Language.CaseClock.AtText(F(e, "NewTime"))}{Mag(e)} de {F(e, "SubjectUserName")} ({WinPath.GetFileName(F(e, "ProcessName"))})"
                              : $"Kernel-General {LogAnalyzer.Dfir.Language.CaseClock.AtText(F(e, "OldTime"))} → {LogAnalyzer.Dfir.Language.CaseClock.AtText(F(e, "NewTime"))}{Mag(e)} ({WinPath.GetFileName(F(e, "ProcessName"))})")) + "."
                        : "Nicio schimbare manuală a ceasului în Security 4616 / Kernel-General 1.") + inversions + zones,
                    refs);
                var jumps = manual.Select(e => tm.Jumps.FirstOrDefault(j => j.Evidence.EvidenceId == e.EvidenceId && j.Evidence.Locator == e.Locator && j.EventId == e.EventId)).OfType<ClockJump>().ToList();
                checks[^1] = checks[^1] with { Plain = ClockPlain(jumps, tm.Inversions.Count, LogAnalyzer.Dfir.Language.CaseClock.Zone) };
            }
            else if (Has(System))
            {
                var system = Cover(System);
                // no count: one change is written in both logs
                string seen = tm.Jumps.Count + tm.ZoneChanges.Count == 0 ? "Nicio înregistrare despre schimbarea orei (Kernel-General 1, Security 4616)."
                    : "Schimbările de oră din jurnale (Kernel-General 1, Security 4616) sunt doar sincronizări, ceasul hardware sau fusul orar.";
                Add("AF05", "Manipularea orei sistemului", "", system.Whole ? AntiForensicResult.NotDetected : AntiForensicResult.Undetermined,
                    seen + $" {system.Said}" + (system.Whole ? "." : ": pentru restul perioadei nu se poate spune dacă ceasul a fost schimbat.") + zones);
            }
            else Add("AF05", "Manipularea orei sistemului", "", AntiForensicResult.Undetermined, "Lipsește jurnalul System (Kernel-General 1).");
        }

        // AF06 — Prefetch disabled (registry) or .pf files deleted (change journal).
        string Window() => usn.Count == 0 ? "" : LogAnalyzer.Dfir.Language.CaseClock.Span(usn.Min(e => e.Time.Utc), usn.Max(e => e.Time.Utc));
        {
            var cfg = events.Where(e => e.Source == "SystemConfig" && e.Fields.ContainsKey("EnablePrefetcher")).ToList();
            var off = cfg.Where(e => F(e, "EnablePrefetcher") == "0").ToList();
            var pfDeleted = usn.Where(e => F(e, "FileName").EndsWith(".pf", StringComparison.OrdinalIgnoreCase) && F(e, "Reason").Contains("File delete", StringComparison.Ordinal)).ToList();
            var parts = new List<string>();
            if (off.Count > 0) parts.Add("EnablePrefetcher = 0: Windows nu mai creează fișiere Prefetch");
            if (pfDeleted.Count > 0)
            {
                // Recreated later under the same name = rewritten by Windows; a burst of distinct names in one second is a bulk deletion.
                var creates = usn.Where(c => F(c, "Reason").Contains("File create", StringComparison.Ordinal) && c.Time.Utc is not null)
                                 .GroupBy(c => F(c, "FileName"), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Max(c => c.Time.Utc!.Value), StringComparer.OrdinalIgnoreCase);
                var recreated = pfDeleted.Count(d => creates.TryGetValue(F(d, "FileName"), out var last) && d.Time.Utc is { } dt && last > dt);
                var burst = pfDeleted.GroupBy(e => e.Time.Utc).OrderByDescending(g => g.Count()).First();
                static string At(DateTimeOffset? t) => t is { } x ? LogAnalyzer.Dfir.Language.CaseClock.AtSeconds(x) : "la o oră necunoscută";
                int byWindows = windows is null ? 0 : pfDeleted.Count(windows.CanRemove);
                // only what says something: no "0 recreated", no "largest group of 1"
                var names = pfDeleted.Select(e => F(e, "FileName")).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                parts.Add($"{LogAnalyzer.Dfir.Language.RoText.Count(pfDeleted.Count, "fișier .pf șters", "fișiere .pf șterse")} (jurnal USN): {string.Join(", ", names.Take(5))}{(names.Count > 5 ? $" și încă {names.Count - 5}" : "")}" +
                          (pfDeleted.Count == 1 ? ", " + At(pfDeleted[0].Time.Utc) : "") +
                          (recreated > 0 ? $", din care {recreated} {(recreated == 1 ? "recreat" : "recreate")} ulterior cu același nume" : "") +
                          (burst.Count() > 1 ? $"; cel mai mare grup: {burst.Count()} în aceeași secundă, {At(burst.Key)}" : "") +
                          ". Jurnalul USN nu arată procesul care a șters." + (byWindows == 0 ? ""
                              : $" {(byWindows == pfDeleted.Count ? byWindows == 1 ? "Era" : "Toate erau" : byWindows == 1 ? "Unul dintre ele era" : $"{byWindows} dintre ele erau")} în folderul Windows.old, cu fișierele de dinainte de {LogAnalyzer.Dfir.Language.CaseClock.At(windows!.At)}, când Windows a fost {windows.Done}; " +
                                $"Windows șterge singur acest folder după aproximativ zece zile, deci {(byWindows == 1 ? "această ștergere poate fi a lui" : "aceste ștergeri pot fi ale lui")}."));
            }
            if (parts.Count > 0)
                Add("AF06", "Prefetch dezactivat / șters", "T1070.004", AntiForensicResult.Detected, string.Join(". ", parts),
                    off.Select(e => Ref(e, "EnablePrefetcher")).Concat(pfDeleted.Select(e => Ref(e, "fișier Prefetch șters"))));
            else if (usn.Count > 0)
            {
                var unreached = NotReached(journal.From);
                Add("AF06", "Prefetch dezactivat / șters", "T1070.004", cfg.Count > 0 && unreached is null ? AntiForensicResult.NotDetected : AntiForensicResult.Undetermined,
                    $"Jurnalul USN ({Window()}) nu conține ștergeri de fișiere .pf" + (cfg.Count > 0 ? $"; Prefetch activ (EnablePrefetcher = {F(cfg[0], "EnablePrefetcher")})." : ", dar configurația Prefetch (hive SYSTEM) nu a fost analizată, deci nu se știe dacă Windows mai face asemenea fișiere.") +
                    " Ce s-a întâmplat înaintea jurnalului nu se vede" + (unreached is null ? "." : $", iar jurnalul începe după o constatare gravă, din {unreached}."),
                    cfg.Select(e => Ref(e, "EnablePrefetcher")));
            }
            else
                Add("AF06", "Prefetch dezactivat / șters", "T1070.004", AntiForensicResult.Undetermined,
                    (cfg.Count > 0 ? $"Prefetch activ (EnablePrefetcher = {F(cfg[0], "EnablePrefetcher")}). " : "Configurația Prefetch (hive SYSTEM) nu a fost analizată. ") +
                    "Ștergerea fișierelor .pf se vede doar în jurnalul USN, care nu a fost analizat.", cfg.Select(e => Ref(e, "EnablePrefetcher")));
        }

        // AF07 — the change journal absent on the system volume, or deleted and recreated: its ID (a FILETIME) is the creation time.
        // Three different answers: the volume has no journal (Windows creates one on the system volume by default), the journal was created long after the
        // oldest event-log record (recreated, or a major repair), and nothing wrong in an analysed journal. No journal analysed and none reported absent = undetermined.
        {
            const string Af07Title = "Anomalii în jurnalul USN";
            var ids = usn.Select(e => F(e, "JournalId")).Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var created = ids.Select(i => (Id: i, At: LogAnalyzer.Dfir.FileSystem.UsnJournalParser.JournalCreatedUtc(i))).ToList();
            // Anchor = the 1st percentile of the event-log times, not the minimum: one record written with a wrong clock must not move it
            // (with 3 or more records at least the earliest one is set aside). A wrong clock or rotated logs still shift the anchor, and the text says so.
            var evtxTimes = evtxSources.Where(e => e.Time.Utc is not null).Select(e => e.Time.Utc!.Value).OrderBy(t => t).ToList();
            var earliestLog = evtxTimes.Count == 0 ? default : evtxTimes[evtxTimes.Count < 3 ? 0 : Math.Max(1, evtxTimes.Count / 100)];
            // The collector's text when the volume has no active journal (Win32 error 1179): "jurnalul USN C: nu a putut fi citit (volumul nu are jurnal USN activ ...)".
            var absent = gaps.Select(g => g.Artifact + " " + g.Reason).Where(t => t.Contains("nu are jurnal USN activ", StringComparison.OrdinalIgnoreCase)).ToList();
            string absentLetter = absent.Select(t => Regex.Match(t, @"jurnalul USN ([A-Za-z]):")).Where(m => m.Success).Select(m => m.Groups[1].Value.ToUpperInvariant()).FirstOrDefault() ?? "";
            // It is the system volume when the text says so, or when the case shows processes or files running from <letter>:\Windows.
            bool IsSystemVolume() => absent.Any(t => t.Contains("volumul de sistem", StringComparison.OrdinalIgnoreCase)) ||
                absentLetter.Length > 0 && events.Any(e => new[] { e.Path, e.Process, F(e, "NewProcessName"), F(e, "Image"), F(e, "ProcessName"), F(e, "CommandLine") }
                    .Any(p => p.TrimStart('"', ' ').StartsWith(absentLetter + @":\Windows\", StringComparison.OrdinalIgnoreCase)));
            var tolerance = TimeSpan.FromHours(24);
            var oldestSetAside = evtxTimes.Count < 3 ? "" : "; pentru acest început nu au fost luate în seamă cele mai vechi înregistrări (1%, cel puțin una)";
            if (absent.Count > 0 && IsSystemVolume())
                Add("AF07", Af07Title, "T1070.004", AntiForensicResult.Detected,
                    $"Gravitate Medie: volumul de sistem nu are jurnal USN activ ({absentLetter}:); Windows îl creează implicit pe volumul de sistem, deci jurnalul a fost oprit sau șters (fsutil usn deletejournal) sau volumul a fost configurat altfel. De verificat: " +
                    "un volum de sistem fără jurnal poate fi și o imagine pregătită special; citirea jurnalului a returnat eroarea „volumul nu are jurnal USN activ”.")
                    ;
            else if (ids.Count == 0)
                Add("AF07", Af07Title, "T1070.004", AntiForensicResult.Undetermined,
                    absent.Count > 0
                        ? $"Jurnalul USN{(absentLetter.Length > 0 ? " " + absentLetter + ":" : "")} nu este activ, dar nu se știe dacă este volumul de sistem (nu există în probe niciun proces sau fișier din {(absentLetter.Length > 0 ? absentLetter + ":" : "acel volum")}\\Windows): fără acest lucru, lipsa jurnalului nu se poate judeca."
                        : "Jurnalul USN nu a fost analizat (export fsutil usn readjournal).");
            else if (ids.Count > 1)
                Add("AF07", Af07Title, "T1070.004", AntiForensicResult.Detected,
                    "Exporturi cu ID-uri de jurnal diferite (jurnal șters și recreat între ele): " + string.Join("; ", created.Select(c => $"{c.Id} creat {LogAnalyzer.Dfir.Language.CaseClock.At(c.At)}")),
                    usn.GroupBy(e => F(e, "JournalId")).Select(g => Ref(g.First(), "ID jurnal")));
            else if (created[0].At is { } at && earliestLog != default && at - earliestLog > tolerance)
                Add("AF07", Af07Title, "T1070.004", AntiForensicResult.Detected,
                    $"Gravitate Medie, De verificat: jurnalul USN {ids[0]} a fost creat la {LogAnalyzer.Dfir.Language.CaseClock.At(at)}, la peste {tolerance.TotalHours:0} de ore după începutul jurnalelor de evenimente ({LogAnalyzer.Dfir.Language.CaseClock.At(earliestLog)}{oldestSetAside}): " +
                    "a fost șters și recreat (sau volumul este nou). Ancora depinde de jurnalele de evenimente: un ceas greșit sau jurnale EVTX rotite (cele vechi șterse de Windows) o mută. Toleranță: un jurnal poate fi recreat și de Windows după un chkdsk sau o actualizare majoră, fără nicio intenție de ascundere.",
                    [Ref(usn[0], "ID jurnal")]);
            else if (created[0].At is not { } made)
                Add("AF07", Af07Title, "T1070.004", AntiForensicResult.Undetermined,
                    $"Un singur jurnal USN ({ids[0]}), dar ora creării lui nu se poate citi din ID, deci nu a fost comparată cu jurnalele de evenimente.", [Ref(usn[0], "ID jurnal")]);
            else
            {
                // compared with nothing, or created after a serious finding: that there was no other journal before it cannot be said
                var before = serious.Where(t => t < made && t >= earliestLog).ToList();
                Add("AF07", Af07Title, "T1070.004", earliestLog != default && before.Count == 0 ? AntiForensicResult.NotDetected : AntiForensicResult.Undetermined,
                    $"Un singur jurnal USN ({ids[0]}), creat la {LogAnalyzer.Dfir.Language.CaseClock.At(made)}. " +
                    (earliestLog != default
                        ? $"Am comparat această oră cu începutul jurnalelor de evenimente ({LogAnalyzer.Dfir.Language.CaseClock.At(earliestLog)}{oldestSetAside}): jurnalul USN nu este mai nou cu peste {tolerance.TotalHours:0} de ore, deci comparația nu arată o ștergere urmată de recreare. Un ceas greșit sau jurnale de evenimente rotite pot schimba rezultatul. "
                        : "Nu există jurnale de evenimente cu oră, deci momentul creării nu a fost comparat cu nimic. ") +
                    (before.Count > 0 ? $"O constatare gravă, din {LogAnalyzer.Dfir.Language.CaseClock.At(before.Min())}, este dinaintea creării lui: nu se știe dacă atunci era alt jurnal. " : "") +
                    $"Perioada acoperită de jurnalul USN: {Window()}. Limită: ora formatării sau a instalării volumului nu este în probe, deci un jurnal recreat imediat după instalare nu se vede.", [Ref(usn[0], "ID jurnal")]);
            }
        }

        // AF08 — timestomp: the NTFS-TIMESTOMP test over $MFT (+ USN), the same one the finding uses (NtfsTimestomp, calibrated on Corpus/NtfsCalib).
        {
            const string Af08Title = "Modificarea marcajelor de timp ale fișierelor (timestomp)";
            const string Limit = "Limite: uneltele care schimbă și $FILE_NAME sau și ora de schimbare a înregistrării nu se văd; fără jurnal USN, o schimbare urmată de redenumire sau mutare nu se vede; " +
                                 "tunelarea NTFS (cu nume scurte 8.3 pe volum, un fișier nou cu numele unuia șters sau redenumit cu puțin înainte moștenește ora lui de creare) produce același tipar și se exclude doar când jurnalul USN arată numele eliberat de alt fișier.";
            var mftEvents = events.Where(e => e.Source == "MFT").ToList();
            var outcome = NtfsTimestomp.Analyze(events);
            var hits = outcome.Hits;
            int possibleTunnel = hits.Count(h => h.Level == NtfsTimestomp.Level.Low);   // only the $MFT and a short name: possible tunnelling, still worth a look
            string tunnelNote = outcome.TunnelExplained > 0 || possibleTunnel > 0
                ? $" Tunelare NTFS: {LogAnalyzer.Dfir.Language.RoText.Count(outcome.TunnelExplained, "fișier explicat", "fișiere explicate")} prin tunelare (jurnalul USN arată numele eliberat de alt fișier chiar înainte), {LogAnalyzer.Dfir.Language.RoText.Number(possibleTunnel)} doar din $MFT cu nume scurt 8.3 (posibil tunelare, neconfirmat)."
                : "";
            long sysTrees = NtfsTimestomp.Sum(mftEvents, "MismatchSystemTrees"), dirsOnly = NtfsTimestomp.Sum(mftEvents, "MismatchDirectories");
            string countedNote = sysTrees + dirsOnly > 0
                ? $"{LogAnalyzer.Dfir.Language.RoText.CountFem(sysTrees, "nepotrivire", "nepotriviri")} din arborii gestionați de sistem și {LogAnalyzer.Dfir.Language.RoText.Number(dirsOnly)} din directoare au fost doar numărate (tiparul normal al instalării și actualizărilor); acolo doar calea cu jurnalul USN poate detecta; "
                : "";
            if (hits.Count == 0 && !NtfsTimestomp.HasMft(mftEvents))
                Add("AF08", Af08Title, "T1070.006", AntiForensicResult.Undetermined,
                    "$MFT nu este parsat: comparația $STANDARD_INFORMATION / $FILE_NAME nu se poate face." +
                    (usn.Count > 0 ? " Motivul USN „Basic info change” apare și la schimbarea atributelor, deci nu dovedește singur o modificare a orelor." : ""));
            else
            {
                long records = NtfsTimestomp.Sum(mftEvents, "TotalRecords");
                string usnPart = usn.Count > 0 ? $"jurnalul USN a fost analizat ({LogAnalyzer.Dfir.Language.RoText.Count(usn.Count, "înregistrare", "înregistrări")})" : "fără jurnal USN";
                if (hits.Count > 0)
                {
                    int high = hits.Count(h => h.Level == NtfsTimestomp.Level.High), medium = hits.Count - high - possibleTunnel;
                    Add("AF08", Af08Title, "T1070.006", AntiForensicResult.Detected,
                        $"{LogAnalyzer.Dfir.Language.RoText.Capitalize(LogAnalyzer.Dfir.Language.RoText.CountMasc(hits.Count, "fișier", "fișiere"))} cu orele de creare care par schimbate după crearea fișierului ({(high == 1 ? "1 confirmat" : LogAnalyzer.Dfir.Language.RoText.Number(high) + " confirmate")} de jurnalul USN, {LogAnalyzer.Dfir.Language.RoText.Number(medium)} doar din $MFT, {LogAnalyzer.Dfir.Language.RoText.Number(possibleTunnel)} doar din $MFT cu nume scurt 8.3 = posibil tunelare; {LogAnalyzer.Dfir.Language.RoText.CountFem(records, "înregistrare", "înregistrări")} $MFT, {usnPart}{(countedNote.Length > 0 ? "; " + countedNote.TrimEnd(' ', ';') : "")}): " +
                        string.Join("; ", hits.Take(5).Select(h => $"{LogAnalyzer.Dfir.FileSystem.MftParser.SafeText(h.Path)} ({(h.Level == NtfsTimestomp.Level.High ? "USN" : h.Level == NtfsTimestomp.Level.Low ? "doar $MFT, posibil tunelare" : "doar $MFT")})")) + (hits.Count > 5 ? $" și încă {LogAnalyzer.Dfir.Language.RoText.Number(hits.Count - 5)}" : "") + "." + tunnelNote + " " + Limit,
                        hits.SelectMany(h => new[] { h.Mft, h.UsnCreate, h.UsnChange }.Where(e => e is not null).Select(e => Ref(e!, e!.Source == "MFT" ? "înregistrare $MFT: orele $SI / $FN" : "jurnal USN"))));
                }
                else if (NtfsTimestomp.Undetermined(mftEvents, usn) is { } why)
                    Add("AF08", Af08Title, "T1070.006", AntiForensicResult.Undetermined, $"$MFT analizat ({LogAnalyzer.Dfir.Language.RoText.CountFem(records, "înregistrare", "înregistrări")}), dar {why}.{(UsnSentence(usn.Count, why) is { Length: > 0 } us ? " " + us : "")}{tunnelNote} " + (countedNote.Length > 0 ? countedNote.TrimEnd(' ', ';') + ". " : "") + Limit);
                else
                    Add("AF08", Af08Title, "T1070.006", AntiForensicResult.NotDetected,
                        $"Verificat: {LogAnalyzer.Dfir.Language.RoText.CountFem(records, "înregistrare", "înregistrări")} $MFT ({LogAnalyzer.Dfir.Language.RoText.Number(NtfsTimestomp.Sum(mftEvents, "MismatchTotal"))} cu nepotrivire $SI/$FN, {LogAnalyzer.Dfir.Language.RoText.Number(NtfsTimestomp.Sum(mftEvents, "RecentTotal"))} recente), {usnPart}; " + countedNote +
                        "niciun fișier cu orele de creare mai vechi decât crearea fără tiparul unei copieri." + tunnelNote + " " + Limit);
            }
        }

        // AF09 — registry changes to logging and audit configuration, visible only with registry auditing (Sysmon 12–14, Security 4657).
        {
            string[] keys = [@"\SERVICES\EVENTLOG", @"\WINEVT\CHANNELS", @"\CONTROL\LSA\AUDIT", @"\POLICIES\MICROSOFT\WINDOWS\EVENTLOG"];
            var regAudit = events.Where(e => Ev(e, Security, "4657") || e.Source.Equals("EventLog:Microsoft-Windows-Sysmon/Operational", StringComparison.OrdinalIgnoreCase) && e.EventId is "12" or "13" or "14").ToList();
            var hits = regAudit.Where(e => keys.Any(k => (F(e, "TargetObject") + F(e, "ObjectName")).ToUpperInvariant().Contains(k))).ToList();
            if (hits.Count > 0)
                Add("AF09", "Modificări în registru ale jurnalizării", "T1112", AntiForensicResult.Detected,
                    string.Join("; ", hits.Take(10).Select(e => $"{LogAnalyzer.Dfir.Language.CaseClock.At(e.Time.Utc)} {F(e, "TargetObject")}{F(e, "ObjectName")}")), hits.Select(e => Ref(e, "modificare de registru")));
            else if (regAudit.Count > 0)
                Add("AF09", "Modificări în registru ale jurnalizării", "T1112", AntiForensicResult.Undetermined,
                    $"{LogAnalyzer.Dfir.Language.RoText.Capitalize(LogAnalyzer.Dfir.Language.RoText.CountMasc(regAudit.Count, "eveniment", "evenimente"))} de audit al registrului, niciunul pe cheile de jurnalizare; nu se știe însă dacă acele chei erau urmărite: " +
                    "4657 apare numai pentru cheile cu o listă de auditare, iar Sysmon 12–14 numai pentru cheile din configurația lui.");
            else Add("AF09", "Modificări în registru ale jurnalizării", "T1112", AntiForensicResult.Undetermined, "Nu există audit al registrului (Sysmon 12–14 sau Security 4657).");
        }

        // AF10 — logging policy weakened: audit removed (4719 %%8448/%%8450), Eventlog service start type changed or disabled.
        {
            var removed = events.Where(e => Ev(e, Security, "4719") && (F(e, "AuditPolicyChanges").Contains("%%8448") || F(e, "AuditPolicyChanges").Contains("%%8450"))).ToList();
            var svc = events.Where(e => Ev(e, System, "7040") && F(e, "param4").Equals("EventLog", StringComparison.OrdinalIgnoreCase)).ToList();
            var disabled = events.Where(e => e.Source == "Service" && e.Service.Equals("EventLog", StringComparison.OrdinalIgnoreCase) && F(e, "StartValue") == "4").ToList();
            var all = removed.Concat(svc).Concat(disabled).ToList();
            if (all.Count > 0)
            {
                string Sub(TimelineEvent e) => Guid.TryParse(F(e, "SubcategoryGuid").Trim('{', '}'), out var g) && AuditSubcategories.ByName.FirstOrDefault(x => x.Value == g).Key is { } n ? n : F(e, "SubcategoryGuid");
                string Change(string c) => c.Replace("%%8448", "Success removed").Replace("%%8449", "Success added").Replace("%%8450", "Failure removed").Replace("%%8451", "Failure added");
                var parts = new List<string>();
                if (removed.Count > 0)
                    parts.Add($"{LogAnalyzer.Dfir.Language.RoText.CountFem(removed.Count, "eliminare", "eliminări")} din politica de audit (4719): " + string.Join("; ", removed.GroupBy(Sub).Take(15)
                        .Select(g => $"{g.Key} ×{g.Count()} ({Change(F(g.First(), "AuditPolicyChanges"))}, de {F(g.First(), "SubjectUserName")}, prima {LogAnalyzer.Dfir.Language.CaseClock.At(g.Min(x => x.Time.Utc))})")));
                if (svc.Count > 0) parts.Add($"serviciul EventLog: modul de pornire schimbat de {LogAnalyzer.Dfir.Language.RoText.Times(svc.Count)} ({string.Join("; ", svc.Take(5).Select(e => $"{F(e, "param2")} → {F(e, "param3")}"))})");
                if (disabled.Count > 0) parts.Add("serviciul EventLog este dezactivat (Start = 4) în hive-ul SYSTEM");
                Add("AF10", "Slăbirea politicii de jurnalizare", "T1562.002", AntiForensicResult.Detected, string.Join(". ", parts), all.Select(e => Ref(e, "schimbare a jurnalizării")));
            }
            else
                Add("AF10", "Slăbirea politicii de jurnalizare", "T1562.002", AntiForensicResult.Undetermined,
                    "Nicio eliminare de audit observată, dar 4719 apare doar dacă subcategoria Audit Policy Change este auditată; absența lui nu dovedește nimic.");
        }

        // AF11 — services installed (System 7045) that are no longer configured in the SYSTEM hive.
        {
            var installed = events.Where(e => Ev(e, System, "7045")).ToList();
            var configured = events.Where(e => e.Source == "Service").ToList();
            if (installed.Count > 0 && configured.Count > 0)
            {
                var names = configured.Select(e => F(e, "DisplayName")).Concat(configured.Select(e => e.Service)).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var images = configured.Select(e => F(e, "ImagePath").Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var gone = installed.Where(e => !names.Contains(F(e, "ServiceName")) && !images.Contains(F(e, "ImagePath").Trim())).ToList();
                var system = Cover(System);
                Add("AF11", "Ștergerea unui serviciu", "T1070.009", gone.Count > 0 ? AntiForensicResult.Detected : system.Whole ? AntiForensicResult.NotDetected : AntiForensicResult.Undetermined,
                    gone.Count > 0
                        ? MissingServices(gone.Count, installed.Count) + " în configurația curentă (dezinstalare legitimă sau ștergere): " +
                          string.Join("; ", gone.Take(15).Select(e => $"{LogAnalyzer.Dfir.Language.CaseClock.At(e.Time.Utc)} {F(e, "ServiceName")} ({F(e, "ImagePath")})"))
                        : InstalledServicesPresent(installed.Count) + $" {system.Said}" + (system.Whole ? ". Un serviciu instalat înaintea lor și șters nu se vede." : ": un serviciu instalat în restul perioadei și șters nu se vede."),
                    gone.Select(e => Ref(e, "serviciu instalat, absent din configurație")));
            }
            else Add("AF11", "Ștergerea unui serviciu", "T1070.009", AntiForensicResult.Undetermined,
                     installed.Count == 0 ? "Nicio instalare de serviciu (System 7045) disponibilă pentru comparație." : "Configurația serviciilor (hive SYSTEM) nu a fost analizată.");
        }

        // AF12 — scheduled task deletion: Security 4699, TaskScheduler/Operational 141.
        {
            var hits = events.Where(e => Ev(e, Security, "4699") || Ev(e, TaskOps, "141")).ToList();
            if (hits.Count > 0)
                Add("AF12", "Ștergerea unei activități planificate", "T1070.009", AntiForensicResult.Detected,
                    $"{LogAnalyzer.Dfir.Language.RoText.CountFem(hits.Count, "ștergere", "ștergeri")}: " + string.Join("; ", hits.Take(15).Select(e => $"{LogAnalyzer.Dfir.Language.CaseClock.At(e.Time.Utc)} {F(e, "TaskName")} de {F(e, "SubjectUserName")}{F(e, "UserName")}")),
                    hits.Select(e => Ref(e, "activitate planificată ștearsă")));
            else if (Has(TaskOps))
            {
                var tasks = Cover(TaskOps);
                Add("AF12", "Ștergerea unei activități planificate", "T1070.009", tasks.Whole ? AntiForensicResult.NotDetected : AntiForensicResult.Undetermined,
                    $"Niciun eveniment 141 în înregistrările aduse. {tasks.Said}" + (tasks.Whole ? ". O ștergere mai veche decât prima înregistrare nu se vede." : ": pentru restul perioadei nu se poate spune dacă a fost ștearsă o activitate."));
            }
            else Add("AF12", "Ștergerea unei activități planificate", "T1070.009", AntiForensicResult.Undetermined,
                     "Lipsește TaskScheduler/Operational; 4699 apare doar dacă Other Object Access Events este auditat.");
        }

        // AF13 — core Windows process names running from elsewhere (paths from Prefetch, BAM, Amcache, 4688, Sysmon 1).
        {
            var withPath = events.Where(e => e.Source is "Prefetch" or "BAM" or "Amcache" or "ShimCache" || Ev(e, Security, "4688")
                                             || e.Source.Equals("EventLog:Microsoft-Windows-Sysmon/Operational", StringComparison.OrdinalIgnoreCase) && e.EventId == "1")
                                 .Where(e => e.Path.Contains('\\')).ToList();
            var hits = withPath.Where(e => IsMasquerading(e.Path)).ToList();
            if (hits.Count > 0)
                Add("AF13", "Deghizare de proces (nume de sistem în altă locație)", "T1036.005", AntiForensicResult.Detected,
                    string.Join("; ", hits.GroupBy(e => e.Path, StringComparer.OrdinalIgnoreCase).Take(15).Select(g => $"{g.Key} ({string.Join(", ", g.Select(x => x.Source).Distinct())})")),
                    hits.Select(e => Ref(e, "binar de sistem în afara locației lui")));
            else if (withPath.Count > 0)
            {
                // Amcache and ShimCache keep the paths of the programs for months, whatever the audit policy; without either of them, a program that ran and left no other trace is not seen
                bool lists = withPath.Any(e => e.Source is "Amcache" or "ShimCache");
                var from = string.Join(", ", withPath.Select(e => e.Source.StartsWith("EventLog:", StringComparison.OrdinalIgnoreCase) ? $"{e.Source["EventLog:".Length..]} {e.EventId}" : e.Source).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase));
                Add("AF13", "Deghizare de proces (nume de sistem în altă locație)", "T1036.005", lists ? AntiForensicResult.NotDetected : AntiForensicResult.Undetermined,
                    $"{LogAnalyzer.Dfir.Language.RoText.Count(withPath.Count, "cale de execuție verificată", "căi de execuție verificate")} ({from}): niciun proces de sistem în afara locației lui. " +
                    (lists ? "Un program care nu a lăsat urmă în aceste surse nu se vede."
                           : "Listele în care Windows ține mai mult timp programele (Amcache, ShimCache) nu sunt în caz, deci nu se poate spune că niciun program nu s-a dat drept unul al Windows."));
            }
            else Add("AF13", "Deghizare de proces (nume de sistem în altă locație)", "T1036.005", AntiForensicResult.Undetermined, "Nicio sursă cu căi de execuție analizată.");
        }

        Add("AF14", "Fluxuri de date alternative (ADS)", "T1564.004", AntiForensicResult.Undetermined,
            "Fluxurile alternative NTFS nu sunt colectate; nicio sursă parsată nu le enumeră.");

        // AF15 — renamed system utility: Amcache OriginalFileName of a system utility under another name.
        {
            var amcache = events.Where(e => e.Source == "Amcache").ToList();
            var hits = amcache.Where(e => IsRenamedUtility(F(e, "OriginalFileName"), WinPath.GetFileName(e.Path))).ToList();
            if (hits.Count > 0)
                Add("AF15", "Executabil de sistem redenumit", "T1036.003", AntiForensicResult.Detected,
                    string.Join("; ", hits.Take(15).Select(e => $"{e.Path} (OriginalFileName {F(e, "OriginalFileName")})")), hits.Select(e => Ref(e, "utilitar redenumit")));
            else if (amcache.Any(e => F(e, "OriginalFileName").Length > 0))
                Add("AF15", "Executabil de sistem redenumit", "T1036.003", AntiForensicResult.NotDetected,
                    $"{LogAnalyzer.Dfir.Language.RoText.Capitalize(LogAnalyzer.Dfir.Language.RoText.CountFem(amcache.Count(e => F(e, "OriginalFileName").Length > 0), "intrare", "intrări"))} Amcache cu OriginalFileName: niciun utilitar de sistem sub alt nume. Un program care nu este în Amcache nu se vede.");
            else Add("AF15", "Executabil de sistem redenumit", "T1036.003", AntiForensicResult.Undetermined, "Amcache (cu OriginalFileName) nu a fost analizat.");
        }

        // AF16 — firewall manipulation: all rules deleted (2059), or an allow rule for a program in a user-writable folder.
        {
            // the firewall service deleting all rules as it starts for the first times is Windows' own doing, not a sign of hiding (customer run 2026-12-22)
            var deletions = events.Where(e => Ev(e, Firewall, "2059")).ToList();
            // the stores that hold the rules the firewall applies from a person or a policy (FW_STORE_TYPE: 1 RSOP, 2 local, 6 group policy): emptying one is never the service's housekeeping
            static bool InternalStore(string store) => int.TryParse(store.Trim(), out var kind) && kind > 0 && kind is not (1 or 2 or 6);
            bool BySystem(TimelineEvent e) => InternalStore(F(e, "Store Type")) && F(e, "ModifyingApplication").Trim().Trim('"').ToLowerInvariant() is @"c:\windows\system32\svchost.exe" or @"%systemroot%\system32\svchost.exe"
                                              && F(e, "ModifyingUser").Trim().ToUpperInvariant() is "S-1-5-18" or "S-1-5-19" or "NT AUTHORITY\\SYSTEM" or "NT AUTHORITY\\LOCAL SERVICE";
            var bySystem = deletions.Where(BySystem).ToList();
            var allDeleted = deletions.Where(e => !BySystem(e)).ToList();
            var allowUser = events.Where(e => Ev(e, Firewall, "2004", "2005", "2097", "2099") && F(e, "Action") == "3"
                                              && F(e, "ApplicationPath").Length > 0 && Correlation.IsUserWritable(F(e, "ApplicationPath"))).ToList();
            var hits = allDeleted.Concat(allowUser).ToList();
            var firewall = Cover(Firewall);
            string covered = $"Jurnalul {firewall.Said}" + (firewall.Whole ? ". Ce a fost înaintea primei înregistrări nu se vede." : ": pentru restul perioadei nu se poate spune.");
            if (hits.Count > 0)
                Add("AF16", "Manipularea firewall-ului", "T1562.004", AntiForensicResult.Detected,
                    string.Join("; ", allDeleted.Take(5).Select(e => $"{LogAnalyzer.Dfir.Language.CaseClock.At(e.Time.Utc)} toate regulile șterse ({StoreName(F(e, "Store Type"))}) de {F(e, "ModifyingApplication")}")
                        .Concat(allowUser.Take(10).Select(e => $"{LogAnalyzer.Dfir.Language.CaseClock.At(e.Time.Utc)} regulă Allow pentru {F(e, "ApplicationPath")}"))),
                    hits.Select(e => Ref(e, "modificare a firewall-ului")));
            else if (bySystem.Count > 0)
                Add("AF16", "Manipularea firewall-ului", "T1562.004", firewall.Whole ? AntiForensicResult.NotDetected : AntiForensicResult.Undetermined,
                    $"Există {LogAnalyzer.Dfir.Language.RoText.CountFem(bySystem.Count, "ștergere", "ștergeri")} a tuturor regulilor dintr-un depozit intern al firewall-ului (nu cel local și nu cel al politicii de grup), făcută de serviciul de sistem al Windows (C:\\Windows\\System32\\svchost.exe, cont de sistem), cum se întâmplă la primele porniri sau la actualizări; " +
                    $"nu este un semn de ascundere. Momente: {string.Join(", ", bySystem.Take(10).Select(e => LogAnalyzer.Dfir.Language.CaseClock.At(e.Time.Utc)))}{(bySystem.Count > 10 ? $" și încă {bySystem.Count - 10}" : "")}. " +
                    $"Momentul instalării Windows nu este comparat. Nicio regulă Allow pentru programe din foldere în care conturi fără drepturi de administrator pot scrie. {covered}",
                    bySystem.Select(e => Ref(e, "ștergerea regulilor de către serviciul de sistem")));
            else if (Has(Firewall))
                Add("AF16", "Manipularea firewall-ului", "T1562.004", firewall.Whole ? AntiForensicResult.NotDetected : AntiForensicResult.Undetermined,
                    $"Nicio ștergere a tuturor regulilor și nicio regulă Allow pentru programe din foldere în care conturi fără drepturi de administrator pot scrie. {covered}");
            else Add("AF16", "Manipularea firewall-ului", "T1562.004", AntiForensicResult.Undetermined, "Lipsește jurnalul Windows Firewall With Advanced Security/Firewall.");
        }
        return checks;
    }

    private static string MissingServices(int gone, int installed)
    {
        if (installed == 1) return "Singurul serviciu instalat (7045) nu mai există";
        var all = LogAnalyzer.Dfir.Language.RoText.Count(installed, "serviciu instalat", "servicii instalate");
        return gone == installed ? $"Toate cele {all} (7045) lipsesc" : $"{gone} din {all} (7045) nu mai există";
    }

    internal static string InstalledServicesPresent(int count) => count == 1
        ? "Singurul serviciu instalat (7045) există în hive-ul SYSTEM."
        : $"Toate cele {LogAnalyzer.Dfir.Language.RoText.Count(count, "serviciu instalat", "servicii instalate")} (7045) există în hive-ul SYSTEM.";

    private static string StoreName(string store) => store.Trim() switch
    {
        "2" => "depozitul local de reguli",
        "1" or "6" => "depozitul politicii de grup",
        var other => other.Length > 0 ? $"depozitul de reguli nr. {other}" : "depozit de reguli neprecizat",
    };

    /// <summary>
    /// AF05 in plain words: who moved the clock, which way, by how much, with what program and when. The Security and Kernel-General records of one
    /// change are told once (Security names the account); records whose order contradicts their time are told as such.
    /// </summary>
    internal static string ClockPlain(IReadOnlyList<ClockJump> jumps, int inversions, TimeZoneInfo zone)
    {
        var security = jumps.Where(j => j.EventId == "4616").ToList();
        // both records of one change are written at the same moment; a 4616 without its new time is still matched by when it was written
        static bool SameProcess(ClockJump s, ClockJump k) => s.Process.Length == 0 || k.Process.Length == 0 || s.Process.Equals(k.Process, StringComparison.OrdinalIgnoreCase);
        bool Same(ClockJump s, ClockJump k) => (s.TimeUtc - k.TimeUtc).Duration() <= TimeSpan.FromSeconds(5) && SameProcess(s, k) || s.New is { } n && k.New is { } m && (n - m).Duration() <= TimeSpan.FromSeconds(2);
        // a 4616 without its times takes the size and direction from its Kernel-General twin; the account stays the 4616's
        var kernel = jumps.Where(j => j.EventId != "4616").ToList();
        security = security.Select(s => s.Delta is null && kernel.FirstOrDefault(k => Same(s, k) && k.Delta is not null) is { } twin
            ? s with { Delta = twin.Delta, Direction = twin.Direction, Previous = twin.Previous, New = twin.New } : s).ToList();
        var told = security.Concat(kernel.Where(j => !security.Any(s => Same(s, j))))
                           .OrderBy(j => j.TimeUtc).ToList();
        var sentences = told.Take(3).Select(j =>
        {
            var who = LogAnalyzer.Dfir.Language.PlainStory.Who(j.Actor, null);
            var how = j.Delta is { } d && d.Duration() >= TimeSpan.FromSeconds(1)
                ? $"a mutat ceasul calculatorului {j.Direction} cu {PlainPhrases.Duration(d)}"
                : "a schimbat ora calculatorului";
            var tool = j.Process.Length > 0 ? $", cu programul {PlainPhrases.Q(WinPath.GetFileName(j.Process))}" : "";
            return $"{LogAnalyzer.Dfir.Language.PlainStory.When(j.TimeUtc, j.TimeUtc, zone)}, {who} {how}{tool}.";
        }).ToList();
        if (told.Count > 3) sentences.Add($"Ceasul a mai fost schimbat {PlainPhrases.Times(told.Count - 3)}.");
        if (inversions > 0)
            sentences.Add($"În jurnale, {(inversions == 1 ? "o înregistrare are" : LogAnalyzer.Dfir.Language.RoText.Count(inversions, "înregistrare are", "înregistrări au"))} o oră mai veche decât cele scrise înaintea lor: ceasul a fost dat înapoi.");
        if (sentences.Count == 0) return "";
        sentences.Add(told.Count + inversions == 1 ? "Orele evenimentelor din jurul acestui moment nu sunt sigure." : "Orele evenimentelor din jurul acestor momente nu sunt sigure.");
        return string.Join(" ", sentences);
    }

    /// <summary>True when the file name is a core Windows process and the folder is not where Windows keeps it.</summary>
    public static bool IsMasquerading(string path)
    {
        var raw = path.Trim().Trim('"').Replace('/', '\\');
        // Win32 extended-length / device prefix (\\?\C:\...) and NT object prefix (\??\C:\...) do not change which file it is.
        if (raw.StartsWith(@"\\?\", StringComparison.Ordinal) || raw.StartsWith(@"\\.\", StringComparison.Ordinal)) raw = raw[4..];
        var p = Correlation.Normalize(raw);
        if (p.StartsWith(@"\??\", StringComparison.Ordinal)) p = Correlation.Normalize(p[4..]);
        if (p.StartsWith(@"\DEVICE\HARDDISKVOLUME", StringComparison.Ordinal)) { int i = p.IndexOf('\\', 8); if (i > 0) p = p[i..]; }
        var name = WinPath.GetFileName(p);
        if (!ExpectedDirs.TryGetValue(name, out var dirs)) return false;
        if (ComponentStores.Any(s => p.StartsWith(s, StringComparison.Ordinal))) return false;
        var dir = p[..^(name.Length + 1)];
        return !dirs.Contains(dir, StringComparer.Ordinal);
    }
}
