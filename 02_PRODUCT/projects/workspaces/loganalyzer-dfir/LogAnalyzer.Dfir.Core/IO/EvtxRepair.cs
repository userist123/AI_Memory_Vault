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

    /// <summary>Whole records behind the last one that the header counts: how many, and the lowest and the highest number they have.</summary>
    public int Uncounted { get; init; }
    public long UncountedFrom { get; init; }
    internal long UncountedTo { get; init; }

    /// <summary>
    /// The <see cref="Uncounted"/> records are not what a full log leaves behind when it goes round: a log that was open when it was copied, or a changed one. What is left from
    /// the time before is older than every record that the log still counts, and the chunk prepared to be used next goes on from the newest one (<see cref="EvtxRepair"/> looks
    /// at the whole file for that): such records are said too (<see cref="EvtxRepair.Older"/>), but not called hidden.
    /// </summary>
    public bool Hidden { get; init; }

    /// <summary>The records left from the time before; they are the <see cref="Uncounted"/> ones when none is hidden.</summary>
    internal EvtxLeft Old { get; init; }

    /// <summary>The header says that the chunk is empty and waits to be used next; <see cref="Next"/> = the number of the record that will be written first.</summary>
    internal bool Prepared { get; init; }
    internal long Next { get; init; }

    /// <summary>The records that the header counts: the lowest and the highest number in the records themselves, and the last one by the log's own count (offset 16). Null = it counts none.</summary>
    internal (long Lowest, long Highest, long LastNumber)? Counted { get; init; }

    /// <summary>Damaged, so left out of the repaired copy. A chunk that was never used, or that waits to be used next, is empty and not damaged.</summary>
    public bool Damaged => !Valid && !Problem.StartsWith(EvtxRepair.EmptyChunk, StringComparison.Ordinal);
}

