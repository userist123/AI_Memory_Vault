using LogAnalyzer.Dfir.Motor;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>
/// The output of the engine is hostile data: what respects the contract is given in the order in which it came, anything else ends the reading with
/// <see cref="MotorProtocolException"/> and never counts as a complete log.
/// </summary>
public sealed class MotorStreamTests
{
    private const long Log = 4096 + 3 * 65536;

    /// <summary>A pipe gives as much as it has, sometimes one byte.</summary>
    private sealed class Trickle(byte[] data, int most) : MemoryStream(data)
    {
        public override int Read(Span<byte> buffer) => base.Read(buffer[..Math.Min(buffer.Length, most)]);
        public override int Read(byte[] buffer, int offset, int count) => base.Read(buffer, offset, Math.Min(count, most));
    }

    private static (List<MotorFrame> Frames, MotorStream Stream) Drain(byte[] bytes, long file = Log, int most = int.MaxValue)
    {
        var s = new MotorStream(new Trickle(bytes, most), file);
        var frames = new List<MotorFrame>();
        while (s.Read() is { } f) frames.Add(f);
        return (frames, s);
    }

    private static string Refusal(MotorTestStream t, long file = Log)
    {
        var s = new MotorStream(new MemoryStream(t.Bytes), file);
        var ex = Assert.Throws<MotorProtocolException>(() => { while (s.Read() is not null) { } });
        Assert.Null(s.End);
        Assert.Throws<MotorProtocolException>(() => s.Read());      // refused once, refused for good
        return ex.Message;
    }

    [Theory]
    [InlineData(1)]
    [InlineData(7)]
    [InlineData(int.MaxValue)]
    public void Records_and_problems_come_in_the_order_given(int most)
    {
        var t = new MotorTestStream().Record(7, "<Event>șapte 𝄞</Event>", chunk: 2, offset: 512, time: 5).Problem(3, "value type 0x33", 2, 900, 8, 8)
            .Record(9, "<Event/>", chunk: 2, offset: 1000).Record(1, "<Event/>", chunk: 0, offset: 512).End(Log, recordsBad: 1);
        var (frames, s) = Drain(t.Bytes, most: most);

        Assert.Equal([new MotorRecord(7, 5, 2, 512, "<Event>șapte 𝄞</Event>"), new MotorProblem(2, 900, 8, 8, MotorProblemCode.BinaryXml, "value type 0x33"),
                      new MotorRecord(9, 133170048000000000, 2, 1000, "<Event/>"), new MotorRecord(1, 133170048000000000, 0, 512, "<Event/>")], frames);
        Assert.Equal(new MotorEnd(2, 0, 3, 1, (ulong)Log), s.End);
        Assert.Null(s.Read());                                       // the end stays the end
    }

    [Fact]
    public void An_empty_log_is_complete()
    {
        var (frames, s) = Drain(new MotorTestStream().End(4096).Bytes, file: 4096);
        Assert.Empty(frames);
        Assert.NotNull(s.End);
    }

    [Fact]
    public void A_log_that_ends_early_is_complete_as_far_as_it_goes()
    {
        var (frames, s) = Drain(new MotorTestStream().Record(1, "<Event/>").Problem(5, "file ends early", chunk: 3).End(Log).Bytes);
        Assert.Equal(2, frames.Count);
        Assert.NotNull(s.End);
    }

    [Theory]
    [InlineData("")]
    [InlineData("LAMOTOR")]
    [InlineData("LAMOTOR2")]
    [InlineData("<Event/>")]
    public void Without_the_magic_nothing_is_read(string start) =>
        Assert.Contains("LAMOTOR1", Refusal(new MotorTestStream(magic: false).Raw(System.Text.Encoding.ASCII.GetBytes(start))));

    [Fact]
    public void An_output_that_stops_anywhere_is_never_complete()
    {
        var whole = new MotorTestStream().Record(1, "<Event/>").Problem(2, chunk: 1, first: 2, last: 2).Record(3, "<Event/>", chunk: 2).End(Log, recordsBad: 1).Bytes;
        Assert.NotNull(Drain(whole).Stream.End);
        for (int cut = 0; cut < whole.Length; cut++) Refusal(new MotorTestStream(magic: false).Raw(whole[..cut]));
    }

