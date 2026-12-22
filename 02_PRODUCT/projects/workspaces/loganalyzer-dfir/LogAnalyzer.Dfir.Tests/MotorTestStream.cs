using System.Buffers.Binary;
using System.Text;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>Writes the output of the engine by hand (the contract of LogAnalyzer.Motor), valid or broken on purpose.</summary>
internal sealed class MotorTestStream
{
    private readonly MemoryStream _out = new();
    private ulong _records, _chunks;
    private uint _lastChunk = uint.MaxValue;

    public MotorTestStream(bool magic = true) { if (magic) _out.Write("LAMOTOR1"u8); }

    public byte[] Bytes => _out.ToArray();

    public MotorTestStream Raw(params byte[] bytes) { _out.Write(bytes); return this; }

    public MotorTestStream Frame(byte kind, byte[] body, uint? length = null)
    {
        Span<byte> head = stackalloc byte[5];
        BinaryPrimitives.WriteUInt32LittleEndian(head, length ?? (uint)body.Length + 1);
        head[4] = kind;
        _out.Write(head);
        _out.Write(body);
        return this;
    }

    public MotorTestStream Record(ulong id, string xml, uint chunk = 0, uint? offset = null, ulong time = 133170048000000000) =>
        RecordBytes(id, Encoding.UTF8.GetBytes(xml), chunk, offset ?? 512 + (uint)(id % 1000) * 32, time);

    public MotorTestStream RecordBytes(ulong id, byte[] xml, uint chunk, uint offset, ulong time = 133170048000000000)
    {
        var b = new byte[24 + xml.Length];
        BinaryPrimitives.WriteUInt64LittleEndian(b, id);
        BinaryPrimitives.WriteUInt64LittleEndian(b.AsSpan(8), time);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(16), chunk);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(20), offset);
        xml.CopyTo(b, 24);
        _records++;
        if (chunk != _lastChunk) { _chunks++; _lastChunk = chunk; }
        return Frame(1, b);
    }

    public MotorTestStream Problem(byte code, string text = "bad", uint chunk = 0, uint offset = 0, ulong first = 0, ulong last = 0)
    {
        var t = Encoding.Latin1.GetBytes(text);
        var b = new byte[25 + t.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(b, chunk);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(4), offset);
        BinaryPrimitives.WriteUInt64LittleEndian(b.AsSpan(8), first);
        BinaryPrimitives.WriteUInt64LittleEndian(b.AsSpan(16), last);
        b[24] = code;
        t.CopyTo(b, 25);
        return Frame(2, b);
    }

    /// <summary>The end frame with the totals of what was written so far, or with others.</summary>
    public MotorTestStream End(long fileBytes, ulong? records = null, ulong recordsBad = 0, ulong chunksBad = 0, ulong? chunksUsed = null)
    {
        var b = new byte[40];
        BinaryPrimitives.WriteUInt64LittleEndian(b, chunksUsed ?? _chunks);
        BinaryPrimitives.WriteUInt64LittleEndian(b.AsSpan(8), chunksBad);
        BinaryPrimitives.WriteUInt64LittleEndian(b.AsSpan(16), records ?? _records);
        BinaryPrimitives.WriteUInt64LittleEndian(b.AsSpan(24), recordsBad);
        BinaryPrimitives.WriteUInt64LittleEndian(b.AsSpan(32), (ulong)fileBytes);
        return Frame(255, b);
    }
}
