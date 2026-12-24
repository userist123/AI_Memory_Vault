using LogAnalyzer.Dfir.Auth;
using LogAnalyzer.Dfir.Devices;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>A journal another program holds open is not an empty journal: it is tried again, never written over unread, and merged when it can be read.</summary>
public sealed class DeviceJournalUnreadTests : IDisposable
{
    private static readonly DateTimeOffset T0 = new(2027, 3, 1, 8, 0, 0, TimeSpan.Zero);
    private readonly string _dir = Directory.CreateTempSubdirectory("la-unread-").FullName;
    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string File_ => Path.Combine(_dir, "device_monitor.json");

    private static DeviceJournalEntry Row(string id, DateTimeOffset seen, string number = "", bool present = false) =>
        new() { Identity = id, Class = DeviceClass.UsbStorage, Name = id, FirstSeenUtc = seen, LastConnectedUtc = seen, RegistrationNumber = number, Present = present };

    private void Saved(params DeviceJournalEntry[] rows) => Assert.Null(DeviceJournalStore.Save(File_, new DeviceJournal { Devices = [.. rows] }));

    private FileStream Hold() => new(File_, FileMode.Open, FileAccess.Read, FileShare.None);

    private static string? NoAudit(string ev, string detail) => throw new InvalidOperationException("nothing is sealed for a held file");

    private static DeviceAuditReading Sealed(string id, string number) =>
        new(true, new Dictionary<string, string> { [id] = number }, [], 0) { Devices = [new SealedDevice(id, "UsbStorage", "", T0, T0, id)] };

    [Fact]
    public void A_journal_held_for_a_moment_is_read()
    {
        Saved(Row("A", T0));
        var held = Hold();
        var release = new Thread(() => { Thread.Sleep(300); held.Dispose(); });      // its own thread: the pool can be busy with other tests for longer than the store waits
        release.Start();
        var j = DeviceJournalStore.LoadForMonitor(File_, NoAudit, out var problem);
        release.Join();
        Assert.Equal("", problem);
        Assert.Equal("", j.UnreadReason);
        Assert.Equal("A", Assert.Single(j.Devices).Identity);
    }

    [Fact]
    public void A_journal_held_all_the_time_is_never_written_over_and_is_merged_when_released()
    {
        Saved(Row("A", T0, number: "R-7"), Row("B", T0, present: true));
        var before = File.ReadAllBytes(File_);
        DeviceJournal live;
        using (Hold())
        {
            live = DeviceJournalStore.LoadForMonitor(File_, NoAudit, out var problem, () => Sealed("A", "R-7"));
            Assert.Contains("nu poate fi citit", problem);
            Assert.Contains("nu se scrie nimic", problem);
            Assert.DoesNotContain("deteriorat", problem);
            Assert.Equal("R-7", Assert.Single(live.Devices).RegistrationNumber);      // known from the sealed audit: not an unnumbered new stick
            Assert.NotNull(DeviceJournalStore.Save(File_, live));
            Assert.Null(DeviceJournalStore.ReadAgain(File_, NoAudit, null, out _));
        }
        Assert.NotNull(DeviceJournalStore.Save(File_, live));                        // released but still not read
        Assert.Equal(before, File.ReadAllBytes(File_));

        var since = T0.AddDays(1);
        DeviceJournalMerge.StartRun(live, "run2", since);
        live.Devices.Add(Row("C", since.AddMinutes(1), present: true));
        DeviceJournalMerge.AddAlert(live, new DeviceAlertRecord(since.AddMinutes(1), "C", "C", DeviceClass.UsbStorage, DeviceAlertSeverity.Info, "dispozitiv conectat"));
        var disk = DeviceJournalStore.ReadAgain(File_, NoAudit, null, out var none)!;
        Assert.Equal("", none);
        DeviceJournalRebuild.Absorb(live, disk, since);
        Assert.Equal(["A", "B", "C"], live.Devices.Select(d => d.Identity).Order());
        Assert.Equal("R-7", live.Find("A")!.RegistrationNumber);
        Assert.Equal(T0, live.Find("A")!.FirstSeenUtc);
        Assert.Single(live.Alerts);
        Assert.Equal("run2", Assert.Single(live.Runs).RunId);
        Assert.Null(DeviceJournalStore.Save(File_, live));
        Assert.Equal(3, DeviceJournalStore.Load(File_, out _).Devices.Count);
    }

    [Fact]
    public void A_row_missing_from_the_file_is_not_put_back_from_the_sealed_audit()
    {
        var live = new DeviceJournal { UnreadReason = "x", Devices = [Row("A", T0)] };
        DeviceJournalRebuild.Absorb(live, new DeviceJournal(), T0.AddDays(1));
        Assert.Empty(live.Devices);
    }

    [Fact]
    public void A_damaged_journal_is_not_called_held_and_an_absent_one_is_the_only_new_empty_one()
    {
        var fresh = DeviceJournalStore.LoadForMonitor(File_, NoAudit, out var nothing);
        Assert.Equal(("", ""), (nothing, fresh.UnreadReason));
        Assert.Null(DeviceJournalStore.Save(File_, fresh));
        File.WriteAllText(File_, "{ nu este json");
        var j = DeviceJournalStore.LoadForMonitor(File_, (_, _) => null, out var problem);
        Assert.Equal("", j.UnreadReason);
        Assert.Contains("deteriorat", problem);
        Assert.DoesNotContain("nu poate fi citit:", problem);
    }

