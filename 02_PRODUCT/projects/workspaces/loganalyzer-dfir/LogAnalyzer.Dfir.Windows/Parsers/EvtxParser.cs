using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using LogAnalyzer.Dfir.FileSystem;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Motor;
using LogAnalyzer.Dfir.Parsing;

namespace LogAnalyzer.Dfir.Windows.Parsers;

/// <summary>
/// Offline EVTX parser over the raw exported file (spec §16-§18). Preserves every EventData/UserData field,
/// uses the EventRecordID as locator, never substitutes "now" for a missing time, and counts malformed
/// records instead of hiding them. Rendered messages are produced only for providers whose text carries
/// the evidence (Defender, MsiInstaller, SCM, PowerShell host lines…), to keep large logs fast.
///
/// Two readers: the engine (LogAnalyzer.Motor, in a process with reduced rights) and the event log API of Windows. The engine reads as long as everything it
/// gives can be used and is the next record of the file; at the first thing that is not, the Windows reader goes on from the same place, and a note says so.
/// The events are the same, in the same order, whoever read them. How many records the file has is counted here, so neither reader can leave one out unseen.
/// </summary>
public sealed class EvtxParser : EvidenceParserBase
{
    /// <summary>The two readers as <see cref="ParseResult.Reader"/> names them, for the technical annex.</summary>
    internal const string EngineReader = "motorul rapid LogAnalyzer.Motor", WindowsReader = "cititorul Windows";

    private readonly Func<string, CancellationToken, IMotorReading>? _motor;
    private readonly Func<string, IEvtxReader> _windows, _descriptions;

    public EvtxParser() : this(MotorIdentity.Sha256 is null ? null : MotorProcess.Start) { }

    /// <summary>The readers of Windows, with another engine or (null) without one.</summary>
    internal EvtxParser(Func<string, CancellationToken, IMotorReading>? motor) : this(motor, WindowsEvtxReader.Open, path => WindowsEvtxReader.Open(path, MessageProviders)) { }

    /// <param name="motor">Starts the engine on a log; null = a build without it.</param>
    /// <param name="windows">The Windows reader over a log.</param>
    /// <param name="descriptions">The Windows reader over the records of <see cref="MessageProviders"/> (others may come too).</param>
    internal EvtxParser(Func<string, CancellationToken, IMotorReading>? motor, Func<string, IEvtxReader> windows, Func<string, IEvtxReader> descriptions)
    {
        (_motor, _windows, _descriptions) = (motor, windows, descriptions);
        Descriptor = Describe(motor is not null);
    }

    public override ParserDescriptor Descriptor { get; }

    private static ParserDescriptor Describe(bool withMotor) => new()
    {
        ParserId = "EvtxParser", Version = "1.1", Artifact = "Jurnal de evenimente Windows (EVTX)",
        SourceTypes = ["evtx", "EventLog:*"], FileNames = [".evtx"], Fingerprints = ["evtx"],
        SupportedOs = withMotor
            ? "Windows (citește cu motorul rapid LogAnalyzer.Motor, într-un proces separat cu drepturi reduse; unde acesta nu poate citi, prin API-ul EventLog al Windows, PathType.FilePath)"
            : $"Windows (citește prin API-ul EventLog al Windows, PathType.FilePath; {MotorIdentity.MissingFromBuild})",
        FormatVersions = ["EVTX 3.x (Windows Vista și ulterior)"],
        Limitations =
        [
            "Mesajele sunt randate doar pentru furnizorii a căror descriere conține proba (Defender, MsiInstaller, SCM, PowerShell); restul păstrează câmpurile EventData/UserData.",
            "Chunk-urile corupte sunt eliminate de EvtxRepair; înregistrările lor lipsesc și sunt raportate ca gol de RecordID.",
            "Nu recuperează înregistrări din spațiul nealocat (carving); câte înregistrări vechi au rămas în fișierul unui jurnal plin, scris din nou de la început, spune o notă din rezultat.",
            .. withMotor
                ? new[]
                {
                    "Mesajele vin întotdeauna de la Windows: cititorul lui parcurge același fișier în pas cu motorul rapid, care dă toate celelalte valori.",
                    "Când motorul rapid nu poate porni sau se oprește, jurnalul este citit de cititorul Windows, fără repetarea înregistrărilor; o notă din rezultat („Citirea jurnalului …” sau „Citirea jurnalelor de evenimente”) o spune. Fără notă, jurnalul a fost citit de motorul rapid.",
                }
                : [],
        ],
        Status = ParserMaturity.Validated,
        Validation = "Cititorul Windows: CorpusRegressionTests (defenderEvtx, msiEvtx), InvestigationTests pe corpusul VendorAgent, EvtxRepairTests"
            + (withMotor ? "; motorul rapid: MotorWindowsTests (aceleași evenimente, câmp cu câmp, ca ale cititorului Windows, pe jurnalele unui Windows real), EvtxMotorTests" : ""),
    };

