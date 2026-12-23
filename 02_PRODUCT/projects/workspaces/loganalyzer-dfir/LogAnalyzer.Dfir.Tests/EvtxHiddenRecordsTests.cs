using System.Buffers.Binary;
using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.IO;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Motor;
using LogAnalyzer.Dfir.Windows.Parsers;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>
/// Records that stand in the file but are not counted any more by the header of their chunk (review R14C-2). A changed header is said, whatever its checksums; a healthy log that
/// went round and wrote over its oldest chunks is full of old records behind the new ones, and nothing is said about it. Everything here is synthetic.
/// </summary>
public sealed class EvtxHiddenRecordsTests : IDisposable
{
    private const string Text = "înregistrări care se află în fișier, dar antetul nu le mai numără: ";
    private readonly string _dir = Directory.CreateTempSubdirectory("evtxhidden").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    private string Log(params byte[][] chunks)
    {
        var path = Path.Combine(_dir, "Security.evtx");
        File.WriteAllBytes(path, EvtxTestLog.Of(chunks));
        return path;
    }

    private static void Set(byte[] chunk, int at, long value) => BinaryPrimitives.WriteInt64LittleEndian(chunk.AsSpan(at), value);
    private static void Free(byte[] chunk, int records) => BinaryPrimitives.WriteInt32LittleEndian(chunk.AsSpan(48), 512 + records * EvtxTestLog.RecordBytes);

    /// <summary>A chunk whose header is made again, checksums included, so that it counts only the first records.</summary>
    private static byte[] Cut(byte[] chunk, int left)
    {
        long first = BinaryPrimitives.ReadInt64LittleEndian(chunk.AsSpan(8));
        foreach (int at in new[] { 16, 32 }) Set(chunk, at, first + left - 1);
        Free(chunk, left);
        EvtxTestLog.Seal(chunk);
        return chunk;
    }

    /// <summary>A chunk that is prepared, or used up to a place, over the records it had before.</summary>
    private static byte[] Over(byte[] now, byte[] before, int records)
    {
        before.AsSpan(512 + records * EvtxTestLog.RecordBytes).CopyTo(now.AsSpan(512 + records * EvtxTestLog.RecordBytes));
        return now;
    }

    // ---- hidden: a header made again over whole records ----

    [Fact]
    public void A_free_offset_moved_back_over_whole_records_is_said_with_their_numbers()
    {
        var chunks = EvtxRepair.Inspect(Log(EvtxTestLog.Records(10), Cut(EvtxTestLog.Records(10, 11), 4)));
        Assert.Equal((true, true, 6, 15L), (chunks[1].Valid, chunks[1].Hidden, chunks[1].Uncounted, chunks[1].UncountedFrom));
        Assert.StartsWith(Text + "6 (#1: RecordID 15–20); înregistrările acelea nu au fost citite", EvtxRepair.Hidden(chunks));
        Assert.Null(EvtxRepair.Miscounted(chunks));
    }

    [Theory]
    [InlineData(1, 0)]
    [InlineData(0, 0)]
    [InlineData(-1, -1)]
    [InlineData(1, -1)]
    public void A_chunk_that_calls_itself_empty_over_ten_whole_records_is_said(long firstId, long lastId)
    {
        var c = EvtxTestLog.Records(10);
        Set(c, 8, firstId); Set(c, 24, firstId); Set(c, 16, lastId); Set(c, 32, lastId);
        Free(c, 0);
        EvtxTestLog.Seal(c);
        var chunks = EvtxRepair.Inspect(Log(c));
        Assert.StartsWith(Text + "10 (#0: RecordID 1–10)", EvtxRepair.Hidden(chunks));
    }

    [Theory]
    [InlineData(0u)]
    [InlineData(0xFFFFFFFFu)]
    public void A_prepared_chunk_whose_first_record_was_spoiled_still_shows_the_others(uint checksum)
    {
        var c = Over(EvtxTestLog.Prepared(1, checksum), EvtxTestLog.Records(10), 0);
        c.AsSpan(512, 4).Clear();
        Assert.StartsWith(Text + "9 (#0: RecordID 2–10)", EvtxRepair.Hidden(EvtxRepair.Inspect(Log(c))));
    }

