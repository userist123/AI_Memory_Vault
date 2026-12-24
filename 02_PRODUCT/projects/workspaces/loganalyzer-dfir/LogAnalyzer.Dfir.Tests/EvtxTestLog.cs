using System.Buffers.Binary;
using System.IO.Hashing;
using System.Text;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>
/// Writes a Windows event log (EVTX 3.1): chunks with one template used by all their records, as programs with a manifest write them, with the string and
/// template tables and all the checksums. Everything in it is synthetic. The log of the self-test is made with it.
/// </summary>
internal static class EvtxTestLog
{
    public const string Provider = "LogAnalyzer-Autotest", Channel = "LogAnalyzer/Autotest", Computer = "STATIE-SINTETICA", Template = "{31414c5a-0000-4000-8000-000000000001}";
    public static readonly string[] Names = ["Text", "Gol"];

    /// <summary>One record; the values are those of <see cref="Names"/>, null = the program gave none.</summary>
    public sealed record Entry(ushort EventId, long FileTime, uint ProcessId, params string?[] Values);

    private const int FileHeader = 4096, ChunkBytes = 65536, ChunkHeader = 512;
    private const byte Text = 0x01, U8 = 0x04, U16 = 0x06, U32 = 0x08, U64 = 0x0A, FileTimeValue = 0x11, Hex64 = 0x15;