    [Theory]
    [InlineData(0u)]
    [InlineData(MotorStream.MaxFrame + 1u)]
    [InlineData(uint.MaxValue)]
    public void A_frame_length_outside_the_limits_is_refused(uint length) =>
        Assert.Contains("lungimea", Refusal(new MotorTestStream().Frame(1, new byte[64], length)));

    [Fact]
    public void The_longest_frame_allowed_is_read()
    {
        var xml = new string('a', MotorStream.MaxFrame - 1 - 24);
        var (frames, _) = Drain(new MotorTestStream().Record(1, xml).Record(2, "<Event/>").End(Log).Bytes);
        Assert.Equal(xml, Assert.IsType<MotorRecord>(frames[0]).Xml);
        Assert.Equal("<Event/>", Assert.IsType<MotorRecord>(frames[1]).Xml);      // the big buffer does not leak into the next frame
    }

    [Theory]
    [InlineData((byte)0)]
    [InlineData((byte)3)]
    [InlineData((byte)254)]
    public void An_unknown_kind_is_refused(byte kind) => Assert.Contains("necunoscut", Refusal(new MotorTestStream().Frame(kind, new byte[40])));

    [Fact]
    public void Frames_too_short_for_their_kind_are_refused()
    {
        Refusal(new MotorTestStream().Frame(1, new byte[23]));
        Refusal(new MotorTestStream().RecordBytes(1, [], 0, 512));                 // a record without its text
        Refusal(new MotorTestStream().Frame(2, new byte[24]));
        Refusal(new MotorTestStream().Frame(255, new byte[39]));
        Refusal(new MotorTestStream().Frame(255, new byte[41]));
    }

    public static TheoryData<byte[]> NotUtf8 => new() { new byte[] { 0xFF }, new byte[] { 0xC0, 0x80 }, new byte[] { 0xED, 0xA0, 0x80 }, new byte[] { 0x61, 0xE2, 0x82 }, new byte[] { 0xF4, 0x90, 0x80, 0x80 } };

    [Theory]
    [MemberData(nameof(NotUtf8))]
    public void Text_that_is_not_valid_utf8_is_refused(byte[] xml) => Assert.Contains("UTF-8", Refusal(new MotorTestStream().RecordBytes(1, xml, 0, 512)));

    [Fact]
    public void A_record_is_never_given_twice_or_from_outside_the_file()
    {
        Refusal(new MotorTestStream().Record(1, "<Event/>", 0, 512).Record(1, "<Event/>", 0, 512).End(Log));
        Refusal(new MotorTestStream().Record(2, "<Event/>", 0, 600).Record(1, "<Event/>", 0, 512).End(Log));
        Assert.Contains("de două ori", Refusal(new MotorTestStream().Record(1, "<Event/>", 0).Record(2, "<Event/>", 1).Record(3, "<Event/>", 0, 9000).End(Log)));
        Refusal(new MotorTestStream().Record(1, "<Event/>", chunk: 3).End(Log));
        Refusal(new MotorTestStream().Record(1, "<Event/>", 0, 511).End(Log));
        Refusal(new MotorTestStream().Record(1, "<Event/>", 0, 65536).End(Log));
        Refusal(new MotorTestStream().Record(1, "<Event/>").End(4096), file: 4096);
    }

