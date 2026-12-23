using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;

namespace LogAnalyzer.Infrastructure.Services
{
    /// <summary>The columns of a table of rows and what each is for; the names are those of the layout of version 1.0.0, one row per event, whose rows are taken over.</summary>
    /// <param name="Few">The columns with few different values.</param>
    /// <param name="Text">The long text a search looks in.</param>
    /// <param name="Shown">The texts that are only shown.</param>
    /// <param name="Severity">The column of <paramref name="Few"/> the severity filter compares.</param>
    /// <param name="Searched">The columns of <paramref name="Few"/> a search looks in besides the text and the number.</param>
    /// <param name="Xml">The place in <paramref name="Shown"/> of the XML whose fields a search looks in too; -1 = there is none.</param>
    internal sealed record BlockColumns(string Table, string Time, string? Number, string[] Few, string Text, string[] Shown, string Severity, string[] Searched, int Xml = -1);

    /// <summary>What a page asks for. Null, or no number, = no such filter; <paramref name="Since"/> is the oldest instant (UTC ticks).</summary>
    internal sealed record BlockFilter(string? Text, IReadOnlyList<string>? Severities, IReadOnlyCollection<int> Numbers, long Since)
    {
        /// <summary>The filter without its time: rows are in order of time, so the time only shortens the list.</summary>
        public string? Key { get; } = Text is null && Severities is null && Numbers.Count == 0 ? null
            : string.Join('\u0001', Severities is null ? "*" : string.Join('\u0002', Severities), string.Join(',', Numbers), Text is null ? "" : "=" + Text);
    }

    /// <summary>The database was emptied (an import, a case) while it was read: what was read belongs to nothing any more, the read has to start again.</summary>
    internal sealed class DataReplacedException : Exception;

    /// <summary>
    /// The events or the timeline, in blocks (<see cref="RowBlocks"/>) that are only ever added. The heads of the blocks stay in memory, so counts, order and filters need no read
    /// and a search reads only the packed texts, on several threads. Every read sees one state of the database; one that changed is read again from the first new block.
    /// </summary>
    internal sealed partial class BlockTable(BlockColumns columns, Func<SqliteConnection> open, WriteTurn writing)
    {
        /// <summary>A row in memory is the place of its block times 256 plus its place in the block: the order in which rows were saved.</summary>
        private sealed class BlockSet(long dataSet, BlockHead[] blocks)
        {
            private readonly Lazy<int[]> _order = new(() => NewestFirst(blocks));
            public long DataSet => dataSet;
            public BlockHead[] Blocks => blocks;
            public int Rows { get; } = blocks.Sum(b => b.Ticks.Length);
            /// <summary>All rows as the pages show them: the newest first, of the same instant the one saved last first.</summary>
            public int[] Order => _order.Value;
            public long Ticks(int row) => blocks[row >> 8].Ticks[row & 255];
        }

        private readonly string _heads = columns.Table + "Heads", _texts = columns.Table + "Texts", _shown = columns.Table + "Shown";
        private readonly int _severity = Array.IndexOf(columns.Few, columns.Severity);
        private readonly int[] _searched = [.. columns.Searched.Select(c => Array.IndexOf(columns.Few, c))];
        private readonly object _gate = new();
        private readonly List<(BlockSet Set, string Key, int[] Rows, int[]? Each)> _found = [];
        private BlockSet? _known;
        private long _older;

        /// <summary>Rows of the older layout still to be taken over by the read that is doing it now; 0 = none does.</summary>
        public long Older => Interlocked.Read(ref _older);

        /// <summary>The statements that make the table anew, empty.</summary>
        public string CreateSql => string.Concat(new[] { _heads, _texts, _shown }.Take(columns.Shown.Length == 0 ? 2 : 3)
            .Select(t => $"DROP TABLE IF EXISTS {t}; CREATE TABLE {t} (No INTEGER PRIMARY KEY, Body BLOB NOT NULL); "));

        /// <summary>The condition "some row is in the blocks".</summary>
        public string HoldsRowsSql => $"EXISTS (SELECT 1 FROM {_heads})";

        // ---- reading

        public int Count(BlockFilter filter, CancellationToken stop)
        {
            var set = Current(stop);
            return filter.Key is null && filter.Since == 0 ? set.Rows : Since(set, Find(set, filter, stop), filter.Since);
        }

