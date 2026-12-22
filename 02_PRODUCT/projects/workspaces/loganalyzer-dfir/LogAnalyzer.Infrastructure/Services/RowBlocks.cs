using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace LogAnalyzer.Infrastructure.Services
{
    /// <summary>A row of the events or of the timeline: its instant (UTC ticks), a number, the columns that hold few different values, the text that is searched and the texts that are only shown.</summary>
    internal readonly record struct BlockRow(long Ticks, int Number, string?[] Few, string? Text, string?[] Shown)
    {
        public bool SameAs(BlockRow other) => Ticks == other.Ticks && Number == other.Number && Text == other.Text && Few.AsSpan().SequenceEqual(other.Few) && Shown.AsSpan().SequenceEqual(other.Shown);
    }

    /// <summary>The three parts of a block, each packed on its own: a page opens all of them, a search only the text, a filter only the head.</summary>
    internal sealed record PackedBlock(int Rows, byte[] Head, byte[] Text, byte[] Shown);

    /// <summary>The head of a block, kept in memory: 15 bytes per row, so the order of the pages and the filters need no read.</summary>
    internal sealed record BlockHead(long No, long[] Ticks, int[] Numbers, string[][] Names, byte[][] Codes)
    {
        /// <summary>The value of a column with few different values; the code 0 is a missing value.</summary>
        public string? Few(int column, int row) => Codes[column][row] is var code and > 0 ? Names[column][code - 1] : null;
    }

    /// <summary>
    /// Rows of a log packed together. Every 4 KB read from the encrypted file cost a decryption, and the rows of a log repeat each other: a search that reads each row where it
    /// lies reads kilobytes per row, the packed texts of a block take tens of bytes per row. A packed part is a byte (1 = Brotli), the length of the content and the content.
    /// </summary>
    internal static class RowBlocks
    {
        /// <summary>So many that the values of a column in a block are numbered in one byte (0 = missing).</summary>
        public const int MaxRows = 255;
        /// <summary>Characters after which a block is closed with fewer rows: showing one row unpacks its block.</summary>
        private const int EnoughText = 1 << 20;
        private const int Prefix = 5;

        /// <summary>The longest value of a column with few different values. They stay in memory for every row, and no station, source or category has so long a name: only a crafted file.</summary>
        public const int LongestName = 1024;

        /// <summary>The row with such names cut; they follow its text whole, where a search finds them and the reader sees them.</summary>
        public static BlockRow WithShortNames(BlockRow row)
        {
            static bool IsLong(string? name) => name?.Length > LongestName;
            if (!Array.Exists(row.Few, IsLong)) return row;
            var whole = string.Join("\r\n", row.Few.Where(IsLong).Distinct());
            return row with { Few = [.. row.Few.Select(ShortName)], Text = (row.Text is null ? "" : row.Text + "\r\n") + "[texte tăiate în coloanele acestui rând, întregi] " + whole };
        }

        /// <summary>The name as a column holds it: a cut one says so, and by the start of its SHA-256 two different ones stay different.</summary>
        public static string? ShortName(string? name)
        {
            if (name is null || name.Length <= LongestName) return name;
            var mark = $"… [text tăiat: lungimea întreagă {name.Length}, amprenta {Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(name)), 0, 4)}]";
            var kept = LongestName - mark.Length;
            if (char.IsHighSurrogate(name[kept - 1])) kept--;
            return name[..kept] + mark;
        }

        public static IEnumerable<BlockRow[]> Split(IEnumerable<BlockRow> rows)
        {
            var block = new List<BlockRow>(MaxRows);
            long text = 0;
            foreach (var row in rows)
            {
                block.Add(row);
                text += row.Text?.Length ?? 0;
                foreach (var shown in row.Shown) text += shown?.Length ?? 0;
                if (block.Count < MaxRows && text < EnoughText) continue;
                yield return [.. block];
                block.Clear();
                text = 0;
            }
            if (block.Count > 0) yield return [.. block];
        }

        public static PackedBlock Pack(BlockRow[] rows)
        {
            var part = new ArrayBufferWriter<byte>(1 << 16);
            PutHead(part, rows);
            var head = Packed(part.WrittenSpan);
            part.ResetWrittenCount();
            PutTexts(part, [.. rows.Select(r => r.Text)]);
            var text = Packed(part.WrittenSpan);
            part.ResetWrittenCount();
            for (var c = 0; c < rows[0].Shown.Length; c++) PutTexts(part, [.. rows.Select(r => r.Shown[c])]);
            return new PackedBlock(rows.Length, head, text, Packed(part.WrittenSpan));
        }

        /// <summary>All rows of a block, for the check that nothing changed when it was packed.</summary>
        public static BlockRow[] Rows(PackedBlock block, int few, int shown)
        {
            var head = Head(0, block.Head, few, []);
            using var text = new Unpacked(block.Text);
            using var rest = new Unpacked(block.Shown);
            var texts = new TextColumns(text.Content, block.Rows, 1);
            var others = new TextColumns(rest.Content, block.Rows, shown);
            var rows = new BlockRow[block.Rows];
            for (var r = 0; r < rows.Length; r++) rows[r] = Row(head, r, text.Content, texts, rest.Content, others);
            return rows;
        }

        public static BlockRow Row(BlockHead head, int row, ReadOnlySpan<byte> text, TextColumns texts, ReadOnlySpan<byte> rest, TextColumns others)
        {
            var few = new string?[head.Codes.Length];
            for (var c = 0; c < few.Length; c++) few[c] = head.Few(c, row);
            var shown = new string?[others.Count];
            for (var c = 0; c < shown.Length; c++) shown[c] = others.Text(rest, c, row);
            return new BlockRow(head.Ticks[row], head.Numbers[row], few, texts.Text(text, 0, row), shown);
        }

        // ---- the head: number of rows, times, numbers, then for each column its different values and a byte per row

        private static void PutHead(ArrayBufferWriter<byte> to, BlockRow[] rows)
        {
            to.Write([(byte)rows.Length]);
            PutNumbers(to, [.. rows.Select(r => r.Ticks)], 8);
            PutNumbers(to, [.. rows.Select(r => (long)r.Number)], 4);
            for (var c = 0; c < rows[0].Few.Length; c++)
            {
                var names = new List<string?>();
                var known = new Dictionary<string, byte>(StringComparer.Ordinal);
                var codes = new byte[rows.Length];
                for (var r = 0; r < rows.Length; r++)
                {
                    if (rows[r].Few[c] is not { } value) continue;
                    if (!known.TryGetValue(value, out var code)) { names.Add(value); known.Add(value, code = (byte)names.Count); }
                    codes[r] = code;
                }
                to.Write([(byte)names.Count]);
                PutTexts(to, names);
                to.Write(codes);
            }
        }

        /// <param name="names">The texts already met in other blocks, so that a name is in memory once.</param>
        public static BlockHead Head(long no, byte[] packed, int few, Dictionary<string, string> names)
        {
            using var part = new Unpacked(packed);
            ReadOnlySpan<byte> content = part.Content;
            int rows = content[0], at = 1;
            var ticks = new long[rows];
            Numbers(content, ref at, 8, ticks);
            var wide = new long[rows];
            Numbers(content, ref at, 4, wide);
            var columns = new string[few][];
            var codes = new byte[few][];
            for (var c = 0; c < few; c++)
            {
                int count = content[at++];
                var texts = new TextColumns(content, count, 1, at);
                columns[c] = new string[count];
                for (var i = 0; i < count; i++)
                {
                    var name = texts.Text(content, 0, i)!;
                    if (!names.TryGetValue(name, out var same)) names.Add(name, same = name);
                    columns[c][i] = same;
                }
                codes[c] = content.Slice(texts.End, rows).ToArray();
                if (codes[c].Max() > count) throw Damaged();
                at = texts.End + rows;
            }
            return new BlockHead(no, ticks, [.. wide.Select(n => (int)n)], columns, codes);
        }

        // numbers byte by byte: first all the lowest bytes, last all the highest, which are nearly always the same
        private static void PutNumbers(ArrayBufferWriter<byte> to, long[] numbers, int bytes)
        {
            var span = to.GetSpan(numbers.Length * bytes);
            for (int b = 0, at = 0; b < bytes; b++)
                foreach (var number in numbers) span[at++] = (byte)(number >> (8 * b));
            to.Advance(numbers.Length * bytes);
        }

        private static void Numbers(ReadOnlySpan<byte> content, ref int at, int bytes, long[] numbers)
        {
            for (var b = 0; b < bytes; b++)
                for (var i = 0; i < numbers.Length; i++) numbers[i] |= (long)content[at++] << (8 * b);
        }

        // ---- texts: the lengths (0 = missing, else 1 + the length), then the texts, each closed by a NUL so that a match never runs from one into the next

        private static void PutTexts(ArrayBufferWriter<byte> to, IReadOnlyList<string?> texts)
        {
            PutNumbers(to, [.. texts.Select(t => t is null ? 0L : 1 + Encoding.UTF8.GetByteCount(t))], 4);
            foreach (var text in texts)
            {
                if (text is not null) Encoding.UTF8.GetBytes(text, to);
                to.Write([(byte)0]);
            }
        }

        /// <summary>Where the texts of a part lie, column after column.</summary>
        internal sealed class TextColumns
        {
            private readonly int _rows;
            private readonly int[] _starts, _lengths;

            public TextColumns(ReadOnlySpan<byte> content, int rows, int columns, int at = 0)
            {
                (_rows, Count) = (rows, columns);
                (_starts, _lengths) = (new int[rows * columns], new int[rows * columns]);
                var sizes = new long[rows];
                for (var c = 0; c < columns; c++)
                {
                    Array.Clear(sizes);
                    Numbers(content, ref at, 4, sizes);
                    for (var r = 0; r < rows; r++)
                    {
                        _starts[c * rows + r] = at;
                        _lengths[c * rows + r] = (int)sizes[r] - 1;
                        at = checked(at + (int)Math.Max(sizes[r], 1));
                    }
                }
                if (at > content.Length) throw Damaged();
                End = at;
            }

            public int Count { get; }
            /// <summary>The place after the last text.</summary>
            public int End { get; }
            public ReadOnlySpan<int> Starts(int column) => _starts.AsSpan(column * _rows, _rows);
            /// <summary>Below 0: no text.</summary>
            public ReadOnlySpan<int> Lengths(int column) => _lengths.AsSpan(column * _rows, _rows);

            public string? Text(ReadOnlySpan<byte> content, int column, int row) =>
                _lengths[column * _rows + row] is var length and >= 0 ? Encoding.UTF8.GetString(content.Slice(_starts[column * _rows + row], length)) : null;
        }

        // ---- packing

        private static byte[] Packed(ReadOnlySpan<byte> content)
        {
            var room = ArrayPool<byte>.Shared.Rent(Prefix + content.Length);
            try
            {
                // quality 1: ten to twenty times smaller already, at the speed at which the file is written
                var smaller = BrotliEncoder.TryCompress(content, room.AsSpan(Prefix, content.Length), out var length, 1, 20);
                if (!smaller) { content.CopyTo(room.AsSpan(Prefix)); length = content.Length; }
                room[0] = smaller ? (byte)1 : (byte)0;
                BinaryPrimitives.WriteInt32LittleEndian(room.AsSpan(1), content.Length);
                return room.AsSpan(0, Prefix + length).ToArray();
            }
            finally { ArrayPool<byte>.Shared.Return(room); }
        }

        /// <summary>The content of a part, in a buffer that goes back to the pool.</summary>
        internal readonly struct Unpacked : IDisposable
        {
            private readonly byte[] _buffer;
            private readonly int _length;

            public Unpacked(byte[] packed)
            {
                if (packed.Length < Prefix) throw Damaged();
                _length = BinaryPrimitives.ReadInt32LittleEndian(packed.AsSpan(1));
                var data = packed.AsSpan(Prefix);
                if (_length < 0 || (packed[0] == 0 && data.Length != _length)) throw Damaged();
                _buffer = ArrayPool<byte>.Shared.Rent(_length);
                if (packed[0] == 0) data.CopyTo(_buffer);
                else if (!BrotliDecoder.TryDecompress(data, _buffer.AsSpan(0, _length), out var written) || written != _length)
                {
                    ArrayPool<byte>.Shared.Return(_buffer);
                    throw Damaged();
                }
            }

            public Span<byte> Content => _buffer.AsSpan(0, _length);
            public void Dispose() => ArrayPool<byte>.Shared.Return(_buffer);
        }

        private static InvalidDataException Damaged() => new("un bloc de rânduri este deteriorat");
    }
}
