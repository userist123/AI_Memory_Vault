using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using LogAnalyzer.Core.Models;

namespace LogAnalyzer.Core.Services.Network
{
    /// <summary>
    /// One turn of the live queue on the screen's thread. The rules run there, and a long script takes milliseconds, so a turn ends when its time is spent: what
    /// is left stays in the queue, in order, for the next turn.
    /// </summary>
    public static class LiveBatching
    {
        public static readonly TimeSpan Budget = TimeSpan.FromMilliseconds(40);

        /// <summary>Takes at most <paramref name="max"/> events in order, giving each to <paramref name="evaluate"/>; at least one when the queue has one.</summary>
        public static List<ParsedEvent> Take(ConcurrentQueue<ParsedEvent> queue, int max, TimeSpan budget, Action<ParsedEvent> evaluate)
        {
            var taken = new List<ParsedEvent>();
            var clock = Stopwatch.StartNew();
            while (taken.Count < max && queue.TryDequeue(out var ev))
            {
                taken.Add(ev);
                evaluate(ev);
                if (clock.Elapsed >= budget) break;
            }
            return taken;
        }
    }
}