        public BlockRow[] Page(BlockFilter filter, int limit, int offset, CancellationToken stop)
        {
            var set = Current(stop);
            var found = Find(set, filter, stop);
            int count = Since(set, found, filter.Since), from = Math.Clamp(offset, 0, count);
            var page = new BlockRow[Math.Clamp(limit, 0, count - from)];
            var blocks = Enumerable.Range(0, page.Length).GroupBy(i => found[from + i] >> 8).ToArray();   // each block is unpacked once
            ForEach(set, blocks.Length, stop, (i, parts) =>
            {
                var head = set.Blocks[blocks[i].Key];
                using var text = new RowBlocks.Unpacked(parts.Read(_texts, head.No));
                using var rest = new RowBlocks.Unpacked(columns.Shown.Length == 0 ? NoContent : parts.Read(_shown, head.No));
                var texts = new RowBlocks.TextColumns(text.Content, head.Ticks.Length, 1);
                var others = new RowBlocks.TextColumns(rest.Content, head.Ticks.Length, columns.Shown.Length);
                foreach (var at in blocks[i]) page[at] = RowBlocks.Row(head, found[from + at] & 255, text.Content, texts, rest.Content, others);
            });
            return page;
        }

        private static readonly byte[] NoContent = new byte[5];

        /// <summary>How many different values a column with few values has. „necunoscută” (a table that names no station) and nothing are not values.</summary>
        public int Different(string column, CancellationToken stop) =>
            Current(stop).Blocks.SelectMany(b => b.Names[Array.IndexOf(columns.Few, column)]).Distinct(StringComparer.Ordinal).Count(Named);

        internal static bool Named(string? value) => !string.IsNullOrEmpty(value) && value != "necunoscută";

        private BlockSet Current(CancellationToken stop)
        {
            using var connection = open();
            TakeOver(connection, stop);
            using var transaction = connection.BeginTransaction(deferred: true);
            var dataSet = DataSet(connection);
            BlockSet? known;
            lock (_gate) known = _known?.DataSet == dataSet ? _known : null;
            var added = new List<BlockHead>();
            var names = new Dictionary<string, string>(StringComparer.Ordinal);
            using (var command = connection.CreateCommand())
            {
                command.CommandText = $"SELECT No, Body FROM {_heads} WHERE No > $last ORDER BY No";
                command.Parameters.AddWithValue("$last", known is { Blocks.Length: > 0 } ? known.Blocks[^1].No : 0);
                using var reader = command.ExecuteReader();
                while (reader.Read())
                {
                    stop.ThrowIfCancellationRequested();
                    added.Add(RowBlocks.Head(reader.GetInt64(0), (byte[])reader[1], columns.Few.Length, names));
                }
            }
            if (known is not null && added.Count == 0) return known;
            var set = new BlockSet(dataSet, [.. known?.Blocks ?? [], .. added]);
            lock (_gate)
            {
                _known = set;
                _found.Clear();
            }
            return set;
        }

        private static long DataSet(SqliteConnection connection)
        {
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT Id FROM DataSet";
            return Convert.ToInt64(command.ExecuteScalar());
        }

        private static int[] NewestFirst(BlockHead[] blocks)
        {
            var times = new long[blocks.Sum(b => b.Ticks.Length)];
            var rows = new int[times.Length];
            int n = 0;
            var sorted = true;
            for (var b = 0; b < blocks.Length; b++)
                for (var r = 0; r < blocks[b].Ticks.Length; r++, n++)
                {
                    (times[n], rows[n]) = (blocks[b].Ticks[r], b << 8 | r);
                    sorted &= n == 0 || times[n - 1] <= times[n];
                }
            if (!sorted)
            {
                Array.Sort(times, rows);
                // the sort mixes the rows of the same instant
                for (int from = 0, to; from < n; from = to)
                {
                    for (to = from + 1; to < n && times[to] == times[from];) to++;
                    if (to - from > 1) Array.Sort(rows, from, to - from);
                }
            }
            Array.Reverse(rows);
            return rows;
        }

        /// <summary>How many of the rows, the newest first, are not older than the instant.</summary>
        private static int Since(BlockSet set, int[] rows, long since)
        {
            int from = 0, to = rows.Length;
            while (from < to)
            {
                var middle = (from + to) / 2;
                if (set.Ticks(rows[middle]) >= since) from = middle + 1; else to = middle;
            }
            return from;
        }

