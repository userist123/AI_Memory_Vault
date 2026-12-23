using System.Buffers.Binary;
using System.IO.Hashing;

namespace LogAnalyzer.Dfir.IO;

public sealed record EvtxChunkInfo(int Index, bool Valid, string Problem, long FirstRecordId, long LastRecordId)
{
    /// <summary>How many records the header of the chunk counts, by the log's own numbers (offsets 8 and 16); 0 = it says that it has none, -1 = numbers no chunk can have.</summary>
    public long Named { get; init; }

    /// <summary>Where the records of the chunk are, found as the readers find them: whole records, one right after the other, up to the free space.</summary>
    public IReadOnlyList<ushort> Records { get; init; } = [];

    /// <summary>The chunk says that it keeps no checksums (flag 4): Windows reads it, but nothing shows whether it was changed after it was written.</summary>
    public bool NoChecksums { get; init; }

    /// <summary>Whole records behind the last one that the header counts, each with the number after the one before it: how many, and the number of the first.</summary>
    public int Uncounted { get; init; }
    public long UncountedFrom { get; init; }

    /// <summary>
    /// The <see cref="Uncounted"/> records go on from the last one that is counted: a log that was open when it was copied, or a changed one. Older numbers are what is
    /// left from the time before, when the log went round and used the chunk again: in every such log, so they are counted and not called hidden.
    /// </summary>
    public bool Hidden { get; init; }

    /// <summary>The number of the last record found in the chunk, the hidden ones too; null = none was found.</summary>
    internal long? LastFound { get; init; }

    /// <summary>Damaged, so left out of the repaired copy. A chunk that was never used, or that waits to be used next, is empty and not damaged.</summary>
    public bool Damaged => !Valid && !Problem.StartsWith(EvtxRepair.EmptyChunk, StringComparison.Ordinal);
}

public sealed record EvtxRepairResult(string OutputPath, int TotalChunks, int KeptChunks, IReadOnlyList<EvtxChunkInfo> Chunks)
{
    public IEnumerable<EvtxChunkInfo> Dropped => Chunks.Where(c => !c.Valid);

    /// <summary>The chunks of the copy, in its order; each keeps the number it has in the original.</summary>
    public IReadOnlyList<EvtxChunkInfo> Kept => Chunks.Where(c => c.Valid).Take(KeptChunks).ToList();
}

/// <summary>
/// Recovers a damaged .evtx: the Windows event log API refuses the whole file when one chunk is corrupt.
/// The file is a 4 KiB header followed by independent 64 KiB chunks, each with its own CRC32 checksums and its own
/// string/template tables, so valid chunks can be copied into a new file with a rebuilt header. Original
/// EventRecordIDs are kept, so the hole left by dropped chunks remains visible. The source file is never modified.
/// </summary>
public static class EvtxRepair
{
    internal const string EmptyChunk = "chunk gol";
    private const int FileHeaderSize = 4096, ChunkSize = 65536, ChunkHeaderSize = 512, RecordMinSize = 28;
    private const uint RecordMagic = 0x2A2A, NoChecksumsFlag = 4;
    private const string UncountedRecords = "înregistrări care se află în fișier, dar antetul nu le mai numără";
    private static readonly byte[] FileMagic = "ElfFile\0"u8.ToArray();
    private static readonly byte[] ChunkMagic = "ElfChnk\0"u8.ToArray();
    private static readonly byte[] RecordStart = [0x2A, 0x2A, 0, 0];

