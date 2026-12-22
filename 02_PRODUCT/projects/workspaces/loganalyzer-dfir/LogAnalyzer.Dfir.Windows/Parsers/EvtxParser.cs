using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using LogAnalyzer.Dfir.FileSystem;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Parsing;

namespace LogAnalyzer.Dfir.Windows.Parsers;

/// <summary>
/// Offline EVTX parser over the raw exported file (spec §16-§18). Preserves every EventData/UserData field,
/// uses the EventRecordID as locator, never substitutes "now" for a missing time, and counts malformed
/// records instead of hiding them. Rendered messages are produced only for providers whose text carries
/// the evidence (Defender, MsiInstaller, SCM, PowerShell host lines…), to keep large logs fast.
/// </summary>
public sealed class EvtxParser : EvidenceParserBase
{
    public override ParserDescriptor Descriptor { get; } = new()
    {
        ParserId = "EvtxParser", Version = "1.0", Artifact = "Jurnal de evenimente Windows (EVTX)",
        SourceTypes = ["evtx", "EventLog:*"], FileNames = [".evtx"], Fingerprints = ["evtx"],
        SupportedOs = "Windows (citește prin API-ul EventLog al Windows, PathType.FilePath)",
        FormatVersions = ["EVTX 3.x (Windows Vista și ulterior)"],
        Limitations =
        [
            "Mesajele sunt randate doar pentru furnizorii a căror descriere conține proba (Defender, MsiInstaller, SCM, PowerShell); restul păstrează câmpurile EventData/UserData.",
            "Chunk-urile corupte sunt eliminate de EvtxRepair; înregistrările lor lipsesc și sunt raportate ca gol de RecordID.",
            "Nu recuperează înregistrări din spațiul nealocat (carving).",
        ],
        Status = ParserMaturity.Validated,
        Validation = "CorpusRegressionTests (defenderEvtx, msiEvtx), InvestigationTests pe corpusul VendorAgent, EvtxRepairTests",
    };