    /// <summary>A log with a chunk for each list; the records are numbered from 1.</summary>
    public static byte[] Write(params IReadOnlyList<Entry>[] chunks)
    {
        var log = new byte[FileHeader + chunks.Length * ChunkBytes];
        long next = 1;
        for (int i = 0; i < chunks.Length; i++)
        {
            Chunk(chunks[i], next, log.AsSpan(FileHeader + i * ChunkBytes, ChunkBytes));
            next += chunks[i].Count;
        }
        var f = log.AsSpan(0, FileHeader);
        "ElfFile\0"u8.CopyTo(f);
        BinaryPrimitives.WriteInt64LittleEndian(f[16..], chunks.Length - 1);                                          // the last chunk
        BinaryPrimitives.WriteInt64LittleEndian(f[24..], next);
        BinaryPrimitives.WriteInt32LittleEndian(f[32..], 128);
        BinaryPrimitives.WriteInt16LittleEndian(f[36..], 1);
        BinaryPrimitives.WriteInt16LittleEndian(f[38..], 3);
        BinaryPrimitives.WriteInt16LittleEndian(f[40..], FileHeader);
        BinaryPrimitives.WriteInt16LittleEndian(f[42..], (short)chunks.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(f[124..], Crc32.HashToUInt32(f[..120]));
        return log;
    }

    /// <summary>Makes the checksums of a chunk again after a change, as someone who hides a change would.</summary>
    public static void Seal(Span<byte> c)
    {
        int free = BinaryPrimitives.ReadInt32LittleEndian(c[48..]);
        BinaryPrimitives.WriteUInt32LittleEndian(c[52..], Crc32.HashToUInt32(c[ChunkHeader..free]));
        SealHeader(c);
    }

    public static void SealHeader(Span<byte> c) => BinaryPrimitives.WriteUInt32LittleEndian(c[124..], Crc32.HashToUInt32([.. c[..120], .. c[128..ChunkHeader]]));

    /// <summary>The chunk that Windows prepares to use next, byte for byte as the last one of a published Security log (security_big_sample.evtx, chunk 480); newer logs have 0 for the records checksum.</summary>
    public static byte[] Prepared(long next, uint recordsChecksum = 0xFFFFFFFF)
    {
        var c = new byte[ChunkBytes];
        "ElfChnk\0"u8.CopyTo(c);
        BinaryPrimitives.WriteInt64LittleEndian(c.AsSpan(8), next);
        foreach (int at in new[] { 16, 24, 32 }) BinaryPrimitives.WriteInt64LittleEndian(c.AsSpan(at), -1);
        BinaryPrimitives.WriteInt32LittleEndian(c.AsSpan(40), 128);
        BinaryPrimitives.WriteInt32LittleEndian(c.AsSpan(48), ChunkHeader);
        BinaryPrimitives.WriteUInt32LittleEndian(c.AsSpan(52), recordsChecksum);
        BinaryPrimitives.WriteInt32LittleEndian(c.AsSpan(120), 1);
        SealHeader(c);
        return c;
    }

    /// <summary>A chunk with whole records of 64 bytes, from place 512 on; only their headers have a meaning.</summary>
    public static byte[] Records(int count, long first = 1)
    {
        var c = new byte[ChunkBytes];
        "ElfChnk\0"u8.CopyTo(c);
        foreach (int at in new[] { 8, 24 }) BinaryPrimitives.WriteInt64LittleEndian(c.AsSpan(at), first);
        foreach (int at in new[] { 16, 32 }) BinaryPrimitives.WriteInt64LittleEndian(c.AsSpan(at), first + count - 1);
        BinaryPrimitives.WriteInt32LittleEndian(c.AsSpan(40), 128);
        BinaryPrimitives.WriteInt32LittleEndian(c.AsSpan(48), ChunkHeader + count * RecordBytes);
        for (int i = 0; i < count; i++)
        {
            var r = c.AsSpan(ChunkHeader + i * RecordBytes, RecordBytes);
            BinaryPrimitives.WriteInt32LittleEndian(r, 0x2A2A);
            BinaryPrimitives.WriteInt32LittleEndian(r[4..], RecordBytes);
            BinaryPrimitives.WriteInt64LittleEndian(r[8..], first + i);
            BinaryPrimitives.WriteInt32LittleEndian(r[(RecordBytes - 4)..], RecordBytes);
        }
        Seal(c);
        return c;
    }

    public const int RecordBytes = 64;

    /// <summary>A log made of these chunks.</summary>
    public static byte[] Of(params byte[][] chunks)
    {
        var log = Write([.. chunks.Select(_ => (IReadOnlyList<Entry>)[])]);
        for (int i = 0; i < chunks.Length; i++) chunks[i].CopyTo(log, FileHeader + i * ChunkBytes);
        return log;
    }

    private static void Chunk(IReadOnlyList<Entry> entries, long first, Span<byte> c)
    {
        var chunk = new Bytes();
        chunk.Add(new byte[ChunkHeader]);
        var names = new Dictionary<string, int>();
        var strings = new int[64];
        var templates = new int[32];
        var guid = Guid.Parse(Template).ToByteArray();
        int template = 0, last = 0;
        for (int i = 0; i < entries.Count; i++)
        {
            var e = entries[i];
            int start = last = chunk.Length;
            chunk.Add([0x2A, 0x2A, 0, 0]).U32(0).U64((ulong)(first + i)).U64((ulong)e.FileTime);
            chunk.Add([0x0F, 1, 1, 0, 0x0C, 1]).Add(guid[..4]);
            if (template == 0)
            {
                template = chunk.Length + 4;
                templates[BinaryPrimitives.ReadUInt32LittleEndian(guid) % 32] = template;
                chunk.U32(template).U32(0).Add(guid);
                chunk.Sized(() => { chunk.Add([0x0F, 1, 1, 0]); Event(new Markup(chunk, names, strings)); chunk.Add([0]); });
            }
            else chunk.U32(template);

            List<(byte Kind, byte[] Value)> values =
            [
                (U16, BitConverter.GetBytes(e.EventId)), (U8, [0]), (U8, [4]), (Hex64, BitConverter.GetBytes(0x8000000000000000)), (FileTimeValue, BitConverter.GetBytes(e.FileTime)),
                (U64, BitConverter.GetBytes((ulong)(first + i))), (U32, BitConverter.GetBytes(e.ProcessId)), (U32, BitConverter.GetBytes(8u)),
                .. e.Values.Select(v => v is null ? ((byte)0, Array.Empty<byte>()) : (Text, Encoding.Unicode.GetBytes(v))),
            ];
            chunk.U32(values.Count);
            foreach (var (kind, value) in values) chunk.U16(value.Length).Add([kind, 0]);
            foreach (var (_, value) in values) chunk.Add(value);
            while ((chunk.Length - start + 4) % 8 != 0) chunk.Add([0]);
            chunk.U32(chunk.Length - start + 4);
            chunk.Set(start + 4, chunk.Length - start);
        }

        int free = chunk.Length;
        if (free > ChunkBytes) throw new ArgumentException("more than one chunk", nameof(entries));
        chunk.ToArray().CopyTo(c);
        "ElfChnk\0"u8.CopyTo(c);
        foreach (int at in new[] { 8, 24 }) BinaryPrimitives.WriteInt64LittleEndian(c[at..], first);                      // first record: number, identifier
        foreach (int at in new[] { 16, 32 }) BinaryPrimitives.WriteInt64LittleEndian(c[at..], first + entries.Count - 1);  // last record
        BinaryPrimitives.WriteInt32LittleEndian(c[40..], 128);
        BinaryPrimitives.WriteInt32LittleEndian(c[44..], last);
        BinaryPrimitives.WriteInt32LittleEndian(c[48..], free);
        for (int i = 0; i < strings.Length; i++) BinaryPrimitives.WriteInt32LittleEndian(c[(128 + i * 4)..], strings[i]);
        for (int i = 0; i < templates.Length; i++) BinaryPrimitives.WriteInt32LittleEndian(c[(384 + i * 4)..], templates[i]);
        Seal(c);
    }

    private static void Event(Markup m) => m.Element("Event", [("xmlns", m.Text("http://schemas.microsoft.com/win/2004/08/events/event"))],
        () => m.Element("System", [],
            () => m.Element("Provider", [("Name", m.Text(Provider)), ("Guid", m.Text(Template))]),
            () => m.Element("EventID", [], m.Value(0, U16)),
            () => m.Element("Version", [], m.Value(1, U8)),
            () => m.Element("Level", [], m.Value(2, U8)),
            () => m.Element("Keywords", [], m.Value(3, Hex64)),
            () => m.Element("TimeCreated", [("SystemTime", m.Value(4, FileTimeValue))]),
            () => m.Element("EventRecordID", [], m.Value(5, U64)),
            () => m.Element("Correlation", []),
            () => m.Element("Execution", [("ProcessID", m.Value(6, U32)), ("ThreadID", m.Value(7, U32))]),
            () => m.Element("Channel", [], m.Text(Channel)),
            () => m.Element("Computer", [], m.Text(Computer)),
            () => m.Element("Security", [])),
        () => m.Element("EventData", [], [.. Names.Select((n, i) => (Action)(() => m.Element("Data", [("Name", m.Text(n))], m.Value(8 + i, EvtxTestLog.Text))))]));

    /// <summary>Binary XML. A name is written where it is first used and found again through its offset.</summary>
    private sealed class Markup(Bytes o, Dictionary<string, int> names, int[] strings)
    {
        public Action Text(string text) => () => o.Add([0x05, EvtxTestLog.Text]).U16(text.Length).Add(Encoding.Unicode.GetBytes(text));

        /// <summary>A place for a value of the record; an attribute or element without its value stays empty.</summary>
        public Action Value(int index, byte kind) => () => o.Add([0x0E]).U16(index).Add([kind]);

        public void Element(string name, (string Name, Action Value)[] attributes, params Action[] content)
        {
            o.Add([(byte)(attributes.Length > 0 ? 0x41 : 0x01)]).U16(0xFFFF);
            o.Sized(() =>
            {
                Name(name);
                if (attributes.Length > 0)
                    o.Sized(() =>
                    {
                        for (int i = 0; i < attributes.Length; i++)
                        {
                            o.Add([(byte)(i < attributes.Length - 1 ? 0x46 : 0x06)]);
                            Name(attributes[i].Name);
                            attributes[i].Value();
                        }
                    });
                if (content.Length == 0) { o.Add([0x03]); return; }
                o.Add([0x02]);
                foreach (var part in content) part();
                o.Add([0x04]);
            });
        }

        private void Name(string name)
        {
            if (names.TryGetValue(name, out int known)) { o.U32(known); return; }
            int at = names[name] = o.Length + 4;
            uint hash = 0;
            foreach (char c in name) hash = unchecked(hash * 65599 + c);
            ushort h = (ushort)hash;
            o.U32(at).U32(strings[h % 64]).U16(h).U16(name.Length).Add(Encoding.Unicode.GetBytes(name)).U16(0);
            strings[h % 64] = at;
        }
    }

    private sealed class Bytes
    {
        private readonly List<byte> _bytes = [];
        public int Length => _bytes.Count;
        public Bytes Add(ReadOnlySpan<byte> bytes) { _bytes.AddRange(bytes); return this; }
        public Bytes U16(int v) => Add(BitConverter.GetBytes(unchecked((ushort)v)));
        public Bytes U32(int v) => Add(BitConverter.GetBytes(v));
        public Bytes U64(ulong v) => Add(BitConverter.GetBytes(v));
        public void Set(int at, int value) { var b = BitConverter.GetBytes(value); for (int i = 0; i < 4; i++) _bytes[at + i] = b[i]; }

        /// <summary>A length (4 bytes) and what it counts.</summary>
        public void Sized(Action content)
        {
            int at = Length;
            U32(0);
            content();
            Set(at, Length - at - 4);
        }

        public byte[] ToArray() => [.. _bytes];
    }
}