    /// <summary>Checks every chunk, reading the log one 64 KiB chunk at a time (never the whole file into memory: research backlog #4).</summary>
    public static IReadOnlyList<EvtxChunkInfo> Inspect(string path)
    {
        var list = new List<EvtxChunkInfo>();
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 16, FileOptions.SequentialScan);
        if (fs.Length < FileHeaderSize) return list;
        fs.Position = FileHeaderSize;
        var chunk = new byte[ChunkSize];
        for (int i = 0; ReadFull(fs, chunk); i++) list.Add(CheckChunk(chunk, i, list.LastOrDefault()?.LastFound));
        return list;
    }

    private static bool ReadFull(Stream s, byte[] buffer)
    {
        int got = 0;
        while (got < buffer.Length) { int n = s.Read(buffer, got, buffer.Length - got); if (n == 0) return false; got += n; }
        return true;
    }

    /// <summary>Writes a copy without the invalid chunks, streaming chunk by chunk; the source is opened read-only and never changed.</summary>
    public static EvtxRepairResult Repair(string sourcePath, string outputPath)
    {
        using var src = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 16, FileOptions.SequentialScan);
        var header = new byte[FileHeaderSize];
        if (src.Length < FileHeaderSize || !ReadFull(src, header) || !header.AsSpan(0, 8).SequenceEqual(FileMagic))
            throw new InvalidDataException("Nu este un fișier EVTX (antet ElfFile absent).");

        // First pass: which chunks are valid (only their offsets are kept in memory).
        var chunks = new List<EvtxChunkInfo>();
        var kept = new List<long>();
        var buf = new byte[ChunkSize];
        for (int i = 0; ReadFull(src, buf); i++)
        {
            var info = CheckChunk(buf, i, chunks.LastOrDefault()?.LastFound);
            chunks.Add(info);
            if (info.Valid) kept.Add(FileHeaderSize + (long)i * ChunkSize);
        }
        if (kept.Count == 0) throw new InvalidDataException("Niciun chunk EVTX valid nu poate fi recuperat.");
        // The header stores the chunk count in 16 bits.
        if (kept.Count > ushort.MaxValue) kept = kept.Take(ushort.MaxValue).ToList();

        long lastKeptChunk = kept.Count - 1;
        long nextRecordId = chunks.Where(c => c.Valid).Max(c => c.LastRecordId) + 1;
        BinaryPrimitives.WriteInt64LittleEndian(header.AsSpan(8), 0);                       // first chunk number
        BinaryPrimitives.WriteInt64LittleEndian(header.AsSpan(16), lastKeptChunk);          // last chunk number
        BinaryPrimitives.WriteInt64LittleEndian(header.AsSpan(24), nextRecordId);           // next record identifier
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(42), (ushort)kept.Count);    // number of chunks
        // flags: not dirty, not full; whether the log keeps checksums stays as it was
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(120), BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(120)) & NoChecksumsFlag);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(124), Crc32.HashToUInt32(header.AsSpan(0, 120)));

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputPath))!);
        using (var fs = new FileStream(outputPath, FileMode.Create, FileAccess.Write))
        {
            fs.Write(header);
            foreach (var off in kept)
            {
                src.Position = off;
                if (!ReadFull(src, buf)) throw new InvalidDataException("Jurnalul EVTX s-a scurtat în timpul reparării.");
                fs.Write(buf, 0, ChunkSize);
            }
        }
        return new EvtxRepairResult(outputPath, chunks.Count, kept.Count, chunks);
    }

    /// <summary>What the chunks show that is not damage: a header that counts other records than the chunk has. Null = every header agrees with its chunk.</summary>
    public static string? Miscounted(IReadOnlyList<EvtxChunkInfo> chunks)
    {
        var wrong = chunks.Where(c => c.Valid && c.Named != c.Records.Count).ToList();
        return wrong.Count == 0 ? null : $"{Analysis.AntiForensics.MiscountedChunksMarker}: {wrong.Count} (" + Named(wrong, c =>
            $"#{c.Index}: {(c.Named < 0 ? "numerele din antet sunt imposibile" : $"antetul numără {c.Named}")}, chunk-ul are {Language.RoText.Count(c.Records.Count, "înregistrare", "înregistrări")}") + ")";
    }

    /// <summary>Null = the log keeps checksums everywhere.</summary>
    public static string? Unchecked(IReadOnlyList<EvtxChunkInfo> chunks)
    {
        int without = chunks.Count(c => c.Valid && c.NoChecksums);
        return without == 0 ? null : $"{Analysis.AntiForensics.NoChecksumsMarker} în {without} din {chunks.Count(c => c.Valid)} chunk-uri: nu se poate verifica dacă înregistrările au fost schimbate după scriere";
    }

    /// <summary>Null = no chunk has a record that goes on from those its header counts. The marker of the check for a corrupt log stands in the text, so that check does not call the log whole.</summary>
    public static string? Hidden(IReadOnlyList<EvtxChunkInfo> chunks)
    {
        var hidden = chunks.Where(c => c.Hidden).ToList();
        return hidden.Count == 0 ? null : $"{UncountedRecords}: {hidden.Sum(c => (long)c.Uncounted)} (" + Named(hidden, c =>
            $"#{c.Index}: RecordID {c.UncountedFrom}" + (c.Uncounted > 1 ? $"–{c.UncountedFrom + c.Uncounted - 1}" : ""))
            + $"); înregistrările acelea nu au fost citite (antet care se oprește prea devreme sau {Analysis.AntiForensics.HiddenRecordsMarker})";
    }

    private static string Named(List<EvtxChunkInfo> chunks, Func<EvtxChunkInfo, string> name) =>
        string.Join("; ", chunks.Take(20).Select(name)) + (chunks.Count > 20 ? $" și încă {chunks.Count - 20}" : "");

    /// <summary>The rules of the engine (LogAnalyzer.Motor/src/container.rs): the two must agree about every chunk.</summary>
    /// <param name="before">The number of the last record found in the chunk before this one; null = not known.</param>
    private static EvtxChunkInfo CheckChunk(ReadOnlySpan<byte> c, int index, long? before)
    {
        if (!c[..8].SequenceEqual(ChunkMagic))
            return new EvtxChunkInfo(index, false, c.IndexOfAnyExcept((byte)0) < 0 ? $"{EmptyChunk} (nealocat)" : "semnătură ElfChnk absentă", 0, 0);
        long firstId = BinaryPrimitives.ReadInt64LittleEndian(c[24..]);
        long lastId = BinaryPrimitives.ReadInt64LittleEndian(c[32..]);
        uint freeOffset = BinaryPrimitives.ReadUInt32LittleEndian(c[48..]);
        uint recordsCrc = BinaryPrimitives.ReadUInt32LittleEndian(c[52..]);
        uint headerCrc = BinaryPrimitives.ReadUInt32LittleEndian(c[124..]);
        bool noChecksums = (BinaryPrimitives.ReadUInt32LittleEndian(c[120..]) & NoChecksumsFlag) != 0;

        var crc = new Crc32();
        crc.Append(c[..120]);
        crc.Append(c[128..ChunkHeaderSize]);
        if (!noChecksums && crc.GetCurrentHashAsUInt32() != headerCrc) return new EvtxChunkInfo(index, false, "CRC antet chunk invalid", firstId, lastId);
        if (freeOffset < ChunkHeaderSize || freeOffset > ChunkSize) return new EvtxChunkInfo(index, false, "offset spațiu liber invalid", firstId, lastId);
        // Windows prepares the chunk it will write next: a good header, no record numbers, nothing behind it, or in a log that goes round the records of the time before.
        // Its records checksum is not one yet (0 or 0xFFFFFFFF).
        bool empty = freeOffset == ChunkHeaderSize, prepared = empty && firstId == -1 && lastId == -1;
        const string Nothing = $"{EmptyChunk} (pregătit pentru scriere)";
        if (prepared && c[ChunkHeaderSize..].IndexOfAnyExcept((byte)0) < 0) return new EvtxChunkInfo(index, false, Nothing, 0, 0);
        long first = BinaryPrimitives.ReadInt64LittleEndian(c[8..]), last = BinaryPrimitives.ReadInt64LittleEndian(c[16..]);
        var (from, uncounted) = Behind(c, (int)freeOffset);
        if (prepared && uncounted == 0) return new EvtxChunkInfo(index, false, "marcat gol, dar cu date după antet", firstId, lastId);
        // older than the number written next, or than the chunk before this one: what the log has already written over in its order. A log cannot go on from before + 1 with old records
        if (prepared && from != before + 1 && (from < first || from <= before)) return new EvtxChunkInfo(index, false, Nothing, 0, 0) { Uncounted = uncounted, UncountedFrom = from };
        if (!prepared && !noChecksums && Crc32.HashToUInt32(c[ChunkHeaderSize..(int)freeOffset]) != recordsCrc)
            return new EvtxChunkInfo(index, false, "CRC înregistrări invalid (date modificate sau corupte)", firstId, lastId);
        var places = Places(c, (int)freeOffset);
        long? counted = places.Count == 0 ? null : Number(c, places[^1]);
        // an empty chunk whose numbers are wiped out counts none; a header that counts more than its chunk has is named for that (Miscounted)
        long named = empty && uncounted > 0 && first <= 0 && last <= 0 ? 0 : Count(first, last);
        bool hidden = uncounted > 0 && named == places.Count && (empty || from == counted + 1);
        return new EvtxChunkInfo(index, true, "", firstId, lastId)
        {
            Named = named, Records = places, NoChecksums = noChecksums, Uncounted = uncounted, UncountedFrom = from, Hidden = hidden, LastFound = hidden ? from + uncounted - 1 : counted,
        };
    }

    /// <summary>
    /// The whole records behind the free offset whose numbers follow one another. Behind a header that counts none they are looked for in the whole chunk, because the first
    /// can be spoiled; behind counted records only right after them, because the rest of a chunk that was used before is full of old records.
    /// </summary>
    private static (long From, int Count) Behind(ReadOnlySpan<byte> c, int free)
    {
        int at = free;
        while (free == ChunkHeaderSize && Whole(c, at, ChunkSize) == 0)
        {
            int next = c[(at + 1)..].IndexOf(RecordStart);
            if (next < 0) return (0, 0);
            at += 1 + next;
        }
        long from = 0;
        int count = 0;
        for (int size; (size = Whole(c, at, ChunkSize)) > 0 && (count == 0 || Number(c, at) == from + count); at += size, count++)
            if (count == 0) from = Number(c, at);
        return (from, count);
    }

    /// <summary>From the first and the last number: a chunk that has no record yet names no last one.</summary>
    private static long Count(long first, long last) =>
        last == -1 || (first > 0 && last == first - 1) ? 0 : first >= 0 && last >= first && last - first < (ChunkSize - ChunkHeaderSize) / RecordMinSize ? last - first + 1 : -1;

    private static List<ushort> Places(ReadOnlySpan<byte> c, int end)
    {
        var places = new List<ushort>();
        for (int at = ChunkHeaderSize, size; (size = Whole(c, at, end)) > 0; at += size) places.Add((ushort)at);
        return places;
    }

    /// <summary>The size of the whole record at this place: its signature, and the same size at both of its ends. 0 = there is none.</summary>
    private static int Whole(ReadOnlySpan<byte> c, int at, int end)
    {
        if (end - at < RecordMinSize || BinaryPrimitives.ReadUInt32LittleEndian(c[at..]) != RecordMagic) return 0;
        uint size = BinaryPrimitives.ReadUInt32LittleEndian(c[(at + 4)..]);
        return size < RecordMinSize || size > end - at || BinaryPrimitives.ReadUInt32LittleEndian(c[(at + (int)size - 4)..]) != size ? 0 : (int)size;
    }

    private static long Number(ReadOnlySpan<byte> c, int at) => BinaryPrimitives.ReadInt64LittleEndian(c[(at + 8)..]);
}
