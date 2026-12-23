using LogAnalyzer.Core.Services.Edition;
using LogAnalyzer.Dfir.Devices;
using LogAnalyzer.Dfir.Windows.Audit;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>The readings of the device list that fail: one sealed record when they stop, one when they are back, and the time in between is not a watched time for the control.</summary>
public sealed class DeviceReadingsTests
{
    private static readonly DateTimeOffset T0 = new(2027, 3, 1, 8, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Silence = TimeSpan.FromMinutes(3);
    private static string Time(DateTimeOffset t) => t.ToString("HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);

    private static DeviceReadings Started()
    {
        var r = new DeviceReadings(Silence);
        r.Started(T0);
        return r;
    }

    [Fact]
    public void A_whole_night_of_failed_readings_gives_two_records_with_the_true_reason()
    {
        var r = Started();
        Assert.Null(r.Good(T0.AddSeconds(2)));
        var records = new List<SealedGap>();
        for (var t = T0.AddSeconds(4); t < T0.AddHours(8); t = t.AddSeconds(2)) records.AddRange(r.Failed(t, t, "motiv de test"));
        var stopped = Assert.Single(records);
        Assert.Equal((T0.AddSeconds(2), T0.AddSeconds(4)), (stopped.FromUtc, stopped.ToUtc));
        Assert.Equal(DeviceReadings.StoppedReason + ": motiv de test", stopped.Reason);
        var back = r.Good(T0.AddHours(8));
        Assert.Equal((T0.AddSeconds(2), T0.AddHours(8), DeviceReadings.IntervalReason + ": motiv de test"), (back!.FromUtc, back.ToUtc, back.Reason));
        Assert.False(r.Failing);
        Assert.Null(r.Good(T0.AddHours(8).AddSeconds(2)));
        Assert.Null(r.Closed(T0.AddHours(9)));
    }

    [Fact]
    public void The_page_says_since_when_and_why_and_that_a_connection_is_not_recorded()
    {
        var r = Started();
        Assert.Equal("", r.Banner(Time, "la 2 secunde"));
        r.Failed(T0, T0, "motiv.");
        Assert.StartsWith("Lista dispozitivelor nu a putut fi citită niciodată de la pornirea monitorului (08:00:00): motiv. Ce se conectează acum nu se vede și nu se înregistrează", r.Banner(Time, "la 2 secunde"));
        r.Good(T0.AddMinutes(1));
        Assert.Equal("", r.Banner(Time, "la 2 secunde"));
        r.Failed(T0.AddMinutes(2), T0.AddMinutes(2), "motiv");
        r.Failed(T0.AddMinutes(3), T0.AddMinutes(3), "alt motiv");
        Assert.StartsWith("Lista dispozitivelor nu a mai fost citită de la 08:01:00: alt motiv. ", r.Banner(Time, "la 2 secunde"));
        Assert.EndsWith("Citirea se reîncearcă singură, la 2 secunde.", r.Banner(Time, "la 2 secunde"));
    }

    /// <summary>The station slept for a night and the first reading after it failed: the night is a pause, only the rest is a reading that failed.</summary>
    [Fact]
    public void A_pause_before_the_first_failure_keeps_its_own_reason()
    {
        var r = Started();
        r.Good(T0);
        var night = T0.AddHours(9);
        var records = r.Failed(night, night.AddSeconds(1), "motiv");
        Assert.Equal([(T0, night, DeviceReadings.PauseReason), (night, night.AddSeconds(1), DeviceReadings.StoppedReason + ": motiv")], records.Select(g => (g.FromUtc, g.ToUtc, g.Reason)));
        Assert.Equal(night, r.Good(night.AddSeconds(3))!.FromUtc);
        // a reading that hangs for minutes and then fails is not a pause of the station
        Assert.Single(r.Failed(night.AddSeconds(5), night.AddMinutes(20), "motiv"));
    }

    [Fact]
    public void A_monitor_closed_while_the_readings_fail_closes_the_interval()
    {
        var r = Started();
        r.Good(T0);
        r.Failed(T0.AddMinutes(1), T0.AddMinutes(1), "motiv");
        var closed = r.Closed(T0.AddHours(1))!;
        Assert.Equal((T0, T0.AddHours(1)), (closed.FromUtc, closed.ToUtc));
        Assert.StartsWith(DeviceReadings.IntervalReason, closed.Reason);
        Assert.Contains("până la oprirea monitorului: motiv", closed.Reason);
    }

    // ---- the control ----

    private static MonitorRun Run(string id, DateTimeOffset start, DateTimeOffset last, bool stopped = false) => new() { RunId = id, StartUtc = start, LastBeatUtc = last, EndUtc = stopped ? last : null };
    private static SealedGap Stopped(string run, DateTimeOffset from) => new(from, from.AddSeconds(2), DeviceReadings.StoppedReason + ": motiv de test") { RunId = run };
    private static SealedGap Interval(string run, DateTimeOffset from, DateTimeOffset to) => new(from, to, DeviceReadings.IntervalReason + ": motiv de test") { RunId = run };

    [Fact]
    public void An_interval_without_readings_is_not_covered_whether_it_ended_or_not()
    {
        var run = Run("A", T0, T0.AddHours(10));
        var from = T0.AddHours(2);
        // it ended: the record of the whole interval counts, the one of its start says nothing more
        Assert.Equal([new CoverageGap(from, T0.AddHours(4))], DeviceMonitorCoverage.Gaps([run], T0, T0.AddHours(10), [Stopped("A", from), Interval("A", from, T0.AddHours(4))]));
        // the readings still fail (the control is made now), although the heartbeats of the monitor go on
        Assert.Equal([new CoverageGap(from, T0.AddHours(10))], DeviceMonitorCoverage.Gaps([run], T0, T0.AddHours(10), [Stopped("A", from)]));
        // the program was ended meanwhile: until the next run
        var next = Run("B", T0.AddHours(6), T0.AddHours(10));
        Assert.Equal([new CoverageGap(from, T0.AddHours(6))], DeviceMonitorCoverage.Gaps([Run("A", T0, T0.AddHours(5)), next], T0, T0.AddHours(10), [Stopped("A", from)]));
        // the record of another run does not close it
        Assert.Equal(2, DeviceMonitorCoverage.Lost([Stopped("A", from), Interval("B", from, from.AddHours(1))], [run]).Count);
    }

    [Fact]
    public void What_is_found_at_the_next_start_happened_after_the_last_good_reading_of_the_previous_run()
    {
        var a = Run("A", T0, T0.AddHours(9), stopped: true);
        Assert.Null(DeviceMonitorCoverage.LastWatched([], []));
        Assert.Equal(T0.AddHours(9), DeviceMonitorCoverage.LastWatched([a], []));
        Assert.Equal(T0.AddHours(9), DeviceMonitorCoverage.LastWatched([a], [Interval("A", T0.AddHours(1), T0.AddHours(2))]));
        Assert.Equal(T0.AddHours(1), DeviceMonitorCoverage.LastWatched([a], [Stopped("A", T0.AddHours(1)), Interval("A", T0.AddHours(1), T0.AddHours(9).AddSeconds(-1))]));
        Assert.Equal(T0.AddHours(1), DeviceMonitorCoverage.LastWatched([Run("A", T0, T0.AddHours(9))], [Stopped("A", T0.AddHours(1))]));
        // a pause of the station and, right after it, readings that failed until the end
        Assert.Equal(T0.AddHours(1), DeviceMonitorCoverage.LastWatched([a], [new SealedGap(T0.AddHours(1), T0.AddHours(8), DeviceReadings.PauseReason) { RunId = "A" }, Interval("A", T0.AddHours(8), T0.AddHours(9))]));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Check_D05_counts_the_interval_as_not_watched_and_does_not_say_that_the_monitor_did_not_run(bool ended)
    {
        var to = T0.AddHours(10);
        var from = T0.AddHours(2);
        var run = Run("A", T0, to);
        var device = new DeviceJournalEntry { Identity = "SN|046D:C077|FAKEMOUSE", Class = DeviceClass.Mouse, Name = "Fake Mouse", Present = true, FirstSeenUtc = T0.AddDays(-9), LastConnectedUtc = T0.AddDays(-9) };
        var audit = new DeviceAuditReading(true, new Dictionary<string, string>(), [], 0)
        {
            Runs = [run], Gaps = ended ? [Stopped("A", from), Interval("A", from, T0.AddHours(4))] : [Stopped("A", from)],
            Devices = [new SealedDevice(device.Identity, "Mouse", "FAKEMOUSE", T0.AddDays(-9), T0.AddDays(-9), device.Name)],
        };
        var r = ControlEvaluator.Evaluate(new StationFacts
        {
            Host = "LAB-PC", Posture = StationPosture.Standalone, IsAdministrator = true, CollectedUtc = to, PeriodStartUtc = T0, PeriodEndUtc = to,
            DeviceMonitor = new DeviceJournal { Runs = [run.Copy()], Devices = [device] }, DeviceAudit = audit,
        });
        var d = r.Checks.Single(c => c.Id == "D05");
        var until = ReportClock.Stamp(ended ? T0.AddHours(4) : to);
        Assert.Equal(ControlStatus.DeVerificat, d.Status);
        Assert.Contains(d.Evidence, e => e.StartsWith("INTERVAL NEACOPERIT: dispozitivele nu au fost urmărite") && e.Contains(ReportClock.Stamp(from)) && e.Contains(until));
        var lost = Assert.Single(d.Evidence, e => e.StartsWith("INTERVAL PIERDUT"));
        Assert.Contains($"{ReportClock.Stamp(from)} – {until} — lista dispozitivelor nu", lost);
        Assert.Contains("motiv de test", lost);
        Assert.DoesNotContain("monitorul nu a rulat", d.Detail);
        Assert.Contains(ControlReportPdf.DeviceSectionLines(r).Select(l => l.Text), l => l.StartsWith("Acoperire incompletă") && l.Contains(ReportClock.Stamp(from)) && l.Contains(until));
    }
}
