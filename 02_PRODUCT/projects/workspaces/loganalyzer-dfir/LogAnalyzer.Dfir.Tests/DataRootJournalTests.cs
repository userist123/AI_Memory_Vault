using LogAnalyzer.Dfir.Devices;
using LogAnalyzer.Dfir.IO;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>Nothing that stands in the place of the monitor's journal keeps the application closed: it is replaced, and that is recorded.</summary>
public sealed class DataRootJournalTests : IDisposable
{
    private const string Journal = "device_monitor/device_monitor.json";
    private readonly string _root = Directory.CreateTempSubdirectory("la-journal-").FullName;
    private readonly string _outside = Directory.CreateTempSubdirectory("la-outside-").FullName;
    public void Dispose() { Directory.Delete(_root, recursive: true); Directory.Delete(_outside, recursive: true); }

    private string Full(string relative) => Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar));

    private void Put(string relative, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Full(relative))!);
        File.WriteAllText(Full(relative), text);
    }

    private (DataRootOutcome Outcome, List<DataRootQuestion> Asked) Start(FakeDataRootSystem s)
    {
        var asked = new List<DataRootQuestion>();
        return (DataRootGuard.Run(_root, s, true, q => { asked.Add(q); return false; }), asked);
    }

    private static string Replaced((DataRootOutcome Outcome, List<DataRootQuestion> Asked) start)
    {
        Assert.True(start.Outcome.Continue, start.Outcome.Notice);
        Assert.Empty(start.Asked);
        return Assert.Single(start.Outcome.Audit, a => a.Event == DataRootGuard.JournalReplacedEvent).Detail;
    }

    [Fact]
    public void A_hard_linked_journal_is_replaced_by_a_copy_with_the_same_content()
    {
        Put(Journal, "{\"continut\":1}");
        var s = new FakeDataRootSystem(_root);
        s.Own(Journal, new EntryFacts(FakeDataRootSystem.Admins, [(FakeDataRootSystem.Admins, FakeDataRootSystem.Full), ("S-1-5-11", 0x1301BF)], HardLinks: 2));
        var start = Start(s);
        Assert.Contains("copied=da", Replaced(start));
        Assert.Equal("{\"continut\":1}", File.ReadAllText(Full(Journal)));
        Assert.Equal(["device_monitor.json"], Directory.GetFiles(Full("device_monitor")).Select(Path.GetFileName));
        Assert.Equal(1, s.Of(Journal).HardLinks);
        Assert.Empty(Start(s).Outcome.Audit.Where(a => a.Event == DataRootGuard.NotVerifiedEvent));
    }

    [Fact]
    public void A_journal_that_is_a_link_is_removed_without_touching_its_target()
    {
        var target = Path.Combine(_outside, "tinta.txt");
        File.WriteAllText(target, "altceva");
        Directory.CreateDirectory(Full("device_monitor"));
        File.CreateSymbolicLink(Full(Journal), target);
        var s = new FakeDataRootSystem(_root);
        Assert.Contains("este o legătură", Replaced(Start(s)));
        Assert.Equal("altceva", File.ReadAllText(target));
        Assert.False(File.GetAttributes(Full(Journal)).HasFlag(FileAttributes.ReparsePoint));
        // what is there now is not a journal: the monitor seals a reset (and rebuilds from the audit) instead of taking it as an empty journal
        var sealedEvents = new List<string>();
        DeviceJournalStore.LoadForMonitor(Full(Journal), (ev, _) => { sealedEvents.Add(ev); return null; }, out var problem);
        Assert.Single(sealedEvents);
        Assert.Contains("deteriorat", problem);
    }

    [Fact]
    public void A_journal_that_is_a_folder_is_moved_aside()
    {
        Put(Journal + "/x.txt", "x");
        var s = new FakeDataRootSystem(_root);
        s.Own(Journal, FakeDataRootSystem.Planted);
        Assert.Contains("este un folder", Replaced(Start(s)));
        Assert.True(File.Exists(Full(Journal)));
        Assert.Single(Directory.GetDirectories(Full("device_monitor"), "device_monitor.json.deteriorat-*"));
    }

    [Fact]
    public void A_journal_too_large_is_kept_aside_and_a_new_one_stands_in_its_place()
    {
        Put(Journal, "mare");
        var s = new FakeDataRootSystem(_root);
        s.Lengths[Journal] = DeviceJournalStore.MaxJournalBytes + 1;
        Assert.Contains("copied=nu", Replaced(Start(s)));
        var aside = Assert.Single(Directory.GetFiles(Full("device_monitor"), "device_monitor.json.deteriorat-*"));
        Assert.Equal("mare", File.ReadAllText(aside));
    }

    [Fact]
    public void A_link_left_beside_the_journal_is_removed()
    {
        Put(Journal, "{}");
        Put(Journal + ".tmp-12", "x");
        var s = new FakeDataRootSystem(_root);
        s.Own(Journal + ".tmp-12", new EntryFacts(FakeDataRootSystem.Admins, [(FakeDataRootSystem.Admins, FakeDataRootSystem.Full)], HardLinks: 2));
        Replaced(Start(s));
        Assert.False(File.Exists(Full(Journal + ".tmp-12")));
        Assert.Equal("{}", File.ReadAllText(Full(Journal)));
    }

    [Fact]
    public void A_journal_held_so_that_it_cannot_be_replaced_still_does_not_stop_the_application()
    {
        Put(Journal, "{}");
        var s = new FakeDataRootSystem(_root);
        s.Own(Journal, new EntryFacts(FakeDataRootSystem.Admins, [(FakeDataRootSystem.Admins, FakeDataRootSystem.Full)], HardLinks: 2));
        s.Before = (_, what) => { if (what.StartsWith("redenumire", StringComparison.Ordinal)) throw new IOException("este ținut deschis de un program"); };
        var start = Start(s);
        Assert.True(start.Outcome.Continue);
        Assert.Contains("nu a putut fi înlocuit", start.Outcome.Notice);
    }

    /// <summary>A linked journal inside a folder of another account does not make that folder impossible to take over.</summary>
    [Fact]
    public void A_linked_journal_in_a_foreign_folder_does_not_stop_the_take_over()
    {
        Put(Journal, "{}");
        Put("profile/p.json", "P");
        var s = new FakeDataRootSystem(_root);
        s.Own("", FakeDataRootSystem.Planted);
        s.Own(Journal, new EntryFacts(FakeDataRootSystem.Admins, [(FakeDataRootSystem.Admins, FakeDataRootSystem.Full)], HardLinks: 2));
        var outcome = DataRootGuard.Run(_root, s, true, q => { Assert.True(q.CanTakeOver); return true; });
        Assert.True(outcome.Continue, outcome.Notice);
        Assert.Equal("P", File.ReadAllText(Full("profile/p.json")));
        Assert.False(File.Exists(Full(Journal)));
        Assert.Contains(outcome.Audit, a => a.Event == DataRootGuard.JournalReplacedEvent && a.Detail.Contains("copied=nu"));
    }

    /// <summary>A name that merely starts like the journal's is judged like any other; only what the application set aside is not asked about, and becomes Administrators'.</summary>
    [Theory]
    [InlineData(Journal + ".ascuns")]
    [InlineData(Journal + "x")]
    [InlineData(Journal + ".deteriorat-manual")]
    [InlineData(Journal + ".deteriorat-20270101000000.exe")]
    public void A_foreign_file_with_a_name_that_starts_like_the_journal_is_asked_about(string name)
    {
        Put(Journal, "{}");
        Put(name, "x");
        var s = new FakeDataRootSystem(_root);
        s.Own(name, FakeDataRootSystem.Planted);
        var (_, asked) = Start(s);
        Assert.Equal(name, Assert.Single(Assert.Single(asked).Decision.Foreign).Path);
    }

    [Theory]
    [InlineData(Journal + ".deteriorat-20270101000000")]
    [InlineData(Journal + ".deteriorat-20270101000000000")]
    [InlineData(Journal + ".inlocuit-20270101000000000")]
    public void What_the_application_set_aside_is_not_asked_about_and_gets_Administrators_as_owner(string name)
    {
        Put(Journal, "{}");
        Put(name, "x");
        var s = new FakeDataRootSystem(_root);
        s.Own(name, FakeDataRootSystem.Planted);
        var start = Start(s);
        Assert.True(start.Outcome.Continue, start.Outcome.Notice);
        Assert.Empty(start.Asked);
        Assert.True(Assert.Single(s.Applied, c => c.Path == name).TakeOwnership);
        Assert.All(s.Applied.Where(c => c.Path != name), c => Assert.False(c.TakeOwnership));
    }
}
