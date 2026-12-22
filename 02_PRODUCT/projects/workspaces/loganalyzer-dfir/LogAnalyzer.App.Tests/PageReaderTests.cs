using System.Collections.Concurrent;
using LogAnalyzer.UI.ViewModels;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>
/// The pages over the working database read away from the window's thread: only the newest request of a page is shown, a superseded one stops, and the reads run one at a time,
/// the page in view first. The window is the thread of the test, which runs what was posted to it when it asks for it.
/// </summary>
public sealed class PageReaderTests
{
    private static readonly TimeSpan Never = TimeSpan.FromHours(1);
    private readonly BlockingCollection<Action> _window = [];
    private readonly List<string> _shown = [];
    private string _inView = "events";

    private PageReader Reader(TimeSpan? slowAfter = null) => new(_window.Add, page => page == _inView ? 1 : 0, slowAfter ?? Never);

    /// <summary>The window handles the next thing posted to it.</summary>
    private void Handle()
    {
        Assert.True(_window.TryTake(out var action, TimeSpan.FromSeconds(20)), "nothing reached the window");
        action!();
    }

    private void Ask(PageReader reader, string page, string name, Func<CancellationToken, string>? read = null) =>
        reader.Read(page, read ?? (_ => name), _shown.Add, ex => _shown.Add(ex.GetType().Name));

    [Fact]
    public void The_read_runs_on_another_thread_and_the_result_is_shown_by_the_window()
    {
        int reading = 0, showing = 0;
        Reader().Read("events", _ => reading = Environment.CurrentManagedThreadId, _ => showing = Environment.CurrentManagedThreadId, _ => { });
        Handle();
        Assert.NotEqual(0, reading);
        Assert.NotEqual(Environment.CurrentManagedThreadId, reading);
        Assert.Equal(Environment.CurrentManagedThreadId, showing);
    }

    [Fact]
    public void A_newer_request_stops_the_running_one_and_only_the_newest_is_shown()
    {
        using var started = new ManualResetEventSlim();
        var stopped = new TaskCompletionSource();
        var reader = Reader();
        Ask(reader, "events", "old", stop =>
        {
            started.Set();
            Assert.True(stop.WaitHandle.WaitOne(TimeSpan.FromSeconds(20)), "the superseded search was left to run to its end");
            stopped.SetResult();
            stop.ThrowIfCancellationRequested();
            return "old";
        });
        Assert.True(started.Wait(TimeSpan.FromSeconds(20)));
        Ask(reader, "events", "new");
        Handle();
        Assert.True(stopped.Task.IsCompletedSuccessfully);
        Assert.Equal(["new"], _shown);
        Assert.False(_window.TryTake(out _, 50));   // nothing else is on its way
    }

    [Fact]
    public void A_result_that_was_ready_before_the_newer_request_is_not_shown_after_it()
    {
        var reader = Reader();
        Ask(reader, "events", "old");
        Assert.True(SpinWait.SpinUntil(() => _window.Count == 1, TimeSpan.FromSeconds(20)));   // read, posted, not handled yet
        Ask(reader, "events", "new");
        Handle();
        Assert.Empty(_shown);
        Handle();
        Assert.Equal(["new"], _shown);
    }

    [Fact]
    public void A_read_that_does_not_stop_is_not_shown_either()
    {
        using var go = new ManualResetEventSlim();
        var reader = Reader();
        Ask(reader, "events", "old", _ => { go.Wait(TimeSpan.FromSeconds(20)); return "old"; });
        Ask(reader, "events", "new");
        go.Set();
        while (_shown.Count == 0) Handle();
        Assert.Equal(["new"], _shown);
    }

    [Fact]
    public void A_dropped_request_shows_nothing_and_the_other_pages_still_get_theirs()
    {
        using var started = new ManualResetEventSlim();
        var reader = Reader();
        Ask(reader, "events", "events", stop => { started.Set(); stop.WaitHandle.WaitOne(TimeSpan.FromSeconds(20)); stop.ThrowIfCancellationRequested(); return "events"; });
        Ask(reader, "timeline", "timeline");
        Assert.True(started.Wait(TimeSpan.FromSeconds(20)));
        reader.Drop("events");
        Handle();
        Assert.Equal(["timeline"], _shown);
        Assert.False(_window.TryTake(out _, 50));
    }

    [Fact]
    public void An_error_reaches_its_page_and_the_next_request_works()
    {
        var reader = Reader();
        Ask(reader, "events", "x", _ => throw new InvalidOperationException("no"));
        Handle();
        Assert.Equal(["InvalidOperationException"], _shown);
        Ask(reader, "events", "again");
        Handle();
        Assert.Equal(["InvalidOperationException", "again"], _shown);
    }