    [Fact]
    public void The_old_journal_is_not_moved_over_a_new_one_that_cannot_be_read()
    {
        Saved(Row("A", T0));
        var before = File.ReadAllBytes(File_);
        var legacy = Path.Combine(_dir, "legacy.json");
        Assert.Null(DeviceJournalStore.Save(legacy, new DeviceJournal { Devices = [Row("OLD", T0)] }));
        using (Hold())
            Assert.Contains("nu a fost mutat", DeviceJournalStore.MigrateLegacy(legacy, File_, (_, _) => null));
        Assert.Equal(before, File.ReadAllBytes(File_));
        Assert.True(File.Exists(legacy));
    }

    [Fact]
    public void The_old_journal_that_is_held_is_not_moved_and_stays_for_the_next_start()
    {
        var legacy = Path.Combine(_dir, "legacy.json");
        Assert.Null(DeviceJournalStore.Save(legacy, new DeviceJournal { Devices = [Row("OLD", T0)] }));
        using (new FileStream(legacy, FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.Contains("nu a putut fi mutat", DeviceJournalStore.MigrateLegacy(legacy, File_, NoAudit));
        Assert.False(File.Exists(File_));
        Assert.Null(DeviceJournalStore.MigrateLegacy(legacy, File_, (_, _) => null));
        Assert.Equal("OLD", Assert.Single(DeviceJournalStore.Load(File_, out _).Devices).Identity);
    }

    /// <summary>The application killed before the journal was read: the record sealed at the start explains it. Once the journal was read, nothing is excused.</summary>
    [Fact]
    public void A_killed_monitor_that_never_read_its_journal_is_not_accused_and_a_read_journal_is_not_excused()
    {
        var t = T0.AddHours(1);
        var (from, to) = (T0.AddDays(-1), T0.AddDays(3));
        var audit = new DeviceAuditReading(true, new Dictionary<string, string>(), [], 0)
        {
            Devices = [new SealedDevice("C", "UsbStorage", "", t, t, "C")],
            Runs = [new MonitorRun { RunId = "r", StartUtc = T0.AddSeconds(1), LastBeatUtc = t }],
            Gaps = [new SealedGap(T0, T0, DeviceJournalStore.UnreadSince)],
        };
        Assert.Empty(DeviceMonitorAuditCheck.DeviceMismatches(new DeviceJournal(), audit, from, to, []));
        Assert.Empty(DeviceMonitorCoverage.CrossCheck([], audit.Runs, from, to, audit.Gaps));
        var read = audit with { Gaps = [.. audit.Gaps, new SealedGap(T0, t, DeviceJournalStore.UnreadRead + " (adăugat după citire)")] };
        Assert.NotEmpty(DeviceMonitorAuditCheck.DeviceMismatches(new DeviceJournal(), read, from, to, []));
        // a record sealed after the next run started is that run's: the journal must have it
        var next = audit with
        {
            Devices = [new SealedDevice("D", "UsbStorage", "", T0.AddDays(2), T0.AddDays(2), "D")],
            Runs = [.. audit.Runs, new MonitorRun { RunId = "s", StartUtc = T0.AddDays(1), LastBeatUtc = T0.AddDays(2) }],
        };
        Assert.NotEmpty(DeviceMonitorAuditCheck.DeviceMismatches(new DeviceJournal(), next, from, to, []));
        Assert.Equal(DeviceJournalStore.UnreadSince, OperationAudit.DeviceField(DeviceJournalStore.UnreadSince));
    }

    /// <summary>What the monitor sealed while it could never write its journal is not a row somebody removed; the same without that sealed gap still is.</summary>
    [Fact]
    public void Records_of_a_time_the_journal_was_never_written_in_are_not_a_tampering_finding()
    {
        var t = T0.AddHours(1);
        var j = new DeviceJournal();
        var audit = new DeviceAuditReading(true, new Dictionary<string, string>(), [], 0)
        {
            Devices = [new SealedDevice("C", "UsbStorage", "", t, t, "C")],
            InfoAlerts = [new DeviceAuditAlert(t, "C", "C", "dispozitiv conectat", "UsbStorage")],
            Presence = [new SealedPresence(t, "C", "UsbStorage", true, "user")],
            Runs = [new MonitorRun { RunId = "r", StartUtc = T0, LastBeatUtc = t, EndUtc = t }],
        };
        var (from, to) = (T0.AddDays(-1), T0.AddDays(1));
        Assert.NotEmpty(DeviceMonitorAuditCheck.DeviceMismatches(j, audit, from, to, []));
        Assert.NotEmpty(DeviceMonitorCoverage.CrossCheck(j.Runs, audit.Runs, from, to, audit.Gaps));
        var unwritten = audit with { Gaps = [new SealedGap(T0, T0.AddHours(2), DeviceJournalStore.UnreadNeverWritten)] };
        Assert.Empty(DeviceMonitorAuditCheck.DeviceMismatches(j, unwritten, from, to, []));
        Assert.Empty(DeviceMonitorAuditCheck.PresenceMismatches(j, unwritten, from, to, []));
        Assert.Empty(DeviceMonitorCoverage.CrossCheck(j.Runs, unwritten.Runs, from, to, unwritten.Gaps));
        Assert.DoesNotContain(";", DeviceJournalStore.UnreadNeverWritten);        // the sealed field keeps the text as it is
        Assert.Equal(DeviceJournalStore.UnreadNeverWritten, OperationAudit.DeviceField(DeviceJournalStore.UnreadNeverWritten));
    }
}