        /// <summary>The rows that pass the filter, whatever their time, in the order of the pages. The last few answers are kept: a page asks for the count, then for each of its pages.</summary>
        private int[] Find(BlockSet set, BlockFilter filter, CancellationToken stop)
        {
            if (filter.Key is not { } key) return set.Order;
            lock (_gate)
                if (_found.Find(f => ReferenceEquals(f.Set, set) && f.Key == key).Rows is { } known) return known;

            var text = filter.Text is null ? null : new LikePattern(filter.Text);
            var numbers = filter.Numbers.Count == 0 ? null : filter.Numbers.ToHashSet();
            var severities = filter.Severities?.ToHashSet(StringComparer.Ordinal);
            var bits = new ulong[set.Blocks.Length * 4];
            ForEach(set, set.Blocks.Length, stop, (b, parts) =>
            {
                var head = set.Blocks[b];
                Span<bool> pass = stackalloc bool[RowBlocks.MaxRows], hit = stackalloc bool[RowBlocks.MaxRows];
                hit.Clear();
                // what the head decides: the filters, and the text where it is the number or a value the head holds
                var severe = severities is null ? null : head.Names[_severity].Select(severities.Contains).ToArray();
                bool[][]? named = text is null ? null : [.. _searched.Select(c => head.Names[c].Select(parts.Matches(text)).ToArray())];
                bool any = false, open = false;
                for (var r = 0; r < head.Ticks.Length; r++)
                {
                    pass[r] = (numbers is null || numbers.Contains(head.Numbers[r])) && (severe is null || head.Codes[_severity][r] is var s and > 0 && severe[s - 1]);
                    if (!pass[r]) continue;
                    any = true;
                    if (named is null) { hit[r] = true; continue; }
                    for (var c = 0; c < named.Length && !hit[r]; c++) hit[r] = head.Codes[_searched[c]][r] is var code and > 0 && named[c][code - 1];
                    if (!hit[r] && columns.Number is not null) hit[r] = parts.Matches(text!, head.Numbers[r]);
                    open |= !hit[r];
                }
                if (!any) return;
                if (open)
                {
                    using var part = new RowBlocks.Unpacked(parts.Read(_texts, head.No));
                    var texts = new RowBlocks.TextColumns(part.Content, head.Ticks.Length, 1);
                    using var folded = new FoldedTexts(part.Content, texts.Starts(0), texts.Lengths(0));
                    text!.Mark(folded, hit);
                    open = false;
                    for (var r = 0; r < head.Ticks.Length && !open; r++) open = pass[r] && !hit[r];
                }
                if (open && columns.Xml >= 0)
                {
                    stop.ThrowIfCancellationRequested();
                    using var part = new RowBlocks.Unpacked(parts.Read(_shown, head.No));
                    var texts = new RowBlocks.TextColumns(part.Content, head.Ticks.Length, columns.Shown.Length);
                    using var folded = new FoldedTexts(part.Content, texts.Starts(columns.Xml), texts.Lengths(columns.Xml));
                    text!.MarkFields(folded, pass, hit);
                }
                for (var r = 0; r < head.Ticks.Length; r++)
                    if (pass[r] && hit[r]) bits[b * 4 + (r >> 6)] |= 1UL << (r & 63);
            });

            var found = new int[bits.Sum(BitOperations.PopCount)];
            var n = 0;
            if (found.Length > 0)
                foreach (var row in set.Order)
                    if ((bits[row >> 6] >> (row & 63) & 1) != 0) found[n++] = row;
            lock (_gate)
            {
                if (_found.Count == 4) _found.RemoveAt(0);
                if (ReferenceEquals(_known, set)) _found.Add((set, key, found, null));
            }
            return found;
        }

        // ---- several threads

        /// <summary>One processor stays free for the window.</summary>
        private static readonly int Threads = Math.Clamp(Environment.ProcessorCount - 1, 1, 8);

        /// <summary>
        /// Does the work for every block, each thread with its own connection. The first connection to the file makes the index of its -wal and the last one removes it, and each keeps
        /// every other out for that moment: the threads open one after another and all is closed after the last has finished, so they never wait for each other.
        /// </summary>
        private void ForEach(BlockSet set, int count, CancellationToken stop, Action<int, Parts> work)
        {
            var opening = new object();
            var parts = new Parts[Math.Clamp(count / 4, 1, Threads)];
            for (var thread = 0; thread < parts.Length; thread++) parts[thread] = new Parts(() => { lock (opening) return open(); }, set.DataSet);
            try
            {
                Share(count, parts.Length, (i, thread) =>
                {
                    stop.ThrowIfCancellationRequested();
                    work(i, parts[thread]);
                });
            }
            finally { foreach (var part in parts) part.Dispose(); }
        }

