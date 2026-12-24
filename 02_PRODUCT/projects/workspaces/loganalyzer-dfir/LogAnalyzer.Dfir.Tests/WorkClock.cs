using System.Runtime.InteropServices;

namespace LogAnalyzer.Testing;

/// <summary>
/// The stopwatch of a test that limits the work of the code („this text is read in a second”): it counts the processor time of the thread that started it, not the time on the wall. A build machine
/// runs several test programs at once, and the same work has waited there for a processor thirty times longer than it lasts. What waits on purpose (a lock, a time limit, another thread) is
/// measured with a <see cref="System.Diagnostics.Stopwatch"/>.
/// </summary>
internal sealed class WorkClock
{
    private readonly int _thread = Environment.CurrentManagedThreadId;
    private readonly TimeSpan _start = OfThisThread();
    private TimeSpan? _stopped;

    public static WorkClock StartNew() => new();

    public void Stop() => _stopped ??= Elapsed;

    public long ElapsedMilliseconds => (long)Elapsed.TotalMilliseconds;

    public TimeSpan Elapsed => _stopped
        ?? (Environment.CurrentManagedThreadId == _thread ? OfThisThread() - _start : throw new InvalidOperationException("This clock counts the work of one thread and is read on that thread."));

    private static TimeSpan OfThisThread()
    {
        if (OperatingSystem.IsWindows())
        {
            if (!GetThreadTimes(GetCurrentThread(), out _, out _, out long kernel, out long user)) throw new System.ComponentModel.Win32Exception();
            return TimeSpan.FromTicks(kernel + user);
        }
        const int threadProcessorTime = 3;                           // CLOCK_THREAD_CPUTIME_ID
        if (clock_gettime(threadProcessorTime, out var now) != 0) throw new System.ComponentModel.Win32Exception();
        return TimeSpan.FromSeconds(now.Seconds) + TimeSpan.FromTicks(now.Nanoseconds / TimeSpan.NanosecondsPerTick);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct UnixTime { public long Seconds, Nanoseconds; }

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentThread();

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetThreadTimes(IntPtr thread, out long created, out long ended, out long kernel, out long user);

    [DllImport("libc", SetLastError = true)]
    private static extern int clock_gettime(int clock, out UnixTime now);
}
