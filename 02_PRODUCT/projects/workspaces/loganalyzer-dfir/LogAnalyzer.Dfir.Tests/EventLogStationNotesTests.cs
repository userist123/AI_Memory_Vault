using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Windows.Acquisition;
using LogAnalyzer.Dfir.Windows.Investigation;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>The Windows logs a station does not have or keeps switched off: said once, in words, with every name, and not as something that could not be read.</summary>
public sealed class EventLogStationNotesTests
{
    [Theory]
    [InlineData("Microsoft-Windows-Storage-ClassPnP/Operational")]
    [InlineData("Microsoft-Windows-DeviceSetupManager/Admin")]
    [InlineData("Microsoft-Windows-Ntfs/Operational")]
    [InlineData("Microsoft-Windows-StorageSpaces-Driver/Operational")]
    public void The_logs_that_remember_a_removed_device_are_collected(string channel) => Assert.Contains(channel, EventLogCollector.Channels);

    [Fact]
    public void An_old_Windows_gets_one_sentence_with_every_missing_log()
    {
        var absent = EventLogCollector.Channels.Skip(3).Take(14).ToList();
        var off = EventLogCollector.Channels.Skip(17).Take(2).ToList();
        var notes = EventLogCollector.StationNotes(absent, off).ToList();
        Assert.Equal(2, notes.Count);
        Assert.StartsWith("14 jurnale nu există pe această stație", notes[0]);
        Assert.StartsWith("2 jurnale sunt oprite pe această stație", notes[1]);

        var gap = GapWording.Of("EventLogCollector", EvidenceStatus.Partial, notes, requiresElevation: false, elevated: true);
        Assert.All(absent.Concat(off), ch => Assert.Contains(ch, gap.Reason));          // the gap quotes at most eight lines: one line per log lost the rest
        Assert.Equal("O parte din surse nu există pe această stație (sau stația nu le ține)", gap.Impact);
        Assert.Equal("", gap.AlternativeSource);
    }

    [Fact]
    public void One_log_is_said_in_the_singular_and_a_complete_station_says_nothing()
    {
        Assert.Equal(["1 jurnal nu există pe această stație (versiunea de Windows sau programele instalate nu îl au): A", "1 jurnal este oprit pe această stație, iar evenimentele din timpul cât un jurnal este oprit nu există: B"],
            EventLogCollector.StationNotes(["A"], ["B"]));
        Assert.Empty(EventLogCollector.StationNotes([], []));
    }

    [Fact]
    public void A_log_that_could_not_be_read_still_makes_the_gap_a_failure_to_read()
    {
        string[] errors = ["Security: export refuzat (cod 5: acces refuzat)", .. EventLogCollector.StationNotes(["A"], [])];
        Assert.False(GapWording.DoesNotExistHere(errors));
    }
}
