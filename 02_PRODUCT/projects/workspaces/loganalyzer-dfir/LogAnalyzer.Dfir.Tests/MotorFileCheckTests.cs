using System.Buffers.Binary;
using LogAnalyzer.Dfir.IO;
using LogAnalyzer.Dfir.Motor;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>
/// The number and the time of every record that the engine gives are compared with the log itself, at the place the engine gives (review R14C-4): an engine that was taken over by
/// the log it reads cannot put another event there. The first difference refuses what it sends, and the Windows reader takes the log over. The log is synthetic.
/// </summary>
public sealed class MotorFileCheckTests : IDisposable
{
    private const long At = 133170048001234567;                      // 2023-01-01T00:00:00.1234567Z
    private const string Start = "<Event xmlns='http://schemas.microsoft.com/win/2004/08/events/event'><System>", Right = "<TimeCreated SystemTime='2023-01-01T00:00:00.1234567Z'/><EventRecordID>1</EventRecordID>";
    private readonly string _dir = Directory.CreateTempSubdirectory("motorfile").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    private static EvtxTestLog.Entry Entry(long time, string text = "a") => new(7, time, 4000, text, null);

    private static string Xml(string timeAndNumber, string after = "") =>
        Start + "<Provider Name='LogAnalyzer-Autotest'/><EventID>7</EventID>" + timeAndNumber + "<Channel>LogAnalyzer/Autotest</Channel>" + after + "</System><EventData><Data Name='Text'>a</Data></EventData></Event>";

    private static string Event(long time, ulong number) =>
        Xml($"<TimeCreated SystemTime='{DateTime.FromFileTimeUtc(time):yyyy-MM-ddTHH:mm:ss.fffffff}Z'/><EventRecordID>{number}</EventRecordID>");

    private string Save(byte[] log)
    {
        var path = Path.Combine(_dir, "Security.evtx");
        File.WriteAllBytes(path, log);
        return path;
    }

