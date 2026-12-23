using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace LogAnalyzer.Infrastructure.Services
{
    internal sealed partial class BlockTable
    {
        /// <summary>
        /// A page of the rows that pass the filter, all of them put in the order of a column first. The heads in memory hold what every column is sorted by, so nothing is read for it:
        /// the values get their rank, then the rows are laid out rank after rank. Rows of the same rank stay as they were, the newest first.
        /// </summary>
        /// <param name="column">A column with few different values; -1 = the number; null = the time.</param>
        /// <param name="names">The order of the values of such a column, the lowest first.</param>
        public BlockRow[] Page(BlockFilter filter, int? column, bool descending, IComparer<string>? names, int limit, int offset, CancellationToken stop)
        {
            var set = Current(stop);
            var found = Find(set, filter, stop);
            var count = Since(set, found, filter.Since);
            return At(set, InOrder(set, found.AsSpan(0, count), column, descending, names, stop), limit, offset, stop);
        }

        private int[] InOrder(BlockSet set, ReadOnlySpan<int> newestFirst, int? column, bool descending, IComparer<string>? names, CancellationToken stop)
        {
            if (column is not { } by)
            {
                var byTime = newestFirst.ToArray();
                if (!descending) Array.Reverse(byTime);
                return byTime;
            }
            var ranks = new int[newestFirst.Length];
            int different;
            if (by < 0)
            {
                var numbers = new HashSet<int>();
                foreach (var row in newestFirst) numbers.Add(set.Blocks[row >> 8].Numbers[row & 255]);
                var rank = Ranks(numbers, Comparer<int>.Default, descending);
                for (var i = 0; i < ranks.Length; i++) ranks[i] = rank[set.Blocks[newestFirst[i] >> 8].Numbers[newestFirst[i] & 255]];
                different = numbers.Count;
            }
            else
            {
                var values = set.Blocks.SelectMany(b => b.Names[by]).Where(n => !string.IsNullOrWhiteSpace(n)).ToHashSet(StringComparer.Ordinal);
                var rank = Ranks(values, names ?? StringComparer.OrdinalIgnoreCase, descending);
                stop.ThrowIfCancellationRequested();
                var ofBlock = set.Blocks.Select(b => Array.ConvertAll(b.Names[by], n => rank.TryGetValue(n, out var known) ? known : values.Count)).ToArray();
                for (var i = 0; i < ranks.Length; i++)
                    ranks[i] = set.Blocks[newestFirst[i] >> 8].Codes[by][newestFirst[i] & 255] is var code and > 0 ? ofBlock[newestFirst[i] >> 8][code - 1] : values.Count;   // no value: last
                different = values.Count;
            }
            stop.ThrowIfCancellationRequested();
            var next = new int[different + 2];
            foreach (var rank in ranks) next[rank + 1]++;
            for (var i = 1; i < next.Length; i++) next[i] += next[i - 1];
            var sorted = new int[ranks.Length];
            for (var i = 0; i < ranks.Length; i++) sorted[next[ranks[i]]++] = newestFirst[i];
            return sorted;
        }

        /// <summary>Values the comparer takes for the same (two spellings of a station) share a rank, so the time decides between their rows.</summary>
        private static Dictionary<T, int> Ranks<T>(IEnumerable<T> values, IComparer<T> order, bool descending) where T : notnull
        {
            var sorted = values.ToList();
            sorted.Sort(order);
            if (descending) sorted.Reverse();
            var ranks = new Dictionary<T, int>(sorted.Count);
            var rank = 0;
            for (var i = 0; i < sorted.Count; i++)
            {
                if (i > 0 && order.Compare(sorted[i - 1], sorted[i]) != 0) rank = i;
                ranks.Add(sorted[i], rank);
            }
            return ranks;
        }

        /// <summary>The rows at these places of the list, read and unpacked; each block once.</summary>
        private BlockRow[] At(BlockSet set, int[] rows, int limit, int offset, CancellationToken stop)
        {
            var from = Math.Clamp(offset, 0, rows.Length);
            var page = new BlockRow[Math.Clamp(limit, 0, rows.Length - from)];
            var blocks = Enumerable.Range(0, page.Length).GroupBy(i => rows[from + i] >> 8).ToArray();
            ForEach(set, blocks.Length, stop, (i, parts) =>
            {
                var head = set.Blocks[blocks[i].Key];
                using var text = new RowBlocks.Unpacked(parts.Read(_texts, head.No));
                using var rest = new RowBlocks.Unpacked(columns.Shown.Length == 0 ? NoContent : parts.Read(_shown, head.No));
                var texts = new RowBlocks.TextColumns(text.Content, head.Ticks.Length, 1);
                var others = new RowBlocks.TextColumns(rest.Content, head.Ticks.Length, columns.Shown.Length);
                foreach (var at in blocks[i]) page[at] = RowBlocks.Row(head, rows[from + at] & 255, text.Content, texts, rest.Content, others);
            });
            return page;
        }
    }
}
