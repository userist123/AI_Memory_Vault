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

    /// <summary>The chunk says that it is empty, but a whole record stands right after its header: a log that was open when it was copied, or a changed one.</summary>
    public bool Hidden { get; init; }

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
    private static readonly byte[] FileMagic = "ElfFile\0"u8.ToArray();
    private static readonly byte[] ChunkMagic = "ElfChnk\0"u8.ToArray();

    /// <summary>Checks every chunk, reading the log one 64 KiB chunk at a time (never the whole file into memory: research backlog #4).</summary>
    public static IReadOnlyList<EvtxChunkInfo> Inspect(string path)
    {
        var list = new List<EvtxChunkInfo>();
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 16, FileOptions.SequentialScan);
        if (fs.Length < FileHeaderSize) return list;
        fs.Position = FileHeaderSize;
        var chunk = new byte[ChunkSize];
        for (int i = 0; ReadFull(fs, chunk); i++) list.Add(CheckChunk(chunk, i));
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
            var info = CheckChunk(buf, i);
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

    /// <summary>Null = no chunk that calls itself empty has a record in it.</summary>
    public static string? Hidden(IReadOnlyList<EvtxChunkInfo> chunks)
    {
        var hidden = chunks.Where(c => c.Hidden).ToList();
        return hidden.Count == 0 ? null : $"{Analysis.AntiForensics.HiddenRecordsMarker}: {hidden.Count} ({Named(hidden, c => $"#{c.Index}")}); înregistrările acelea nu au fost citite";
    }

    private static string Named(List<EvtxChunkInfo> chunks, Func<EvtxChunkInfo, string> name) =>
        string.Join("; ", chunks.Take(20).Select(name)) + (chunks.Count > 20 ? $" și încă {chunks.Count - 20}" : "");

    /// <summary>The rules of the engine (LogAnalyzer.Motor/src/container.rs): the two must agree about every chunk.</summary>
    private static EvtxChunkInfo CheckChunk(ReadOnlySpan<byte> c, int index)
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
        // Windows prepares the chunk it will write next: a good header, no record numbers, nothing behind it. Its records checksum is not one yet (0 or 0xFFFFFFFF).
        bool prepared = freeOffset == ChunkHeaderSize && firstId == -1 && lastId == -1;
        if (prepared && c[ChunkHeaderSize..].IndexOfAnyExcept((byte)0) < 0) return new EvtxChunkInfo(index, false, $"{EmptyChunk} (pregătit pentru scriere)", 0, 0);
        if (!noChecksums && Crc32.HashToUInt32(c[ChunkHeaderSize..(int)freeOffset]) != recordsCrc)
            return new EvtxChunkInfo(index, false, prepared ? "marcat gol, dar cu date după antet" : "CRC înregistrări invalid (date modificate sau corupte)", firstId, lastId);
        return new EvtxChunkInfo(index, true, "", firstId, lastId)
        {
            Named = Count(BinaryPrimitives.ReadInt64LittleEndian(c[8..]), BinaryPrimitives.ReadInt64LittleEndian(c[16..])),
            Records = Places(c, (int)freeOffset), NoChecksums = noChecksums, Hidden = prepared && Places(c, ChunkSize).Count > 0,
        };
    }

    /// <summary>From the first and the last number: a chunk that has no record yet names no last one.</summary>
    private static long Count(long first, long last) =>
        last == -1 || (first > 0 && last == first - 1) ? 0 : first >= 0 && last >= first && last - first < (ChunkSize - ChunkHeaderSize) / RecordMinSize ? last - first + 1 : -1;

    private static List<ushort> Places(ReadOnlySpan<byte> c, int end)
    {
        var places = new List<ushort>();
        for (int at = ChunkHeaderSize; end - at >= RecordMinSize && BinaryPrimitives.ReadUInt32LittleEndian(c[at..]) == RecordMagic;)
        {
            uint size = BinaryPrimitives.ReadUInt32LittleEndian(c[(at + 4)..]);
            if (size < RecordMinSize || size > end - at || BinaryPrimitives.ReadUInt32LittleEndian(c[(at + (int)size - 4)..]) != size) break;
            places.Add((ushort)at);
            at += (int)size;
        }
        return places;
    }
}