        /// <summary>
        /// Does <paramref name="work"/> (which number, which thread) for every number below <paramref name="count"/>, on this thread and on others made for it: the shared ones may all be
        /// held by a collection or an import, and Parallel.For would wait for them. The first failure ends it and is thrown as it was, after the last thread has finished.
        /// </summary>
        internal static void Share(int count, int threads, Action<int, int> work)
        {
            var next = -1;
            Exception? failure = null;
            void Run(int thread)
            {
                try
                {
                    for (int i; (i = Interlocked.Increment(ref next)) < count;) work(i, thread);
                }
                catch (Exception ex)
                {
                    Interlocked.CompareExchange(ref failure, ex, null);
                    Volatile.Write(ref next, count);
                }
            }
            var others = new List<Task>();
            try
            {
                for (var thread = 1; thread < threads; thread++)
                {
                    var number = thread;
                    others.Add(Task.Factory.StartNew(() => Run(number), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default));
                }
                Run(0);
            }
            finally { Task.WaitAll([.. others]); }
            if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
        }

        /// <summary>What one thread reads: the parts of blocks, in one state of the database, from its first read on.</summary>
        private sealed class Parts(Func<SqliteConnection> open, long dataSet) : IDisposable
        {
            private readonly Dictionary<string, SqliteCommand> _commands = [];
            private readonly Dictionary<string, bool> _matches = new(StringComparer.Ordinal);
            private readonly Dictionary<int, bool> _numbers = [];
            private SqliteConnection? _connection;
            private SqliteTransaction? _transaction;

            // few different values, asked for in every block
            public Func<string, bool> Matches(LikePattern text) => value =>
            {
                if (!_matches.TryGetValue(value, out var hit)) _matches.Add(value, hit = text.Matches(value));
                return hit;
            };

            public bool Matches(LikePattern text, int number)
            {
                if (!_numbers.TryGetValue(number, out var hit)) _numbers.Add(number, hit = text.Matches(number.ToString(System.Globalization.CultureInfo.InvariantCulture)));
                return hit;
            }

            public byte[] Read(string table, long no)
            {
                if (_connection is null)
                {
                    _connection = open();
                    _transaction = _connection.BeginTransaction(deferred: true);
                    if (DataSet(_connection) != dataSet) throw new DataReplacedException();
                }
                if (!_commands.TryGetValue(table, out var command))
                {
                    _commands.Add(table, command = _connection.CreateCommand());
                    command.CommandText = $"SELECT Body FROM {table} WHERE No = $no";
                    command.Parameters.Add("$no", SqliteType.Integer);
                }
                command.Parameters[0].Value = no;
                return command.ExecuteScalar() as byte[] ?? throw new InvalidDataException($"lipsește un bloc de rânduri ({table}, {no})");
            }

            public void Dispose()
            {
                foreach (var command in _commands.Values) command.Dispose();
                _transaction?.Dispose();
                _connection?.Dispose();
            }
        }

        // ---- writing

        /// <summary>Adds rows in one transaction: all of them or none. One thread at a time writes.</summary>
        public void Save(IEnumerable<BlockRow> rows)
        {
            var blocks = Pack(rows.Select(RowBlocks.WithShortNames));
            DatabaseService.StoreUndisturbed(() =>
            {
                using var connection = open();
                TakeOver(connection, CancellationToken.None);   // what is there already is older
                DatabaseService.InTransaction(connection, () => { Add(connection, blocks); DatabaseService.KeepAsWhole(connection); });
            });
        }

        private static PackedBlock[] Pack(IEnumerable<BlockRow> rows)
        {
            var blocks = RowBlocks.Split(rows).ToArray();   // on the thread of the caller, whose rows may be made while they are read
            var packed = new PackedBlock[blocks.Length];
            Share(blocks.Length, Math.Min(blocks.Length, Threads), (i, _) => packed[i] = RowBlocks.Pack(blocks[i]));
            return packed;
        }

