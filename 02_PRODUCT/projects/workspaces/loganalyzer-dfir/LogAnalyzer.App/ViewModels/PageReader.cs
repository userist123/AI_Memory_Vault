using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace LogAnalyzer.UI.ViewModels
{
    /// <summary>
    /// Reads what the pages show away from the window's thread. A page has one request at a time: a newer one stops the older (its token is cancelled, so the search ends there)
    /// and only the newest result is given back, so the rows of an earlier filter, page, import or case are never shown. Reads run one after another, the most urgent first;
    /// a less urgent one that is running gives way and starts again afterwards. No WPF here: <paramref name="post"/> brings an action to the window's thread.
    /// </summary>
    /// <param name="post">Runs an action on the window's thread, later.</param>
    /// <param name="urgency">How urgent the reads of a page are now (the page in view first).</param>
    /// <param name="slowAfter">How long a read may take before the page says that it is searching.</param>
    internal sealed class PageReader(Action<Action> post, Func<string, int> urgency, TimeSpan slowAfter)
    {
        private sealed class Request(string page, long number, Func<CancellationToken, Action> read, Action<Exception> failed)
        {
            public string Page => page;
            public long Number => number;
            public Func<CancellationToken, Action> Read => read;
            public Action<Exception> Failed => failed;
            /// <summary>Ends the request: a newer one came, the page was filled by something else, or the result was given.</summary>
            public CancellationTokenSource Over { get; } = new();
            /// <summary>Ends only the run: the request starts again after a more urgent one.</summary>
            public CancellationTokenSource? Run { get; set; }
            /// <summary>The result is on its way to the window.</summary>
            public bool Done { get; set; }
        }

        private static readonly TimeSpan AgainEvery = TimeSpan.FromMilliseconds(500);

        private readonly object _gate = new();
        private readonly Dictionary<string, Request> _newest = [];   // by page: waiting, running, or on its way to the window
        private Request? _running;
        private long _count;

        /// <summary>
        /// Asks for the content of a page. <paramref name="read"/> runs on a background thread; <paramref name="show"/> or <paramref name="failed"/> run on the window's thread,
        /// and only if nothing newer was asked for this page. <paramref name="slow"/> runs there while the read takes longer than expected, repeated until it ends.
        /// </summary>
        public void Read<T>(string page, Func<CancellationToken, T> read, Action<T> show, Action<Exception> failed, Action? slow = null)
        {
            Request request;
            lock (_gate)
            {
                End(page);
                request = new Request(page, ++_count, stop =>
                {
                    var result = read(stop);
                    return () => { try { show(result); } catch (Exception ex) { failed(ex); } };
                }, failed);
                _newest[page] = request;
                if (_running is { } other && urgency(page) > urgency(other.Page)) other.Run!.Cancel();
                Next();
            }
            if (slow is not null) OnItsOwnThread(() => SayItIsSlow(request, slow));
        }

        /// <summary>What is being read for this page is not wanted any more: it stops and nothing of it is shown.</summary>
        public void Drop(string page) { lock (_gate) End(page); }

        // Everything below that touches the fields runs under the lock.
        private void End(string page)
        {
            if (_newest.Remove(page, out var old)) old.Over.Cancel();
        }

        private void Next()
        {
            if (_running is not null) return;
            var next = _newest.Values.Where(r => !r.Done).OrderByDescending(r => urgency(r.Page)).ThenBy(r => r.Number).FirstOrDefault();
            if (next is null) return;
            _running = next;
            next.Run = CancellationTokenSource.CreateLinkedTokenSource(next.Over.Token);
            OnItsOwnThread(() => RunOne(next, next.Run.Token));
        }

        /// <summary>A collection or an import may hold every shared thread, and while the processors are busy the runtime adds one only every few seconds: a page does not wait for that.</summary>
        private static void OnItsOwnThread(Action work) => Task.Factory.StartNew(work, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

        private void RunOne(Request request, CancellationToken stop)
        {
            Action? give = null;
            try { give = request.Read(stop); }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }   // not wanted any more, or it gave way and starts again
            catch (Exception ex) { give = () => request.Failed(ex); }
            lock (_gate)
            {
                _running = null;
                request.Done = give is not null;
                // sent before the next read begins: that one may be over at once, and its result would reach the window first
                if (give is not null) post(() => Give(request, give));
                Next();
            }
        }

        private bool IsNewest(Request request)
        {
            lock (_gate) return _newest.TryGetValue(request.Page, out var newest) && ReferenceEquals(newest, request);
        }

        /// <summary>On the window's thread, where requests are made too: nothing newer can come between the question and the answer.</summary>
        private void Give(Request request, Action give)
        {
            if (!IsNewest(request)) return;
            Drop(request.Page);
            give();
        }

        private void SayItIsSlow(Request request, Action slow)
        {
            var over = request.Over.Token.WaitHandle;
            for (var wait = slowAfter; !over.WaitOne(wait); wait = AgainEvery)
                post(() => { if (IsNewest(request)) slow(); });
        }
    }
}
