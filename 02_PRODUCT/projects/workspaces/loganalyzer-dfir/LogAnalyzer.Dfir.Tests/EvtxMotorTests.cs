using System.Diagnostics.Eventing.Reader;
using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Motor;
using LogAnalyzer.Dfir.Windows.Parsers;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>
/// The investigation parser over the engine: from the XML of an event come exactly the values Windows gives through its own functions, and whatever the engine
/// does not give comes from the Windows reader, once, in the order of the file, with a note. The readers here are written by hand; the same comparison
/// with the real ones, on the logs of a real Windows, is in MotorWindowsTests.
/// </summary>
public sealed class EvtxMotorTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("evtxmotor").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    // ---- the records, as Windows writes them ----

    private const string Ns = "http://schemas.microsoft.com/win/2004/08/events/event";

    private const string Logon = $"<Event xmlns='{Ns}'><System><Provider Name='Microsoft-Windows-Security-Auditing' Guid='{{54849625-5478-4994-a5ba-3e3b0328c30d}}'/>"
        + "<EventID>4624</EventID><Version>2</Version><Level>0</Level><Task>12544</Task><Opcode>0</Opcode><Keywords>0x8020000000000000</Keywords><TimeCreated SystemTime='2023-01-01T10:00:00.1234567Z'/>"
        + "<EventRecordID>15</EventRecordID><Correlation ActivityID='{a8c5a4c2-1d5e-0001-0ca5-c5a85e1dd901}'/><Execution ProcessID='700' ThreadID='708'/><Channel>Security</Channel><Computer>LAB-PC</Computer><Security/></System>"
        + "<EventData><Data Name='SubjectUserSid'>S-1-5-18</Data><Data Name='SubjectUserName'>LAB-PC$</Data><Data Name='TargetUserName'>user</Data><Data Name='LogonType'>5</Data>"
        + "<Data Name='ProcessName'>C:\\Windows\\System32\\services.exe</Data><Data Name='IpAddress'>-</Data></EventData></Event>";

    private const string Classic = $"<Event xmlns='{Ns}'><System><Provider Name='MsiInstaller'/><EventID Qualifiers='0'>1033</EventID><Version>0</Version><Level>4</Level><Task>0</Task><Opcode>0</Opcode>"
        + "<Keywords>0x80000000000000</Keywords><TimeCreated SystemTime='2023-07-01T10:00:00.0000000Z'/><EventRecordID>16</EventRecordID><Correlation/><Execution ProcessID='0' ThreadID='0'/><Channel>Application</Channel>"
        + "<Computer>LAB-PC</Computer><Security UserID='S-1-5-21-1-2-3-1001'/></System><EventData><Data>Program &amp; Co</Data><Data>1.0</Data><Data>(NULL)</Data><Binary>7B0041007D00</Binary></EventData></Event>";

    private const string Cleared = $"<Event xmlns='{Ns}'><System><Provider Name='Microsoft-Windows-Eventlog' Guid='{{fc65ddd8-d6ef-4962-83d5-6e5cfe9ce148}}'/><EventID>1102</EventID><Version>0</Version><Level>4</Level>"
        + "<Task>104</Task><Opcode>0</Opcode><Keywords>0x4020000000000000</Keywords><TimeCreated SystemTime='2023-02-01T10:00:00.5Z'/><EventRecordID>17</EventRecordID><Correlation/><Execution ProcessID='4294967295' ThreadID='8'/>"
        + "<Channel>Security</Channel><Computer>LAB-PC</Computer><Security/></System><UserData><LogFileCleared xmlns='http://manifests.microsoft.com/win/2004/08/windows/eventlog'><SubjectUserSid>S-1-5-21-1-2-3-500</SubjectUserSid>"
        + "<SubjectUserName>Administrator</SubjectUserName><SubjectDomainName>LAB-PC</SubjectDomainName><SubjectLogonId>0x50e87</SubjectLogonId></LogFileCleared></UserData></Event>";

    /// <summary>An old classic event: no version, no execution, no data; nothing may be invented for what is not there.</summary>
    private const string Bare = $"<Event xmlns='{Ns}'><System><Provider Name='EventLog'/><EventID Qualifiers='32768'>6005</EventID><Level>4</Level><Task>0</Task><Keywords>0x80000000000000</Keywords><TimeCreated/>"
        + "<Channel/><Computer/><Security/></System></Event>";

    /// <summary>The values Windows gives for a record through its functions, written by hand.</summary>
    private sealed record Values(string Xml, int Id = 0, string? ProviderName = null, string? LogName = null, string? MachineName = null, string? UserId = null, int? ProcessId = null, long? RecordId = null,
        long? FileTime = null, Func<string?>? Text = null, Exception? Unreadable = null) : IEvtxRecord
    {
        public DateTime? TimeCreated => FileTime is { } t ? DateTime.FromFileTime(t) : null;          // what EventLogRecord does with the FILETIME of the event
        public EvtxParser.XmlOutcome ReadFields(Dictionary<string, string> fields) => EvtxParser.ReadFields(() => Unreadable is null ? Xml : throw Unreadable, fields);
        public string? FormatDescription() => Text?.Invoke();
        public void Dispose() { }
    }

    private static long Time(string utc) => DateTime.Parse(utc, null, System.Globalization.DateTimeStyles.RoundtripKind).ToFileTimeUtc();

    private static Values OfLogon => new(Logon, 4624, "Microsoft-Windows-Security-Auditing", "Security", "LAB-PC", null, 700, 15, Time("2023-01-01T10:00:00.1234567Z"));
    private static Values OfClassic => new(Classic, 1033, "MsiInstaller", "Application", "LAB-PC", "S-1-5-21-1-2-3-1001", 0, 16, Time("2023-07-01T10:00:00Z"), () => "S-a instalat Program & Co.\r\nVersiunea 1.0");
    private static Values OfCleared => new(Cleared, 1102, "Microsoft-Windows-Eventlog", "Security", "LAB-PC", null, -1, 17, Time("2023-02-01T10:00:00.5Z"), () => null);
    private static Values OfBare => new(Bare, 6005, "EventLog");

    // ---- the readers ----

    /// <summary>The Windows reader over records written by hand; an exception in the list is a record it cannot read.</summary>
    private sealed class FakeWindows(IEnumerable<object> records) : IEvtxReader
    {
        private readonly Queue<object> _left = new(records);
        public int Taken { get; private set; }
        public bool Closed { get; private set; }
        public IEvtxRecord? Read()
        {
            Taken++;
            return !_left.TryDequeue(out var next) ? null : next is Exception ex ? throw ex : (IEvtxRecord)next;
        }
        public void Dispose() => Closed = true;
    }

    /// <summary>The exception of the Windows reader. Its constructors refuse to run on another system, so none is run.</summary>
    private sealed class WindowsError : EventLogException
    {
        public static WindowsError New() => (WindowsError)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(WindowsError));
        public override string Message => "Windows refuză fișierul";
    }

    /// <summary>The engine: gives frames, and after them ends as told.</summary>
    private sealed class FakeMotor(IEnumerable<MotorFrame> frames, Exception? end = null) : IMotorReading
    {
        private readonly IEnumerator<MotorFrame> _frames = frames.GetEnumerator();
        public bool Closed { get; private set; }
        public MotorFrame? Read() => _frames.MoveNext() ? _frames.Current : end is null ? null : throw end;
        public void Dispose() => Closed = true;
    }

    /// <summary>The place of a record in <see cref="Log"/>.</summary>
    private static uint At(int index) => 512 + (uint)index * EvtxTestLog.RecordBytes;

    private static MotorRecord Frame(Values v, int index = 0) => new((ulong)(v.RecordId ?? 0), (ulong)(v.FileTime ?? 0), 0, At(index), v.Xml);

    /// <summary>A log with one chunk that has so many records (the application counts them; what they say comes from the readers here), and after it a chunk that is cut.</summary>
    private string Log(int records = 0, int cut = 0) => File(EvtxTestLog.Of(records == 0 ? new byte[65536] : EvtxTestLog.Records(records)), cut);

    private string File(byte[] log, int cut = 0)
    {
        var path = Path.Combine(_dir, "Security.evtx");
        System.IO.File.WriteAllBytes(path, [.. log, .. new byte[cut]]);
        return path;
    }

    private (ParseResult Result, List<TimelineEvent> Events) Parse(EvtxParser parser, string path, IEventSink? into = null, CancellationToken ct = default)
    {
        var sink = into ?? new ListSink();
        var item = new EvidenceItem { EvidenceId = "EV-1", CaseId = "C", Source = "Copie", SourceType = "EventLog:Copie", StoredPath = path };
        return (parser.Parse(item, path, sink, ct), ((ListSink)sink).Events);
    }

    private (ParseResult Result, List<TimelineEvent> Events) WithWindowsOnly(params object[] records) => Parse(new EvtxParser(null, _ => new FakeWindows(records), _ => throw new InvalidOperationException()), Log());

    /// <summary>The engine gives <paramref name="frames"/> and ends as told; Windows has <paramref name="windows"/>.</summary>
    private (ParseResult Result, List<TimelineEvent> Events) WithMotor(IEnumerable<MotorFrame> frames, Exception? end, params object[] windows) =>
        Parse(new EvtxParser((_, _) => new FakeMotor(frames, end), _ => new FakeWindows(windows), _ => new FakeWindows(windows)), Log(Math.Max(frames.Count(f => f is MotorRecord), windows.Length)));

    /// <summary>Every field of every event.</summary>
    private static void Same(IReadOnlyList<TimelineEvent> expected, IReadOnlyList<TimelineEvent> actual)
    {
        Assert.Equal(expected.Count, actual.Count);
        for (int i = 0; i < expected.Count; i++) SameEvent(expected[i], actual[i]);
    }

    internal static void SameEvent(TimelineEvent expected, TimelineEvent actual)
    {
        foreach (var p in typeof(TimelineEvent).GetProperties())
        {
            var (a, b) = (p.GetValue(expected), p.GetValue(actual));
            if (p.Name == nameof(TimelineEvent.Fields))
            {
                // the order too: the summary is made from the first fields
                var (x, y) = ((Dictionary<string, string>)a!, (Dictionary<string, string>)b!);
                Assert.True(x.SequenceEqual(y), $"{expected.Locator}: câmpurile diferă\n{string.Join("\n", x)}\n---\n{string.Join("\n", y)}");
            }
            else Assert.True(Equals(a, b), $"{expected.Locator}: {p.Name} „{a}” / „{b}”");
        }
    }

    // ---- the event ----

    public static TheoryData<string> Kinds => new() { "logon", "classic", "cleared", "bare" };
    private static Values Kind(string kind) => kind switch { "logon" => OfLogon, "classic" => OfClassic, "cleared" => OfCleared, _ => OfBare };

    [Theory]
    [MemberData(nameof(Kinds))]
    public void The_event_made_from_the_xml_is_the_event_made_from_the_values_of_windows(string kind)
    {
        var v = Kind(kind);
        var (byWindows, windows) = WithWindowsOnly(v);
        var (byMotor, motor) = WithMotor([Frame(v)], null, v);
        Same(windows, motor);
        Assert.Equal((byWindows.Status, byWindows.Records, byWindows.MalformedRecords), (byMotor.Status, byMotor.Records, byMotor.MalformedRecords));
        Assert.Empty(byMotor.Gaps);
    }

    [Fact]
    public void Each_value_of_the_event_is_the_one_in_the_xml()
    {
        var (_, events) = WithMotor([Frame(OfLogon), Frame(OfClassic, 1), Frame(OfCleared, 2), Frame(OfBare, 3)], null, OfClassic, OfCleared);
        var e = events[0];
        Assert.Equal(new DateTimeOffset(2023, 1, 1, 10, 0, 0, TimeSpan.Zero).AddTicks(1234567), e.Time.Utc);
        Assert.Equal(DateTime.FromFileTime(Time("2023-01-01T10:00:00.1234567Z")).ToString("o"), e.Time.Raw);
        Assert.Equal(("EventLog:Security", "4624", "Microsoft-Windows-Security-Auditing", "LAB-PC", "user", 700), (e.Source, e.EventId, e.Provider, e.Host, e.User, e.Pid));
        Assert.Equal((@"C:\Windows\System32\services.exe", "services.exe", "EventRecordID=15"), (e.Path, e.Process, e.Locator));
        Assert.Equal("Microsoft-Windows-Security-Auditing 4624: SubjectUserSid=S-1-5-18; SubjectUserName=LAB-PC$; TargetUserName=user; LogonType=5; ProcessName=C:\\Windows\\System32\\services.exe; IpAddress=-", e.Summary);

        Assert.Equal("MsiInstaller 1033: S-a instalat Program & Co.", events[1].Summary);
        Assert.Equal("S-a instalat Program & Co.\r\nVersiunea 1.0", events[1].Fields["_message"]);
        Assert.Equal("S-1-5-21-1-2-3-1001", events[1].User);
        Assert.Equal(("Program & Co", "7B0041007D00", "4"), (events[1].Fields["Data0"], events[1].Fields["Data3"], events[1].Fields["_xLevel"]));

        Assert.Equal(("Administrator", -1), (events[2].Fields["SubjectUserName"], events[2].Pid));
        Assert.DoesNotContain("_message", events[2].Fields.Keys);

        Assert.False(events[3].Time.IsKnown);
        Assert.Equal(("EventLog:Copie", "", "", null, "EventRecordID="), (events[3].Source, events[3].Host, events[3].User, events[3].Pid, events[3].Locator));
    }

    [Theory]
    [InlineData("2023-10-29T00:30:00.0000000Z")]       // in many zones of Europe this local hour comes twice
    [InlineData("2023-10-29T01:30:00.0000000Z")]
    [InlineData("1601-01-01T00:00:00.0000000Z")]
    [InlineData("9998-12-31T23:59:59.9999999Z")]
    [InlineData("2023-03-05T07:08:09.123Z")]
    public void The_time_is_the_one_windows_gives_with_every_digit(string text)
    {
        using var r = new XmlEvtxRecord(Logon.Replace("2023-01-01T10:00:00.1234567Z", text), _ => null);
        var expected = DateTime.FromFileTime(Time(text));
        Assert.Equal((expected.ToString("o"), expected.ToUniversalTime(), DateTimeKind.Local), (r.TimeCreated!.Value.ToString("o"), r.TimeCreated.Value.ToUniversalTime(), r.TimeCreated.Value.Kind));
    }

    [Theory]
    [InlineData("<EventID>4624</EventID>", "<EventID>70000</EventID>")]
    [InlineData("<EventID>4624</EventID>", "<EventID>0x10</EventID>")]
    [InlineData("ProcessID='700'", "ProcessID='4294967296'")]
    [InlineData("<EventRecordID>15<", "<EventRecordID>-15<")]
    [InlineData("10:00:00.1234567Z", "25:00:00.1234567Z")]
    [InlineData("<System>", "<Sistem>")]
    [InlineData("<Event ", "<Alt ")]
    [InlineData("</Event>", "")]
    [InlineData("<Event ", "<!DOCTYPE Event><Event ")]
    public void A_value_that_cannot_be_right_is_asked_from_windows_never_guessed(string good, string bad)
    {
        var xml = Logon.Replace(good, bad);
        if (bad == "<Sistem>") xml = xml.Replace("</System>", "</Sistem>");
        if (bad == "<Alt ") xml = xml.Replace("</Event>", "</Alt>");
        var (result, events) = WithMotor([Frame(OfClassic), Frame(OfLogon with { Xml = xml }, 1), Frame(OfCleared, 2)], null, OfClassic, OfLogon, OfCleared);
        var (byWindows, windows) = WithWindowsOnly(OfClassic, OfLogon, OfCleared);
        Same(windows, events);
        Assert.Contains("nu a putut fi folosită", Assert.Single(result.Gaps.Except(byWindows.Gaps)).Reason);
    }

    [Fact]
    public void A_character_that_xml_forbids_is_replaced_and_counted_as_before()
    {
        var v = OfLogon with { Xml = Logon.Replace(">user<", ">us\u001ber<") };
        var (byWindows, windows) = WithWindowsOnly(v);
        var (byMotor, motor) = WithMotor([Frame(v)], null, v);
        Same(windows, motor);
        Assert.Equal("us\uFFFDer", motor[0].User);
        Assert.Equal(Assert.Single(byWindows.Gaps), Assert.Single(byMotor.Gaps));
    }

    // ---- what the engine does not give ----

    private static Values Numbered(long id, string at = "2023-01-01T10:00:00Z", string provider = "Test")
    {
        var time = Time(at);
        return new Values($"<Event xmlns='{Ns}'><System><Provider Name='{provider}'/><EventID>7</EventID><TimeCreated SystemTime='{DateTime.FromFileTimeUtc(time):yyyy-MM-ddTHH:mm:ss.fffffff}Z'/><EventRecordID>{id}</EventRecordID>"
            + $"<Channel>Security</Channel><Computer>LAB-PC</Computer></System><EventData><Data Name='N'>{id} {at}</Data></EventData></Event>", 7, provider, "Security", "LAB-PC", null, null, id, time, () => $"textul {id}");
    }

    private static string[] Locators(IEnumerable<TimelineEvent> events) => [.. events.Select(e => e.Locator["EventRecordID=".Length..])];

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(4)]
    [InlineData(5)]
    public void After_an_interruption_windows_finishes_the_log_without_repeating_a_record(int given)
    {
        // records of the same second, and numbers that start again in the middle: only a number together with its time names one record
        object[] log = [Numbered(1), Numbered(2), Numbered(3), Numbered(1, "2023-01-02T10:00:00Z"), Numbered(2, "2023-01-02T10:00:00Z"), Numbered(4)];
        var (byWindows, windows) = WithWindowsOnly(log);
        var (result, events) = WithMotor(log.Take(given).Select((r, i) => Frame((Values)r, i)), new MotorException("nu a mai trimis nimic timp de 60 de secunde"), log);
        Same(windows, events);
        Assert.Equal(["1", "2", "3", "1;occurrence=2", "2;occurrence=2", "4"], Locators(events));

        var note = Assert.Single(result.Gaps, g => g.Artifact == "Citirea jurnalului Security");
        Assert.Equal(EvidenceStatus.Success, note.Status);                                        // nothing is missing
        Assert.Contains("nu a mai trimis nimic timp de 60 de secunde", note.Reason);
        Assert.Contains("restul jurnalului a fost citit cu cititorul Windows", note.Reason);
        Assert.Equal(byWindows.Gaps, result.Gaps.Where(g => g != note));                          // the reused numbers are said once, as before
        Assert.Equal((byWindows.Status, byWindows.Records, byWindows.MalformedRecords), (result.Status, result.Records, result.MalformedRecords));
    }

    [Fact]
    public void What_the_engine_cannot_read_is_read_by_windows_in_its_place()
    {
        object[] log = [Numbered(1), Numbered(2), Numbered(3)];
        var frames = new MotorFrame[] { Frame((Values)log[0]), new MotorProblem(0, At(1), 2, 2, MotorProblemCode.BinaryXml, "value type 0x33"), Frame((Values)log[2], 2) };
        var (result, events) = WithMotor(frames, null, log);
        Assert.Equal(["1", "2", "3"], Locators(events));
        Assert.Contains("nu a putut citi înregistrarea 2 (conținut pe care nu îl înțelege)", Assert.Single(result.Gaps).Reason);
        Assert.Equal(EvidenceStatus.Success, result.Status);
    }

    [Fact]
    public void What_neither_can_read_is_said_as_before()
    {
        object[] log = [Numbered(1), WindowsError.New(), Numbered(3) with { Unreadable = WindowsError.New() }, Numbered(4)];
        var (byWindows, windows) = WithWindowsOnly(log);
        var (result, events) = WithMotor([Frame(Numbered(1)), new MotorProblem(0, At(1), 2, 2, MotorProblemCode.RecordHeader, "size")], null, log);
        Same(windows, events);
        Assert.Equal((EvidenceStatus.Partial, 1), (result.Status, result.MalformedRecords));
        Assert.Equal(byWindows.Gaps, result.Gaps.Where(g => !g.Artifact.StartsWith("Citirea", StringComparison.Ordinal)));
        Assert.Contains("înregistrări care nu au putut fi citite: 1 (una după record 1)", Assert.Single(byWindows.Gaps).Reason);

        // the note about the two readers does not say that nothing is missing
        var note = Assert.Single(result.Gaps, g => g.Artifact == "Citirea jurnalului Security");
        Assert.Equal(EvidenceStatus.Partial, note.Status);
        Assert.Contains("restul jurnalului a fost citit cu cititorul Windows, dar 1 înregistrare nu a putut fi citită nici de el", note.Reason);
        Assert.DoesNotContain("Nicio înregistrare nu lipsește", note.Impact);
    }

    // ---- a record that disappears ----

    [Fact]
    public void An_engine_that_leaves_out_a_record_is_not_believed()
    {
        object[] log = [Numbered(1), Numbered(2), Numbered(3)];
        var (_, windows) = WithWindowsOnly(log);
        void Whole((ParseResult Result, List<TimelineEvent> Events) read, string reason)
        {
            Same(windows, read.Events);
            var note = Assert.Single(read.Result.Gaps);
            Assert.Equal(EvidenceStatus.Success, note.Status);                                   // Windows had all of them
            Assert.Contains(reason, note.Reason);
            Assert.Equal((EvidenceStatus.Success, 3), (read.Result.Status, read.Result.Records));
        }
        Whole(WithMotor([Frame(Numbered(1)), Frame(Numbered(3), 2)], null, log), $"a sărit înregistrarea de la poziția {At(1)} din chunk-ul 0");
        Whole(WithMotor([Frame(Numbered(1)), Frame(Numbered(2), 1)], null, log), $"a sărit înregistrarea de la poziția {At(2)} din chunk-ul 0");
        Whole(WithMotor([], null, log), $"a sărit înregistrarea de la poziția {At(0)} din chunk-ul 0");                                              // „the log is empty”
    }

    [Fact]
    public void A_record_that_only_the_engine_gave_and_one_that_windows_passes_over_are_said_with_their_numbers()
    {
        // the engine gave 1 and 2 and stopped, Windows has 1 and 3
        var (result, events) = WithMotor([Frame(Numbered(1)), Frame(Numbered(2), 1)], new MotorException("s-a oprit"), Numbered(1), Numbered(3));
        Assert.Equal(["1", "2", "3"], Locators(events));
        var note = Assert.Single(result.Gaps);
        Assert.Equal(EvidenceStatus.Partial, note.Status);
        Assert.Contains("1 înregistrare dată de motorul rapid nu există pentru el (păstrate în cronologie, neconfirmate)", note.Reason);

        // the file has three records, Windows gives two and says nothing: with the engine and without it
        var windows = new object[] { Numbered(1), Numbered(3) };
        var parser = new EvtxParser((_, _) => new FakeMotor([Frame(Numbered(1))], new MotorException("s-a oprit")), _ => new FakeWindows(windows), _ => new FakeWindows(windows));
        var (passed, _) = Parse(parser, Log(3));
        Assert.Contains("dar 1 înregistrare a fost sărită de el fără explicație", Assert.Single(passed.Gaps).Reason);
        Assert.Equal((EvidenceStatus.Partial, 2, 1), (passed.Status, passed.Records, passed.MalformedRecords));
        var (alone, _) = Parse(new EvtxParser(null, _ => new FakeWindows(windows), _ => throw new InvalidOperationException()), Log(3));
        Assert.Equal((EvidenceStatus.Partial, "cititorul Windows a sărit fără explicație 1 înregistrare din cele 3 ale fișierului"), (alone.Status, Assert.Single(alone.Gaps).Reason));
    }

    [Fact]
    public void The_records_that_windows_cannot_read_have_names_also_when_the_reading_ends_with_an_error()
    {
        IEnumerable<object> Endless() { yield return Numbered(7); while (true) yield return WindowsError.New(); }
        var (result, events) = Parse(new EvtxParser(null, _ => new FakeWindows(Endless().Take(5000)), _ => throw new InvalidOperationException()), Log(2));
        Assert.Single(events);
        Assert.Contains("prea multe înregistrări la rând nu pot fi citite", result.Error);
        Assert.Contains("înregistrări care nu au putut fi citite: 1001 (una după record 7)", Assert.Single(result.Gaps).Reason);
        var (first, _) = WithWindowsOnly(WindowsError.New(), Numbered(2));
        Assert.Contains("1 (una înainte de prima înregistrare citită)", Assert.Single(first.Gaps).Reason);
    }

    [Fact]
    public void A_date_past_the_year_9999_is_asked_from_windows_and_never_shown_as_another_year()
    {
        // year 12023: the text of the engine, like the one of Windows, has only its last four digits
        long far = Time("2023-01-01T00:00:00Z") + 3652425L * TimeSpan.TicksPerDay;
        var record = Numbered(2) with { FileTime = far };
        Assert.Throws<ArgumentOutOfRangeException>(() => record.TimeCreated);                     // what the Windows reader does with it
        var (result, events) = WithMotor([Frame(Numbered(1)), Frame(record, 1), Frame(Numbered(3), 2)], null, Numbered(1), record, Numbered(3));
        Assert.Equal(["1", "3"], Locators(events));
        Assert.Contains(result.Gaps, g => g.Reason.Contains("înregistrări care nu au putut fi citite: 1 (record 2)", StringComparison.Ordinal));
        Assert.Contains(result.Gaps, g => g.Status == EvidenceStatus.Partial && g.Reason.Contains("a dat pentru înregistrarea 2 o dată de după anul 9999", StringComparison.Ordinal));
        Assert.Equal((EvidenceStatus.Partial, 1), (result.Status, result.MalformedRecords));
    }

    // ---- what the chunks show ----

    private static AntiForensicCheck Af02(ParseResult result, List<TimelineEvent> events) => AntiForensics.Evaluate(events, result.Gaps, evtxFiles: 1).Single(c => c.Id == "AF02");

    /// <summary>The engine and Windows both give the records 1..n.</summary>
    private (ParseResult Result, List<TimelineEvent> Events) ParseLog(byte[] log, int records)
    {
        var values = Enumerable.Range(1, records).Select(i => Numbered(i)).ToArray();
        return Parse(new EvtxParser((_, _) => new FakeMotor(values.Select((v, i) => Frame(v, i))), _ => new FakeWindows(values), _ => new FakeWindows(values)), File(log));
    }

    [Theory]
    [InlineData(0xFFFFFFFFu)]                       // as in the published Security log
    [InlineData(0u)]                                // as in other logs
    public void A_chunk_prepared_to_be_used_next_is_no_damage(uint checksum)
    {
        // the bytes are those of chunk 480 of the published log: the checksum that Windows wrote in its header
        var published = EvtxTestLog.Prepared(62032);
        Assert.Equal(0x0FA8CD97u, System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(published.AsSpan(124)));
        var chunk = LogAnalyzer.Dfir.IO.EvtxRepair.Inspect(File(EvtxTestLog.Of(EvtxTestLog.Records(3), published)))[1];
        Assert.Equal((false, false, "chunk gol (pregătit pentru scriere)"), (chunk.Valid, chunk.Damaged, chunk.Problem));

        var (result, events) = ParseLog(EvtxTestLog.Of(EvtxTestLog.Records(3), EvtxTestLog.Prepared(4, checksum)), 3);
        Assert.Empty(result.Gaps);
        Assert.Equal((EvidenceStatus.Success, 3, 0), (result.Status, result.Records, result.MalformedRecords));
        Assert.Equal((AntiForensicResult.NotDetected, "Toate fișierele EVTX parsate au trecut verificarea structurii (antet, chunk-uri, CRC)."), (Af02(result, events).Result, Af02(result, events).Reason));
    }

    [Fact]
    public void Bytes_behind_a_chunk_that_calls_itself_empty_are_said()
    {
        var used = EvtxTestLog.Prepared(4);
        used[60_000] = 1;
        var (result, events) = ParseLog(EvtxTestLog.Of(EvtxTestLog.Records(3), used), 3);
        Assert.Contains("1 chunk-uri corupte eliminate: #1 (marcat gol, dar cu date după antet)", Assert.Single(result.Gaps).Reason);
        Assert.Equal((EvidenceStatus.Partial, AntiForensicResult.Detected), (result.Status, Af02(result, events).Result));

        // its checksums are good and a whole record stands behind the header, as in a published copy of a log that was open: not damage, but not „empty” either
        var hidden = EvtxTestLog.Prepared(4, 0);
        EvtxTestLog.Records(1, first: 4).AsSpan(512, 64).CopyTo(hidden.AsSpan(512));
        var (open, _) = ParseLog(EvtxTestLog.Of(EvtxTestLog.Records(3), hidden), 3);
        Assert.Equal("înregistrări care se află în fișier, dar antetul nu le mai numără: 1 (#1: RecordID 4); înregistrările acelea nu au fost citite "
            + "(antet care se oprește prea devreme sau chunk marcat gol, cu înregistrări după antet)", Assert.Single(open.Gaps).Reason);
        Assert.Equal((EvidenceStatus.Partial, 3, 1), (open.Status, open.Records, open.MalformedRecords));
        Assert.Equal(AntiForensicResult.Undetermined, Af02(open, events).Result);
        Assert.StartsWith("Nedeterminat: Security.evtx: înregistrări care se află în fișier, dar antetul nu le mai numără", Af02(open, events).Reason);
    }

    [Fact]
    public void A_header_that_counts_more_records_than_its_chunk_has_is_said_although_the_checksums_are_good()
    {
        var c = EvtxTestLog.Records(3);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(c.AsSpan(48), 512 + EvtxTestLog.RecordBytes);      // the free space now begins after the first record
        EvtxTestLog.Seal(c);
        var (result, events) = ParseLog(EvtxTestLog.Of(c), 1);
        var gap = Assert.Single(result.Gaps);
        Assert.Equal("antet de chunk care numără alte înregistrări decât are chunk-ul: 1 (#0: antetul numără 3, chunk-ul are 1 înregistrare)", gap.Reason);
        Assert.Equal((EvidenceStatus.Partial, 1, 2), (result.Status, result.Records, result.MalformedRecords));
        Assert.Equal(AntiForensicResult.Detected, Af02(result, events).Result);

        // numbers that no chunk can have
        System.Buffers.Binary.BinaryPrimitives.WriteInt64LittleEndian(c.AsSpan(16), long.MaxValue);
        EvtxTestLog.Seal(c);
        var (impossible, _) = ParseLog(EvtxTestLog.Of(c), 1);
        Assert.Contains("#0: numerele din antet sunt imposibile, chunk-ul are 1 înregistrare", Assert.Single(impossible.Gaps).Reason);
        Assert.Equal(1, impossible.MalformedRecords);
    }

    [Fact]
    public void A_log_without_checksums_is_read_and_the_reader_is_told_that_a_change_would_not_be_seen()
    {
        // flag 4 („no checksums”) in the chunk, as in a published Application log that Windows reads
        var c = EvtxTestLog.Records(2);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(c.AsSpan(120), 5);
        c.AsSpan(52, 4).Clear();
        c.AsSpan(124, 4).Clear();
        var (result, events) = ParseLog(EvtxTestLog.Of(c), 2);
        var gap = Assert.Single(result.Gaps);
        Assert.StartsWith("jurnal fără sume de control (CRC) în 1 din 1 chunk-uri", gap.Reason);
        Assert.Equal((EvidenceStatus.Partial, EvidenceStatus.Success, 2), (gap.Status, result.Status, result.Records));
        Assert.Equal(AntiForensicResult.Undetermined, Af02(result, events).Result);
        // the check for a shortened log looked at something else, and says what
        Assert.Equal("Niciun fișier EVTX parsat nu este mai scurt decât spune antetul lui.", AntiForensics.Evaluate(events, result.Gaps, evtxFiles: 1).Single(x => x.Id == "AF03").Reason);
    }

    [Fact]
    public void A_log_in_which_every_chunk_is_damaged_is_corrupt_and_not_only_refused()
    {
        var c = EvtxTestLog.Records(2);
        c[600] ^= 1;
        var (result, events) = ParseLog(EvtxTestLog.Of(c), 0);
        Assert.Equal(EvidenceStatus.Failed, result.Status);
        var gap = Assert.Single(result.Gaps);
        Assert.Equal((EvidenceStatus.Failed, AntiForensicResult.Detected), (gap.Status, Af02(result, events).Result));
        Assert.Contains("RecordID 1–2", gap.Reason);
        Assert.Empty(result.DerivedOutputs);
    }

    [Fact]
    public void A_record_with_broken_xml_is_one_unreadable_record_not_the_end_of_the_log()
    {
        // broken for both readers: the engine hands the log over, and Windows keeps the record without its data and goes on
        var broken = Numbered(2) with { Xml = Numbered(2).Xml.Replace("</Event>", "") };
        object[] log = [Numbered(1), broken, Numbered(3), Numbered(4)];
        var (byWindows, windows) = WithWindowsOnly(log);
        var (result, events) = WithMotor(log.Select((r, i) => Frame((Values)r, i)), null, log);
        Same(windows, events);
        Assert.Equal(["1", "2", "3", "4"], Locators(events));
        Assert.Equal((4, "unavailable", "4 2023-01-01T10:00:00Z"), (result.Records, events[1].Fields["_xml"], events[3].Fields["N"]));
        var lost = Assert.Single(result.Gaps, g => !g.IsNote);
        Assert.Equal(EvidenceStatus.Partial, lost.Status);
        Assert.Contains("înregistrări păstrate fără datele evenimentului (XML necitibil): 1 (record 2)", lost.Reason);
        Assert.Equal(lost, Assert.Single(byWindows.Gaps));

        // a record that Windows does not even give: counted, and the ones after it are read
        var (refused, after) = WithMotor([Frame(Numbered(1)), Frame(broken, 1), Frame(Numbered(3), 2)], null, Numbered(1), WindowsError.New(), Numbered(3));
        Assert.Equal(["1", "3"], Locators(after));
        Assert.Equal((EvidenceStatus.Partial, 1), (refused.Status, refused.MalformedRecords));
    }

    [Fact]
    public void The_result_says_which_reader_read_the_log()
    {
        object[] log = [Numbered(1), Numbered(2)];
        Assert.Equal("cititorul Windows", WithWindowsOnly(log).Result.Reader);
        Assert.Equal("motorul rapid LogAnalyzer.Motor", WithMotor(log.Select((r, i) => Frame((Values)r, i)), null, log).Result.Reader);
        Assert.Equal("motorul rapid LogAnalyzer.Motor, apoi cititorul Windows", WithMotor([Frame((Values)log[0])], new MotorException("s-a oprit"), log).Result.Reader);
        Assert.Equal("cititorul Windows", WithMotor([], new MotorException("s-a oprit"), log).Result.Reader);   // stopped before the first record
        var refused = new EvtxParser((_, _) => throw new MotorException("o politică a stației nu permite pornirea lui"), _ => new FakeWindows(log), _ => throw new InvalidOperationException());
        Assert.Equal("cititorul Windows", Parse(refused, Log()).Result.Reader);
    }

    [Fact]
    public void The_cut_end_of_a_file_is_said_once_and_does_not_stop_the_engine()
    {
        var problem = new MotorProblem(1, 0, 0, 0, MotorProblemCode.FileEndsEarly, "the file ends inside the chunk");
        var parser = new EvtxParser((_, _) => new FakeMotor([Frame(Numbered(1)), problem, Frame(Numbered(2), 1)]), _ => throw WindowsError.New(), _ => throw new InvalidOperationException());
        var (result, events) = Parse(parser, Log(2, cut: 1000));
        Assert.Equal(["1", "2"], Locators(events));
        Assert.StartsWith(LogAnalyzer.Dfir.Analysis.AntiForensics.TruncatedMarker, Assert.Single(result.Gaps).Reason);
        Assert.Equal(EvidenceStatus.Partial, result.Status);

        // the same from a file that was whole when it was checked: it changed while it was read
        var (changed, _) = WithMotor([Frame(Numbered(1)), problem], null, Numbered(1), Numbered(2));
        Assert.Contains("fișierul se termină prea devreme", Assert.Single(changed.Gaps).Reason);
        Assert.Equal(2, changed.Records);
    }

    [Fact]
    public void When_windows_cannot_finish_the_log_the_note_does_not_say_that_it_did()
    {
        var parser = new EvtxParser((_, _) => new FakeMotor([Frame(Numbered(1))], new MotorException("s-a oprit")), _ => throw WindowsError.New(), _ => throw new InvalidOperationException());
        var (result, events) = Parse(parser, Log(2));
        Assert.Single(events);
        Assert.Contains("Windows refuză fișierul", result.Error);
        var note = Assert.Single(result.Gaps);
        Assert.Equal(EvidenceStatus.Partial, note.Status);
        Assert.Contains("nu a terminat restul jurnalului", note.Reason);
    }

    [Fact]
    public void An_engine_that_cannot_start_is_said_once_for_all_the_logs_of_a_timeline()
    {
        var parser = new EvtxParser((_, _) => throw new MotorException("o politică a stației nu permite pornirea lui (eroare Windows 1260)"), _ => new FakeWindows([Numbered(1)]), _ => throw new InvalidOperationException());
        var first = new ListSink();
        var (one, _) = Parse(parser, Log(), first);
        var (two, _) = Parse(parser, Log(), first);
        var (other, _) = Parse(parser, Log(), new ListSink());
        var note = Assert.Single(one.Gaps);
        Assert.Equal((EvidenceStatus.Success, "Citirea jurnalelor de evenimente"), (note.Status, note.Artifact));
        Assert.Contains("eroare Windows 1260", note.Reason);
        Assert.Contains("cititorul Windows", note.Reason);
        Assert.Empty(two.Gaps);
        Assert.Equal(note, Assert.Single(other.Gaps));                                            // another analysis says it again
        Assert.All(new[] { one, two, other }, r => Assert.Equal((EvidenceStatus.Success, 1), (r.Status, r.Records)));
    }

    [Fact]
    public void A_stop_asked_by_the_person_stops_both_readers()
    {
        using var stop = new CancellationTokenSource();
        FakeMotor? motor = null;
        IEnumerable<MotorFrame> Frames()
        {
            yield return Frame(Numbered(1));
            stop.Cancel();
            yield return Frame(Numbered(2), 1);
        }
        var parser = new EvtxParser((_, _) => motor = new FakeMotor(Frames()), _ => throw new InvalidOperationException("Windows nu trebuia pornit"), _ => throw new InvalidOperationException());
        var (result, _) = Parse(parser, Log(2), ct: stop.Token);
        Assert.Contains("Oprit de utilizator", result.Error);
        Assert.Empty(result.Gaps);
        Assert.True(motor!.Closed);
    }

    // ---- the texts of Windows ----

    [Fact]
    public void The_texts_come_from_one_reading_of_windows_in_step_and_only_when_they_are_needed()
    {
        object[] log = [Numbered(1), Numbered(2, provider: "msiinstaller"), Numbered(3), Numbered(4, provider: "User32"), Numbered(5)];
        int opened = 0;
        FakeWindows? texts = null;
        EvtxParser With(object[] records) => new((_, _) => new FakeMotor(records.Select((r, i) => Frame((Values)r, i))), _ => throw new InvalidOperationException("nu era nevoie"),
            _ => { opened++; return texts = new FakeWindows(records); });
        var (result, events) = Parse(With(log), Log(log.Length));
        Same(WithWindowsOnly(log).Events, events);
        Assert.Equal([false, true, false, true, false], events.Select(e => e.Fields.ContainsKey("_message")));
        Assert.Equal(("textul 2", "textul 4"), (events[1].Fields["_message"], events[3].Fields["_message"]));
        Assert.Empty(result.Gaps);
        Assert.Equal((1, 4), (opened, texts!.Taken));                                             // the last record was not needed
        Assert.True(texts.Closed);

        Parse(With([Numbered(1), Numbered(3)]), Log(2));
        Assert.Equal(1, opened);                                                                 // no such provider, no second reading
    }

    [Fact]
    public void A_text_that_windows_does_not_have_leaves_the_fields_as_before()
    {
        object[] log = [Numbered(1, provider: "User32") with { Text = () => throw WindowsError.New() }, Numbered(2, provider: "User32") with { Text = () => null }];
        var (result, events) = WithMotor(log.Select((r, i) => Frame((Values)r, i)), null, log);
        Same(WithWindowsOnly(log).Events, events);
        Assert.All(events, e => Assert.DoesNotContain("_message", e.Fields.Keys));
        Assert.Empty(result.Gaps);
    }

    [Fact]
    public void A_text_is_never_put_on_another_record()
    {
        // the engine gives a record that Windows does not have: from there Windows alone is believed
        object[] windows = [Numbered(1, provider: "User32"), Numbered(3, provider: "User32"), Numbered(4)];
        var frames = new[] { Numbered(1, provider: "User32"), Numbered(2, provider: "User32"), Numbered(3, provider: "User32") }.Select((v, i) => Frame(v, i));
        var (result, events) = WithMotor(frames, null, windows);
        Same(WithWindowsOnly(windows).Events, events);
        Assert.Contains("cititorul Windows a dat o altă înregistrare (3)", Assert.Single(result.Gaps).Reason);

        // and a second reading that fails has the same end
        var parser = new EvtxParser((_, _) => new FakeMotor(frames), _ => new FakeWindows(windows), _ => throw new UnauthorizedAccessException());
        Same(WithWindowsOnly(windows).Events, Parse(parser, Log(3)).Events);
    }

    // ---- which reader ----

    [Fact]
    public void The_description_of_the_parser_says_which_readers_this_version_has()
    {
        var without = new EvtxParser(null, _ => throw new InvalidOperationException(), _ => throw new InvalidOperationException()).Descriptor;
        Assert.Contains(MotorIdentity.MissingFromBuild, without.SupportedOs);
        Assert.DoesNotContain(without.Limitations, l => l.Contains("motorul rapid", StringComparison.Ordinal));

        var with = new EvtxParser((_, _) => throw new InvalidOperationException(), _ => throw new InvalidOperationException(), _ => throw new InvalidOperationException()).Descriptor;
        Assert.Contains("motorul rapid", with.SupportedOs);
        Assert.Contains(with.Limitations, l => l.Contains("Când motorul rapid nu poate porni sau se oprește", StringComparison.Ordinal));
        Assert.Contains("MotorWindowsTests", with.Validation);
        Assert.Equal(MotorIdentity.Sha256 is null ? without.SupportedOs : with.SupportedOs, new EvtxParser().Descriptor.SupportedOs);
    }
}