    [Theory]
    [InlineData(11)]
    [InlineData(21)]
    [InlineData(500)]                 // a number that is not true cannot make the records behind it „old”: they go on from the chunk before
    public void A_middle_chunk_that_is_called_prepared_is_said_whatever_number_it_gives(long next)
    {
        var chunks = EvtxRepair.Inspect(Log(EvtxTestLog.Records(10), Over(EvtxTestLog.Prepared(next), EvtxTestLog.Records(10, 11), 0), EvtxTestLog.Records(10, 21)));
        Assert.StartsWith(Text + "10 (#1: RecordID 11–20)", EvtxRepair.Hidden(chunks));
    }

    [Fact]
    public void Two_chunks_hidden_one_after_the_other_are_both_said()
    {
        var chunks = EvtxRepair.Inspect(Log(EvtxTestLog.Records(10), Over(EvtxTestLog.Prepared(900), EvtxTestLog.Records(10, 11), 0), Over(EvtxTestLog.Prepared(900), EvtxTestLog.Records(10, 21), 0)));
        Assert.StartsWith(Text + "20 (#1: RecordID 11–20; #2: RecordID 21–30)", EvtxRepair.Hidden(chunks));
    }

    // ---- healthy: a log that went round ----

    /// <summary>Six chunks of ten records; the log wrote 61–94 over the first four, so the chunk after the last one is prepared and has the old records behind it.</summary>
    private static byte[][] Round(uint checksum) =>
    [
        EvtxTestLog.Records(10, 61), EvtxTestLog.Records(10, 71), Over(EvtxTestLog.Records(4, 81), EvtxTestLog.Records(10, 21), 4),
        Over(EvtxTestLog.Prepared(85, checksum), EvtxTestLog.Records(10, 31), 0), EvtxTestLog.Records(10, 41), EvtxTestLog.Records(10, 51),
    ];

    [Theory]
    [InlineData(0u)]
    [InlineData(0xFFFFFFFFu)]
    public void The_old_records_of_a_log_that_went_round_are_counted_and_not_called_hidden(uint checksum)
    {
        var chunks = EvtxRepair.Inspect(Log(Round(checksum)));
        Assert.Null(EvtxRepair.Hidden(chunks));
        Assert.Null(EvtxRepair.Miscounted(chunks));
        Assert.DoesNotContain(chunks, c => c.Damaged || c.Hidden);
        Assert.Equal([(0, 0L), (0, 0L), (6, 25L), (10, 31L), (0, 0L), (0, 0L)], chunks.Select(c => (c.Uncounted, c.UncountedFrom)));
        Assert.Equal("chunk gol (pregătit pentru scriere)", chunks[3].Problem);
    }

    [Theory]
    [InlineData(0u)]
    [InlineData(0xFFFFFFFFu)]
    public void The_first_chunk_prepared_again_after_the_last_one_is_healthy_too(uint checksum)
    {
        var chunks = EvtxRepair.Inspect(Log(Over(EvtxTestLog.Prepared(31, checksum), EvtxTestLog.Records(10), 0), EvtxTestLog.Records(10, 11), EvtxTestLog.Records(10, 21)));
        Assert.Null(EvtxRepair.Hidden(chunks));
        Assert.Equal((false, false, 10, 1L), (chunks[0].Valid, chunks[0].Damaged, chunks[0].Uncounted, chunks[0].UncountedFrom));
    }

    // ---- the same words from both ways of reading ----