    private static readonly HashSet<string> MessageProviders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Microsoft-Windows-Windows Defender", "MsiInstaller", "Service Control Manager", "User32", "PowerShell",
        "Microsoft-Windows-PowerShell", "Microsoft-Windows-Windows Firewall With Advanced Security",
        "Microsoft-Windows-TaskScheduler", "Microsoft-Windows-Bits-Client", "Application Error", "Windows Error Reporting",
        "Microsoft-Windows-Kernel-General", "Microsoft-Windows-Kernel-Power", "Microsoft-Windows-Eventlog",
    };

    private static readonly string[] PathFields = ["Path", "NewProcessName", "ApplicationPath", "Application", "ImagePath", "Image", "TargetFilename", "Process Name", "ProcessName", "ExePath", "HostApplication"];
    private static readonly string[] UserFields = ["Detection User", "TargetUserName", "SubjectUserName", "User", "UserName"];

    protected override void ParseCore(EvidenceItem item, string fullPath, IEventSink sink, ParseResult result, CancellationToken ct)
    {
        string? work = null;
        try { ParseCore(item, fullPath, sink, result, ct, ref work); }
        finally { LogAnalyzer.Dfir.IO.WorkFolders.TryDelete(work); }
    }

    /// <summary>
    /// Where the repaired copy of a damaged log goes (security audit #14): for case evidence, &lt;case&gt;\Derived\evtx_repair (kept, listed in
    /// <see cref="ParseResult.DerivedOutputs"/> so the pipeline hashes it into custody); otherwise a per-user working folder deleted after parsing. Never %TEMP%.
    /// </summary>
    private static (string Path, string Shown) RepairTarget(EvidenceItem item, string fullPath, ParseResult result, ref string? work)
    {
        var name = $"{string.Concat(item.EvidenceId.Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch))}_{Path.GetFileName(fullPath)}";
        if (LogAnalyzer.Dfir.IO.WorkFolders.CaseRootOf(fullPath) is { } root)
        {
            var target = Path.Combine(root, LogAnalyzer.Dfir.IO.WorkFolders.CaseDerivedFolder, "evtx_repair", name);
            if (File.Exists(target)) File.SetAttributes(target, FileAttributes.Normal);    // a previous run: the repair is deterministic, same content
            var rel = Path.GetRelativePath(root, target).Replace('\\', '/');
            result.DerivedOutputs.Add(rel);
            return (target, $"copia reparată {rel} (probă derivată, în dosarul cazului, cu SHA-256 în lanțul de custodie)");
        }
        work = LogAnalyzer.Dfir.IO.WorkFolders.NewWorkDirectory(fullPath, "evtx_repair");
        return (Path.Combine(work, name), "o copie de lucru reparată (ștearsă după citire)");
    }

    private void ParseCore(EvidenceItem item, string fullPath, IEventSink sink, ParseResult result, CancellationToken ct, ref string? work)
    {
        // The Windows API refuses the whole file when one chunk is corrupt: check first, and parse a repaired copy if needed.
        var damaged = LogAnalyzer.Dfir.IO.EvtxRepair.Inspect(fullPath).Where(c => !c.Valid && !c.Problem.StartsWith("chunk gol", StringComparison.Ordinal)).ToList();
        if (damaged.Count > 0)
        {
            var (repaired, shown) = RepairTarget(item, fullPath, result, ref work);
            var r = LogAnalyzer.Dfir.IO.EvtxRepair.Repair(fullPath, repaired);
            result.Gaps.Add(new EvidenceGap(Path.GetFileName(fullPath), EvidenceStatus.Partial,
                $"{damaged.Count} {LogAnalyzer.Dfir.Analysis.AntiForensics.CorruptChunksMarker}: " + string.Join("; ", damaged.Take(20).Select(c => $"#{c.Index} ({c.Problem}, RecordID {c.FirstRecordId}–{c.LastRecordId})")),
                "Înregistrările din aceste intervale lipsesc din cronologie (corupere sau alterare a jurnalului)",
                "Copii VSS ale jurnalului, SIEM, alte surse (SRUM, Prefetch)", "Doar din alte copii",
                $"Fișierul original nu a fost modificat; s-a parsat {shown} ({r.KeptChunks}/{r.TotalChunks} chunk-uri)."));
            result.MalformedRecords += damaged.Count;
            fullPath = repaired;
        }
        // A file shorter than its header says (or not ending on a chunk boundary) lost its tail: say so before reading it.
        if (Truncation(fullPath) is { } cut)
        {
            result.Gaps.Add(new EvidenceGap(Path.GetFileName(fullPath), EvidenceStatus.Partial, $"{LogAnalyzer.Dfir.Analysis.AntiForensics.TruncatedMarker}: {cut}",
                "Înregistrările de la sfârșitul jurnalului lipsesc (copiere întreruptă sau alterare)", "Copii VSS ale jurnalului, SIEM", "Doar din alte copii"));
            result.MalformedRecords++;
        }
        using var reader = new EventLogReader(fullPath, PathType.FilePath);
        int consecutiveErrors = 0;
        // RecordIDs normally only grow. When one repeats, the locator gets ";occurrence=n" so it stays unique, and the step is reported.
        var seen = new Dictionary<long, int>();
        long previous = -1;
        DateTime? previousTime = null;
        var steps = new List<string>();
        var records = new RecordProblems();
        long ordinal = 0;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            EventRecord? rec;
            try { rec = reader.ReadEvent(); consecutiveErrors = 0; }
            catch (EventLogException ex)
            {
                result.MalformedRecords++;
                if (++consecutiveErrors > 1000) throw new InvalidDataException("Too many consecutive unreadable records.", ex);
                continue;
            }
            if (rec is null) break;
            using (rec)
            {
                ordinal++;
                TimelineEvent e;
                XmlOutcome xml;
                // one record that cannot be converted never ends the reading of the log
                try { (e, xml) = ToEvent(item, rec); }
                catch (Exception ex) when (IsRecordError(ex))
                {
                    records.Lost.Add(NameOf(rec, ordinal));
                    result.MalformedRecords++;
                    continue;
                }
                if (xml == XmlOutcome.Cleaned) records.Cleaned.Add(NameOf(rec, ordinal));
                else if (xml == XmlOutcome.Unreadable) records.NoData.Add(NameOf(rec, ordinal));
                if (rec.RecordId is long id)
                {
                    if (id <= previous)
                        steps.Add($"după RecordID {previous} ({previousTime:yyyy-MM-ddTHH:mm:ssZ}) urmează {id} ({rec.TimeCreated?.ToUniversalTime():yyyy-MM-ddTHH:mm:ssZ})");
                    int n = seen[id] = seen.GetValueOrDefault(id) + 1;
                    if (n > 1) e = WithLocator(e, $"EventRecordID={id};occurrence={n}");
                    previous = id;
                    previousTime = rec.TimeCreated?.ToUniversalTime();
                }
                sink.Add(e);
                result.Records++;
            }
        }
        if (records.Gap(Path.GetFileName(fullPath)) is { } problems) result.Gaps.Add(problems);
        if (steps.Count > 0)
            result.Gaps.Add(new EvidenceGap(Path.GetFileName(fullPath), EvidenceStatus.Partial,
                $"{LogAnalyzer.Dfir.Analysis.AntiForensics.RecordIdReuseMarker}: {seen.Count(kv => kv.Value > 1)} ID-uri apar de mai multe ori; " + string.Join("; ", steps.Take(10)),
                "EventRecordID nu identifică unic aceste înregistrări; locatorul celei de-a doua apariții are sufixul ;occurrence=n",
                "Jurnalul System (6008, Kernel-Power 41) pentru o oprire necurată; alte copii ale jurnalului", "Nu este necesar: toate înregistrările au fost citite"));
    }

    private static TimelineEvent WithLocator(TimelineEvent e, string locator) => new()
    {
        Time = e.Time, Source = e.Source, EvidenceId = e.EvidenceId, EventId = e.EventId, Provider = e.Provider, Host = e.Host, User = e.User,
        Process = e.Process, Pid = e.Pid, Path = e.Path, Summary = e.Summary, TimeSemantics = e.TimeSemantics, TemporalType = e.TemporalType,
        Classification = e.Classification, Confidence = e.Confidence, Locator = locator, Fields = e.Fields,
    };

    internal enum XmlOutcome { Clean, Cleaned, Unreadable }

    /// <summary>What happened to individual records, for the gap of the log: names of the records, never a silent loss.</summary>
    internal sealed class RecordProblems
    {
        public List<string> Cleaned { get; } = [];
        public List<string> NoData { get; } = [];
        public List<string> Lost { get; } = [];

        public EvidenceGap? Gap(string artifact)
        {
            var parts = new List<string>();
            void Say(List<string> list, string what)
            {
                if (list.Count > 0) parts.Add($"{what}: {list.Count} ({string.Join(", ", list.Take(20))}{(list.Count > 20 ? $" și încă {list.Count - 20}" : "")})");
            }
            Say(Lost, "înregistrări care nu au putut fi citite");
            Say(NoData, "înregistrări păstrate fără datele evenimentului (XML necitibil)");
            Say(Cleaned, "înregistrări păstrate în care caracterele nepermise în XML au fost înlocuite cu „\uFFFD”");
            return parts.Count == 0 ? null : new EvidenceGap(artifact, EvidenceStatus.Partial, string.Join("; ", parts),
                Lost.Count + NoData.Count > 0 ? "Aceste înregistrări lipsesc din cronologie sau nu au câmpurile lor: regulile nu le-au putut verifica"
                                              : "Textul acestor înregistrări diferă de original numai la caracterele înlocuite",
                "Jurnalul original, deschis cu Event Viewer", "Da");
        }
    }

    private static string NameOf(EventRecord rec, long ordinal)
    {
        try { if (rec.RecordId is long id) return $"record {id}"; }
        catch (Exception ex) when (IsRecordError(ex)) { }
        return $"a {ordinal}-a înregistrare citită";
    }

    private static bool IsRecordError(Exception ex) =>
        ex is EventLogException or XmlException or InvalidDataException or ArgumentException or InvalidOperationException or FormatException or OverflowException;

    /// <summary>The fields of one record. A character XML does not allow (an ANSI escape in a script block) is replaced, not allowed to end the parsing.</summary>
    internal static XmlOutcome ReadFields(Func<string> toXml, Dictionary<string, string> fields)
    {
        try
        {
            var xml = toXml();
            var clean = WithoutForbiddenCharacters(xml);
            ExtractFields(clean, fields);
            return ReferenceEquals(clean, xml) ? XmlOutcome.Clean : XmlOutcome.Cleaned;
        }
        catch (Exception ex) when (IsRecordError(ex))
        {
            fields.Clear();
            fields["_xml"] = "unavailable";
            return XmlOutcome.Unreadable;
        }
    }

    private static readonly Regex CharacterReference = new("&#(x[0-9A-Fa-f]{1,8}|[0-9]{1,10});", RegexOptions.NonBacktracking);

    /// <summary>Raw characters and character references XML 1.0 does not allow become U+FFFD; the same string when there is none.</summary>
    internal static string WithoutForbiddenCharacters(string xml)
    {
        static bool Allowed(long c) => c is 9 or 10 or 13 or >= 0x20 and <= 0xD7FF or >= 0xE000 and <= 0xFFFD or >= 0x10000 and <= 0x10FFFF;
        if (xml.Contains("&#", StringComparison.Ordinal))
        {
            bool replaced = false;
            var result = CharacterReference.Replace(xml, m =>
            {
                var t = m.Groups[1].Value;
                bool ok = t[0] == 'x' ? long.TryParse(t.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var n)
                                      : long.TryParse(t, NumberStyles.None, CultureInfo.InvariantCulture, out n);
                if (ok && Allowed(n)) return m.Value;
                replaced = true;
                return "\uFFFD";
            });
            if (replaced) xml = result;
        }
        char[]? chars = null;
        for (int i = 0; i < xml.Length; i++)
        {
            if (char.IsHighSurrogate(xml[i]) && i + 1 < xml.Length && char.IsLowSurrogate(xml[i + 1])) { i++; continue; }
            if (Allowed(xml[i])) continue;
            chars ??= xml.ToCharArray();
            chars[i] = '\uFFFD';
        }
        return chars is null ? xml : new string(chars);
    }

    private (TimelineEvent Event, XmlOutcome Xml) ToEvent(EvidenceItem item, EventRecord rec)
    {
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var outcome = ReadFields(rec.ToXml, fields);

        string provider = rec.ProviderName ?? "";
        string message = "";
        if (MessageProviders.Contains(provider))
        {
            try { message = rec.FormatDescription() ?? ""; }
            catch (EventLogException) { /* message templates missing on this host: the raw fields above still hold the data */ }
        }

        string path = PathFields.Select(f => fields.GetValueOrDefault(f, "")).FirstOrDefault(v => v.Length > 0) ?? "";
        if (path.StartsWith("file:_", StringComparison.Ordinal)) path = path[6..];
        string user = UserFields.Select(f => fields.GetValueOrDefault(f, "")).FirstOrDefault(v => v.Length > 0) ?? (rec.UserId?.Value ?? "");

        var time = rec.TimeCreated is DateTime t
            ? Timestamp.FromUtc(t.ToUniversalTime(), t.ToString("o"), "EVTX SystemTime")
            : Timestamp.Unknown();

        string firstLine = message.Split('\n', 2)[0].Trim();
        string summary = firstLine.Length > 0
            ? $"{provider} {rec.Id}: {Truncate(firstLine, 300)}"
            : $"{provider} {rec.Id}: {Truncate(string.Join("; ", fields.Where(kv => !kv.Key.StartsWith('_')).Take(6).Select(kv => $"{kv.Key}={kv.Value}")), 300)}";
        if (message.Length > 0) fields["_message"] = Truncate(message, 4000);

        var built = new TimelineEvent
        {
            Time = time,
            Source = "EventLog:" + (rec.LogName ?? item.Source),
            EvidenceId = item.EvidenceId,
            EventId = rec.Id.ToString(),
            Provider = provider,
            Host = rec.MachineName ?? "",
            User = user,
            Process = path.Length > 0 ? WinPath.GetFileName(path.TrimEnd('\\')) : "",
            Pid = rec.ProcessId is int p ? p : null,
            Path = path,
            Summary = summary,
            TimeSemantics = "event recorded",
            TemporalType = TemporalType.Historical,
            Classification = Classification.Direct,
            Confidence = Confidence.High,
            Locator = $"EventRecordID={rec.RecordId}",
            Fields = fields,
        };
        return (built, outcome);
    }

    /// <summary>EVTX = 4096-byte header + whole 64 KiB chunks; the header's chunk count (offset 42) must fit in the file.</summary>
    public static string? Truncation(string path)
    {
        var len = new FileInfo(path).Length;
        if (len < 4096) return $"{len} octeți, mai puțin decât antetul de 4096";
        using var fs = File.OpenRead(path);
        var header = new byte[128];
        fs.ReadExactly(header);
        int declared = BitConverter.ToUInt16(header, 42);
        long whole = (len - 4096) / 65536, rest = (len - 4096) % 65536;
        if (rest != 0) return $"{rest} octeți după ultimul chunk complet (fișierul nu se termină la granița unui chunk de 64 KiB)";
        if (declared > whole) return $"antetul declară {declared} chunk-uri, fișierul conține {whole}";
        return null;
    }

    internal static void ExtractFields(string xml, Dictionary<string, string> fields)
    {
        var doc = LogAnalyzer.Dfir.IO.SafeXml.Parse(xml);
        XNamespace ns = doc.Root?.Name.Namespace ?? XNamespace.None;
        var data = doc.Root?.Element(ns + "EventData");
        if (data is not null)
        {
            int i = 0;
            foreach (var d in data.Elements())
            {
                var name = (string?)d.Attribute("Name") ?? $"Data{i}";
                fields[name] = d.Value;
                i++;
            }
        }
        // System/Level (1 critical ... 3 warning ...) is kept under a hidden key: Windows marks suspicious PowerShell script blocks as Warning.
        if (doc.Root?.Element(ns + "System")?.Element(ns + "Level")?.Value is { Length: > 0 } level) fields.TryAdd("_xLevel", level);
        var user = doc.Root?.Element(ns + "UserData");
        if (user is not null)
            foreach (var leaf in user.Descendants().Where(e => !e.HasElements))
                fields[leaf.Name.LocalName] = leaf.Value;
    }

    private static string Truncate(string s, int n) => s.Length <= n ? s : s[..n] + "…";
}
