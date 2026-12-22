using LogAnalyzer.Dfir.Devices;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>The monitor is owned by a file held open in the administrators-only folder, never by a name anybody may create first.</summary>
public sealed class DeviceMonitorOwnershipTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("la-owner-").FullName;
    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Lock => Path.Combine(_root, "device_monitor", DeviceJournalStore.OwnerLockName);

    [Fact]
    public void A_second_owner_is_another_instance_until_the_first_lets_go()
    {
        Assert.Equal(MonitorOwnership.Owner, DeviceJournalStore.TryLock(Lock, out var first).State);
        using (first)
        {
            Assert.Equal(MonitorOwnership.OtherInstance, DeviceJournalStore.TryLock(Lock, out var second).State);
            Assert.Null(second);
        }
        Assert.Equal(MonitorOwnership.Owner, DeviceJournalStore.TryLock(Lock, out var third).State);
        third!.Dispose();
    }

    [Fact]
    public void Whatever_else_keeps_the_monitor_from_starting_is_a_failure_with_its_reason()
    {
        Directory.CreateDirectory(Lock);      // a folder in the place of the file
        var result = DeviceJournalStore.TryLock(Lock, out var held);
        Assert.Equal(MonitorOwnership.Failed, result.State);
        Assert.NotEqual("", result.Reason);
        Assert.Null(held);
    }

    [Fact]
    public void The_monitor_is_not_owned_by_a_named_object()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !Directory.Exists(Path.Combine(d.FullName, "LogAnalyzer.Dfir.Core"))) d = d.Parent;
        var source = File.ReadAllText(Path.Combine(d!.FullName, "LogAnalyzer.Dfir.Core", "Devices", "DeviceMonitorJournal.cs"));
        Assert.DoesNotContain("new Mutex", source);
        Assert.DoesNotContain(@"Global\LogAnalyzer", source);
    }

    /// <summary>The control reads this: an unreadable journal is a problem with its cause (D05 is then NEDETERMINAT), never an empty journal.</summary>
    [Fact]
    public void A_journal_held_open_by_another_program_is_said_to_be_unreadable()
    {
        var path = Path.Combine(_root, "device_monitor.json");
        Assert.Null(DeviceJournalStore.Save(path, new DeviceJournal()));
        using var held = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
        DeviceJournalStore.Load(path, out var problem);
        Assert.Contains("nu poate fi citit", problem);
    }
}