/// <summary>Records that no header counts: how many, their lowest and their highest number. Windows counts from 1: what is there with a number below that is counted, but gives no number (0 = none of them has one).</summary>
internal readonly record struct EvtxLeft(int Count, long From, long To)
{
    public EvtxLeft With(long number) => number <= 0 ? this with { Count = Count + 1 }
        : From == 0 ? new(Count + 1, number, number) : new(Count + 1, Math.Min(From, number), Math.Max(To, number));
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
    private const string NeverUsed = $"{EmptyChunk} (nealocat)", WaitsToBeUsed = $"{EmptyChunk} (pregătit pentru scriere)";
    private const int FileHeaderSize = 4096, ChunkSize = 65536, ChunkHeaderSize = 512, RecordMinSize = 28;
    private const uint RecordMagic = 0x2A2A, NoChecksumsFlag = 4;
    private const string UncountedRecords = "înregistrări care se află în fișier, dar antetul nu le mai numără";
    private const string WithoutNumber = "fără un RecordID posibil";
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
        byte[] chunk = new byte[ChunkSize], before = new byte[ChunkSize];
        for (int i = 0; ReadFull(fs, chunk); i++, (chunk, before) = (before, chunk)) list.Add(CheckChunk(chunk, i == 0 ? [] : before, i));
        JudgeWhatIsLeft(list);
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
        byte[] buf = new byte[ChunkSize], before = new byte[ChunkSize];
        for (int i = 0; ReadFull(src, buf); i++, (buf, before) = (before, buf)) chunks.Add(CheckChunk(buf, i == 0 ? [] : before, i));
        JudgeWhatIsLeft(chunks);
        foreach (var info in chunks) if (info.Valid) kept.Add(FileHeaderSize + (long)info.Index * ChunkSize);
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
            $"#{c.Index}: " + (c.UncountedFrom == 0 ? $"{c.Uncounted}, {WithoutNumber}"
                : c.UncountedTo - c.UncountedFrom + 1 != c.Uncounted ? $"{c.Uncounted} cu RecordID între {c.UncountedFrom} și {c.UncountedTo}"
                : $"RecordID {c.UncountedFrom}" + (c.Uncounted > 1 ? $"–{c.UncountedTo}" : "")))
            + $"); înregistrările acelea nu au fost citite (antet care se oprește prea devreme sau {Analysis.AntiForensics.HiddenRecordsMarker})";
    }

    /// <summary>
    /// Null = nothing is left from the time before the log went round. Otherwise it is always said, in every log: a full log of Windows has such records, but someone who calls the
    /// oldest chunk of a log „prepared”, with the right number, makes the same file.
    /// </summary>
    public static string? Older(IReadOnlyList<EvtxChunkInfo> chunks)
    {
        var old = chunks.Where(c => c.Old.Count > 0).Select(c => c.Old).ToList();
        if (old.Count == 0) return null;
        var numbered = old.Where(o => o.From > 0).ToList();
        return $"înregistrări vechi, rămase în fișier, pe care jurnalul nu le mai numără și care nu au fost citite: {Language.RoText.Number(old.Sum(o => (long)o.Count))} ("
            + (numbered.Count == 0 ? WithoutNumber : $"RecordID între {numbered.Min(o => o.From)} și {numbered.Max(o => o.To)}")
            + "); când un jurnal este plin, Windows scrie din nou de la începutul lui, peste cele mai vechi înregistrări";
    }

    private static string Named(List<EvtxChunkInfo> chunks, Func<EvtxChunkInfo, string> name) =>
        string.Join("; ", chunks.Take(20).Select(name)) + (chunks.Count > 20 ? $" și încă {chunks.Count - 20}" : "");

    /// <summary>
    /// The rules of the engine (LogAnalyzer.Motor/src/container.rs): the two must agree about the records that a chunk counts. What stands behind them is said only here
    /// (<see cref="JudgeWhatIsLeft"/>): the engine gives no record that the log does not count.
    /// </summary>
    /// <param name="before">The chunk before this one in the file; empty for the first.</param>
    private static EvtxChunkInfo CheckChunk(ReadOnlySpan<byte> c, ReadOnlySpan<byte> before, int index)
    {
        if (!c[..8].SequenceEqual(ChunkMagic))
            return new EvtxChunkInfo(index, false, c.IndexOfAnyExcept((byte)0) < 0 ? NeverUsed : "semnătură ElfChnk absentă", 0, 0);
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
        if (prepared && c[ChunkHeaderSize..].IndexOfAnyExcept((byte)0) < 0) return new EvtxChunkInfo(index, false, WaitsToBeUsed, 0, 0);
        long first = BinaryPrimitives.ReadInt64LittleEndian(c[8..]), last = BinaryPrimitives.ReadInt64LittleEndian(c[16..]);
        if (prepared && Behind(c, [], ChunkHeaderSize, null).New.Count == 0) return new EvtxChunkInfo(index, false, "marcat gol, dar cu date după antet", firstId, lastId);
        if (!prepared && !noChecksums && Crc32.HashToUInt32(c[ChunkHeaderSize..(int)freeOffset]) != recordsCrc)
            return new EvtxChunkInfo(index, false, "CRC înregistrări invalid (date modificate sau corupte)", firstId, lastId);
        var places = Places(c, (int)freeOffset);
        (long Lowest, long Highest)? counted = places.Count == 0 ? null : (long.MaxValue, long.MinValue);
        foreach (int at in places) counted = (Math.Min(counted!.Value.Lowest, Number(c, at)), Math.Max(counted.Value.Highest, Number(c, at)));
        var (left, old) = Behind(c, empty ? [] : before, (int)freeOffset, counted?.Highest);
        // an empty chunk whose numbers are wiped out counts none; a header that counts more than its chunk has is named for that (Miscounted)
        long named = empty && left.Count > 0 && first <= 0 && last <= 0 ? 0 : Count(first, last);
        return new EvtxChunkInfo(index, true, "", firstId, lastId)
        {
            Named = named, Records = places, NoChecksums = noChecksums, Uncounted = left.Count, UncountedFrom = left.From, UncountedTo = left.To, Old = old, Prepared = prepared, Next = first,
            Counted = counted is var (lowest, highest) ? (lowest, highest, last) : null,
        };
    }

    /// <summary>
    /// What the records behind the free space of the chunks are, with the whole file in view. A full log goes round over its oldest chunk. So what is left there is older than every
    /// record that the log still counts, and the chunk prepared to be used next comes right after the newest one and names the number after it. A header that says „prepared” over
    /// other records, or with another number, hides them, whatever its checksums: also when no chunk of the file counts a record any more.
    /// </summary>
    private static void JudgeWhatIsLeft(List<EvtxChunkInfo> chunks)
    {
        if (chunks.TrueForAll(c => c.Uncounted == 0 && c.Old.Count == 0)) return;
        var counted = chunks.Where(c => c.Valid).Select(c => c.Counted).OfType<(long Lowest, long Highest, long LastNumber)>().ToList();
        long oldest = counted.Count == 0 ? long.MinValue : counted.Min(r => r.Lowest), newest = counted.Count == 0 ? 0 : counted.Max(r => r.LastNumber);
        int lastUsed = chunks.FindLastIndex(c => c.Problem != NeverUsed);
        for (int i = 0; i < chunks.Count; i++)
        {
            var c = chunks[i];
            if (c.Uncounted == 0 && c.Old.Count == 0) continue;
            bool agrees = c.Named == c.Records.Count;           // otherwise the header is named for its count
            if (c.Prepared && c.UncountedTo < oldest && ComesAfter(chunks[i > 0 ? i - 1 : lastUsed], newest, c.Next))
                chunks[i] = new EvtxChunkInfo(i, false, WaitsToBeUsed, 0, 0)
                    { Uncounted = c.Uncounted, UncountedFrom = c.UncountedFrom, UncountedTo = c.UncountedTo, Old = new(c.Uncounted, c.UncountedFrom, c.UncountedTo) };
            else if (c.Uncounted > 0) chunks[i] = c with { Hidden = agrees, Old = agrees ? c.Old : default };
            else chunks[i] = c with { Uncounted = c.Old.Count, UncountedFrom = c.Old.From, UncountedTo = c.Old.To, Old = agrees ? c.Old : default };
        }
    }

    /// <summary>
    /// The number of a prepared chunk goes on from the chunk before it, which has the newest record of the file (also one that its header does not count yet). Of a damaged chunk
    /// that is not known: then no newer record may be counted.
    /// </summary>
    private static bool ComesAfter(EvtxChunkInfo before, long newest, long next) =>
        before.Damaged ? next > newest
        : before.Counted is { } last && last.LastNumber == newest && (next == newest + 1 || next == last.Highest + 1 || before.Hidden && next == newest + 1 + before.Uncounted);

    /// <summary>
    /// The whole records in the rest of the chunk: those with a number above the highest one that the header counts (all of them, when it counts none), and the others. They are looked
    /// for up to the end, not only at the free offset: one spoiled record would hide all that come after it. What stands at the same place in the chunk before, byte for byte, is
    /// the rest of a buffer that was written twice: it is judged there.
    /// </summary>
    private static (EvtxLeft New, EvtxLeft Old) Behind(ReadOnlySpan<byte> c, ReadOnlySpan<byte> before, int free, long? highest)
    {
        EvtxLeft left = default, old = default;
        for (int at = free; at <= ChunkSize - RecordMinSize;)
        {
            int size = Whole(c, at, ChunkSize);
            if (size > 0)
            {
                if (before.IsEmpty || !c.Slice(at, size).SequenceEqual(before.Slice(at, size)))
                    if (highest is null || Number(c, at) > highest) left = left.With(Number(c, at)); else old = old.With(Number(c, at));
                at += size;
            }
            else if (c[(at + 1)..].IndexOf(RecordStart) is var next and >= 0) at += 1 + next;
            else break;
        }
        return (left, old);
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