        private void Add(SqliteConnection connection, IReadOnlyCollection<PackedBlock> blocks)
        {
            using var last = connection.CreateCommand();
            last.CommandText = $"SELECT ifnull(max(No), 0) FROM {_heads}";
            var no = Convert.ToInt64(last.ExecuteScalar());
            foreach (var (table, part) in new (string, Func<PackedBlock, byte[]>)[] { (_heads, b => b.Head), (_texts, b => b.Text), (_shown, b => b.Shown) })
            {
                if (table == _shown && columns.Shown.Length == 0) continue;
                using var insert = connection.CreateCommand();
                insert.CommandText = $"INSERT INTO {table} (No, Body) VALUES ($no, $body)";
                var number = insert.Parameters.Add("$no", SqliteType.Integer);
                var body = insert.Parameters.Add("$body", SqliteType.Blob);
                var at = no;
                foreach (var block in blocks)
                {
                    (number.Value, body.Value) = (++at, part(block));
                    insert.ExecuteNonQuery();
                }
            }
        }

        // ---- the older layout

        private const int OlderAtOnce = 8 * RowBlocks.MaxRows;

        /// <summary>
        /// Takes over the rows that a version with one row per event left in its table, some thousand in a transaction: packed, unpacked and compared, added, deleted there. At any
        /// moment a row is in exactly one of the two places, so an interruption loses nothing and the next read goes on from there; the freed pages take the new blocks, so
        /// the file does not grow. The read waits for it: a page that showed the part already done would look complete.
        /// </summary>
        private void TakeOver(SqliteConnection connection, CancellationToken stop)
        {
            try
            {
                while (OlderRowsLeft(connection) is > 0 and var left)
                {
                    Interlocked.Exchange(ref _older, left);
                    stop.ThrowIfCancellationRequested();
                    writing.WriteInBetween(() => TakeOverSome(connection));
                }
            }
            finally { Interlocked.Exchange(ref _older, 0); }
        }

        /// <summary>How many rows of the older layout the database still holds.</summary>
        public long OlderRowsLeft(SqliteConnection connection)
        {
            using var command = connection.CreateCommand();
            command.CommandText = $"SELECT (SELECT max(Id) FROM {columns.Table}) - (SELECT min(Id) FROM {columns.Table}) + 1";   // no gaps: they are saved in one go and taken over from the first on
            return command.ExecuteScalar() is long left ? left : 0;
        }

        private void TakeOverSome(SqliteConnection connection)
        {
            // the rows stay in the database, so SQLCipher does not have to write zeros where they lay (a third of the time); compacting gives those pages back
            DatabaseService.Execute(connection, "PRAGMA secure_delete = OFF");
            DatabaseService.InTransaction(connection, () =>
            {
                // asked again where nobody else writes: rows that came after the database was opened may be those of another set, which never go beside what the blocks hold
                if (!DatabaseService.IsCurrent(connection)) throw new DataReplacedException();
                var (rows, last) = OlderRows(connection);
                var blocks = Pack(rows);
                var at = 0;
                foreach (var block in blocks)
                    foreach (var row in RowBlocks.Rows(block, columns.Few.Length, columns.Shown.Length))
                        if (!row.SameAs(rows[at++])) throw new InvalidDataException($"un rând nu a putut fi trecut la formatul acestei versiuni ({columns.Table}, {last - rows.Count + at}); rândurile vechi au rămas neschimbate");
                Add(connection, blocks);
                DatabaseService.Execute(connection, $"DELETE FROM {columns.Table} WHERE Id <= {last}");
                DatabaseService.KeepOlderTables(connection);
            });
        }

        private (List<BlockRow> Rows, long Last) OlderRows(SqliteConnection connection)
        {
            using var command = connection.CreateCommand();
            command.CommandText = $"SELECT * FROM {columns.Table} ORDER BY Id LIMIT {OlderAtOnce}";
            using var reader = command.ExecuteReader();
            int id = reader.GetOrdinal("Id"), time = reader.GetOrdinal(columns.Time), text = reader.GetOrdinal(columns.Text), number = columns.Number is null ? -1 : reader.GetOrdinal(columns.Number);
            int[] few = [.. columns.Few.Select(reader.GetOrdinal)], shown = [.. columns.Shown.Select(reader.GetOrdinal)];
            string? Text(int column) => reader.IsDBNull(column) ? null : reader.GetString(column);
            var rows = new List<BlockRow>(OlderAtOnce);
            long last = 0;
            while (reader.Read())
            {
                last = reader.GetInt64(id);
                rows.Add(RowBlocks.WithShortNames(new BlockRow(StoredTime.ToUtc(StoredTime.Read(Text(time))).Ticks, number < 0 ? 0 : reader.GetInt32(number), [.. few.Select(Text)], Text(text), [.. shown.Select(Text)])));
            }
            return (rows, last);
        }
    }
}
