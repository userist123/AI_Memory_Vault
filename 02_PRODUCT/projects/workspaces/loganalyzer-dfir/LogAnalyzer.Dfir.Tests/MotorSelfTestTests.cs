using LogAnalyzer.Dfir.Motor;
using LogAnalyzer.Dfir.Windows.Investigation;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>The step of the self-test that runs the engine. That it runs in its sandbox is proven on Windows, by MotorWindowsTests and by the self-test of the installed package.</summary>
public sealed class MotorSelfTestTests
{
    private sealed class Frames(params MotorFrame[] frames) : IMotorReading
    {
        private int _next;
        public MotorFrame? Read() => _next < frames.Length ? frames[_next++] : null;
        public void Dispose() { }
    }

    /// <summary>The built-in log is the one the writer of the tests makes: nothing in it comes from a real station.</summary>
    [Fact]
    public void The_built_in_log_is_synthetic_and_can_be_made_again()
    {
        var entries = MotorSelfTest.Expected.Select((e, i) => new EvtxTestLog.Entry((ushort)e.EventId, e.FileTime, (uint)e.ProcessId, e.Text, i == 1 ? e.Empty : null)).ToList();
        Assert.Equal(EvtxTestLog.Write(entries), MotorSelfTest.LogBytes());
    }

    [Fact]
    public void The_built_in_log_passes_the_checks_that_every_log_passes()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(path, MotorSelfTest.LogBytes());
            var chunk = Assert.Single(LogAnalyzer.Dfir.IO.EvtxRepair.Inspect(path));
            Assert.Equal((true, 1L, (long)MotorSelfTest.Expected.Length), (chunk.Valid, chunk.FirstRecordId, chunk.LastRecordId));
            Assert.Null(LogAnalyzer.Dfir.Windows.Parsers.EvtxParser.Truncation(path));
        }
        finally { File.Delete(path); }
    }

    /// <summary>The long log of MotorWindowsTests is made of several chunks: their numbers go on from one to the next.</summary>
    [Fact]
    public void A_synthetic_log_of_several_chunks_passes_them_too()
    {
        var path = Path.GetTempFileName();
        try
        {
            List<EvtxTestLog.Entry> chunk = [new(1, 133170048000000000, 4000, "a", null), new(2, 133170048000000001, 4000, "b", null)];
            File.WriteAllBytes(path, EvtxTestLog.Write(chunk, chunk, chunk));
            Assert.Equal([(true, 1L, 2L), (true, 3L, 4L), (true, 5L, 6L)], LogAnalyzer.Dfir.IO.EvtxRepair.Inspect(path).Select(c => (c.Valid, c.FirstRecordId, c.LastRecordId)));
            Assert.Null(LogAnalyzer.Dfir.Windows.Parsers.EvtxParser.Truncation(path));
        }
        finally { File.Delete(path); }
    }

    private static MotorRecord Record(int i, string? xml = null)
    {
        var e = MotorSelfTest.Expected[i];
        return new((ulong)i + 1, (ulong)e.FileTime, 0, 512 + 100 * (uint)i, xml ??
            $"<Event xmlns='http://schemas.microsoft.com/win/2004/08/events/event'><System><Provider Name='LogAnalyzer-Autotest'/><EventID>{e.EventId}</EventID>"
            + $"<TimeCreated SystemTime='{DateTime.FromFileTimeUtc(e.FileTime):yyyy-MM-ddTHH:mm:ss.fffffff}Z'/><EventRecordID>{i + 1}</EventRecordID><Execution ProcessID='{e.ProcessId}' ThreadID='8'/>"
            + $"<Channel>LogAnalyzer/Autotest</Channel><Computer>STATIE-SINTETICA</Computer><Security/></System><EventData><Data Name='Text'>{System.Security.SecurityElement.Escape(e.Text)}</Data><Data Name='Gol'>{e.Empty}</Data></EventData></Event>");
    }

    [Fact]
    public void Only_an_engine_that_gives_every_value_passes()
    {
        Assert.StartsWith("3 ", MotorSelfTest.Check(new Frames(Record(0), Record(1), Record(2))));
        Assert.Throws<InvalidDataException>(() => MotorSelfTest.Check(new Frames(Record(0), Record(1))));
        Assert.Throws<InvalidDataException>(() => MotorSelfTest.Check(new Frames(Record(0), Record(1), Record(2), Record(2))));
        Assert.Throws<InvalidDataException>(() => MotorSelfTest.Check(new Frames(Record(1), Record(0), Record(2))));
        Assert.Throws<InvalidDataException>(() => MotorSelfTest.Check(new Frames(Record(0), new MotorProblem(0, 600, 2, 2, MotorProblemCode.BinaryXml, "x"), Record(2))));
        foreach (var (good, bad) in new[] { ("ăâîșț", "aaist"), ("€", "?"), (".1234567Z", ".1234560Z"), ("4001", "4002"), ("STATIE", "Statie"), ("<EventRecordID>1<", "<EventRecordID>2<") })
        {
            Assert.Contains(good, Record(0).Xml);
            Assert.Throws<InvalidDataException>(() => MotorSelfTest.Check(new Frames(Record(0, Record(0).Xml.Replace(good, bad)), Record(1), Record(2))));
        }
    }

    [Fact]
    public void A_version_without_the_engine_says_so_and_the_report_does_not_call_it_checked()
    {
        if (MotorIdentity.Sha256 is not null) return;                      // a build made with LaMotorPath: MotorWindowsTests runs the step there
        var (read, detail) = MotorSelfTest.Run();
        Assert.Equal((false, "motorul rapid lipsește din această versiune"), (read, detail));
        var text = SelfTest.Format([new("pdf", true, "1 bytes"), new("motor", true, detail) { Note = true }]);
        Assert.Contains($"NOTE motor {detail} (0 ms)", text);
        Assert.DoesNotContain("OK   motor", text);
        Assert.EndsWith("SELF-TEST PASSED" + Environment.NewLine, text);
        Assert.Contains("OK   motor 3 events", SelfTest.Format([new("motor", true, MotorSelfTest.Check(new Frames(Record(0), Record(1), Record(2))))]));
    }
}
