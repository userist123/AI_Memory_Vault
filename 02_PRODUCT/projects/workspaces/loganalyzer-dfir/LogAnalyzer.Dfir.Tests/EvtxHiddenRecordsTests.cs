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
/// went round and wrote over its oldest chunks is full of old records behind the new ones: they are counted in a note, and nothing is missing because of them. Everything here is synthetic.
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

    /// <summary>Review R16A-H2: the number that the emptied header names was enough to call its fifty records „old”, and nothing was said.</summary>
    [Theory]
    [InlineData(1_000_000, 0u)]
    [InlineData(1_000_000, 0xFFFFFFFFu)]
    [InlineData(51, 0u)]
    [InlineData(1, 0u)]
    [InlineData(long.MaxValue, 0u)]
    public void An_emptied_log_is_said_whatever_number_its_header_gives(long next, uint checksum)
    {
        var chunks = EvtxRepair.Inspect(Log(Over(EvtxTestLog.Prepared(next, checksum), EvtxTestLog.Records(50), 0)));
        Assert.StartsWith(Text + "50 (#0: RecordID 1–50); înregistrările acelea nu au fost citite", EvtxRepair.Hidden(chunks));
        Assert.Null(EvtxRepair.Older(chunks));
        Assert.Equal((true, false, 0, 50), (chunks[0].Hidden, chunks[0].Damaged, chunks[0].Records.Count, chunks[0].Uncounted));
    }

    [Theory]
    [InlineData(31)]                  // the number that a true header would have
    [InlineData(1_000_000)]
    public void A_log_with_every_chunk_emptied_shows_all_its_records(long next)
    {
        var chunks = EvtxRepair.Inspect(Log(Over(EvtxTestLog.Prepared(next), EvtxTestLog.Records(10), 0), Over(EvtxTestLog.Prepared(next), EvtxTestLog.Records(10, 11), 0), Over(EvtxTestLog.Prepared(next), EvtxTestLog.Records(10, 21), 0)));
        Assert.StartsWith(Text + "30 (#0: RecordID 1–10; #1: RecordID 11–20; #2: RecordID 21–30)", EvtxRepair.Hidden(chunks));
    }

    [Fact]
    public void Only_the_chunk_right_after_the_newest_record_can_be_prepared_with_old_ones()
    {
        // the two oldest chunks emptied, both with the number that fits the file
        var chunks = EvtxRepair.Inspect(Log(Over(EvtxTestLog.Prepared(31), EvtxTestLog.Records(10), 0), Over(EvtxTestLog.Prepared(31), EvtxTestLog.Records(10, 11), 0), EvtxTestLog.Records(10, 21)));
        Assert.StartsWith(Text + "10 (#1: RecordID 11–20)", EvtxRepair.Hidden(chunks));
        Assert.Contains("nu au fost citite: 10 (RecordID între 1 și 10)", EvtxRepair.Older(chunks));

        // in a log that went round, the chunk behind the one that is really prepared; and the newest one
        var round = Round(0);
        round[4] = Over(EvtxTestLog.Prepared(85), EvtxTestLog.Records(10, 41), 0);
        Assert.StartsWith(Text + "10 (#4: RecordID 41–50)", EvtxRepair.Hidden(EvtxRepair.Inspect(Log(round))));
        round = Round(0);
        round[2] = Over(EvtxTestLog.Prepared(81), round[2], 0);
        round[3] = Over(EvtxTestLog.Prepared(81), EvtxTestLog.Records(10, 31), 0);
        Assert.Contains("#2: 10 cu RecordID între 25 și 84", EvtxRepair.Hidden(EvtxRepair.Inspect(Log(round))));
    }

    [Theory]
    [InlineData(100, 1)]              // the old number is not the one after the newest record
    [InlineData(31, 25)]              // the records behind it are not older than those that are counted
    public void The_first_chunk_prepared_with_numbers_that_do_not_fit_the_file_is_said(long next, long first)
    {
        var chunks = EvtxRepair.Inspect(Log(Over(EvtxTestLog.Prepared(next), EvtxTestLog.Records(10, first), 0), EvtxTestLog.Records(10, 11), EvtxTestLog.Records(10, 21)));
        Assert.StartsWith(Text + $"10 (#0: RecordID {first}–{first + 9})", EvtxRepair.Hidden(chunks));
    }

    /// <summary>A header that counts one record, and the second one spoiled or given an old number: the others still stand in the chunk.</summary>
    [Theory]
    [InlineData(0, 0, "48 (#0: RecordID 3–50)")]
    [InlineData(8, 0, "48 (#0: RecordID 3–50)")]
    [InlineData(8, 900, "49 (#0: 49 cu RecordID între 3 și 900)")]
    public void One_spoiled_record_does_not_cover_those_behind_it(int at, long value, string said)
    {
        var c = Cut(EvtxTestLog.Records(50), 1);
        Set(c, 512 + EvtxTestLog.RecordBytes + at, value);
        Assert.StartsWith(Text + said, EvtxRepair.Hidden(EvtxRepair.Inspect(Log(c))));
    }

    // ---- healthy: a log that went round ----

    /// <summary>The logs that a station has: full, being written, right after it was cleared, prepared to go on, and a chunk written through the buffer of the one before it.</summary>
    [Fact]
    public void Ordinary_logs_have_nothing_hidden_and_nothing_left()
    {
        byte[][][] logs =
        [
            [EvtxTestLog.Records(1000), EvtxTestLog.Records(1000, 1001)],
            [EvtxTestLog.Records(10), EvtxTestLog.Records(4, 11)],
            [EvtxTestLog.Records(0)],
            [EvtxTestLog.Prepared(1, 0)],
            [EvtxTestLog.Records(1, 5001)],
            [EvtxTestLog.Records(10), EvtxTestLog.Prepared(11, 0), new byte[65536]],
            [EvtxTestLog.Records(10), Over(EvtxTestLog.Records(4, 11), EvtxTestLog.Records(10), 4)],
        ];
        Assert.All(logs, chunks =>
        {
            var seen = EvtxRepair.Inspect(Log(chunks));
            Assert.Null(EvtxRepair.Hidden(seen));
            Assert.Null(EvtxRepair.Older(seen));
            Assert.Null(EvtxRepair.Miscounted(seen));
            Assert.DoesNotContain(seen, c => c.Damaged);
        });
    }

    /// <summary>Beside a damaged chunk the number cannot be compared: what was not damaged is not accused, and the old records are counted all the same.</summary>
    [Fact]
    public void A_damaged_newest_chunk_does_not_turn_the_old_records_into_hidden_ones()
    {
        var round = Round(0);
        round[2][600] ^= 1;
        var chunks = EvtxRepair.Inspect(Log(round));
        Assert.True(chunks[2].Damaged);
        Assert.Null(EvtxRepair.Hidden(chunks));
        Assert.Contains("nu au fost citite: 10 (RecordID între 31 și 40)", EvtxRepair.Older(chunks));
    }

    /// <summary>Windows counts its records from 1. The Security log of a Windows Server 2025 had two leftovers numbered -4837990748651454193, and the report printed that number.</summary>
    [Fact]
    public void What_is_left_without_a_possible_number_is_counted_and_no_number_is_given()
    {
        var c = Cut(EvtxTestLog.Records(10), 8);
        foreach (int record in new[] { 8, 9 }) Set(c, 512 + record * EvtxTestLog.RecordBytes + 8, -4837990748651454193);
        var chunks = EvtxRepair.Inspect(Log(c));
        Assert.Null(EvtxRepair.Hidden(chunks));
        Assert.Contains("nu au fost citite: 2 (fără un RecordID posibil); când un jurnal este plin", EvtxRepair.Older(chunks));

        // beside records that have one, the numbers are those of the others
        Set(c, 512 + 9 * EvtxTestLog.RecordBytes + 8, 3);
        Assert.Contains("nu au fost citite: 2 (RecordID între 3 și 3)", EvtxRepair.Older(EvtxRepair.Inspect(Log(c))));

        // under a header that counts nothing they are hidden ones, and still without a number
        Set(c, 512 + 9 * EvtxTestLog.RecordBytes + 8, 0);
        c.AsSpan(512, 8 * EvtxTestLog.RecordBytes).Clear();
        Set(c, 8, 1); Set(c, 24, 1); Set(c, 16, 0); Set(c, 32, 0);
        Free(c, 0);
        EvtxTestLog.Seal(c);
        Assert.StartsWith(Text + "2 (#0: 2, fără un RecordID posibil)", EvtxRepair.Hidden(EvtxRepair.Inspect(Log(c))));
    }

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
        Assert.Equal("înregistrări vechi, rămase în fișier, pe care jurnalul nu le mai numără și care nu au fost citite: 16 (RecordID între 25 și 40); când un jurnal este plin, "
            + "Windows scrie din nou de la începutul lui, peste cele mai vechi înregistrări", EvtxRepair.Older(chunks));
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
        var note = Assert.Single(healthy.Gaps, g => g.IsNote && g.Artifact == "Citirea jurnalului Security" && g.Reason.StartsWith("înregistrări vechi, rămase în fișier", StringComparison.Ordinal));
        Assert.Contains("nu au fost citite: 16 (RecordID între 25 și 40)", note.Reason);

        // the emptied log of review R16A-H2: no event, and the reading is not „whole”
        var (emptied, unsure) = Parse(engine, Log(Over(EvtxTestLog.Prepared(1_000_000, 0), EvtxTestLog.Records(50), 0)));
        Assert.StartsWith(Text + "50 (#0: RecordID 1–50)", Assert.Single(emptied.Gaps, g => !g.IsNote).Reason);
        Assert.Equal((EvidenceStatus.Partial, 0, AntiForensicResult.Undetermined), (emptied.Status, emptied.Records, unsure.Result));

        // a chunk that is damaged elsewhere: the repaired copy leaves the prepared one out, the count is said all the same
        var round = Round(0);
        round[5][600] ^= 1;
        var (repaired, _) = Parse(engine, Log(round), (0, 61, 10), (1, 71, 10), (2, 81, 4), (3, 41, 10));
        Assert.Single(repaired.Gaps, g => g.IsNote && g.Reason.Contains("nu au fost citite: 16 (RecordID între 25 și 40)", StringComparison.Ordinal));
    }

    /// <summary>The pages of a session read the same file with the other reader: it says the same two things, and the old records are no problem of the reading.</summary>
    [Fact]
    public void The_reader_of_the_session_says_the_same()
    {
        var reader = new LogAnalyzer.Infrastructure.EvtxParser();
        // the records have only headers, so what Windows makes of them does not matter (and the tests on Linux have no Windows)
        Record.Exception(() => reader.ParseEvtxFile(Log(Over(EvtxTestLog.Prepared(1_000_000, 0), EvtxTestLog.Records(50), 0))).ToList());
        Assert.StartsWith(Text + "50 (#0: RecordID 1–50)", reader.LastRepairNote);
        Assert.Equal(("", 0L), (reader.LastOlderNote, reader.LastAnnouncedRecords));

        Record.Exception(() => reader.ParseEvtxFile(Log(Round(0))).ToList());
        Assert.Equal("", reader.LastRepairNote);
        Assert.StartsWith("înregistrări vechi, rămase în fișier, pe care jurnalul nu le mai numără și care nu au fost citite: 16 (RecordID între 25 și 40)", reader.LastOlderNote);
        Assert.Equal(44, reader.LastAnnouncedRecords);
    }
}
