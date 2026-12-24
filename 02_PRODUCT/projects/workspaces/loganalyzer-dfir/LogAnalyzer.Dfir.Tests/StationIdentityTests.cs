using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.Model;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>Senior review I1: a report on imported evidence must name the evidence's station, not the examiner's machine.</summary>
public class StationIdentityTests
{
    private static TimelineEvent E(string host) => new() { Time = new Timestamp(DateTimeOffset.UtcNow, "test", "utc"), Source = "EVTX", EvidenceId = "E1", Summary = "s", Host = host };

    [Fact]
    public void Imported_evidence_names_its_own_station_and_the_analysis_machine_separately()
    {
        var r = StationIdentity.FromEvidence([E("WS-07.corp.local"), E("WS-07"), E("ws-07")], "EXAMINER-PC");
        Assert.Equal("WS-07", r.Station);
        Assert.Equal("stația WS-07 (din probe; analiza a rulat pe EXAMINER-PC)", r.Line);
    }

    [Fact]
    public void Several_stations_are_all_listed_and_no_host_falls_back_with_a_note()
    {
        Assert.Contains("stațiile din probe: A (2 evenimente), B (1 eveniment)", StationIdentity.FromEvidence([E("A"), E("A"), E("B")], "X").Line);
        Assert.Contains("numele nu apare în probe; s-a folosit numele calculatorului pe care s-a făcut analiza", StationIdentity.FromEvidence([E(""), E("-")], "X").Line);   // true for an imported folder too
        Assert.Equal("stația X", StationIdentity.FromEvidence([E("x")], "X").Line);
    }

    [Fact]
    public void Brought_evidence_that_names_no_station_is_of_no_station_and_a_hive_names_it()
    {
        // tester T7-1: the computer of the analysis is not the station of the evidence
        var none = StationIdentity.FromEvidence([E(""), E("-")], "LAB-PC", caseStation: "");
        Assert.Equal(("stație neprecizată", "stație neprecizată (probele nu îi spun numele; analiza a rulat pe LAB-PC)"), (none.Station, none.Line));
        Assert.Equal(none.Line, StationIdentity.FromEvidence([], "LAB-PC", StationIdentity.Unknown).Line);
        var hive = StationIdentity.FromEvidence([], "LAB-PC", "STATIE-B");
        Assert.Equal(("STATIE-B", "stația STATIE-B (din probe; analiza a rulat pe LAB-PC)"), (hive.Station, hive.Line));
        Assert.Equal("LAB-PC", StationIdentity.FromEvidence([], "LAB-PC", "lab-pc").Station);   // collected here
        Assert.Equal("WS-07", StationIdentity.FromEvidence([E("WS-07")], "LAB-PC", "").Station);   // the events name it
    }
}
