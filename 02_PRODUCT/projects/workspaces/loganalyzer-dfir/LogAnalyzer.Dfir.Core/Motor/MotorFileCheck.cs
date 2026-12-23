using System.Buffers;
using System.Buffers.Binary;
using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace LogAnalyzer.Dfir.Motor;

/// <summary>
/// The log as the application reads it itself, beside the engine: a record is taken from the engine only when the number and the time that its text states are in the file, in the
/// record at the place the engine gives. So an engine that was taken over by the log it reads cannot give an event another number or another time, or one event in the place of
/// another (review R14C-4). What else the text says is not proven by this.
/// </summary>
/// <param name="log">A handle of its own, not the one the engine reads through: the place where a file is read next belongs to its handle.</param>
internal sealed class MotorFileCheck(SafeFileHandle log)
{
    private const int FileHeader = 4096, ChunkBytes = 65536, RecordHead = 24, SmallestRecord = 28;
    private const uint RecordMagic = 0x2A2A;

    // how the engine writes the beginning of every event; a text that is written in another way could state a number twice, once for this check and once for the timeline
    private const string Start = "<Event xmlns='http://schemas.microsoft.com/win/2004/08/events/event'><System>", End = "</System>",
                         TimeStart = "<TimeCreated SystemTime='", NumberStart = "'/><EventRecordID>", NumberEnd = "</EventRecordID>";
    private static readonly SearchValues<string> Again = SearchValues.Create(["<System", "<!", "<?", "SystemTime", "EventRecordID"], StringComparison.Ordinal);

    private readonly byte[] _chunk = new byte[ChunkBytes];
    private uint? _read;

    /// <summary>Null = the file has this record at this place. Otherwise what is wrong, in words that follow „motorul rapid s-a oprit”.</summary>
    /// <param name="number">The number of the event, given beside its text; <paramref name="written"/> is the time in the header of the record.</param>
    public string? Wrong(ulong number, ulong written, uint chunk, uint offset, string xml)
    {
        if (chunk != _read) Load(chunk);
        ReadOnlySpan<byte> record = _chunk.AsSpan((int)offset);
        uint size = record.Length < SmallestRecord || BinaryPrimitives.ReadUInt32LittleEndian(record) != RecordMagic ? 0 : BinaryPrimitives.ReadUInt32LittleEndian(record[4..]);
        if (size < SmallestRecord || size > record.Length) return $"a dat o înregistrare de la poziția {offset} din chunk-ul {chunk}, unde fișierul nu are una";
        ulong itsNumber = BinaryPrimitives.ReadUInt64LittleEndian(record[8..]), itsTime = BinaryPrimitives.ReadUInt64LittleEndian(record[16..]);
        var values = record[RecordHead..((int)size - 4)];
        if (!States(xml, out var time, out var name)) return $"a dat pentru înregistrarea de la poziția {offset} din chunk-ul {chunk} un text în care numărul și ora nu stau la locul lor";
        // an exported log numbers its records again, and a program can give the time of the event itself: then the value stands in the record, as a number or, in a forwarded event, as text
        bool sameNumber = ulong.TryParse(name, NumberStyles.None, CultureInfo.InvariantCulture, out ulong stated) && stated == number && (stated == itsNumber || Has(values, stated, name));
        bool sameTime = written == itsTime && (FileTime(time) is { } at ? at == itsTime || Has(values, at, time) : values.IndexOf(MemoryMarshal.AsBytes(time)) >= 0);
        return sameNumber && sameTime ? null : $"a dat pentru înregistrarea de la poziția {offset} din chunk-ul {chunk} alt număr sau altă oră decât are fișierul acolo";
    }

    private static bool Has(ReadOnlySpan<byte> values, ulong value, ReadOnlySpan<char> text)
    {
        Span<byte> bytes = stackalloc byte[8];
        BinaryPrimitives.WriteUInt64LittleEndian(bytes, value);
        return values.IndexOf(bytes) >= 0 || values.IndexOf(MemoryMarshal.AsBytes(text)) >= 0;
    }

    private static ulong? FileTime(ReadOnlySpan<char> text) =>
        DateTime.TryParseExact(text, "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var t) && t.Year >= 1601
            ? (ulong)t.ToFileTimeUtc() : null;

    /// <summary>The time and the number of the event, each stated once, where the application takes them from. False = the text is not written as the engine writes one.</summary>
    private static bool States(ReadOnlySpan<char> xml, out ReadOnlySpan<char> time, out ReadOnlySpan<char> number)
    {
        time = number = default;
        if (!xml.StartsWith(Start, StringComparison.Ordinal)) return false;
        var system = xml[Start.Length..];
        int end = system.IndexOf(End, StringComparison.Ordinal);
        if (end < 0) return false;
        system = system[..end];
        int t = system.IndexOf(TimeStart, StringComparison.Ordinal), n = system.IndexOf(NumberStart, StringComparison.Ordinal), e = system.IndexOf(NumberEnd, StringComparison.Ordinal);
        if (t < 0 || n < t + TimeStart.Length || e < n + NumberStart.Length) return false;
        time = system[(t + TimeStart.Length)..n];
        number = system[(n + NumberStart.Length)..e];
        return !system[..t].ContainsAny(Again) && !system[(e + NumberEnd.Length)..].ContainsAny(Again);
    }

    private void Load(uint chunk)
    {
        int got = 0;
        long start = FileHeader + (long)chunk * ChunkBytes;
        try
        {
            while (got < ChunkBytes && RandomAccess.Read(log, _chunk.AsSpan(got), start + got) is > 0 and var n) got += n;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { throw new MotorException("jurnalul nu a mai putut fi citit pentru comparație", ex); }
        _chunk.AsSpan(got).Clear();                                // a file that became shorter has no record there
        _read = chunk;
    }
}