    [Fact]
    public void A_page_says_that_it_is_searching_only_when_the_read_takes_long()
    {
        var slow = 0;
        Reader().Read("events", _ => 1, _ => _shown.Add("quick"), _ => { }, () => slow++);
        Handle();
        Assert.Equal((0, "quick"), (slow, _shown.Single()));

        using var go = new ManualResetEventSlim();
        Reader(TimeSpan.FromMilliseconds(20)).Read("events", _ => go.Wait(TimeSpan.FromSeconds(20)), _ => _shown.Add("long"), _ => { }, () => slow++);
        Handle();
        Assert.Equal((1, 1), (slow, _shown.Count));   // said while it still runs, with the rows of before still there
        go.Set();
        while (_shown.Count == 1) Handle();
        var said = slow;
        Assert.False(_window.TryTake(out var late, 700) && Run(late));
        Assert.Equal(said, slow);                      // and not again after the result
        static bool Run(Action a) { a(); return true; }
    }

    [Fact]
    public void A_page_does_not_wait_for_the_shared_threads_that_other_work_may_hold()
    {
        // a collection or an import can hold every thread of the pool, and while the processors are busy the runtime adds one only every few seconds
        using var go = new ManualResetEventSlim();
        var shared = new ConcurrentQueue<string>();
        void Note(string what) { if (Thread.CurrentThread.IsThreadPoolThread) shared.Enqueue(what); }
        var slow = 0;
        new PageReader(action => { Note("posted"); _window.Add(action); }, _ => 0, TimeSpan.FromMilliseconds(20))
            .Read("events", _ => { Note("read"); return go.Wait(TimeSpan.FromSeconds(60)); }, _ => _shown.Add("rows"), _ => { }, () => slow++);
        Handle();
        Assert.Equal((1, 0), (slow, _shown.Count));
        go.Set();
        while (_shown.Count == 0) Handle();
        Assert.Empty(shared);
    }

    [Fact]
    public void The_results_reach_the_window_in_the_order_of_the_reads()
    {
        // the way to the window of the first result takes a moment (the processors are busy): the read after it may not overtake it
        using var overtaken = new ManualResetEventSlim();
        var threadOfTheFirst = 0;
        var reader = new PageReader(action =>
        {
            var first = Environment.CurrentManagedThreadId == threadOfTheFirst;
            if (first) overtaken.Wait(TimeSpan.FromSeconds(1));
            _window.Add(action);
            if (!first) overtaken.Set();
        }, _ => 0, Never);
        using var both = new ManualResetEventSlim();
        Ask(reader, "events", "first", _ => { threadOfTheFirst = Environment.CurrentManagedThreadId; both.Wait(TimeSpan.FromSeconds(20)); return "first"; });
        Ask(reader, "timeline", "second");
        both.Set();
        while (_shown.Count < 2) Handle();
        Assert.Equal(["first", "second"], _shown);
    }

    [Fact]
    public void Reads_run_one_at_a_time_and_the_page_in_view_goes_first()
    {
        using var started = new ManualResetEventSlim();
        int running = 0, most = 0, runsOfHidden = 0;
        var order = new ConcurrentQueue<string>();
        string One(string name, CancellationToken stop, bool wait)
        {
            most = Math.Max(most, Interlocked.Increment(ref running));
            try
            {
                if (wait) { started.Set(); stop.WaitHandle.WaitOne(TimeSpan.FromSeconds(20)); stop.ThrowIfCancellationRequested(); }
                order.Enqueue(name);
                return name;
            }
            finally { Interlocked.Decrement(ref running); }
        }
        _inView = "events";
        var reader = Reader();
        // the timeline is not in view: its search is running when the events are asked for, so it gives way and starts again after them
        Ask(reader, "timeline", "", stop => One("timeline", stop, wait: Interlocked.Increment(ref runsOfHidden) == 1));
        Assert.True(started.Wait(TimeSpan.FromSeconds(20)));
        Ask(reader, "registry", "", stop => One("registry", stop, wait: false));
        Ask(reader, "events", "", stop => One("events", stop, wait: false));
        while (_shown.Count < 3) Handle();
        Assert.Equal(["events", "timeline", "registry"], order);
        Assert.Equal(["events", "timeline", "registry"], _shown);
        Assert.Equal((1, 2), (most, runsOfHidden));
    }
}