    private sealed record Read(long Id) : IEvtxRecord
    {
        public string Xml => $"<Event xmlns='http://schemas.microsoft.com/win/2004/08/events/event'><System><Provider Name='Test'/><EventID>7</EventID><TimeCreated SystemTime='2023-01-01T10:00:00.0000000Z'/>"
            + $"<EventRecordID>{Id}</EventRecordID><Channel>Security</Channel><Computer>LAB-PC</Computer></System></Event>";
        public static long FileTime => new DateTime(2023, 1, 1, 10, 0, 0, DateTimeKind.Utc).ToFileTimeUtc();
        int IEvtxRecord.Id => 7;
        public string? ProviderName => "Test";
        public string? LogName => "Security";
        public string? MachineName => "LAB-PC";
        public string? UserId => null;
        public int? ProcessId => null;
        public long? RecordId => Id;
        public DateTime? TimeCreated => DateTime.FromFileTime(FileTime);
        public EvtxParser.XmlOutcome ReadFields(Dictionary<string, string> fields) => EvtxParser.ReadFields(() => Xml, fields);
        public string? FormatDescription() => null;
        public void Dispose() { }
    }

    private sealed class ByWindows(IEnumerable<Read> records) : IEvtxReader
    {
        private readonly Queue<Read> _left = new(records);
        public IEvtxRecord? Read() => _left.TryDequeue(out var next) ? next : null;
        public void Dispose() { }
    }

    private sealed class ByEngine(IEnumerable<MotorFrame> frames) : IMotorReading
    {
        private readonly Queue<MotorFrame> _left = new(frames);
        public MotorFrame? Read() => _left.TryDequeue(out var next) ? next : null;
        public void Dispose() { }
    }

    /// <summary>The records of the log, given by the engine or, when it does not start, by Windows alone.</summary>
    private (ParseResult Result, AntiForensicCheck Af02) Parse(bool engine, string path, params (int Chunk, int First, int Count)[] records)
    {
        var frames = records.SelectMany(c => Enumerable.Range(0, c.Count).Select(i =>
            (MotorFrame)new MotorRecord((ulong)(c.First + i), (ulong)Read.FileTime, (uint)c.Chunk, 512 + (uint)i * EvtxTestLog.RecordBytes, new Read(c.First + i).Xml))).ToList();
        var all = records.SelectMany(c => Enumerable.Range(c.First, c.Count).Select(i => new Read(i))).ToList();
        var parser = new EvtxParser((_, _) => engine ? new ByEngine(frames) : throw new MotorException("nu pornește"), _ => new ByWindows(all), _ => new ByWindows(all));
        var sink = new ListSink();
        var result = parser.Parse(new EvidenceItem { EvidenceId = "EV-1", CaseId = "C", Source = "Copie", SourceType = "EventLog:Copie", StoredPath = path }, path, sink, default);
        return (result, AntiForensics.Evaluate(sink.Events, result.Gaps, evtxFiles: 1).Single(c => c.Id == "AF02"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_engine_and_windows_alone_say_the_same_about_hidden_records_and_nothing_about_a_healthy_log(bool engine)
    {
        var (cut, af02) = Parse(engine, Log(EvtxTestLog.Records(10), Cut(EvtxTestLog.Records(10, 11), 4)), (0, 1, 10), (1, 11, 4));
        Assert.Single(cut.Gaps, g => g.Reason.StartsWith(Text + "6 (#1: RecordID 15–20)", StringComparison.Ordinal));
        Assert.Equal((EvidenceStatus.Partial, 14, AntiForensicResult.Undetermined), (cut.Status, cut.Records, af02.Result));

        var (healthy, whole) = Parse(engine, Log(Round(0)), (0, 61, 10), (1, 71, 10), (2, 81, 4), (4, 41, 10), (5, 51, 10));
        Assert.DoesNotContain(healthy.Gaps, g => g.Reason.Contains("înregistrări care se află în fișier", StringComparison.Ordinal) || g.Reason.Contains("chunk", StringComparison.Ordinal));
        Assert.Equal((EvidenceStatus.Success, 44, AntiForensicResult.NotDetected), (healthy.Status, healthy.Records, whole.Result));
    }
}
