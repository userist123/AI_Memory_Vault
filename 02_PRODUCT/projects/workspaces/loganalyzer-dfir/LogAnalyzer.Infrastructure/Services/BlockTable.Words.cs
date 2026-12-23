using System;
using System.Buffers;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Threading;

namespace LogAnalyzer.Infrastructure.Services
{
    /// <summary>What is looked for by words: a row is found when it holds one form of every word.</summary>
    /// <param name="Stored">For each word, the forms looked for in all that is stored of a row.</param>
    /// <param name="Shown">For each word, the forms looked for in the line made for a row.</param>
    /// <param name="Line">Makes that line; null = the table has none.</param>
    internal sealed record BlockWords(string[][] Stored, string[][] Shown, Func<BlockRow, string>? Line)
    {
        /// <summary>How many of the rows that pass the filters hold each word; null = not asked for.</summary>
        public int[]? Each { get; init; }

        /// <summary>No filter by text has such a key: those begin with a severity or with „*”.</summary>
        public string Key { get; } = "\u0004" + string.Join('\u0005', Stored.Select(f => string.Join('\u0006', f))) + "\u0004" + string.Join('\u0005', Shown.Select(f => string.Join('\u0006', f))) + "\u0004";
    }

    internal sealed partial class BlockTable
    {
        public int Count(BlockFilter filter, BlockWords words, CancellationToken stop)
        {
            var set = Current(stop);
            return Since(set, Find(set, filter, words, stop), filter.Since);
        }

        /// <summary>A page of the rows that hold the words, in the order of a column as <see cref="Page(BlockFilter, int?, bool, IComparer{string}?, int, int, CancellationToken)"/> gives it.</summary>
        public BlockRow[] Page(BlockFilter filter, BlockWords words, int? column, bool descending, IComparer<string>? names, int limit, int offset, CancellationToken stop)
        {
            var set = Current(stop);
            var found = Find(set, filter, words, stop);
            return At(set, InOrder(set, found.AsSpan(0, Since(set, found, filter.Since)), column, descending, names, stop), limit, offset, stop);
        }

