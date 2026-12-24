using System.Buffers.Binary;
using System.Text;

namespace LogAnalyzer.Dfir.Motor;

/// <summary>The engine cannot be used for this log, or no longer: the reason is a Romanian text for a person. The caller goes on with the Windows reader.</summary>
public class MotorException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>What the engine sent breaks the contract: from here on nothing it says about the log is used.</summary>
public sealed class MotorProtocolException(string message, Exception? inner = null) : MotorException(message, inner);

/// <summary>Why a chunk or a record was not read (the code of a problem frame).</summary>
public enum MotorProblemCode : byte { Chunk = 1, RecordHeader = 2, BinaryXml = 3, Limit = 4, FileEndsEarly = 5 }

public abstract record MotorFrame;

/// <summary>
/// One event: its number (the EventRecordID that its XML states; in an exported log the record header holds another number, because the export numbers its records
/// again), its time from the record header, its place in the file, and the XML Windows gives for it.
/// </summary>
public sealed record MotorRecord(ulong RecordId, ulong WrittenFileTime, uint Chunk, uint Offset, string Xml) : MotorFrame;

/// <summary>Something the engine could not read. Offset 0 = the whole chunk; record numbers 0 = not known.</summary>
public sealed record MotorProblem(uint Chunk, uint Offset, ulong FirstRecordId, ulong LastRecordId, MotorProblemCode Code, string Text) : MotorFrame;

/// <summary>The totals the engine declares at the end.</summary>
public sealed record MotorEnd(ulong ChunksUsed, ulong ChunksBad, ulong RecordsWritten, ulong RecordsBad, ulong FileBytes);

/// <summary>
/// Reads the output of the engine („LogAnalyzer.Motor evtx”: LAMOTOR1, then frames of u32 length, u8 kind, body; little-endian). The engine reads a log that
/// may come from a compromised station, so what it sends is treated as if an attacker wrote it: every length, kind, position and total is checked, the text
/// must be valid UTF-8, the end frame must come and nothing may follow it. The first violation is a <see cref="MotorProtocolException"/> and the reader
/// stays refused: there is no partial success. The frames are given in the order in which they came.
/// </summary>
public sealed class MotorStream
{
    public const int MaxFrame = 16 * 1024 * 1024;
    private const int RecordHead = 24, ProblemHead = 25, EndBody = 40, MaxProblemText = 200;
    private const byte RecordKind = 1, ProblemKind = 2, EndKind = 255;
    private const uint FileHeader = 4096, ChunkBytes = 65536, FirstRecordOffset = 512, SmallestRecord = 28;
    private static readonly byte[] Magic = "LAMOTOR1"u8.ToArray();
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private readonly Stream _source;
    private readonly MotorFileCheck? _file;
    private readonly ulong _fileBytes, _fileChunks;
    private readonly HashSet<uint> _chunksLeft = [];
    private ulong _chunksRead;
    private byte[] _frame = new byte[64 * 1024];
    private bool _started, _refused, _lossNamed;
    private uint? _chunk;
    private uint _offset;

    /// <param name="fileBytes">The length of the log as the application measured it: the engine must have read the same file.</param>
    /// <param name="log">The log itself, open for the application alone: every record must be in it as the engine gives it. Null only where there is no log, in the tests of the format.</param>
    public MotorStream(Stream source, long fileBytes, Microsoft.Win32.SafeHandles.SafeFileHandle? log = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(fileBytes);
        _source = source;
        _file = log is null ? null : new MotorFileCheck(log);
        _fileBytes = (ulong)fileBytes;
        _fileChunks = _fileBytes <= FileHeader ? 0 : (_fileBytes - FileHeader + ChunkBytes - 1) / ChunkBytes;
    }

    public ulong Records { get; private set; }
    public ulong Problems { get; private set; }

    /// <summary>The totals, once the end frame came, agreed with what was received and nothing followed it. Null = the log is not completely read.</summary>
    public MotorEnd? End { get; private set; }

