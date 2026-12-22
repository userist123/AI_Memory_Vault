using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;

namespace LogAnalyzer.Infrastructure
{
    /// <summary>A record that is in the log and cannot be read; the next one may be fine.</summary>
    internal sealed class UnreadableRecordException(Exception cause) : Exception(cause.Message, cause);

    /// <summary>One reader over a whole log, standing before its first record. One thread uses it.</summary>
    internal interface ILogReader<T> : IDisposable where T : class
    {
        /// <summary>Stands before the record at this position of the log (0 = the first).</summary>
        void Seek(long position);
        /// <summary>The next record, prepared; null at the end of the log. <see cref="UnreadableRecordException"/> = that one cannot be read.</summary>
        T? Read();
        /// <summary>What tells the next record from every other, without preparing it; null at the end of the log.</summary>
        string? ReadMark();
    }

    /// <summary>How a log is divided between readers.</summary>
    internal static class LogParts
    {
        /// <summary>Records in a part.</summary>
        public const int Size = 1000;
        /// <summary>More records than this in a row that cannot be read end the reading of the file.</summary>
        public const int MostErrorsInARow = 1000;
        private const int MostReaders = 4;

        /// <summary>
        /// Readers at once: a processor is left for the writing and the window, and a log is not given more readers than it has parts. <paramref name="announced"/> = the records its
        /// chunks announce, 0 = not known. Windows formats the description of a record on one processor, so this is the number the customer run measures (LARGE-LOG lines).
        /// </summary>
        public static int Readers(int processors, long announced = 0)
        {
            var readers = Math.Clamp(processors - 1, 1, MostReaders);
            return announced > 0 ? (int)Math.Min(readers, (announced + Size - 1) / Size) : readers;
        }
    }

    /// <summary>
    /// Reads a log with several readers at once and gives exactly the records one reader gives, in the same order. A reader takes the next part of the log by its position; before it
    /// reads the part it looks at the record in front of it, which has to be the last one of the part before, so that the parts join is seen for each of them and never assumed.
    /// What is read ahead is bounded: two parts for a reader. Whatever is not a whole part that joins (a record that cannot be read, a position that is not there, a reader that fails)
    /// ends the division: ONE reader goes through the log from its first record, passes over what was given and goes on from there, with the rules of a single reader.
    /// </summary>
    internal sealed class PartedLog<T>(Func<ILogReader<T>> open, Func<T, string> markOf, string name, int readers, int partSize = LogParts.Size) where T : class
    {
        private sealed class Part
        {
            public List<T> Records { get; } = [];
            /// <summary>The mark of the record in front of the part; null for the first part.</summary>
            public string? Before { get; set; }
            /// <summary>The log ends in this part.</summary>
            public bool Last { get; set; }
            /// <summary>The part was not read to its end.</summary>
            public bool Broken { get; set; }
        }

        /// <summary>Records that could not be read, so far.</summary>
        public int Unreadable { get; private set; }

        public IEnumerable<T> Records()
        {
            long given = 0;
            string mark = "";
            using (var team = new Team(this))
                for (long number = 0; ; number++)
                {
                    var part = team.Take(number);
                    if (part.Broken || (number > 0 && (mark.Length == 0 || part.Before != mark))) break;
                    if (part.Records.Count > 0) mark = markOf(part.Records[^1]);
                    foreach (var record in part.Records) { given++; yield return record; }
                    if (part.Last) yield break;
                }
            foreach (var record in Alone(given, mark)) yield return record;
        }