        private int[] Find(BlockSet set, BlockFilter filter, BlockWords words, CancellationToken stop)
        {
            var key = words.Key + filter.Key + (words.Each is null ? "" : "\u0004each");
            var each = words.Each is null ? null : new int[words.Each.Length];
            lock (_gate)
                if (_found.Find(f => ReferenceEquals(f.Set, set) && f.Key == key) is { Rows: { } known } kept)
                {
                    kept.Each?.CopyTo(words.Each!, 0);
                    return known;
                }

            LikePattern[][] stored = [.. words.Stored.Select(f => f.Select(t => new LikePattern(t)).ToArray())], shown = [.. words.Shown.Select(f => f.Select(t => new LikePattern(t)).ToArray())];
            // a number holds only digits
            LikePattern[][] digits = [.. words.Stored.Select((f, w) => stored[w].Where((_, i) => f[i].All(char.IsAsciiDigit)).ToArray())];
            var numbers = filter.Numbers.Count == 0 ? null : filter.Numbers.ToHashSet();
            var severities = filter.Severities?.ToHashSet(StringComparer.Ordinal);
            var ofNames = new ConcurrentDictionary<(LikePattern, string), bool>();      // few different values, asked for in every block
            var ofNumbers = new ConcurrentDictionary<(LikePattern, int), bool>();
            var bits = new ulong[set.Blocks.Length * 4];
            ForEach(set, set.Blocks.Length, stop, (b, parts) =>
            {
                var head = set.Blocks[b];
                var rows = head.Ticks.Length;
                var severe = severities is null ? null : head.Names[_severity].Select(severities.Contains).ToArray();
                bool[] pass = new bool[rows], open = new bool[rows];
                for (var r = 0; r < rows; r++) pass[r] = (numbers is null || numbers.Contains(head.Numbers[r])) && (severe is null || head.Codes[_severity][r] is var s and > 0 && severe[s - 1]);
                if (!pass.Contains(true)) return;
                var hits = new bool[stored.Length][];
                bool StillOpen()
                {
                    var any = false;
                    for (var r = 0; r < rows; r++) any |= open[r] = pass[r] && Array.Exists(hits, h => !h[r]);
                    return any;
                }

                // what the head holds
                for (var w = 0; w < hits.Length; w++)
                {
                    var hit = hits[w] = new bool[rows];
                    foreach (var column in _searched)
                    {
                        bool[] named = [.. head.Names[column].Select(n => stored[w].Any(p => ofNames.GetOrAdd((p, n), static k => k.Item1.Matches(k.Item2))))];
                        for (var r = 0; r < rows; r++) hit[r] |= head.Codes[column][r] is var code and > 0 && named[code - 1];
                    }
                    if (columns.Number is not null && digits[w].Length > 0)
                        for (var r = 0; r < rows; r++)
                            hit[r] |= Array.Exists(digits[w], p => ofNumbers.GetOrAdd((p, head.Numbers[r]), static k => k.Item1.Matches(k.Item2.ToString(CultureInfo.InvariantCulture))));
                }

                using var text = new RowBlocks.Unpacked(parts.Read(_texts, head.No));
                var texts = new RowBlocks.TextColumns(text.Content, rows, 1);
                // a search folds the texts where they lie; the line is made of what they were
                var ownText = words.Line is null ? null : ArrayPool<byte>.Shared.Rent(text.Content.Length);
                byte[]? ownRest = null;
                try
                {
                    if (ownText is not null) text.Content.CopyTo(ownText);
                    using (var folded = new FoldedTexts(text.Content, texts.Starts(0), texts.Lengths(0)))
                        for (var w = 0; w < hits.Length; w++)
                            foreach (var form in stored[w]) form.Mark(folded, hits[w]);

                    if (StillOpen() && columns.Shown.Length > 0)
                    {
                        stop.ThrowIfCancellationRequested();
                        using var rest = new RowBlocks.Unpacked(parts.Read(_shown, head.No));
                        var others = new RowBlocks.TextColumns(rest.Content, rows, columns.Shown.Length);
                        if (ownText is not null)
                        {
                            ownRest = ArrayPool<byte>.Shared.Rent(rest.Content.Length);
                            rest.Content.CopyTo(ownRest);
                        }
                        if (columns.Xml >= 0)
                            using (var folded = new FoldedTexts(rest.Content, others.Starts(columns.Xml), others.Lengths(columns.Xml)))
                                for (var w = 0; w < hits.Length; w++)
                                    foreach (var form in stored[w]) form.MarkFields(folded, open, hits[w]);

                        if (ownText is not null && StillOpen())
                        {
                            stop.ThrowIfCancellationRequested();
                            var lines = new ArrayBufferWriter<byte>(rows * 128);
                            int[] starts = new int[rows], lengths = new int[rows];
                            for (var r = 0; r < rows; r++)
                            {
                                starts[r] = lines.WrittenCount;
                                lengths[r] = open[r] ? (int)Encoding.UTF8.GetBytes(words.Line!(RowBlocks.Row(head, r, ownText, texts, ownRest, others)), lines) : -1;
                                lines.Write([(byte)0]);      // so that what is found never runs from one line into the next
                            }
                            using var folded = new FoldedTexts(lines.WrittenSpan.ToArray(), starts, lengths);
                            for (var w = 0; w < hits.Length; w++)
                                foreach (var form in shown[w]) form.Mark(folded, hits[w]);
                        }
                    }
                }
                finally
                {
                    if (ownText is not null) ArrayPool<byte>.Shared.Return(ownText);
                    if (ownRest is not null) ArrayPool<byte>.Shared.Return(ownRest);
                }
                StillOpen();
                if (each is not null)
                    for (var w = 0; w < each.Length; w++)
                        Interlocked.Add(ref each[w], Enumerable.Range(0, rows).Count(r => pass[r] && hits[w][r]));
                for (var r = 0; r < rows; r++)
                    if (pass[r] && !open[r]) bits[b * 4 + (r >> 6)] |= 1UL << (r & 63);
            });

            var found = new int[bits.Sum(BitOperations.PopCount)];
            var n = 0;
            if (found.Length > 0)
                foreach (var row in set.Order)
                    if ((bits[row >> 6] >> (row & 63) & 1) != 0) found[n++] = row;
            lock (_gate)
            {
                if (_found.Count == 4) _found.RemoveAt(0);
                if (ReferenceEquals(_known, set)) _found.Add((set, key, found, each));
            }
            each?.CopyTo(words.Each!, 0);
            return found;
        }
    }
}
