using System.IO;
using LogAnalyzer.Dfir.IO;
using LogAnalyzer.Infrastructure;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>
/// A log read by several readers at once gives the records of one reader, in its order: whatever the number of records, however slow a reader is, and also when a record cannot be read, a
/// position is not found or a reader fails half-way. The log here is a list; the reader of Windows is the only part that cannot run in a test of this project.
/// </summary>
public sealed class PartedLogTests
{
    private const int Part = 10;

    private static string Mark(string record) => "<Event>" + record + "</Event>";
    private static List<string> Log(int records) => Enumerable.Range(1, records).Select(i => "R" + i).ToList();

    private static PartedLog<string> Parted(FakeLog log, int readers) => new(log.Open, Mark, "jurnal.evtx", readers, Part);

    public static TheoryData<int, int> Sizes()
    {
        var sizes = new TheoryData<int, int>();
        foreach (var readers in new[] { 1, 2, 4 })
            foreach (var records in new[] { 0, 1, Part - 1, Part, Part + 1, 2 * Part, 5 * Part + 3, 97 })
                sizes.Add(records, readers);
        return sizes;
    }

    [Theory]
    [MemberData(nameof(Sizes))]
    public void Every_record_is_there_once_and_in_order(int records, int readers)
    {
        var log = new FakeLog(Log(records));
        var parted = Parted(log, readers);
        Assert.Equal(Log(records), parted.Records());
        Assert.Equal(0, parted.Unreadable);
        Assert.InRange(log.Opened, 1, readers);          // no second pass over a whole log
        Assert.Equal(log.Opened, log.Closed);
    }

    [Fact]
    public void A_log_of_exactly_one_thousand_records_ends_where_it_ends()
    {
        var log = new FakeLog(Log(1000));
        Assert.Equal(Log(1000), new PartedLog<string>(log.Open, Mark, "x", 4).Records());
        Assert.InRange(log.Opened, 1, 4);
    }

    [Fact]
    public void A_slow_reader_holds_nothing_back_and_changes_no_order()
    {
        // the reader of the first part stands still until another one has come to the fourth
        using var later = new ManualResetEventSlim();
        var log = new FakeLog(Log(200))
        {
            Before = position => { if (position >= 3 * Part) later.Set(); else if (position == 5) Assert.True(later.Wait(TimeSpan.FromSeconds(20)), "the others waited for the slow one"); },
        };
        Assert.Equal(Log(200), Parted(log, 4).Records());
        Assert.InRange(log.Opened, 2, 4);
    }

    [Fact]
    public void What_is_read_ahead_is_bounded_while_nobody_takes_it()
    {
        var log = new FakeLog(Log(5000));
        using var records = Parted(log, 4).Records().GetEnumerator();
        Assert.True(records.MoveNext());
        Thread.Sleep(300);                               // the writing to the database takes its time
        Assert.InRange(log.Read, 1, (1 + 2 * 4) * (Part + 1));     // the part that is given and two for each reader; a look at the record in front of each
    }

    [Fact]
    public void A_record_that_cannot_be_read_is_counted_and_everything_else_is_there()
    {
        var log = new FakeLog(Log(200)) { Unreadable = [0, 57, 58, 199] };
        var parted = Parted(log, 4);
        Assert.Equal(Log(200).Where(r => r is not ("R1" or "R58" or "R59" or "R200")), parted.Records());
        Assert.Equal(4, parted.Unreadable);
    }