        private IEnumerable<T> Alone(long given, string mark)
        {
            using var reader = open();
            int errorsInARow = 0;
            for (long passed = 0; ;)
            {
                T? record = null;
                string? seen = null;
                try
                {
                    if (passed < given) seen = reader.ReadMark(); else record = reader.Read();
                    errorsInARow = 0;
                }
                catch (UnreadableRecordException)
                {
                    // A corrupt record must not end the file: count it and continue with the next one.
                    Unreadable++;
                    if (++errorsInARow > LogParts.MostErrorsInARow) throw new InvalidDataException($"Prea multe înregistrări ilizibile consecutive în {name}.");
                    continue;
                }
                if (passed < given)
                {
                    // records that are not the ones already given would be missing or there twice, and nobody would see it
                    if (seen is null || (++passed == given && seen != mark))
                        throw new InvalidDataException($"{name} nu dă aceleași înregistrări la a doua citire; s-au păstrat primele {given}, restul fișierului nu a fost citit.");
                    continue;
                }
                if (record is null) yield break;
                yield return record;
            }
        }

        /// <summary>The readers, each on a thread of its own for the whole reading: a reader of Windows keeps the texts of the providers it has opened.</summary>
        private sealed class Team : IDisposable
        {
            private readonly PartedLog<T> _log;
            private readonly object _gate = new();
            private readonly Dictionary<long, Part> _ready = [];
            private readonly List<Thread> _threads = [];
            private readonly int _ahead;
            private long _next, _taken;     // the part that is read next; how many were given
            private bool _over;             // no further part is begun: the log ended, a part broke, or nobody wants the rest
            private volatile bool _left;    // nobody wants the rest

            public Team(PartedLog<T> log)
            {
                _log = log;
                var readers = Math.Max(1, log.ReaderCount);
                _ahead = 2 * readers;
                var (culture, texts) = (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture);   // Windows gives the descriptions in the language of the thread that asks
                for (int i = 0; i < readers; i++)
                {
                    var thread = new Thread(() =>
                    {
                        (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture) = (culture, texts);
                        Work();
                    }) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "Citire jurnal " + (i + 1) };
                    _threads.Add(thread);
                    thread.Start();
                }
            }

            /// <summary>Waits for a part. Parts are begun in order and each one that was begun gets here, whole or broken.</summary>
            public Part Take(long number)
            {
                lock (_gate)
                {
                    Part? part;
                    while (!_ready.Remove(number, out part)) Monitor.Wait(_gate);
                    _taken = number + 1;
                    Monitor.PulseAll(_gate);
                    return part;
                }
            }

            private long? Begin()
            {
                lock (_gate)
                {
                    while (!_over && _next - _taken >= _ahead) Monitor.Wait(_gate);
                    return _over ? null : _next++;
                }
            }

            private void Work()
            {
                ILogReader<T>? reader = null;
                (long Position, string Mark) at = (0, "");
                try
                {
                    while (Begin() is { } number)
                    {
                        var part = new Part();
                        try { ReadPart(reader ??= _log.Open(), number * _log.Size, part, ref at); }
                        catch (Exception) { part.Broken = true; }   // not hidden: the single reader that goes on from here meets the same and says it
                        lock (_gate)
                        {
                            _ready[number] = part;
                            _over |= part.Broken || part.Last;
                            Monitor.PulseAll(_gate);
                        }
                    }
                }
                finally { reader?.Dispose(); }
            }

            private void ReadPart(ILogReader<T> reader, long first, Part part, ref (long Position, string Mark) at)
            {
                if (first > 0)
                {
                    if (at.Position == first) part.Before = at.Mark;   // this reader read the part before too: it stands there already
                    else
                    {
                        reader.Seek(first - 1);
                        part.Before = reader.ReadMark();
                        if (part.Before is null) { part.Broken = true; return; }
                    }
                }
                while (part.Records.Count < _log.Size)
                {
                    if (_left) { part.Broken = true; return; }
                    if (reader.Read() is not { } record) { part.Last = true; return; }
                    part.Records.Add(record);
                }
                at = (first + _log.Size, _log.MarkOf(part.Records[^1]));
            }

            public void Dispose()
            {
                lock (_gate)
                {
                    _over = _left = true;
                    Monitor.PulseAll(_gate);
                }
                foreach (var thread in _threads) thread.Join();   // the file is free when the reading ends
            }
        }

        private int ReaderCount => readers;
        private int Size => partSize;
        private ILogReader<T> Open() => open();
        private string MarkOf(T record) => markOf(record);
    }
}