    /// <summary>The next record or problem; null when the engine finished and everything agrees.</summary>
    public MotorFrame? Read()
    {
        if (_refused) throw new MotorProtocolException("ce a trimis motorul a fost deja refuzat");
        if (End is not null) return null;
        try { return Next(); }
        catch { _refused = true; throw; }
    }

    private MotorFrame? Next()
    {
        if (!_started)
        {
            var magic = new byte[Magic.Length];
            if (Fill(magic) != magic.Length || !magic.AsSpan().SequenceEqual(Magic)) throw new MotorProtocolException("antetul LAMOTOR1 lipsește");
            _started = true;
        }
        Span<byte> size = stackalloc byte[4];
        int got = Fill(size);
        if (got == 0) throw new MotorProtocolException("s-a oprit înainte de cadrul final");
        if (got < size.Length) throw new MotorProtocolException("s-a oprit în mijlocul unui cadru");
        uint length = BinaryPrimitives.ReadUInt32LittleEndian(size);
        if (length is 0 or > MaxFrame) throw new MotorProtocolException($"cadru cu lungimea {length}, în afara limitelor 1–{MaxFrame}");
        if (_frame.Length < length) _frame = new byte[Math.Min(MaxFrame, Math.Max((int)length, _frame.Length * 2))];
        if (Fill(_frame.AsSpan(0, (int)length)) != (int)length) throw new MotorProtocolException("s-a oprit în mijlocul unui cadru");
        var body = _frame.AsSpan(1, (int)length - 1);
        switch (_frame[0])
        {
            case RecordKind: return Record(body);
            case ProblemKind: return Problem(body);
            case EndKind: Finish(body); return null;
            default: throw new MotorProtocolException($"cadru de un fel necunoscut ({_frame[0]})");
        }
    }

    private MotorRecord Record(ReadOnlySpan<byte> body)
    {
        if (body.Length <= RecordHead) throw new MotorProtocolException("cadru de înregistrare prea scurt");
        ulong id = BinaryPrimitives.ReadUInt64LittleEndian(body);
        ulong time = BinaryPrimitives.ReadUInt64LittleEndian(body[8..]);
        uint chunk = BinaryPrimitives.ReadUInt32LittleEndian(body[16..]);
        uint offset = BinaryPrimitives.ReadUInt32LittleEndian(body[20..]);
        if (chunk >= _fileChunks) throw new MotorProtocolException($"înregistrarea {id} este pusă în chunk-ul {chunk}, pe care fișierul nu îl are");
        if (offset is < FirstRecordOffset or >= ChunkBytes) throw new MotorProtocolException($"înregistrarea {id} este pusă la poziția {offset}, în afara zonei de înregistrări");
        Take(chunk, offset, $"înregistrarea {id}");
        string xml;
        try { xml = StrictUtf8.GetString(body[RecordHead..]); }
        catch (DecoderFallbackException ex) { throw new MotorProtocolException($"textul înregistrării {id} nu este UTF-8 valid", ex); }
        if (_file?.Wrong(id, time, chunk, offset, xml) is { } wrong) throw new MotorProtocolException(wrong);
        Records++;
        return new MotorRecord(id, time, chunk, offset, xml);
    }

    /// <summary>
    /// One frame for a place, in the order of the records: inside a chunk the places only grow, by a whole record at least, and a chunk that was left does not
    /// come back. So the number of frames has a limit too, whatever the engine sends. Place 0 = the whole chunk: nothing else of it can come.
    /// </summary>
    private void Take(uint chunk, uint offset, string what)
    {
        if (chunk != _chunk)
        {
            if (_chunk is { } left) _chunksLeft.Add(left);
            if (_chunksLeft.Contains(chunk)) throw new MotorProtocolException($"chunk-ul {chunk} apare de două ori");
            _chunk = chunk;
            if (offset > 0) _chunksRead++;
        }
        else if (offset < _offset + SmallestRecord) throw new MotorProtocolException($"{what} repetă o poziție deja citită din chunk-ul {chunk}");
        _offset = offset == 0 ? ChunkBytes : offset;
    }

