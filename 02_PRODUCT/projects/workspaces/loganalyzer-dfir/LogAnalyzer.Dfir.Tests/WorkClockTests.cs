using System.Diagnostics;
using LogAnalyzer.Testing;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>The limits of the tests are only as good as their clock: one that stands still would let any slow code pass.</summary>
public class WorkClockTests
{
    [Fact]
    public void Work_is_counted_and_is_never_more_than_the_time_that_passed()
    {
        var wall = Stopwatch.StartNew();
        var clock = WorkClock.StartNew();
        while (clock.ElapsedMilliseconds < 100)
        {
            Thread.SpinWait(2000);
            Assert.True(wall.Elapsed < TimeSpan.FromSeconds(60), $"the clock shows {clock.Elapsed} after {wall.Elapsed} of work");
        }
        clock.Stop();
        Assert.True(clock.Elapsed <= wall.Elapsed + TimeSpan.FromMilliseconds(50), $"{clock.Elapsed} of work in {wall.Elapsed}");   // Windows counts the work in steps of 16 ms
        var stopped = clock.Elapsed;
        Thread.SpinWait(200_000);
        Assert.Equal(stopped, clock.Elapsed);
    }

    [Fact]
    public void Waiting_is_not_work()
    {
        var clock = WorkClock.StartNew();
        Thread.Sleep(600);
        Assert.True(clock.ElapsedMilliseconds < 200, clock.Elapsed.ToString());
    }

    [Fact]
    public void The_work_of_another_thread_cannot_be_read_by_mistake()
    {
        var clock = WorkClock.StartNew();
        Exception? refused = null;
        var other = new Thread(() => refused = Record.Exception(() => clock.Elapsed));
        other.Start();
        other.Join();
        Assert.IsType<InvalidOperationException>(refused);
    }
}