    /// <summary>A problem has its place in the order of the records too, so an engine that was taken over cannot send them without end.</summary>
    [Fact]
    public void A_place_has_one_frame_and_the_places_only_grow()
    {
        MotorTestStream One() => new MotorTestStream().Record(1, "<Event/>", 0, 512);
        Refusal(One().Problem(3, offset: 512).End(Log, recordsBad: 1));
        Refusal(One().Problem(3, offset: 539).End(Log, recordsBad: 1));                                    // inside the record before it: a record has at least 28 bytes
        Assert.NotNull(Drain(One().Problem(3, offset: 540).End(Log, recordsBad: 1).Bytes).Stream.End);
        Refusal(One().Problem(3, offset: 900).Problem(3, offset: 900).End(Log, recordsBad: 2));
        Refusal(One().Problem(3, offset: 900).Record(2, "<Event/>", 0, 900).End(Log, recordsBad: 1));
        Refusal(One().Problem(3, offset: 100).End(Log, recordsBad: 1));
        Refusal(One().Problem(1).End(Log, chunksBad: 1));                                                  // a chunk that gave a record is not bad as a whole
        Refusal(One().Problem(1, chunk: 1).Record(2, "<Event/>", 1).End(Log, chunksBad: 1));
        Refusal(One().Problem(1, chunk: 1).Problem(1, chunk: 1).End(Log, chunksBad: 2));
        Refusal(One().Problem(1, chunk: 1).Problem(3, chunk: 0, offset: 900).End(Log, chunksBad: 1));
        // a place that the file does not have: only „the file ends early” right after the last chunk
        Refusal(One().Problem(1, chunk: 3).End(Log, chunksBad: 1));
        Refusal(One().Problem(5, chunk: 4).End(Log));
        Refusal(One().Problem(5, chunk: 3).Problem(5, chunk: 3).End(Log));
        Refusal(One().Problem(4, chunk: uint.MaxValue).End(Log, chunksBad: 1));
        // a chunk with a problem and no record is not a chunk that was read
        Assert.NotNull(Drain(One().Problem(1, chunk: 1).Problem(5, chunk: 3).End(Log, chunksBad: 1, chunksUsed: 1).Bytes).Stream.End);
    }

    [Fact]
    public void The_totals_must_be_those_of_what_came()
    {
        MotorTestStream One() => new MotorTestStream().Record(1, "<Event/>");
        Refusal(One().End(Log, records: 2));
        Refusal(One().End(Log, records: 0));
        Refusal(One().End(Log + 1));                                                // another file than the one opened
        Refusal(One().End(Log, chunksUsed: 0));
        Refusal(One().End(Log, chunksUsed: 4));
        Assert.Contains("nu le-a numit", Refusal(One().End(Log, recordsBad: 1)));    // a loss nobody named
        Assert.Contains("nu le-a numit", Refusal(One().End(Log, chunksBad: 1)));
        Assert.Contains("totalurile", Refusal(One().Problem(3, offset: 1000, first: 2, last: 2).End(Log)));   // a named loss the totals hide
        Assert.NotNull(Drain(One().Problem(3, offset: 1000, first: 2, last: 2).End(Log, recordsBad: 1).Bytes).Stream.End);
        Assert.NotNull(Drain(One().Problem(1, chunk: 1).End(Log, chunksBad: 1).Bytes).Stream.End);
    }

    [Fact]
    public void Nothing_may_follow_the_end()
    {
        Assert.Contains("după cadrul final", Refusal(new MotorTestStream().End(Log).Raw(0)));
        Refusal(new MotorTestStream().End(Log).Record(1, "<Event/>"));
        Refusal(new MotorTestStream().End(Log).End(Log));
    }

    [Theory]
    [InlineData((byte)0, "bad")]
    [InlineData((byte)6, "bad")]
    [InlineData((byte)3, "line\nbreak")]
    [InlineData((byte)3, "caf\u00e9")]
    public void A_problem_with_an_unknown_code_or_an_odd_text_is_refused(byte code, string text) => Refusal(new MotorTestStream().Problem(code, text).End(Log, recordsBad: 1));

    [Fact]
    public void A_problem_text_is_short() => Refusal(new MotorTestStream().Problem(3, new string('x', 201)).End(Log, recordsBad: 1));

    /// <summary>Whatever the bytes are, the reader ends, and only a <see cref="MotorProtocolException"/> comes out of it.</summary>
    [Fact]
    public void Changed_bytes_never_give_another_error_or_an_endless_reading()
    {
        var whole = new MotorTestStream().Record(1, "<Event>unu</Event>").Problem(3, "x", 0, 1000, 2, 2).Record(3, "<Event>trei</Event>", 1).End(Log, recordsBad: 1).Bytes;
        var random = new Random(20261222);
        int refused = 0;
        for (int i = 0; i < 20_000; i++)
        {
            var b = (byte[])whole.Clone();
            for (int k = random.Next(1, 4); k > 0; k--) b[random.Next(b.Length)] = (byte)random.Next(256);
            try { Assert.True(Drain(b).Frames.Count <= whole.Length / 5); }
            catch (MotorProtocolException) { refused++; }
        }
        Assert.InRange(refused, 5_000, 20_000);
    }
}