    private static readonly HashSet<string> MessageProviders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Microsoft-Windows-Windows Defender", "MsiInstaller", "Service Control Manager", "User32", "PowerShell",
        "Microsoft-Windows-PowerShell", "Microsoft-Windows-Windows Firewall With Advanced Security",
        "Microsoft-Windows-TaskScheduler", "Microsoft-Windows-Bits-Client", "Application Error", "Windows Error Reporting",
        "Microsoft-Windows-Kernel-General", "Microsoft-Windows-Kernel-Power", "Microsoft-Windows-Eventlog",
    };

    /// <summary>9999-12-31T23:59:59.9999999Z, the last time that a date of .NET can hold.</summary>
    private const ulong LastFileTime = 2_650_467_743_999_999_999;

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
    private static (string Path, string Shown, string? Derived) RepairTarget(EvidenceItem item, string fullPath, ref string? work)
    {
        var name = $"{string.Concat(item.EvidenceId.Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch))}_{Path.GetFileName(fullPath)}";
        if (LogAnalyzer.Dfir.IO.WorkFolders.CaseRootOf(fullPath) is { } root)
        {
            var target = Path.Combine(root, LogAnalyzer.Dfir.IO.WorkFolders.CaseDerivedFolder, "evtx_repair", name);
            if (File.Exists(target)) File.SetAttributes(target, FileAttributes.Normal);    // a previous run: the repair is deterministic, same content
            var rel = Path.GetRelativePath(root, target).Replace('\\', '/');
            return (target, $"copia reparată {rel} (probă derivată, în dosarul cazului, cu SHA-256 în lanțul de custodie)", rel);
        }
        work = LogAnalyzer.Dfir.IO.WorkFolders.NewWorkDirectory(fullPath, "evtx_repair");
        return (Path.Combine(work, name), "o copie de lucru reparată (ștearsă după citire)", null);
    }

    private void ParseCore(EvidenceItem item, string fullPath, IEventSink sink, ParseResult result, CancellationToken ct, ref string? work)
    {
        // The Windows API refuses the whole file when one chunk is corrupt: check first, and parse a repaired copy if needed.
        var chunks = LogAnalyzer.Dfir.IO.EvtxRepair.Inspect(fullPath);
        var damaged = chunks.Where(c => c.Damaged).ToList();
        if (LogAnalyzer.Dfir.IO.EvtxRepair.Older(chunks) is { } older)      // of the whole file: the repaired copy leaves such a chunk out
            result.Gaps.Add(new EvidenceGap($"Citirea jurnalului {Path.GetFileNameWithoutExtension(fullPath)}", EvidenceStatus.Success, older, "Nu fac parte din cronologie: jurnalul însuși nu le mai numără",
                "Un program de recuperare a înregistrărilor EVTX, rulat pe o copie a jurnalului; copii VSS", "Posibil"));
        if (damaged.Count > 0)
        {
            var corrupt = $"{damaged.Count} {LogAnalyzer.Dfir.Analysis.AntiForensics.CorruptChunksMarker}: " + string.Join("; ", damaged.Take(20).Select(Corrupt)) + (damaged.Count > 20 ? $" și încă {damaged.Count - 20}" : "");
            const string elsewhere = "Copii VSS ale jurnalului, SIEM, alte surse (SRUM, Prefetch)", otherCopies = "Doar din alte copii";
            result.MalformedRecords += damaged.Count;
            var (repaired, shown, derived) = RepairTarget(item, fullPath, ref work);
            LogAnalyzer.Dfir.IO.EvtxRepairResult r;
            try { r = LogAnalyzer.Dfir.IO.EvtxRepair.Repair(fullPath, repaired); }
            catch (InvalidDataException) when (LogAnalyzer.Dfir.Integrity.EvidenceFingerprint.Detect(fullPath) == "evtx")
            {
                // nothing is left to read: that the log is corrupt is said here too, not only that it was refused
                result.Gaps.Add(new EvidenceGap(Path.GetFileName(fullPath), EvidenceStatus.Failed, corrupt, "Nicio înregistrare a acestui jurnal nu este în cronologie (corupere sau alterare a jurnalului)",
                    elsewhere, otherCopies, "Fișierul original nu a fost modificat."));
                throw;
            }
            if (derived is not null) result.DerivedOutputs.Add(derived);
            result.Gaps.Add(new EvidenceGap(Path.GetFileName(fullPath), EvidenceStatus.Partial, corrupt, "Înregistrările din aceste intervale lipsesc din cronologie (corupere sau alterare a jurnalului)",
                elsewhere, otherCopies, $"Fișierul original nu a fost modificat; s-a parsat {shown} ({r.KeptChunks}/{r.TotalChunks} chunk-uri)."));
            fullPath = repaired;
            chunks = r.Kept;
        }
        SayWhatTheChunksShow(Path.GetFileName(fullPath), chunks, result);
        // A file shorter than its header says (or not ending on a chunk boundary) lost its tail: say so before reading it.
        var cut = Truncation(fullPath);
        if (cut is not null)
        {
            result.Gaps.Add(new EvidenceGap(Path.GetFileName(fullPath), EvidenceStatus.Partial, $"{LogAnalyzer.Dfir.Analysis.AntiForensics.TruncatedMarker}: {cut}",
                "Înregistrările de la sfârșitul jurnalului lipsesc (copiere întreruptă sau alterare)", "Copii VSS ale jurnalului, SIEM", "Doar din alte copii"));
            result.MalformedRecords++;
        }
        ReadRecords(new Course(item, sink, result), fullPath, chunks, endsEarly: cut is not null, result, ct);
    }

    private static string Corrupt(LogAnalyzer.Dfir.IO.EvtxChunkInfo c) =>
        c.FirstRecordId < 0 || c.LastRecordId < c.FirstRecordId ? $"#{c.Index} ({c.Problem})" : $"#{c.Index} ({c.Problem}, RecordID {c.FirstRecordId}–{c.LastRecordId})";

    /// <summary>What is wrong with a chunk whose checksums are good: records taken out or added by someone who made the checksums again, or no checksums at all.</summary>
    private static void SayWhatTheChunksShow(string file, IReadOnlyList<LogAnalyzer.Dfir.IO.EvtxChunkInfo> chunks, ParseResult result)
    {
        const string copies = "Copii VSS ale jurnalului, SIEM";
        if (LogAnalyzer.Dfir.IO.EvtxRepair.Miscounted(chunks) is { } miscounted)
        {
            result.Gaps.Add(new EvidenceGap(file, EvidenceStatus.Partial, miscounted, "Înregistrări au fost scoase din jurnal sau antetul lui a fost schimbat; ce lipsește nu se poate citi", copies, "Doar din alte copii"));
            result.MalformedRecords += (int)chunks.Where(c => c.Valid && c.Named != c.Records.Count).Sum(c => Math.Max(1, c.Named - c.Records.Count));
        }
        if (LogAnalyzer.Dfir.IO.EvtxRepair.Hidden(chunks) is { } hidden)
        {
            result.Gaps.Add(new EvidenceGap(file, EvidenceStatus.Partial, hidden, "Jurnalul era deschis când a fost copiat sau a fost modificat; înregistrările acelea lipsesc din cronologie",
                "Exportul jurnalului de pe stație (Event Viewer sau wevtutil epl), copii VSS", "Posibil"));
            result.MalformedRecords += chunks.Count(c => c.Hidden);
        }
        if (LogAnalyzer.Dfir.IO.EvtxRepair.Unchecked(chunks) is { } uncheckable)
            result.Gaps.Add(new EvidenceGap(file, EvidenceStatus.Partial, uncheckable, "Înregistrările au fost citite; o modificare a lor nu s-ar vedea", copies, "Nu este necesar: toate înregistrările găsite au fost citite"));
    }

    /// <summary>
    /// The engine first. When it does not read the log to its end, the Windows reader takes the file from the beginning and leaves out what is already in the
    /// timeline, so the events are those the Windows reader alone gives, in the same order.
    /// </summary>
    private void ReadRecords(Course course, string fullPath, IReadOnlyList<LogAnalyzer.Dfir.IO.EvtxChunkInfo> chunks, bool endsEarly, ParseResult result, CancellationToken ct)
    {
        var name = Path.GetFileName(fullPath);
        long there = chunks.Sum(c => (long)c.Records.Count);
        result.Reader = WindowsReader;
        try
        {
            if (_motor is null) ReadAllWithWindows(course, fullPath, there, result, ct);
            else if (!TryStart(_motor, fullPath, ct, out var motor, out var refusal))
            {
                course.SayOnce(refusal);
                ReadAllWithWindows(course, fullPath, there, result, ct);
            }
            else if (ReadWithMotor(course, motor, fullPath, new MotorCourse(chunks), endsEarly, ct) is { } stopped)
            {
                int before = result.Records, lost = result.MalformedRecords;
                if (before > 0) result.Reader = $"{EngineReader}, apoi {WindowsReader}";
                bool whole = false;
                long missing = 0;
                course.FromTheBeginning();
                try
                {
                    missing = ReadWithWindows(course, fullPath, there, result, ct);
                    whole = true;
                }
                finally { result.Gaps.Add(Interrupted(name, stopped, before, whole, result.MalformedRecords - lost - missing, course.OnlyByMotor, missing)); }
            }
            else result.Reader = EngineReader;
        }
        finally
        {
            // also when the reading ended with an error: what was lost until then has its names
            if (course.Problems.Gap(name) is { } problems) result.Gaps.Add(problems);
            if (course.StepsBack(name) is { } steps) result.Gaps.Add(steps);
        }
    }

    private static bool TryStart(Func<string, CancellationToken, IMotorReading> start, string fullPath, CancellationToken ct,
        [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out IMotorReading? motor, out string refusal)
    {
        (motor, refusal) = (null, "");
        try { motor = start(fullPath, ct); return true; }
        catch (MotorException ex) { refusal = ex.Message; return false; }
    }

    /// <summary>Null = the engine read the log to its end; otherwise why it is no longer used, in words that follow „motorul rapid s-a oprit”.</summary>
    private string? ReadWithMotor(Course course, IMotorReading motor, string fullPath, MotorCourse places, bool endsEarly, CancellationToken ct)
    {
        using (motor)
        {
            using var descriptions = new EvtxDescriptions(() => _descriptions(fullPath), MessageProviders.Contains);
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                XmlEvtxRecord values;
                (TimelineEvent, XmlOutcome) read;
                try
                {
                    switch (motor.Read())
                    {
                        case null: return places.End();
                        // the lost end of the file was already said by the check before the reading; what is there is read to its end
                        case MotorProblem { Code: MotorProblemCode.FileEndsEarly } when endsEarly: continue;
                        case MotorProblem problem: return $"nu a putut citi {Place(problem)} ({Meaning(problem.Code)})";
                        // an engine that leaves out a record, or puts one where the file has none, is not believed further
                        case MotorRecord record when places.Next(record.Chunk, record.Offset) is { } wrong: return wrong;
                        // the text has only four digits for the year: what it says past 9999 is another year
                        case MotorRecord { WrittenFileTime: > LastFileTime } record: return $"a dat pentru înregistrarea {record.RecordId} o dată de după anul 9999";
                        case MotorRecord record: values = new XmlEvtxRecord(record.Xml, descriptions.Of); break;
                        default: return "a trimis ceva necunoscut";
                    }
                    read = ToEvent(course.Item, values);
                }
                catch (MotorException ex) { return ex.Message; }
                catch (Exception ex) when (IsRecordError(ex)) { return $"o înregistrare dată de el nu a putut fi folosită ({(ex is InvalidDataException ? ErrorText.Of(ex) : ex.GetType().Name)})"; }
                course.Add(values, read, byMotor: true);
            }
        }
    }

    private static string Place(MotorProblem p) =>
        p.FirstRecordId == 0 ? $"chunk-ul {p.Chunk}" : p.LastRecordId <= p.FirstRecordId ? $"înregistrarea {p.FirstRecordId}" : $"înregistrările {p.FirstRecordId}–{p.LastRecordId}";

    private static string Meaning(MotorProblemCode code) => code switch
    {
        MotorProblemCode.Chunk => "chunk deteriorat",
        MotorProblemCode.RecordHeader => "antet de înregistrare deteriorat",
        MotorProblemCode.BinaryXml => "conținut pe care nu îl înțelege",
        MotorProblemCode.Limit => "înregistrare peste limitele de siguranță",
        _ => "fișierul se termină prea devreme",
    };

    /// <summary>
    /// Nothing is missing when the Windows reader reached the end, read every record and has every record of the engine too; then the note stands only because
    /// two readers read one log. Otherwise it is a gap, with the numbers.
    /// </summary>
    /// <param name="unread">Records that the Windows reader could not read; they are named in the gap of the log.</param>
    /// <param name="onlyByMotor">Records in the timeline that only the engine gave.</param>
    /// <param name="missing">Records that the file has and the Windows reader passed over without a word.</param>
    private static EvidenceGap Interrupted(string file, string why, int before, bool whole, long unread, long onlyByMotor, long missing)
    {
        var artifact = $"Citirea jurnalului {Path.GetFileNameWithoutExtension(file)}";
        var start = (before == 0 ? "motorul rapid s-a oprit înainte de prima înregistrare" : $"motorul rapid s-a oprit după {RoText.Count(before, "înregistrare", "înregistrări")}") + $": {why}; ";
        const string original = "Jurnalul original, deschis cu Event Viewer";
        if (!whole)
            return new EvidenceGap(artifact, EvidenceStatus.Partial, start + "cititorul Windows nu a terminat restul jurnalului", "Înregistrări de după acest loc pot lipsi din cronologie", original, "Posibil");
        var but = new List<string>();
        if (unread > 0) but.Add($"{RoText.Count(unread, "înregistrare nu a putut fi citită", "înregistrări nu au putut fi citite")} nici de el");
        if (missing > 0) but.Add($"{RoText.Count(missing, "înregistrare a fost sărită", "înregistrări au fost sărite")} de el fără explicație");
        if (onlyByMotor > 0) but.Add($"{RoText.Count(onlyByMotor, "înregistrare dată de motorul rapid nu există", "înregistrări date de motorul rapid nu există")} pentru el (păstrate în cronologie, neconfirmate)");
        const string rest = "restul jurnalului a fost citit cu cititorul Windows";
        return but.Count == 0
            ? new EvidenceGap(artifact, EvidenceStatus.Success, start + rest, "Nicio înregistrare nu lipsește din această cauză", "", "Nu este necesar")
            : new EvidenceGap(artifact, EvidenceStatus.Partial, $"{start}{rest}, dar {string.Join(", ", but)}", "Aceste înregistrări lipsesc din cronologie sau nu sunt confirmate de Windows", original, "Posibil");
    }

    /// <summary>The Windows reader alone: here nobody else says how many records it passed over.</summary>
    private void ReadAllWithWindows(Course course, string fullPath, long there, ParseResult result, CancellationToken ct)
    {
        if (ReadWithWindows(course, fullPath, there, result, ct) is > 0 and var missing)
            result.Gaps.Add(new EvidenceGap(Path.GetFileName(fullPath), EvidenceStatus.Partial, $"cititorul Windows a sărit fără explicație {RoText.Count(missing, "înregistrare", "înregistrări")} din cele {there} ale fișierului",
                "Aceste înregistrări lipsesc din cronologie", "Jurnalul original, deschis cu Event Viewer", "Posibil"));
    }

    /// <summary>Reads the log to its end. Returns how many of the records that are <paramref name="there"/> it passed over without a word; they are counted as lost.</summary>
    private long ReadWithWindows(Course course, string fullPath, long there, ParseResult result, CancellationToken ct)
    {
        using var reader = _windows(fullPath);
        int consecutiveErrors = 0;
        long met = 0;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            IEvtxRecord? rec;
            try { rec = reader.Read(); consecutiveErrors = 0; }
            catch (EventLogException ex)
            {
                course.LoseUnread();
                met++;
                if (++consecutiveErrors > 1000) throw new InvalidDataException("prea multe înregistrări la rând nu pot fi citite; restul jurnalului nu a fost citit", ex);
                continue;
            }
            if (rec is null) break;
            met++;
            using (rec)
            {
                (TimelineEvent, XmlOutcome) read;
                // one record that cannot be converted never ends the reading of the log
                try
                {
                    if (course.IsThere(rec)) continue;
                    read = ToEvent(course.Item, rec);
                }
                catch (Exception ex) when (IsRecordError(ex)) { course.Lose(rec); continue; }
                course.Add(rec, read, byMotor: false);
            }
        }
        long missing = Math.Max(0, there - met);
        result.MalformedRecords += (int)Math.Min(missing, int.MaxValue - result.MalformedRecords);
        return missing;
    }

    /// <summary>What is kept while the records of one log come, in the order of the file, whoever reads them.</summary>
    private sealed class Course(EvidenceItem item, IEventSink sink, ParseResult result)
    {
        /// <summary>For each timeline, what was said once about the engine: a station that does not let it start says it for all its logs together.</summary>
        private static readonly ConditionalWeakTable<IEventSink, HashSet<string>> Said = new();

        // RecordIDs normally only grow. When one repeats, the locator gets ";occurrence=n" so it stays unique, and the step is reported.
        private readonly Dictionary<long, int> _seen = [];
        private readonly List<string> _steps = [];
        private long _previous = -1;
        private DateTime? _previousTime;
        private long _ordinal;

        // which records the engine gave: the number alone can repeat, together with the time (100 ns) it does not
        private readonly Dictionary<(long?, DateTime?), int> _byMotor = [];
        private long _byMotorLeft;

        public EvidenceItem Item => item;
        public RecordProblems Problems { get; } = new();

        /// <summary>Records in the timeline that the engine gave and the Windows reader did not meet so far.</summary>
        public long OnlyByMotor => _byMotorLeft;

        private static (long?, DateTime?) Key(IEvtxRecord rec) => (rec.RecordId, rec.TimeCreated?.ToUniversalTime());

        public void Add(IEvtxRecord rec, (TimelineEvent Event, XmlOutcome Xml) read, bool byMotor)
        {
            _ordinal++;
            if (read.Xml == XmlOutcome.Cleaned) Problems.Cleaned.Add(NameOf(rec, _ordinal));
            else if (read.Xml == XmlOutcome.Unreadable) Problems.NoData.Add(NameOf(rec, _ordinal));
            int occurrence = Number(rec);
            sink.Add(occurrence > 1 ? WithLocator(read.Event, $"EventRecordID={rec.RecordId};occurrence={occurrence}") : read.Event);
            result.Records++;
            if (!byMotor) return;
            var key = Key(rec);
            _byMotor[key] = _byMotor.GetValueOrDefault(key) + 1;
            _byMotorLeft++;
        }

        public void Lose(IEvtxRecord rec)
        {
            Problems.Lost.Add(NameOf(rec, ++_ordinal));
            result.MalformedRecords++;
        }

        /// <summary>The reader could not give the record at all: its number is not known, only its place.</summary>
        public void LoseUnread()
        {
            _ordinal++;
            Problems.Lost.Add(_previous < 0 ? "una înainte de prima înregistrare citită" : $"una după record {_previous}");
            result.MalformedRecords++;
        }

        /// <summary>The next record is the first one of the file again: its numbers are followed anew, what the engine gave stays known.</summary>
        public void FromTheBeginning()
        {
            _seen.Clear();
            _steps.Clear();
            (_previous, _previousTime, _ordinal) = (-1, null, 0);
        }

        /// <summary>True for a record that the engine gave: it is counted and not added again.</summary>
        public bool IsThere(IEvtxRecord rec)
        {
            if (_byMotorLeft == 0) return false;
            var key = Key(rec);
            if (_byMotor.GetValueOrDefault(key) == 0) return false;
            _byMotor[key]--;
            if (--_byMotorLeft == 0) _byMotor.Clear();
            _ordinal++;
            Number(rec);
            return true;
        }

        /// <summary>Follows the numbers of the records; returns how many times this one came so far.</summary>
        private int Number(IEvtxRecord rec)
        {
            if (rec.RecordId is not long id) return 0;
            var time = rec.TimeCreated?.ToUniversalTime();
            if (id <= _previous) _steps.Add($"după RecordID {_previous} ({_previousTime:yyyy-MM-ddTHH:mm:ssZ}) urmează {id} ({time:yyyy-MM-ddTHH:mm:ssZ})");
            (_previous, _previousTime) = (id, time);
            return _seen[id] = _seen.GetValueOrDefault(id) + 1;
        }

        public EvidenceGap? StepsBack(string file) => _steps.Count == 0 ? null : new EvidenceGap(file, EvidenceStatus.Partial,
            $"{LogAnalyzer.Dfir.Analysis.AntiForensics.RecordIdReuseMarker}: {_seen.Count(kv => kv.Value > 1)} ID-uri apar de mai multe ori; " + string.Join("; ", _steps.Take(10)),
            "EventRecordID nu identifică unic aceste înregistrări; locatorul celei de-a doua apariții are sufixul ;occurrence=n",
            "Jurnalul System (6008, Kernel-Power 41) pentru o oprire necurată; alte copii ale jurnalului", "Nu este necesar: toate înregistrările au fost citite");

        public void SayOnce(string refusal)
        {
            if (!Said.GetValue(sink, _ => []).Add(refusal)) return;
            result.Gaps.Add(new EvidenceGap("Citirea jurnalelor de evenimente", EvidenceStatus.Success, $"motorul rapid nu a fost folosit: {refusal}; pentru jurnale s-a folosit cititorul Windows",
                "Nicio înregistrare nu lipsește din această cauză; citirea durează mai mult", "", "Nu este necesar"));
        }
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
                var names = list.Distinct(StringComparer.Ordinal).ToList();              // records in a row that cannot be read have one place
                if (list.Count > 0) parts.Add($"{what}: {list.Count} ({string.Join(", ", names.Take(20))}{(names.Count > 20 ? $" și încă {names.Count - 20}" : "")})");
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

    private static string NameOf(IEvtxRecord rec, long ordinal)
    {
        try { if (rec.RecordId is long id) return $"record {id}"; }
        catch (Exception ex) when (IsRecordError(ex)) { }
        return $"a {ordinal}-a înregistrare citită";
    }

    internal static bool IsRecordError(Exception ex) =>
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

    private static (TimelineEvent Event, XmlOutcome Xml) ToEvent(EvidenceItem item, IEvtxRecord rec)
    {
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var outcome = rec.ReadFields(fields);

        string provider = rec.ProviderName ?? "";
        string message = "";
        if (MessageProviders.Contains(provider))
        {
            try { message = rec.FormatDescription() ?? ""; }
            catch (EventLogException) { /* message templates missing on this host: the raw fields above still hold the data */ }
        }

        string path = PathFields.Select(f => fields.GetValueOrDefault(f, "")).FirstOrDefault(v => v.Length > 0) ?? "";
        if (path.StartsWith("file:_", StringComparison.Ordinal)) path = path[6..];
        string user = UserFields.Select(f => fields.GetValueOrDefault(f, "")).FirstOrDefault(v => v.Length > 0) ?? (rec.UserId ?? "");

        var time = rec.TimeCreated is DateTime t
            ? Timestamp.FromUtc(t.ToUniversalTime(), t.ToString("o"), "EVTX SystemTime")
            : Timestamp.Unknown();

        string firstLine = message.Split('\n', 2)[0].Trim();
        var alert = LogAnalyzer.Dfir.Analysis.OfficeAlerts.Read(provider, rec.Id, fields);
        string summary = alert is not null ? $"{provider} {rec.Id}: {LogAnalyzer.Dfir.Analysis.OfficeAlerts.Sentence(alert)}"
            : LogAnalyzer.Dfir.Analysis.WindowsDeletionCounts.Row(provider, rec.Id, k => fields.GetValueOrDefault(k)) is { } counted ? $"{provider} {rec.Id}: {counted}"
            : firstLine.Length > 0
            ? $"{provider} {rec.Id}: {Truncate(firstLine, 300)}"
            : LogAnalyzer.Dfir.Devices.NtfsVolumeLog.Channel.Equals(rec.LogName, StringComparison.OrdinalIgnoreCase) && LogAnalyzer.Dfir.Devices.NtfsVolumeLog.Summary(rec.Id, n => fields.GetValueOrDefault(n)) is { } volume
            ? $"{provider} {rec.Id}: {volume}"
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
            Path = alert?.Document ?? path,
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

    internal static void ExtractFields(string xml, Dictionary<string, string> fields) => ExtractFields(LogAnalyzer.Dfir.IO.SafeXml.Parse(xml), fields);

    internal static void ExtractFields(XDocument doc, Dictionary<string, string> fields)
    {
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
