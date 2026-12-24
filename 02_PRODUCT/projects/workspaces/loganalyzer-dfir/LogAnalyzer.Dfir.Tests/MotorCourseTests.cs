using LogAnalyzer.Dfir.IO;
using LogAnalyzer.Dfir.Motor;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>The application knows where the records of a log are: an engine that passes over one, or gives one that is not there, is found out at that record.</summary>
public sealed class MotorCourseTests
{
    private static EvtxChunkInfo Chunk(int index, params ushort[] places) => new(index, places.Length > 0, "", 0, 0) { Records = places };

    private static string? Way(IReadOnlyList<EvtxChunkInfo> chunks, params (uint Chunk, uint Offset)[] given)
    {
        var course = new MotorCourse(chunks);
        foreach (var (chunk, offset) in given)
            if (course.Next(chunk, offset) is { } wrong) return wrong;
        return course.End();
    }

    [Fact]
    public void Every_record_in_the_order_of_the_log_is_right_wherever_the_log_begins()
    {
        EvtxChunkInfo[] log = [Chunk(0, 512, 600), Chunk(1, 512), Chunk(2), Chunk(3, 512, 700)];
        Assert.Null(Way(log, (0, 512), (0, 600), (1, 512), (3, 512), (3, 700)));
        Assert.Null(Way(log, (3, 512), (3, 700), (0, 512), (0, 600), (1, 512)));       // a full log goes on over its oldest chunk
        Assert.Null(Way(log, (1, 512), (3, 512), (3, 700), (0, 512), (0, 600)));
        Assert.Null(Way([Chunk(0), Chunk(1)]));
        Assert.Null(Way([]));
    }

    [Fact]
    public void A_record_left_out_anywhere_is_named()
    {
        EvtxChunkInfo[] log = [Chunk(0, 512, 600), Chunk(1, 512), Chunk(2), Chunk(3, 512, 700)];
        const string skipped = "a sărit înregistrarea de la poziția ";
        Assert.Equal(skipped + "512 din chunk-ul 0", Way(log));                                                    // „the log is empty”
        Assert.Equal(skipped + "512 din chunk-ul 0", Way(log, (0, 600)));
        Assert.Equal(skipped + "600 din chunk-ul 0", Way(log, (0, 512), (1, 512), (3, 512), (3, 700)));
        Assert.Equal(skipped + "512 din chunk-ul 1", Way(log, (0, 512), (0, 600), (3, 512), (3, 700)));
        Assert.Equal(skipped + "700 din chunk-ul 3", Way(log, (0, 512), (0, 600), (1, 512), (3, 512)));
        Assert.Equal(skipped + "512 din chunk-ul 0", Way(log, (1, 512), (3, 512), (3, 700)));                      // the part before the place where it began
        Assert.Equal(skipped + "600 din chunk-ul 0", Way(log, (3, 512), (3, 700), (0, 512)));
        Assert.Equal(skipped + "600 din chunk-ul 0", Way([Chunk(0, 512, 600)], (0, 512)));
    }

    [Fact]
    public void A_record_that_the_file_does_not_have_is_refused()
    {
        EvtxChunkInfo[] log = [Chunk(0, 512, 600), Chunk(1)];
        Assert.Contains("unde fișierul nu are una", Way(log, (0, 512), (0, 550)));
        Assert.Contains("mai multe înregistrări decât are chunk-ul 0 (2)", Way(log, (0, 512), (0, 600), (0, 700)));
        Assert.Contains("mai multe înregistrări decât are chunk-ul 1 (0)", Way(log, (0, 512), (0, 600), (1, 512)));
        Assert.Contains("chunk-ul 2, pe care fișierul nu îl are", Way(log, (2, 512)));
        Assert.Contains("chunk-ul 4294967295", Way(log, (uint.MaxValue, 512)));
    }
}