    private MotorProblem Problem(ReadOnlySpan<byte> body)
    {
        if (body.Length < ProblemHead) throw new MotorProtocolException("cadru de problemă prea scurt");
        uint chunk = BinaryPrimitives.ReadUInt32LittleEndian(body);
        uint offset = BinaryPrimitives.ReadUInt32LittleEndian(body[4..]);
        ulong first = BinaryPrimitives.ReadUInt64LittleEndian(body[8..]);
        ulong last = BinaryPrimitives.ReadUInt64LittleEndian(body[16..]);
        byte code = body[24];
        var text = body[ProblemHead..];
        if (code is < (byte)MotorProblemCode.Chunk or > (byte)MotorProblemCode.FileEndsEarly) throw new MotorProtocolException($"problemă cu un cod necunoscut ({code})");
        if (text.Length > MaxProblemText || text.IndexOfAnyExceptInRange((byte)0x20, (byte)0x7E) >= 0) throw new MotorProtocolException("problemă cu un text care nu este ASCII scurt");
        if (offset is > 0 and < FirstRecordOffset or >= ChunkBytes) throw new MotorProtocolException($"problemă pusă la poziția {offset}, în afara zonei de înregistrări");
        // only two problems are not about a chunk of the file: the first chunk that is missing at its end, and more chunks than have a number
        if (chunk >= _fileChunks && !(offset == 0 && (code == (byte)MotorProblemCode.FileEndsEarly && chunk == _fileChunks || code == (byte)MotorProblemCode.Limit && chunk == uint.MaxValue && _fileChunks > uint.MaxValue)))
            throw new MotorProtocolException($"problemă pusă în chunk-ul {chunk}, pe care fișierul nu îl are");
        Take(chunk, offset, "o problemă");
        Problems++;
        _lossNamed |= code != (byte)MotorProblemCode.FileEndsEarly;     // a file that ends early is no damaged chunk or record
        return new MotorProblem(chunk, offset, first, last, (MotorProblemCode)code, Encoding.ASCII.GetString(text));
    }

    /// <summary>The totals must be those of what was received; a loss that no problem frame named, or a named one that the totals hide, is a violation.</summary>
    private void Finish(ReadOnlySpan<byte> body)
    {
        if (body.Length != EndBody) throw new MotorProtocolException("cadru final de lungime greșită");
        var end = new MotorEnd(BinaryPrimitives.ReadUInt64LittleEndian(body), BinaryPrimitives.ReadUInt64LittleEndian(body[8..]), BinaryPrimitives.ReadUInt64LittleEndian(body[16..]),
                               BinaryPrimitives.ReadUInt64LittleEndian(body[24..]), BinaryPrimitives.ReadUInt64LittleEndian(body[32..]));
        if (end.RecordsWritten != Records) throw new MotorProtocolException($"motorul declară {end.RecordsWritten} înregistrări, dar a trimis {Records}");
        if (end.FileBytes != _fileBytes) throw new MotorProtocolException($"motorul declară un fișier de {end.FileBytes} octeți, iar jurnalul are {_fileBytes}");
        if (end.ChunksUsed > _fileChunks || end.ChunksBad > _fileChunks || end.ChunksUsed < _chunksRead) throw new MotorProtocolException("numărul de chunk-uri declarat nu se potrivește cu fișierul");
        bool lossCounted = end.ChunksBad > 0 || end.RecordsBad > 0;
        if (lossCounted && Problems == 0) throw new MotorProtocolException("motorul declară pierderi pe care nu le-a numit");
        if (_lossNamed && !lossCounted) throw new MotorProtocolException("motorul a numit pierderi pe care totalurile nu le au");
        if (_source.ReadByte() >= 0) throw new MotorProtocolException("au venit date după cadrul final");
        End = end;
    }

    /// <summary>Fills the buffer; a smaller number than its length = the output ended.</summary>
    private int Fill(Span<byte> buffer)
    {
        int got = 0;
        while (got < buffer.Length)
        {
            int n = _source.Read(buffer[got..]);
            if (n <= 0) break;
            got += n;
        }
        return got;
    }
}
