using System;
using System.Threading;

namespace LogAnalyzer.Infrastructure.Services
{
    /// <summary>
    /// One change of the working database at a time. An import or a case goes first: the work done in between (rows of an older version, compacting the file) takes the turn only when
    /// nobody waits for it. A lock alone gives no order, and the thread that has just let it go usually gets it again.
    /// </summary>
    internal sealed class WriteTurn
    {
        private readonly object _turn = new();
        private int _wanted;

        /// <summary>An import or a case writes or waits to write.</summary>
        public bool Wanted => Volatile.Read(ref _wanted) > 0;

        public void Write(Action write)
        {
            Interlocked.Increment(ref _wanted);
            try { lock (_turn) write(); }
            finally { Interlocked.Decrement(ref _wanted); }
        }

        /// <summary>May run inside <see cref="Write"/> too, as a part of it.</summary>
        public void WriteInBetween(Action write)
        {
            if (!Monitor.IsEntered(_turn)) SpinWait.SpinUntil(() => !Wanted);
            lock (_turn) write();
        }
    }
}