    /// <summary>What the application makes of an answer of the engine: null = the whole log was taken, otherwise why not.</summary>
    private static string? Read(string log, MotorTestStream answer, int given)
    {
        using var file = File.OpenHandle(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var s = new MotorStream(new MemoryStream(answer.Bytes), RandomAccess.GetLength(file), file);
        int got = 0;
        try { while (s.Read() is not null) got++; }
        catch (MotorProtocolException ex)
        {
            Assert.Equal(given, got);
            Assert.Null(s.End);
            Assert.Contains("deja refuzat", Assert.Throws<MotorProtocolException>(() => s.Read()).Message);          // nothing after it is taken either
            return ex.Message;
        }
        Assert.Equal(given, got);
        return null;
    }

    [Fact]
    public void An_answer_that_agrees_with_the_file_is_taken_whole_also_when_an_export_numbered_the_records_again()
    {
        var log = EvtxTestLog.Write([Entry(At), Entry(At + 1)], [Entry(At + 2), Entry(At + 3)]);
        var path = Save(log);
        var places = EvtxRepair.Inspect(path).Select(c => c.Records).ToList();
        var answer = new MotorTestStream();
        for (uint i = 0; i < 4; i++) answer.Record(i + 1, Event(At + i, i + 1), i / 2, places[(int)i / 2][(int)i % 2], (ulong)(At + i));
        answer.End(log.Length);
        Assert.Null(Read(path, answer, 4));

        // an export gives the headers new numbers and leaves those of the events; a header can also have a later time than its event
        foreach (int at in places.SelectMany((p, c) => p.Select(place => 4096 + c * 65536 + place)))
        {
            BinaryPrimitives.WriteInt64LittleEndian(log.AsSpan(at + 8), 900 + at);
            BinaryPrimitives.WriteInt64LittleEndian(log.AsSpan(at + 16), At + 500);
        }
        answer = new MotorTestStream();
        for (uint i = 0; i < 4; i++) answer.Record(i + 1, Event(At + i, i + 1), i / 2, places[(int)i / 2][(int)i % 2], (ulong)At + 500);
        Assert.Null(Read(Save(log), answer.End(log.Length), 4));
    }

    [Fact]
    public void The_number_and_the_time_of_a_forwarded_event_stand_in_the_record_as_text()
    {
        const string number = "1447406953", time = "2019-11-09T10:34:14.670500400Z";                                 // nine digits, as such an event has them
        var log = EvtxTestLog.Write([Entry(At, $"{time} {number}")]);
        var xml = Xml($"<TimeCreated SystemTime='{time}'/><EventRecordID>{number}</EventRecordID>");
        Assert.Null(Read(Save(log), new MotorTestStream().Record(1447406953, xml, 0, 512, (ulong)At).End(log.Length), 1));
        Assert.Contains("alt număr sau altă oră", Read(Save(log), new MotorTestStream().Record(1447406954, xml.Replace(number, "1447406954"), 0, 512, (ulong)At).End(log.Length), 0));
        Assert.Contains("alt număr sau altă oră", Read(Save(log), new MotorTestStream().Record(1447406953, xml.Replace("10:34", "10:35"), 0, 512, (ulong)At).End(log.Length), 0));
    }

    public static TheoryData<string, ulong, long, string> Changed => new()
    {
        { "alt număr sau altă oră", 4321, At, Event(At, 4321) },                                                    // the number of another record
        { "alt număr sau altă oră", 1, At, Event(At, 4321) },                                                       // the right number beside a text with another one
        { "alt număr sau altă oră", 1, At, Event(At + 10_000_000, 1) },                                             // one second later
        { "alt număr sau altă oră", 1, At + 1, Event(At, 1) },                                                      // the time of the header
        { "alt număr sau altă oră", 1, At, Xml(Right.Replace(">1<", "> 1<")) },
        { "alt număr sau altă oră", 1, At, Xml(Right.Replace("2023-01-01T", "&#50;023-01-01T")) },
        // the right values stated where the application does not read them, and others where it does
        { "nu stau la locul lor", 1, At, Xml("<!--" + Right + "-->" + Right.Replace(">1<", ">9<")) },
        { "nu stau la locul lor", 1, At, Xml(Right, Right.Replace(">1<", ">9<")) },
        { "nu stau la locul lor", 1, At, Xml("<X>" + Right + "</X><EventRecordID a='1'>9</EventRecordID>") },
        { "nu stau la locul lor", 1, At, Xml("<System xmlns=''>" + Right + "</System>") },
        { "nu stau la locul lor", 1, At, Xml(Right).Replace("<System>", "<System xmlns='x'>") },
        { "nu stau la locul lor", 1, At, "<!-- -->" + Xml(Right) },
        { "nu stau la locul lor", 1, At, Xml("") },
        { "nu stau la locul lor", 1, At, "<Event/>" },
    };

    [Theory, MemberData(nameof(Changed))]
    public void Another_number_or_another_time_than_the_file_has_there_ends_the_use_of_the_engine(string why, ulong number, long written, string xml)
    {
        var log = EvtxTestLog.Write([Entry(At), Entry(At + 7)]);
        var path = Save(log);
        Assert.Null(Read(path, new MotorTestStream().Record(1, Xml(Right), 0, 512, (ulong)At).End(log.Length), 1));
        var said = Read(path, new MotorTestStream().Record(number, xml, 0, 512, (ulong)written).End(log.Length), 0);
        Assert.StartsWith("a dat pentru înregistrarea de la poziția 512 din chunk-ul 0 ", said);
        Assert.Contains(why, said);
    }

    [Fact]
    public void A_place_without_a_record_and_a_file_that_became_shorter_are_said()
    {
        var log = EvtxTestLog.Write([Entry(At)], [Entry(At + 1)]);
        var path = Save(log);
        Assert.Equal("a dat o înregistrare de la poziția 520 din chunk-ul 0, unde fișierul nu are una", Read(path, new MotorTestStream().Record(1, Xml(Right), 0, 520, (ulong)At).End(log.Length), 0));

        using var file = File.OpenHandle(Save(log[..(4096 + 65536)]), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var s = new MotorStream(new MemoryStream(new MotorTestStream().Record(1, Xml(Right), 0, 512, (ulong)At).Record(2, Event(At + 1, 2), 1, 512, (ulong)At + 1).End(log.Length).Bytes), log.Length, file);
        Assert.NotNull(s.Read());
        Assert.Equal("a dat o înregistrare de la poziția 512 din chunk-ul 1, unde fișierul nu are una", Assert.Throws<MotorProtocolException>(() => s.Read()).Message);
    }
}