    [Fact]
    public void A_thousand_records_in_a_row_may_be_unreadable_and_not_one_more()
    {
        var some = Parted(new FakeLog(Log(1100)) { Unreadable = [.. Enumerable.Range(50, LogParts.MostErrorsInARow)] }, 3);
        Assert.Equal(100, some.Records().Count());
        Assert.Equal(LogParts.MostErrorsInARow, some.Unreadable);

        var all = Parted(new FakeLog(Log(1100)) { Unreadable = [.. Enumerable.Range(50, LogParts.MostErrorsInARow + 1)] }, 3);
        var taken = new List<string>();
        var error = Assert.Throws<InvalidDataException>(() => { foreach (var record in all.Records()) taken.Add(record); });
        Assert.Equal("Prea multe înregistrări ilizibile consecutive în jurnal.evtx.", error.Message);
        Assert.Equal(Log(50), taken);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_position_that_is_not_the_right_one_never_loses_or_doubles_a_record(bool fails)
    {
        // a reader that cannot go to a position, or that goes to another one without saying it
        var log = new FakeLog(Log(200)) { Seeking = position => fails && position > 60 ? throw new IOException("seek") : position > 60 ? position - 3 : position };
        Assert.Equal(Log(200), Parted(log, 4).Records());
    }

    [Fact]
    public void A_reader_that_fails_half_way_is_followed_by_a_single_one()
    {
        int failed = 0;
        var log = new FakeLog(Log(200)) { Before = position => { if (position == 83 && Interlocked.Exchange(ref failed, 1) == 0) throw new InvalidOperationException("once"); } };
        Assert.Equal(Log(200), Parted(log, 4).Records());
    }

    [Fact]
    public void A_failure_that_stays_is_told_after_the_records_before_it()
    {
        var log = new FakeLog(Log(200)) { Before = position => { if (position == 83) throw new InvalidOperationException("mereu"); } };
        var taken = new List<string>();
        var error = Assert.Throws<InvalidOperationException>(() => { foreach (var record in Parted(log, 4).Records()) taken.Add(record); });
        Assert.Equal("mereu", error.Message);
        Assert.Equal(Log(83), taken);
        Assert.Equal(log.Opened, log.Closed);
    }

    [Fact]
    public void A_file_that_cannot_be_opened_says_why()
    {
        var parted = new PartedLog<string>(() => throw new UnauthorizedAccessException("fără drepturi"), Mark, "x", 4);
        Assert.Equal("fără drepturi", Assert.Throws<UnauthorizedAccessException>(() => parted.Records().Count()).Message);
    }

    [Fact]
    public void A_log_that_is_another_one_the_second_time_is_not_completed_in_silence()
    {
        var log = new FakeLog(Log(200)) { Unreadable = [83], Other = opened => opened > 1 ? Log(200).Skip(1).ToList() : null };
        var taken = new List<string>();
        var error = Assert.Throws<InvalidDataException>(() => { foreach (var record in Parted(log, 1).Records()) taken.Add(record); });
        Assert.Equal(Log(80), taken);
        Assert.EndsWith(" nu dă aceleași înregistrări la a doua citire.", error.Message);   // the import adds how many were kept: said here too, the number stood twice in one sentence
    }

    [Fact]
    public void Leaving_the_reading_stops_every_reader_and_closes_the_file()
    {
        var log = new FakeLog(Log(100_000)) { Before = _ => Thread.Sleep(1) };
        foreach (var record in Parted(log, 4).Records()) if (record == "R25") break;
        Assert.Equal(log.Opened, log.Closed);            // closed when the loop is left, not some time later: a repaired copy is deleted then
        var read = log.Read;
        Thread.Sleep(50);
        Assert.Equal(read, log.Read);
    }

    [Theory]
    [InlineData(1, 0, 1)]
    [InlineData(2, 0, 1)]
    [InlineData(4, 0, 3)]
    [InlineData(5, 0, 4)]
    [InlineData(64, 0, 4)]
    [InlineData(64, 1, 1)]
    [InlineData(64, 1000, 1)]
    [InlineData(64, 1001, 2)]
    [InlineData(64, 150_000, 4)]
    [InlineData(2, 150_000, 1)]
    public void The_number_of_readers_leaves_a_processor_and_no_part_without_records(int processors, long announced, int readers) =>
        Assert.Equal(readers, LogParts.Readers(processors, announced));

    [Fact]
    public void The_records_a_file_announces_are_those_of_its_valid_chunks()
    {
        Assert.Equal(250, EvtxParser.Announced([new(0, true, "", 1, 100), new(1, false, "CRC", 101, 200), new(2, true, "", 201, 350), new(3, false, "chunk gol (nealocat)", 0, 0)]));
        Assert.Equal(0, EvtxParser.Announced([]));
        Assert.Equal(0, EvtxParser.Announced([new EvtxChunkInfo(0, true, "", 1, long.MaxValue)]));     // a number the file cannot hold is no measure
        Assert.Equal(0, EvtxParser.Announced([new EvtxChunkInfo(0, true, "", 100, 1)]));
    }

    /// <summary>A log in memory. It counts what is read, and fails where it is told to.</summary>
    private sealed class FakeLog(List<string> records)
    {
        public int Opened, Closed, Read;
        public HashSet<int> Unreadable { get; init; } = [];
        public Action<int> Before { get; init; } = _ => { };
        public Func<long, long> Seeking { get; init; } = position => position;
        public Func<int, List<string>?> Other { get; init; } = _ => null;

        public ILogReader<string> Open() => new Reader(this, Other(Interlocked.Increment(ref Opened)) ?? records);

        private sealed class Reader(FakeLog log, List<string> records) : ILogReader<string>
        {
            private int _at;
            public void Seek(long position) => _at = (int)log.Seeking(position);
            public string? ReadMark() => Next() is { } record ? Mark(record) : null;
            public string? Read() => Next();
            public void Dispose() => Interlocked.Increment(ref log.Closed);

            private string? Next()
            {
                if (_at >= records.Count) return null;
                Interlocked.Increment(ref log.Read);
                log.Before(_at);
                var at = _at++;
                return log.Unreadable.Contains(at) ? throw new UnreadableRecordException(new IOException("damaged")) : records[at];
            }
        }
    }
}
